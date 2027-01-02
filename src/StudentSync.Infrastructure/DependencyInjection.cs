using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StudentSync.Application;
using StudentSync.Application.Common;
using StudentSync.Application.Platform;
using StudentSync.Domain.Identity;
using StudentSync.Infrastructure.Identity;
using StudentSync.Infrastructure.Persistence;
using StudentSync.Infrastructure.Seeding;
using StudentSync.Infrastructure.Services;

namespace StudentSync.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config, IHostEnvironment env)
    {
        var connection = config.GetConnectionString("Default") ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connection, pg => pg.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        // Keys protect file-download tokens and integration secrets; persist them so restarts and multiple nodes share them.
        var dp = services.AddDataProtection().SetApplicationName("StudentSync");
        if (config["DataProtection:KeysPath"] is { Length: > 0 } keysPath) dp.PersistKeysToFileSystem(new DirectoryInfo(keysPath));

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();
        services.AddScoped<ITenantContext, TenantContext>();
        services.AddSingleton<IClock, SystemClock>();

        services.AddIdentityCore<AppUser>(o =>
            {
                // Owner decision 2026-11-17: at least 6 characters, no character-class rules; CommonPasswordValidator
                // refuses the most guessable ones. Wrong passwords are counted by SignInAttempts (per visitor, so nobody
                // can lock somebody else out) and the sign-in rate limit stays; Identity's own lockout is not used.
                o.Password.RequiredLength = 6;
                o.Password.RequiredUniqueChars = 1;
                o.Password.RequireDigit = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;
                o.User.RequireUniqueEmail = false; // uniqueness is tenant-scoped (TenantId, NormalizedEmail)
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddPasswordValidator<CommonPasswordValidator>();

        services.AddOptions<JwtOptions>().Bind(config.GetSection("Jwt")).PostConfigure(o =>
        {
            if (string.IsNullOrWhiteSpace(o.SigningKey) && env.IsDevelopment()) o.SigningKey = DevelopmentKey(env);
            if (o.SigningKey.Length < 32) throw new InvalidOperationException("Jwt:SigningKey must be configured with at least 32 characters.");
        });
        services.AddSingleton<SignInAttempts>();
        services.AddMemoryCache();
        services.AddSingleton<AccountAccess>();
        services.AddScoped<AuthService>();
        services.AddScoped<IUserAccountService, UserAccountService>();

        services.Configure<StorageOptions>(config.GetSection("Storage:Local"));
        services.AddSingleton<IFileStorage, LocalFileStorage>();
        // The nightly copy of uploaded files (only where Backup:FilesUploadUrl is set). A large archive on a slow line
        // takes a while; the link is a secret, so requests are not logged.
        services.Configure<BackupOptions>(config.GetSection("Backup"));
        services.AddHttpClient(FilesBackupJob.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(60)).RemoveAllLoggers();
        services.AddTransient<FilesBackupJob>();
        services.AddSingleton<IFileAccessTokens, FileAccessTokens>();

        services.Configure<SmtpOptions>(config.GetSection("Email:Smtp"));
        // Email goes through the institute's own SMTP server when it has one, else the server-wide Email:Smtp.
        services.AddScoped<IEmailSender, InstitutionEmailSender>();
        services.AddSingleton<IIntegrationSecrets, IntegrationSecrets>();
        services.AddHttpClient(IntegrationClients.HttpClientName, c => { c.Timeout = TimeSpan.FromSeconds(20); c.DefaultRequestHeaders.UserAgent.ParseAdd("StudentSync/1.0"); });
        services.AddScoped<IIntegrationClients, IntegrationClients>();
        // Push notifications (Web Push): this server's key pair is all that is needed. Development makes its own.
        services.AddOptions<WebPushOptions>().Bind(config.GetSection("Push:Vapid")).PostConfigure(o =>
        {
            if (env.IsDevelopment() && string.IsNullOrWhiteSpace(o.PublicKey) && string.IsNullOrWhiteSpace(o.PrivateKey))
                (o.PublicKey, o.PrivateKey) = DevelopmentPushKeys(env);
            // Who the push services may contact about this sender: by default the web app's own address.
            if (string.IsNullOrWhiteSpace(o.Subject))
                o.Subject = (config["App:WebBaseUrl"] ?? config.GetSection("Cors:Origins").Get<string[]>()?.FirstOrDefault()) is { } web && web.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? web
                    : env.IsDevelopment() ? "mailto:dev@studentsync.example.test" : null;
        });
        // A subscription's address is private to its device, so the client's own request logging (which prints it) is off.
        services.AddHttpClient(WebPushSender.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15)).RemoveAllLoggers();
        services.AddSingleton<IPushSender, WebPushSender>();
        services.AddSingleton<ITranscriptionProvider, NotConfiguredTranscriptionProvider>();
        services.Configure<AnthropicOptions>(config.GetSection("Ai:Anthropic"));
        services.AddSingleton<ILanguageModel, ClaudeLanguageModel>();
        services.AddScoped<IBackgroundJobs, HangfireBackgroundJobs>();

        services.AddSingleton(sp =>
        {
            var llm = sp.GetRequiredService<ILanguageModel>();
            return new IntegrationFlags(
                Email: !string.IsNullOrWhiteSpace(config["Email:Smtp:Host"]),
                Push: sp.GetRequiredService<IPushSender>().IsConfigured,
                LanguageModel: llm.IsConfigured,
                Transcription: sp.GetRequiredService<ITranscriptionProvider>().IsConfigured,
                GoogleWorkspace: !string.IsNullOrWhiteSpace(config["Integrations:Google:ClientId"]),
                BillingProvider: false,
                LlmDetail: llm.IsConfigured ? $"Configured: {llm.ProviderName} / {llm.ModelName}." : null);
        });

        // Where people open the web app (payment "done" page, links in messages): App:WebBaseUrl, else the first CORS origin.
        services.AddSingleton(new PublicLinks((config["App:WebBaseUrl"] ?? config.GetSection("Cors:Origins").Get<string[]>()?.FirstOrDefault())?.TrimEnd('/')));
        services.Configure<DemoOptions>(config.GetSection("Demo"));
        services.AddScoped<ReferenceDataSeeder>();
        services.AddScoped<DemoDataSeeder>();

        services.AddApplication();
        return services;
    }

    /// <summary>Development only: a push key pair persisted outside source control, so subscriptions survive restarts.</summary>
    private static (string PublicKey, string PrivateKey) DevelopmentPushKeys(IHostEnvironment env)
    {
        var path = Path.Combine(env.ContentRootPath, "App_Data", "dev-push.key");
        if (File.Exists(path) && File.ReadAllText(path).Trim().Split('|') is [var pub, var priv]) return (pub, priv);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var keys = WebPushCrypto.GenerateKeys();
        File.WriteAllText(path, $"{keys.PublicKey}|{keys.PrivateKey}");
        return keys;
    }

    /// <summary>Development only: a random signing key persisted outside source control (App_Data is git-ignored).</summary>
    private static string DevelopmentKey(IHostEnvironment env)
    {
        var path = Path.Combine(env.ContentRootPath, "App_Data", "dev-jwt.key");
        if (File.Exists(path)) return File.ReadAllText(path).Trim();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
        File.WriteAllText(path, key);
        return key;
    }
}
