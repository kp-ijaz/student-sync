using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Contracts;
using StudentSync.Infrastructure.Seeding;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(StudentSync.IntegrationTests.ApiFixture))]

namespace StudentSync.IntegrationTests;

/// <summary>
/// Runs the real API against PostgreSQL 18 with the demo dataset. Uses Testcontainers by default; set
/// STUDENTSYNC_TEST_SQL to an existing PostgreSQL server's connection string (without a database name, as a user that
/// can create databases) to reuse a running server.
/// Each run gets its own uniquely named database, which is dropped afterwards.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    public const string Password = "Integration-Test-Pass1";
    public static readonly JsonSerializerOptions Json = CreateJson();
    private PostgreSqlContainer? _container;
    private string _connection = "";
    public WebApplicationFactory<Program> Factory { get; private set; } = default!;
    public RecordingPushSender Push { get; } = new();
    /// <summary>Connection string of this run's database; tests that need an empty database swap the catalog name.</summary>
    public string ConnectionString => _connection;

    private static JsonSerializerOptions CreateJson()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        o.Converters.Add(new JsonStringEnumConverter());
        return o;
    }

    public async ValueTask InitializeAsync()
    {
        var database = $"StudentSync_Test_{Guid.NewGuid():N}";
        var external = Environment.GetEnvironmentVariable("STUDENTSYNC_TEST_SQL");
        if (!string.IsNullOrWhiteSpace(external))
            _connection = new NpgsqlConnectionStringBuilder(external) { Database = database }.ConnectionString;
        else
        {
            _container = new PostgreSqlBuilder("postgres:18.7-alpine").Build();
            await _container.StartAsync();
            _connection = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = database }.ConnectionString;
        }

        // A PostgreSQL server allows 100 connections by default. Test classes run side by side, so cap the pool below
        // that: a busy moment then waits for a connection instead of failing a random test with "too many clients".
        _connection = new NpgsqlConnectionStringBuilder(_connection) { MaxPoolSize = 60 }.ConnectionString;

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:Default", _connection);
            b.UseSetting("Jobs:Mode", "Inline");
            b.UseSetting("Database:MigrateOnStartup", "true");
            b.UseSetting("Jwt:SigningKey", "integration-tests-signing-key-0123456789-abcdefghijklmnop");
            b.UseSetting("RateLimits:AuthPerMinute", "10000");
            b.UseSetting("RateLimits:EnquiryBurst", "10000");
            b.UseSetting("Storage:Local:LocalRootPath", Path.Combine(Path.GetTempPath(), "ss-test-storage-" + database));
            b.UseSetting("Email:Smtp:Host", "");
            // Notifications to devices are recorded here instead of going to a browser's push service.
            b.ConfigureTestServices(services => services.AddSingleton<StudentSync.Application.Common.IPushSender>(Push));
        });
        _ = Factory.CreateClient(); // starts the host, migrates and seeds reference data

        using var scope = Factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<DemoDataSeeder>().SeedAsync(new DemoOptions { Password = Password, ForcePasswordChange = false }, CancellationToken.None);
        // Each test makes its own people, and together they pass the demo plan's 40 teachers: the cap is lifted here only.
        await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ExecuteUpdateAsync(
            scope.ServiceProvider.GetRequiredService<StudentSync.Infrastructure.Persistence.AppDbContext>().Plans, u => u.SetProperty(p => p.MaxTeachers, 100_000));
        // The centre's own subject list comes into being with its first subject. Made here once, so that tests adding
        // a subject at the same moment do not race to make the list (the loser was answered "duplicate").
        await (await LoginAsync(Accounts.Admin)).Post<StudentSync.Contracts.IdResponse>("academics/centre-subjects", new StudentSync.Contracts.CentreSubjectRequest("Fixture subject"));
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var scope = Factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<StudentSync.Infrastructure.Persistence.AppDbContext>().Database.EnsureDeletedAsync();
        }
        catch { /* best effort */ }
        await Factory.DisposeAsync();
        if (_container is not null) await _container.DisposeAsync();
    }

    private static int _visitors;

    public async Task<Client> LoginAsync(string email, string? password = null, string? institution = null)
    {
        var http = Factory.CreateClient();
        // Each sign-in of the tests is a visitor of its own: many tests sign in as the same person at the same moment,
        // which from one address would look like somebody sending tries all at once (SignInAttempts).
        var n = Interlocked.Increment(ref _visitors);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login") { Content = JsonContent.Create(new LoginRequest(email, password ?? Password, institution, "tests"), options: Json) };
        request.Headers.Add("X-Forwarded-For", $"198.18.{n / 256 % 256}.{n % 256}");
        var r = await http.SendAsync(request);
        Assert.True(r.IsSuccessStatusCode, $"Login failed for {email}: {(int)r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        var auth = (await r.Content.ReadFromJsonAsync<AuthResponse>(Json))!;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return new Client(http, auth);
    }

    public HttpClient Anonymous() => Factory.CreateClient();
}

