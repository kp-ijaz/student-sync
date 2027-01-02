using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hangfire;
using Hangfire.Dashboard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Application.Jobs;
using StudentSync.Domain.Communication;
using StudentSync.Domain.Identity;
using StudentSync.Domain.Platform;
using StudentSync.Infrastructure.Identity;
using StudentSync.Infrastructure.Persistence;

namespace StudentSync.Api.Hosting;

// ---------------- Authorization ----------------

public sealed record PermissionRequirement(string Permission) : IAuthorizationRequirement;

public sealed class PermissionHandler(ICurrentUser user) : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (user.Has(requirement.Permission)) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

/// <summary>Creates "perm:{name}" policies on demand so endpoints can declare fine-grained permissions.</summary>
public sealed class PermissionPolicyProvider(Microsoft.Extensions.Options.IOptions<AuthorizationOptions> options) : DefaultAuthorizationPolicyProvider(options)
{
    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (!policyName.StartsWith("perm:", StringComparison.Ordinal)) return await base.GetPolicyAsync(policyName);
        return new AuthorizationPolicyBuilder().RequireAuthenticatedUser().AddRequirements(new PermissionRequirement(policyName[5..])).Build();
    }
}

public static class EndpointExtensions
{
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permission) where TBuilder : IEndpointConventionBuilder
        => builder.RequireAuthorization("perm:" + permission);
}

/// <summary>
/// A file is a form with parts. Before one is read, the sender is asked the questions that need nothing of the file:
/// have they used their allowance, and is there room for it. A refused file never reaches the server's temporary
/// space. Permission is asked earlier still, by the address itself (<c>RequirePermission</c>).
/// </summary>
public sealed class UploadGate(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, StudentSync.Application.Content.FileService files)
    {
        if (http.User.Identity?.IsAuthenticated == true && http.Request.ContentType?.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase) == true)
            await files.EnsureMayReceiveAsync(http.Request.ContentLength, http.RequestAborted);
        await next(http);
    }
}

/// <summary>Accounts with a temporary password may only use authentication endpoints until it is changed.</summary>
public sealed class PasswordChangeGate(RequestDelegate next)
{
    private static readonly string[] Allowed = ["/api/v1/auth", "/api/v1/me", "/hubs"];

    public Task InvokeAsync(HttpContext http)
    {
        if (http.User.HasClaim(ClaimNames.MustChangePassword, "1") && !Allowed.Any(p => http.Request.Path.StartsWithSegments(p)))
        {
            http.Response.StatusCode = 403;
            return http.Response.WriteAsJsonAsync(new { title = "Change your temporary password to continue.", status = 403, code = "password_change_required" });
        }
        return next(http);
    }
}

/// <summary>
/// A parent's account reaches only the family area (owner decision 2026-12-29: parents sign in, read-only, own child).
/// Everything else in the API is refused here, before any service runs, so a rule written for staff or students can
/// never open to a parent by accident. What a parent may read inside the family area is decided by the services.
/// </summary>
public sealed class ParentGate(RequestDelegate next)
{
    private const string Api = "/api/v1";
    // Any method: the parent's own account, the family area, their notifications and devices.
    private static readonly string[] Open = ["/auth", "/me", "/family", "/notifications", "/devices", "/public"];
    // Reading only: announcements sent to parents, a sent monthly report of their child, a picture link already issued.
    private static readonly string[] ReadOnly = ["/announcements", "/progress-reports", "/files/download"];

    public Task InvokeAsync(HttpContext http)
    {
        if (!http.User.HasClaim(ClaimNames.Role, nameof(UserRole.Parent)) || !http.Request.Path.StartsWithSegments(Api, out var rest)) return next(http);
        if (Open.Any(p => rest.StartsWithSegments(p)) || (HttpMethods.IsGet(http.Request.Method) && ReadOnly.Any(p => rest.StartsWithSegments(p)))) return next(http);
        http.Response.StatusCode = 403;
        return http.Response.WriteAsJsonAsync(new { title = "This is not part of the parent account.", status = 403, code = "forbidden" });
    }
}

public sealed class SecurityHeaders(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext http)
    {
        var h = http.Response.Headers;
        h["X-Content-Type-Options"] = "nosniff";
        h["X-Frame-Options"] = "DENY";
        h["Referrer-Policy"] = "no-referrer";
        h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        if (!http.Request.Path.StartsWithSegments("/swagger") && !http.Request.Path.StartsWithSegments("/hangfire"))
            h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'; media-src 'self'";
        return next(http);
    }
}

