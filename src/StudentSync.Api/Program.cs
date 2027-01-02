using StudentSync.Contracts;
using Microsoft.AspNetCore.HttpOverrides;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using StudentSync.Api.Endpoints;
using StudentSync.Api.Hosting;
using StudentSync.Application.Common;
using StudentSync.Infrastructure;
using StudentSync.Infrastructure.Identity;
using StudentSync.Infrastructure.Persistence;
using StudentSync.Infrastructure.Seeding;

var builder = WebApplication.CreateBuilder(args);
if (builder.Environment.IsDevelopment())
{
    DevEnvironment.Load(builder.Environment.ContentRootPath);
    builder.Configuration.AddEnvironmentVariables();
}

builder.Host.UseSerilog((ctx, cfg) => cfg.ReadFrom.Configuration(ctx.Configuration).Enrich.FromLogContext().WriteTo.Console());

builder.Services.AddInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddScoped<INotificationDispatcher, NotificationDispatcher>();
builder.Services.AddScoped<IRealtimeNotifier, SignalRNotifier>();

var jobsMode = builder.Configuration["Jobs:Mode"] ?? "Hangfire";
if (jobsMode == "Inline")
{
    // AddInfrastructure registers the Hangfire adapter; drop it so service validation (on in Development) does not
    // try to construct it without Hangfire.
    builder.Services.RemoveAll<IBackgroundJobs>();
    builder.Services.AddSingleton<InlineBackgroundJobs>();
    builder.Services.AddScoped<IBackgroundJobs>(sp => sp.GetRequiredService<InlineBackgroundJobs>());
}
else
{
    builder.Services.AddHangfire(cfg => cfg
        .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
        .UseSimpleAssemblyNameTypeSerializer()
        .UseRecommendedSerializerSettings()
        .UsePostgreSqlStorage(o => o.UseNpgsqlConnection(builder.Configuration.GetConnectionString("Default")), new PostgreSqlStorageOptions { SchemaName = "hangfire", PrepareSchemaIfNecessary = true }));
    builder.Services.AddHangfireServer(o => o.WorkerCount = Math.Max(2, Environment.ProcessorCount));
}

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).Configure<IOptions<JwtOptions>>((o, jwt) =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = jwt.Value.Issuer,
        ValidAudience = jwt.Value.Audience,
        IssuerSigningKey = jwt.Value.Key(),
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = "name",
        RoleClaimType = ClaimNames.Role,
    };
    // SignalR sends the token on the query string for WebSocket connections.
    o.Events = new JwtBearerEvents
    {
        OnMessageReceived = ctx =>
        {
            var token = ctx.Request.Query["access_token"];
            if (!string.IsNullOrEmpty(token) && ctx.HttpContext.Request.Path.StartsWithSegments("/hubs")) ctx.Token = token;
            return Task.CompletedTask;
        },
        // A token is good for a quarter of an hour; an account that was switched off, deleted or given a new password
        // by the admin in the meantime is refused straight away (see AccountAccess).
        OnTokenValidated = async ctx =>
        {
            var access = ctx.HttpContext.RequestServices.GetRequiredService<StudentSync.Infrastructure.Identity.AccountAccess>();
            if (!Guid.TryParse(ctx.Principal?.FindFirst("sub")?.Value, out var userId)
                || !await access.AllowsAsync(userId, ctx.SecurityToken.ValidFrom, ctx.HttpContext.RequestAborted))
                ctx.Fail("This sign-in is no longer valid.");
        },
    };
});
builder.Services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
builder.Services.AddScoped<IAuthorizationHandler, PermissionHandler>();

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    // Sign-in attempts, per visitor: the address is the visitor's own (forwarded headers below), so one person's wrong
    // passwords never use up everybody's attempts.
    o.AddPolicy("auth", http => RateLimitPartition.GetFixedWindowLimiter(VisitorKey.Of(http.Connection.RemoteIpAddress),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimits:AuthPerMinute", 20), Window = TimeSpan.FromMinutes(1) }));
    // Keeping a session alive and signing out are done by the web server for everybody who is signed in, from its one
    // address. They get a bucket of their own, so a burst of sign-in attempts can never sign people out.
    o.AddPolicy("session", http => RateLimitPartition.GetFixedWindowLimiter(VisitorKey.Of(http.Connection.RemoteIpAddress),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimits:SessionPerMinute", 1200), Window = TimeSpan.FromMinutes(1) }));
    // Gateway webhooks: their own bucket, so sign-in traffic never throttles payment confirmations (and vice versa).
    o.AddPolicy("webhooks", http => RateLimitPartition.GetFixedWindowLimiter(VisitorKey.Of(http.Connection.RemoteIpAddress),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
    // Sending the public enquiry form, per visitor (the web server passes the visitor's address on, as for sign-in):
    // a few at once, then one more every two hours. One visitor can therefore neither use up everybody's allowance
    // nor reach the form's daily cap alone. Reading the form's class list is part of the website ("site" below).
    o.AddPolicy("enquiry", http => RateLimitPartition.GetTokenBucketLimiter(VisitorKey.Of(http.Connection.RemoteIpAddress),
        _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = builder.Configuration.GetValue("RateLimits:EnquiryBurst", 5), TokensPerPeriod = 1,
            ReplenishmentPeriod = TimeSpan.FromHours(2), QueueLimit = 0, AutoReplenishment = true,
        }));
    // The public website. Behind the web server every visitor arrives from one address, so this is a ceiling for the
    // whole site rather than per person; pages are also cached for a short while by the web app.
    o.AddPolicy("site", http => RateLimitPartition.GetFixedWindowLimiter(VisitorKey.Of(http.Connection.RemoteIpAddress),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimits:SitePerMinute", 6000), Window = TimeSpan.FromMinutes(1) }));
    // Pictures of the public website are fetched by visitors' browsers straight from this host: per visitor.
    o.AddPolicy("site-images", http => RateLimitPartition.GetFixedWindowLimiter("img|" + VisitorKey.Of(http.Connection.RemoteIpAddress),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = builder.Configuration.GetValue("RateLimits:SiteImagesPerMinute", 600), Window = TimeSpan.FromMinutes(1) }));
    // The readiness check asks the database each time: the platform calls it now and then, nobody needs it in a loop.
    o.AddPolicy("health", http => RateLimitPartition.GetFixedWindowLimiter("health|" + VisitorKey.Of(http.Connection.RemoteIpAddress),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) }));
    // Files sent through the general upload: a few at a time per person. The rest wait their turn (nothing of a
    // waiting file is read yet), so one account cannot fill the server's temporary space with many at once.
    o.AddPolicy("uploads", http => RateLimitPartition.GetConcurrencyLimiter("up|" + (http.User.FindFirst("sub")?.Value ?? VisitorKey.Of(http.Connection.RemoteIpAddress)),
        _ => new ConcurrencyLimiterOptions { PermitLimit = 4, QueueLimit = 20, QueueProcessingOrder = QueueProcessingOrder.OldestFirst }));
    o.AddPolicy("ai", http => RateLimitPartition.GetFixedWindowLimiter(http.User.FindFirst("sub")?.Value ?? "anon",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>("database", tags: ["ready"]);
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [])
    .AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = 2_000_000_000);

var app = builder.Build();

// The API is reached only through the web server (its reverse proxy, or the web app itself over the private network),
// which passes the visitor's address in X-Forwarded-For. Trust that header from private addresses only, one hop, so
// sign-in limits and the audit log see the visitor and not the web server.
var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor, ForwardLimit = 1 };
foreach (var (prefix, length) in new[] { ("10.0.0.0", 8), ("172.16.0.0", 12), ("192.168.0.0", 16), ("fc00::", 7) })
    forwarded.KnownIPNetworks.Add(new System.Net.IPNetwork(System.Net.IPAddress.Parse(prefix), length));
app.UseForwardedHeaders(forwarded);

// A request body is read into memory before anything looks at it. Addresses that need no sign-in take a few kilobytes
// (an email and a password, a token, a gateway's notice); every other body that is not a file upload is JSON of modest
// size. File uploads (multipart) keep the limits set on their own addresses.
app.Use((http, next) =>
{
    var path = http.Request.Path;
    long? most = path.StartsWithSegments("/api/v1/auth") || path.StartsWithSegments("/api/v1/public") ? 64_000
        : path.StartsWithSegments("/api/v1/webhooks") ? 512_000
        : http.Request.HasFormContentType ? null : 4_000_000;
    if (most is { } bytes)
    {
        if (http.Request.ContentLength > bytes) { http.Response.StatusCode = StatusCodes.Status413PayloadTooLarge; return Task.CompletedTask; }
        if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = bytes;
    }
    return next(http);
});

// ---------- Command-line maintenance commands ----------
// push-keys: prints a new key pair for push notifications (Push__Vapid__PublicKey / PrivateKey). Needs no database.
if (args.Length > 0 && args[0] == "push-keys")
{
    var (publicKey, privateKey) = StudentSync.Infrastructure.Services.WebPushCrypto.GenerateKeys();
    Console.WriteLine($"Push__Vapid__PublicKey={publicKey}\nPush__Vapid__PrivateKey={privateKey}");
    return;
}
// backup-files: sends the archive of uploaded files now (the nightly "files-backup" job, on demand). Needs no database.
if (args.Length > 0 && args[0] == "backup-files")
{
    var sent = await app.Services.GetRequiredService<StudentSync.Infrastructure.Services.FilesBackupJob>().RunAsync(CancellationToken.None);
    Console.WriteLine(sent is { } n ? $"Files backup sent: {n} file(s)." : "Backup__FilesUploadUrl is not set: nothing was sent.");
    return;
}
if (args.Length > 0 && args[0] is "migrate" or "seed-demo" or "reset-demo" or "load-catalogue" or CreateInstitutionCommand.Name)
{
    await RunCommandAsync(app, args);
    return;
}

if (app.Configuration.GetValue("Database:MigrateOnStartup", app.Environment.IsDevelopment()))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<ReferenceDataSeeder>().SeedAsync(CancellationToken.None);
}

// The request log line is written outside the error handling, so it carries the answer the visitor really got (401,
// 403, 404 ...) at the usual level. A real fault is logged with its details by ApiExceptionHandler, once.
app.UseSerilogRequestLogging();
app.UseExceptionHandler();
app.UseMiddleware<SecurityHeaders>();
app.UseCors();
app.UseAuthentication();
app.UseMiddleware<PasswordChangeGate>();
app.UseMiddleware<ParentGate>();
app.UseAuthorization();
app.UseRateLimiter();
app.UseMiddleware<UploadGate>(); // after the limiter: a file that waits its turn is asked when its turn comes

// The API's description is for developers: never served by the live site (the proxy hides these addresses too).
if (!app.Environment.IsProduction())
{
    app.MapOpenApi().AllowAnonymous();
    app.UseSwaggerUI(o => { o.SwaggerEndpoint("/openapi/v1.json", "BellMates API v1"); o.DocumentTitle = "BellMates API"; });
}
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous().RequireRateLimiting("health");
app.MapHub<NotificationHub>("/hubs/notifications");
app.Services.GetRequiredService<StudentSync.Infrastructure.Identity.AccountAccess>().SessionsEnded += NotificationHub.CloseFor;

if (jobsMode != "Inline")
{
    if (app.Environment.IsDevelopment())
        app.UseHangfireDashboard("/hangfire", new DashboardOptions { Authorization = [new LocalOnlyDashboardFilter()] });
    RecurringJobs.Register(app.Services.GetRequiredService<IRecurringJobManager>());
}

var api = app.MapGroup("/api/v1");
api.MapAuth();
api.MapPlatform();
api.MapInstitution();
api.MapPeople();
api.MapFamily();
api.MapAcademics();
api.MapSessions();
api.MapContent();
api.MapMySubjects();
api.MapAssessments();
api.MapDoubts();
api.MapCommunication();
api.MapAi();
api.MapReporting();
api.MapAutomations();
api.MapMarketing();
api.MapWebsite();
api.MapBranding();
api.MapHr();
api.MapPlay();

app.Run();

static async Task RunCommandAsync(WebApplication app, string[] args)
{
    using var scope = app.Services.CreateScope();
    var sp = scope.ServiceProvider;
    var db = sp.GetRequiredService<AppDbContext>();
    var log = sp.GetRequiredService<ILogger<Program>>();
    switch (args[0])
    {
        case "migrate":
            await db.Database.MigrateAsync();
            await sp.GetRequiredService<ReferenceDataSeeder>().SeedAsync(CancellationToken.None);
            log.LogInformation("Database migrated.");
            break;
        case CreateInstitutionCommand.Name:
            await db.Database.MigrateAsync();
            await sp.GetRequiredService<ReferenceDataSeeder>().SeedAsync(CancellationToken.None);
            Environment.ExitCode = await CreateInstitutionCommand.RunAsync(sp, args, Console.Out, CancellationToken.None);
            break;
        case "load-catalogue":
            {
                // load-catalogue <institution code>: adds the default syllabi (NCERT, Kerala State, ICSE), Classes 1–12, their
                // subjects and the current academic year to an existing institute — the same idempotent merge as the
                // "Load default catalogue" button in Academics. Safe to run again: nothing is duplicated or changed.
                var slug = args.Length > 1 ? args[1].Trim().ToLowerInvariant() : throw new InvalidOperationException("Usage: load-catalogue <institution code>");
                var tenantId = await db.Tenants.Where(t => t.Slug == slug).Select(t => (Guid?)t.Id).FirstOrDefaultAsync()
                               ?? throw new InvalidOperationException($"No institution with code '{slug}'.");
                using (sp.GetRequiredService<ITenantContext>().BeginScope(tenantId))
                {
                    var r = await sp.GetRequiredService<StudentSync.Application.Academics.DefaultCatalogue>().LoadForCurrentTenantAsync(CancellationToken.None);
                    Console.WriteLine($"Added {r.Syllabi} syllabi, {r.Classes} classes, {r.Courses} class courses, {r.Subjects} subjects, {r.AcademicYears} academic years; tidied {r.Tidied} name(s)/order(s).");
                }
                break;
            }
        case "seed-demo":
            if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Demo data can only be seeded in the Development environment.");
            await db.Database.MigrateAsync();
            await sp.GetRequiredService<ReferenceDataSeeder>().SeedAsync(CancellationToken.None);
            var created = await sp.GetRequiredService<DemoDataSeeder>().SeedAsync(sp.GetRequiredService<IOptions<DemoOptions>>().Value, CancellationToken.None);
            log.LogInformation(created ? "Demo data seeded. Sign in with the demo accounts listed in DEVELOPMENT.md (password from DEMO_PASSWORD in .env)." : "Demo data already present.");
            break;
        case "reset-demo":
            var database = db.Database.GetDbConnection().Database;
            if (!app.Environment.IsDevelopment() || !args.Contains("--confirm-development") || !database.StartsWith("StudentSync", StringComparison.Ordinal))
                throw new InvalidOperationException("reset-demo only runs in Development, against a StudentSync* database, with --confirm-development.");
            log.LogWarning("Dropping development database {Database}", database);
            await db.Database.EnsureDeletedAsync();
            await db.Database.MigrateAsync();
            await sp.GetRequiredService<ReferenceDataSeeder>().SeedAsync(CancellationToken.None);
            await sp.GetRequiredService<DemoDataSeeder>().SeedAsync(sp.GetRequiredService<IOptions<DemoOptions>>().Value, CancellationToken.None);
            log.LogInformation("Development database reset and demo data seeded.");
            break;
    }
}

public partial class Program;
