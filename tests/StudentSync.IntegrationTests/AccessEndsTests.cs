using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Contracts;
using StudentSync.Infrastructure.Identity;
using StudentSync.Infrastructure.Persistence;

namespace StudentSync.IntegrationTests;

/// <summary>
/// The lower findings of the 2027-01-02 security check: a sign-in stops working the moment the account is deleted or
/// given a new password by the admin (not a quarter of an hour later), a one-time password does not last for ever and
/// cannot be kept as the person's own, a teacher asks about the hours of their own students only, and the API's
/// description is not served by the live site.
/// </summary>
public class AccessEndsTests(ApiFixture api)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private async Task<(Client Admin, Guid Id, string Email, string TemporaryPassword)> NewStudent(string tag)
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var email = $"ends-{tag}@horizon.example.test";
        var created = await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Ends {tag} (Demo Student)", email, $"EN-{tag}", null, null, "Asia/Dubai"));
        return (admin, created.Id, email, created.TemporaryPassword);
    }

    private async Task<Client> WithOwnPassword(string email, string temporary, string tag)
    {
        var first = await api.LoginAsync(email, temporary);
        await first.Post("me/password", new ChangePasswordRequest(temporary, $"Ends-{tag}-Pw1"));
        return await api.LoginAsync(email, $"Ends-{tag}-Pw1");
    }

    [Fact]
    public async Task A_deleted_account_stops_working_at_once()
    {
        var tag = Tag();
        var (admin, id, email, temporary) = await NewStudent(tag);
        var student = await WithOwnPassword(email, temporary, tag);
        Assert.Equal(HttpStatusCode.OK, (await student.GetRaw("me")).StatusCode);

        Assert.True((await admin.DeleteRaw($"students/{id}")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await student.GetRaw("me")).StatusCode);
    }

    [Fact]
    public async Task A_new_password_from_the_admin_signs_the_old_sessions_out_at_once()
    {
        var tag = Tag();
        var (admin, id, email, temporary) = await NewStudent(tag);
        var before = await WithOwnPassword(email, temporary, tag);
        Assert.Equal(HttpStatusCode.OK, (await before.GetRaw("me")).StatusCode);

        await Task.Delay(1100); // sign-ins carry their time in whole seconds: the reset below happens in a later second
        var reset = await admin.Post<CreatedPersonResponse>($"students/{id}/password-reset", null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await before.GetRaw("me")).StatusCode);
        // The new one-time password works, and the session it opens is not affected.
        var after = await api.LoginAsync(email, reset.TemporaryPassword);
        Assert.Equal(HttpStatusCode.OK, (await after.GetRaw("me")).StatusCode);
    }

    [Fact]
    public async Task A_one_time_password_ends_after_a_month_and_cannot_be_kept()
    {
        var tag = Tag();
        var (admin, id, email, temporary) = await NewStudent(tag);

        // It cannot be "changed" to itself.
        var first = await api.LoginAsync(email, temporary);
        Assert.Equal(HttpStatusCode.BadRequest, (await first.PostRaw("me/password", new ChangePasswordRequest(temporary, temporary))).StatusCode);

        // A month later it no longer signs in, and says so (only to somebody who typed it correctly).
        using (var scope = api.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var old = DateTime.UtcNow - AuthService.TemporaryPasswordLifetime - TimeSpan.FromHours(1);
            Assert.Equal(1, await db.Users.IgnoreQueryFilters().Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.TemporaryPasswordSetAtUtc, old)));
        }
        var late = await api.Anonymous().PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, temporary, null, "tests"), ApiFixture.Json);
        Assert.Equal(HttpStatusCode.Unauthorized, late.StatusCode);
        Assert.Equal("temporary_password_expired", await Client.Code(late));
        var wrong = await api.Anonymous().PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, "not-the-password", null, "tests"), ApiFixture.Json);
        Assert.Equal("invalid_credentials", await Client.Code(wrong));

        // The admin issues a new one; once the person has chosen their own password there is nothing left to expire.
        var reset = await admin.Post<CreatedPersonResponse>($"students/{id}/password-reset", null);
        var student = await WithOwnPassword(email, reset.TemporaryPassword, tag);
        using (var scope = api.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Null(await db.Users.IgnoreQueryFilters().Where(u => u.Id == id).Select(u => u.TemporaryPasswordSetAtUtc).SingleAsync());
        }
        Assert.Equal(HttpStatusCode.OK, (await student.GetRaw("me")).StatusCode);
    }

    [Fact]
    public async Task A_teacher_asks_about_the_hours_of_their_own_students_only()
    {
        var (admin, id, _, _) = await NewStudent(Tag());
        var teacher = await api.LoginAsync(Accounts.Priya); // teaches nobody made here
        Assert.Equal(HttpStatusCode.NotFound, (await teacher.GetRaw($"sessions/student-hours/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetRaw($"sessions/student-hours/{id}")).StatusCode);
    }

    [Fact]
    public async Task The_live_site_does_not_serve_the_api_description()
    {
        using var live = api.Factory.WithWebHostBuilder(b => b.UseEnvironment("Production")
            .UseSetting("Database:MigrateOnStartup", "false").UseSetting("Cors:Origins:0", "https://app.example.test"));
        var http = live.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/openapi/v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/swagger/index.html")).StatusCode);
        var health = await http.GetAsync("/health/live");
        Assert.True(health.StatusCode == HttpStatusCode.OK, await health.Content.ReadAsStringAsync());
        // Developers still have it, and it can be built (a field with an unusable default value once broke it).
        Assert.Equal(HttpStatusCode.OK, (await api.Anonymous().GetAsync("/openapi/v1.json")).StatusCode);
    }
}