// ---------------- Real time ----------------

/// <summary>Per-user real-time channel. Connections join a group keyed by their own user id only.</summary>
[Authorize]
public sealed class NotificationHub(ICurrentUser user) : Hub
{
    /// <summary>Most live connections one person may hold (phone, tablet, a few browser tabs).</summary>
    public const int PerPerson = 20;
    // One lock for the whole list: opening, closing and counting can then never cross each other. The oldest first.
    private static readonly Dictionary<Guid, List<HubCallerContext>> Open = [];

    public override async Task OnConnectedAsync()
    {
        HubCallerContext? oldest = null;
        lock (Open)
        {
            if (!Open.TryGetValue(user.UserId, out var mine)) Open[user.UserId] = mine = [];
            mine.Add(Context);
            // One more than allowed: the oldest goes (a page left behind by a reload), the page just opened stays live.
            if (mine.Count > PerPerson) { oldest = mine[0]; mine.RemoveAt(0); }
        }
        oldest?.Abort();
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(user.UserId));
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        lock (Open)
        {
            if (Open.TryGetValue(user.UserId, out var mine))
            {
                mine.RemoveAll(c => c.ConnectionId == Context.ConnectionId);
                if (mine.Count == 0) Open.Remove(user.UserId);
            }
        }
        return base.OnDisconnectedAsync(exception);
    }

    /// <summary>Closes every live connection of a person whose sessions were ended (account switched off, new password).</summary>
    public static void CloseFor(Guid userId)
    {
        HubCallerContext[] theirs;
        lock (Open) theirs = Open.TryGetValue(userId, out var mine) ? [.. mine] : [];
        foreach (var connection in theirs) connection.Abort();
    }

    public static string GroupFor(Guid userId) => $"user:{userId:N}";
}

public sealed class SignalRNotifier(IHubContext<NotificationHub> hub) : IRealtimeNotifier
{
    public async Task SendToUsersAsync(IEnumerable<Guid> userIds, string eventName, object payload, CancellationToken ct = default)
    {
        foreach (var id in userIds.Distinct())
            await hub.Clients.Group(NotificationHub.GroupFor(id)).SendAsync(eventName, payload, ct);
    }
}

/// <summary>After commit: push each notification in real time and schedule external delivery.</summary>
public sealed class NotificationDispatcher(IHubContext<NotificationHub> hub, IBackgroundJobs jobs, ILogger<NotificationDispatcher> logger) : INotificationDispatcher
{
    public void Dispatch(IReadOnlyList<Notification> committed)
    {
        foreach (var n in committed)
        {
            _ = hub.Clients.Group(NotificationHub.GroupFor(n.UserId)).SendAsync("notification", new { n.Id, n.Title, n.Body, n.Link, Type = n.Type.ToString(), n.CreatedAtUtc });
            try { jobs.Enqueue<NotificationDeliveryJob>(j => j.DeliverAsync(n.Id, CancellationToken.None)); }
            catch (Exception ex) { logger.LogError(ex, "Could not schedule delivery for notification {Id}", n.Id); }
        }
    }
}

/// <summary>Runs jobs in-process immediately (tests / environments without Hangfire). Delayed jobs are skipped and logged.</summary>
public sealed class InlineBackgroundJobs(IServiceScopeFactory scopes, ILogger<InlineBackgroundJobs> logger) : IBackgroundJobs
{
    public string Enqueue<T>(Expression<Func<T, Task>> job)
    {
        var compiled = job.Compile();
        // Run after the current request's transaction has committed, in its own scope.
        _ = Task.Run(async () =>
        {
            using var scope = scopes.CreateScope();
            try { await compiled((T)scope.ServiceProvider.GetRequiredService(typeof(T))); }
            catch (Exception ex) { logger.LogError(ex, "Inline job {Job} failed", typeof(T).Name); }
        });
        return Guid.NewGuid().ToString("N");
    }

    public string Schedule<T>(Expression<Func<T, Task>> job, TimeSpan delay)
    {
        logger.LogInformation("Inline job mode: delayed job {Job} ({Delay}) not scheduled", typeof(T).Name, delay);
        return "";
    }
}