/// <summary>Stands in for the browsers' push services: keeps what would have been sent, and can play a subscription that has gone or a service that is down.</summary>
public sealed class RecordingPushSender : StudentSync.Application.Common.IPushSender
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(StudentSync.Application.Common.PushTarget Target, StudentSync.Application.Common.PushMessage Message)> _sent = new();
    public System.Collections.Concurrent.ConcurrentDictionary<string, bool> Gone { get; } = new();
    public System.Collections.Concurrent.ConcurrentDictionary<string, bool> Down { get; } = new();
    public bool IsConfigured => true;
    public string? PublicKey => "test-public-key";
    public bool IsAllowedEndpoint(string endpoint) => StudentSync.Infrastructure.Services.WebPushSender.IsPushService(endpoint);

    public Task<StudentSync.Application.Common.PushResult> SendAsync(StudentSync.Application.Common.PushTarget target, StudentSync.Application.Common.PushMessage message, CancellationToken ct)
    {
        if (Gone.ContainsKey(target.Endpoint)) return Task.FromResult(new StudentSync.Application.Common.PushResult(false, true, "Push service answered 410."));
        if (Down.ContainsKey(target.Endpoint)) return Task.FromResult(new StudentSync.Application.Common.PushResult(false, false, "Push service answered 503."));
        _sent.Enqueue((target, message));
        return Task.FromResult(new StudentSync.Application.Common.PushResult(true, false, null));
    }

    /// <summary>Messages sent to one device.</summary>
    public List<StudentSync.Application.Common.PushMessage> To(string endpoint) => _sent.Where(x => x.Target.Endpoint == endpoint).Select(x => x.Message).ToList();
}

public sealed record Client(HttpClient Http, AuthResponse Auth)
{
    public Guid UserId => Auth.User.Id;

    public async Task<T> Get<T>(string path)
    {
        var r = await Http.GetAsync("/api/v1/" + path);
        await Ensure(r, path);
        return (await r.Content.ReadFromJsonAsync<T>(ApiFixture.Json))!;
    }

    public Task<HttpResponseMessage> GetRaw(string path) => Http.GetAsync("/api/v1/" + path);
    public Task<HttpResponseMessage> PostRaw(string path, object? body) => Http.PostAsJsonAsync("/api/v1/" + path, body ?? new { }, ApiFixture.Json);
    public Task<HttpResponseMessage> PutRaw(string path, object? body) => Http.PutAsJsonAsync("/api/v1/" + path, body, ApiFixture.Json);
    public Task<HttpResponseMessage> DeleteRaw(string path) => Http.DeleteAsync("/api/v1/" + path);

    public async Task<T> Post<T>(string path, object? body)
    {
        var r = await PostRaw(path, body);
        await Ensure(r, path);
        return (await r.Content.ReadFromJsonAsync<T>(ApiFixture.Json))!;
    }

    public async Task Post(string path, object? body = null) => await Ensure(await PostRaw(path, body), path);
    public async Task Put(string path, object? body) => await Ensure(await PutRaw(path, body), path);

    public async Task<T> Put<T>(string path, object? body)
    {
        var r = await PutRaw(path, body);
        await Ensure(r, path);
        return (await r.Content.ReadFromJsonAsync<T>(ApiFixture.Json))!;
    }

    private static async Task Ensure(HttpResponseMessage r, string path)
    {
        if (!r.IsSuccessStatusCode) Assert.Fail($"{r.RequestMessage?.Method} {path} → {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
    }

    public static async Task<string> Code(HttpResponseMessage r)
    {
        var json = await r.Content.ReadFromJsonAsync<JsonElement>();
        return json.TryGetProperty("code", out var c) ? c.GetString() ?? "" : "";
    }
}

/// <summary>
/// The demo institute's own day. The server dates payments, leads and "today" figures where the centre is (Asia/Dubai),
/// not in UTC, so a test that means "today" must use this: the UTC date is a day behind from 00:00 to 04:00 in Dubai.
/// </summary>
public static class CentreDay
{
    public const string TimeZoneId = "Asia/Dubai";
    public static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, TimeZoneId));
}

public static class Accounts
{
    public const string Admin = "admin@horizon.example.test";
    public const string Amira = "amira@horizon.example.test";       // batch maths teacher
    public const string Priya = "priya@horizon.example.test";       // one-to-one chemistry
    public const string Daniel = "daniel@horizon.example.test";
    public const string Aisha = "aisha@horizon.example.test";       // batch student, parent.khan's child
    public const string Ben = "ben@horizon.example.test";
    public const string Fatima = "fatima@horizon.example.test";     // one-to-one chemistry student
    public const string Hiro = "hiro@horizon.example.test";         // in no batch
    public const string ParentKhan = "parent.khan@horizon.example.test";
    public const string ParentAlMansoori = "parent.almansoori@horizon.example.test";
    public const string OtherAdmin = "admin@northbridge.example.test";
    public const string OtherTeacher = "teacher@northbridge.example.test";
    public const string SuperAdmin = "superadmin@studentsync.example.test";
}

public static class Http
{
    public static void Status(HttpStatusCode expected, HttpResponseMessage r) => Assert.Equal(expected, r.StatusCode);
}