// ---------------- Idempotency ----------------

/// <summary>
/// Honours an "Idempotency-Key" header on retried commands: the first result is stored per (user, key) and replayed.
/// Reusing a key with a different request body is rejected. The key is claimed before the command runs, so two
/// requests with the same key at the same moment (a double tap) run it once: the other is told to wait (409).
/// </summary>
public sealed class IdempotencyFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key)) return await next(ctx);
        if (key.Length > 100) return Results.Problem("Idempotency-Key is too long.", statusCode: 400);

        var user = http.RequestServices.GetRequiredService<ICurrentUser>();
        var db = http.RequestServices.GetRequiredService<AppDbContext>();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(http.Request.Path + "|" + JsonSerializer.Serialize(ctx.Arguments.Where(a => a is not CancellationToken)))));
        var existing = await db.IdempotencyRecords.AsNoTracking().FirstOrDefaultAsync(r => r.UserId == user.UserId && r.Key == key);
        // A claim whose request died without an answer is given up after ten minutes (longer than any command runs),
        // so a retry is not refused forever.
        if (existing is { StatusCode: InProgress } && existing.CreatedAtUtc < DateTime.UtcNow.AddMinutes(-10))
        {
            await db.IdempotencyRecords.Where(r => r.Id == existing.Id && r.StatusCode == InProgress).ExecuteDeleteAsync();
            existing = null;
        }
        if (existing is not null)
        {
            if (existing.RequestHash != hash) return Results.Problem("This Idempotency-Key was already used for a different request.", statusCode: 422);
            if (existing.StatusCode == InProgress) return Busy();
            return Results.Content(existing.ResponseBody, "application/json", Encoding.UTF8, existing.StatusCode);
        }

        // The claim is its own small transaction (the unique index on user + key decides who is first).
        var claimId = Guid.NewGuid();
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "IdempotencyRecords" ("Id", "UserId", "Key", "RequestHash", "StatusCode", "ResponseBody", "CreatedAtUtc")
                VALUES ({claimId}, {user.UserId}, {key}, {hash}, {InProgress}, '', {DateTime.UtcNow})
                """);
        }
        catch (Exception e) when (e is DbUpdateException or Npgsql.PostgresException { SqlState: "23505" }) { return Busy(); }

        object? result;
        try { result = await next(ctx); }
        catch
        {
            await ReleaseAsync(http, claimId);
            throw;
        }
        var (status, body) = result switch
        {
            IStatusCodeHttpResult { StatusCode: { } sc } r and IValueHttpResult v => (sc, JsonSerializer.Serialize(v.Value, JsonSerializerOptions.Web)),
            IStatusCodeHttpResult { StatusCode: { } sc } => (sc, "null"),
            null => (204, "null"),
            _ => (200, JsonSerializer.Serialize(result, JsonSerializerOptions.Web)),
        };
        // Only a success is replayed; a refused command frees the key so the corrected request can be sent again.
        if (status < 300)
        {
            // The command is saved. If its answer cannot be stored the claim stays "in progress", so a retry is refused
            // (409) instead of running the command a second time.
            try { await db.IdempotencyRecords.Where(r => r.Id == claimId).ExecuteUpdateAsync(u => u.SetProperty(r => r.StatusCode, status).SetProperty(r => r.ResponseBody, body)); }
            catch (Exception e) when (e is DbUpdateException or System.Data.Common.DbException)
            {
                http.RequestServices.GetRequiredService<ILogger<IdempotencyFilter>>().LogWarning(e, "The answer for an idempotency key could not be stored");
            }
        }
        else
            await ReleaseAsync(http, claimId);
        return result;
    }

    /// <summary>Marks a key whose command is still running; never a real HTTP status.</summary>
    private const int InProgress = 0;

    private static IResult Busy() => Results.Problem("This was already sent and is still being saved. Please wait a moment.", statusCode: 409, title: "Conflict",
        extensions: new Dictionary<string, object?> { ["code"] = "request_in_progress" });

    /// <summary>Frees a claimed key. Uses its own scope: the request's context may hold a failed save.</summary>
    private static async Task ReleaseAsync(HttpContext http, Guid claimId)
    {
        await using var scope = http.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().IdempotencyRecords.Where(r => r.Id == claimId).ExecuteDeleteAsync(CancellationToken.None);
    }
}

// ---------------- Hangfire ----------------

/// <summary>Hangfire dashboard is only reachable from the local machine (development diagnostics).</summary>
public sealed class LocalOnlyDashboardFilter : Hangfire.Dashboard.IDashboardAuthorizationFilter
{
    public bool Authorize(Hangfire.Dashboard.DashboardContext context)
    {
        var http = context.GetHttpContext();
        var ip = http.Connection.RemoteIpAddress;
        return ip is not null && System.Net.IPAddress.IsLoopback(ip);
    }
}

public static class RecurringJobs
{
    public static void Register(IRecurringJobManager jobs)
    {
        jobs.AddOrUpdate<MaintenanceJobs>("session-reminders", j => j.SessionRemindersAsync(CancellationToken.None), "*/5 * * * *");
        jobs.AddOrUpdate<MaintenanceJobs>("doubt-follow-up", j => j.DoubtFollowUpAsync(CancellationToken.None), "15 * * * *");
        jobs.AddOrUpdate<MaintenanceJobs>("assignment-reminders", j => j.AssignmentRemindersAsync(CancellationToken.None), "0 * * * *");
        jobs.AddOrUpdate<MaintenanceJobs>("exam-finalise", j => j.FinaliseExpiredExamsAsync(CancellationToken.None), "*/5 * * * *");
        jobs.AddOrUpdate<MaintenanceJobs>("recording-retention", j => j.RecordingRetentionAsync(CancellationToken.None), "30 2 * * *");
        // Uploaded files, sent off this host each night; does nothing unless Backup:FilesUploadUrl is set.
        jobs.AddOrUpdate<StudentSync.Infrastructure.Services.FilesBackupJob>("files-backup", j => j.RunAsync(CancellationToken.None), "45 21 * * *");
        jobs.AddOrUpdate<MaintenanceJobs>("weekly-digest", j => j.WeeklyDigestAsync(CancellationToken.None), "0 16 * * 5");
        // Settings ▸ Automations (2026-11-17). Times inside each job follow the centre's own clock and settings.
        jobs.AddOrUpdate<AutomationJobs>("sms-outbox", j => j.SendSmsAsync(CancellationToken.None), "* * * * *");
        jobs.AddOrUpdate<AutomationJobs>("attendance-nudge", j => j.AttendanceNudgeAsync(CancellationToken.None), "*/10 * * * *");
        jobs.AddOrUpdate<AutomationJobs>("daily-automations", j => j.DailyAsync(CancellationToken.None), "*/15 * * * *");
        jobs.AddOrUpdate<AutomationJobs>("payment-links", j => j.PaymentLinksAsync(CancellationToken.None), "7-59/15 * * * *");
    }
}

// ---------------- Development environment ----------------

/// <summary>Development only: loads the git-ignored repository .env so `dotnet run` works without exporting variables.</summary>
public static class DevEnvironment
{
    public static void Load(string contentRoot)
    {
        var dir = new DirectoryInfo(contentRoot);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, ".env"))) dir = dir.Parent;
        if (dir is null) return;
        var values = File.ReadAllLines(Path.Combine(dir.FullName, ".env"))
            .Where(l => l.Contains('=') && !l.TrimStart().StartsWith('#'))
            .Select(l => l.Split('=', 2)).ToDictionary(p => p[0].Trim(), p => p[1].Trim());
        void Set(string name, string? value) { if (value is not null && Environment.GetEnvironmentVariable(name) is null) Environment.SetEnvironmentVariable(name, value); }
        if (values.TryGetValue("POSTGRES_PASSWORD", out var pw))
            Set("ConnectionStrings__Default", $"Host=localhost;Port={values.GetValueOrDefault("DB_PORT", "15432")};Database=StudentSync;Username=studentsync;Password={pw}");
        Set("Jwt__SigningKey", values.GetValueOrDefault("JWT_SIGNING_KEY"));
        Set("Demo__Password", values.GetValueOrDefault("DEMO_PASSWORD"));
        Set("Demo__ForcePasswordChange", values.GetValueOrDefault("DEMO_FORCE_PASSWORD_CHANGE"));
        Set("Ai__Anthropic__ApiKey", values.GetValueOrDefault("ANTHROPIC_API_KEY"));
    }
}
