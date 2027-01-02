using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Contracts;
using StudentSync.Domain.Content;
using StudentSync.Infrastructure.Identity;
using StudentSync.Infrastructure.Persistence;

namespace StudentSync.IntegrationTests;

/// <summary>
/// The second security check (2027-01-02): tries sent all at once are counted one by one, nothing oversized is taken
/// from a stranger, a changed password ends the other devices, a teacher does not record a family's consent, nobody
/// enters a commission for themselves and the plan list is not everybody's.
/// </summary>
public class SecondCheckTests(ApiFixture api)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private sealed class FixedClock : StudentSync.Application.Common.IClock { public DateTime UtcNow { get; set; } = new(2027, 1, 2, 9, 0, 0, DateTimeKind.Utc); }

    [Fact]
    public void Tries_sent_all_at_once_are_counted_one_by_one_and_a_right_password_gives_its_try_back()
    {
        var attempts = new SignInAttempts(new FixedClock());
        var allowed = 0;
        Parallel.For(0, 200, _ => { if (attempts.Begin("BURST@EXAMPLE.TEST", "203.0.113.7") == SignInAttempts.Try.Allowed) Interlocked.Increment(ref allowed); });
        Assert.Equal(SignInAttempts.PerVisitor, allowed);
        Assert.True(attempts.MustWait("BURST@EXAMPLE.TEST", "203.0.113.7"));
        Assert.False(attempts.MustWait("BURST@EXAMPLE.TEST", "203.0.113.8")); // somebody else, same email: not kept out

        // The owner signing in many times (right password each time) never waits and never fills the account's count.
        for (var i = 0; i < 200; i++)
        {
            Assert.Equal(SignInAttempts.Try.Allowed, attempts.Begin("OWNER@EXAMPLE.TEST", "203.0.113.9"));
            attempts.Succeeded("OWNER@EXAMPLE.TEST", "203.0.113.9");
        }
        Assert.False(attempts.MustWait("OWNER@EXAMPLE.TEST", "203.0.113.9"));

        // A try that ends without a verdict (a slow database, a visitor who went away) is given back.
        for (var i = 0; i < 40; i++) attempts.NotJudged("SLOW@EXAMPLE.TEST", "203.0.113.10", attempts.Begin("SLOW@EXAMPLE.TEST", "203.0.113.10"));
        Assert.False(attempts.MustWait("SLOW@EXAMPLE.TEST", "203.0.113.10"));
        // An IPv6 home is one visitor, whichever of its addresses it uses.
        for (var i = 0; i < SignInAttempts.PerVisitor; i++) attempts.Begin("SIX@EXAMPLE.TEST", $"2001:db8:1:2::{i + 1}");
        Assert.Equal(SignInAttempts.Try.VisitorWaits, attempts.Begin("SIX@EXAMPLE.TEST", "2001:db8:1:2:ffff::9"));

        // Many addresses: the account waits for strangers after PerAccount wrong tries, and says so as AccountWaits
        // (which sign-in lets through for an address the owner has used before).
        for (var i = 0; i < SignInAttempts.PerAccount; i++) attempts.Begin("MANY@EXAMPLE.TEST", $"198.51.100.{i}");
        Assert.Equal(SignInAttempts.Try.AccountWaits, attempts.Begin("MANY@EXAMPLE.TEST", "192.0.2.1"));
        // The owner getting in from a known address during that wait opens no extra guess for anybody else.
        attempts.Succeeded("MANY@EXAMPLE.TEST", "192.0.2.1", SignInAttempts.Try.AccountWaits);
        Assert.Equal(SignInAttempts.Try.AccountWaits, attempts.Begin("MANY@EXAMPLE.TEST", "192.0.2.2"));
    }

    [Fact]
    public async Task An_oversized_email_or_request_is_refused_before_anything_is_remembered()
    {
        var http = api.Factory.CreateClient();
        var longEmail = new string('a', 5_000) + "@nobody.example.test";
        var r = await http.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(longEmail, "whatever-1", null, "tests"), ApiFixture.Json);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        var longPassword = await http.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("nobody@nobody.example.test", new string('p', 5_000), null, "tests"), ApiFixture.Json);
        Assert.Equal(HttpStatusCode.Unauthorized, longPassword.StatusCode);

        // A sign-in request is a few hundred bytes; a megabyte is not read.
        var big = new StringContent("{\"email\":\"" + new string('b', 1_000_000) + "\"}", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await http.PostAsync("/api/v1/auth/login", big)).StatusCode);
    }

    [Fact]
    public async Task Changing_the_password_ends_the_sign_ins_on_other_devices()
    {
        var tag = Tag();
        var admin = await api.LoginAsync(Accounts.Admin);
        var email = $"second-{tag}@horizon.example.test";
        var created = await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Second {tag} (Demo Student)", email, $"SC-{tag}", null, null, "Asia/Dubai"));
        var first = await api.LoginAsync(email, created.TemporaryPassword);
        await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, $"Second-{tag}-Pw1"));
        var phone = await api.LoginAsync(email, $"Second-{tag}-Pw1");
        var laptop = await api.LoginAsync(email, $"Second-{tag}-Pw1");
        Assert.Equal(HttpStatusCode.OK, (await phone.GetRaw("me")).StatusCode);

        await Task.Delay(1100); // a sign-in is told apart from the change by its second
        await laptop.Post("me/password", new ChangePasswordRequest($"Second-{tag}-Pw1", $"Second-{tag}-Pw2"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await phone.GetRaw("me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await (await api.LoginAsync(email, $"Second-{tag}-Pw2")).GetRaw("me")).StatusCode);
    }

    [Fact]
    public async Task A_teacher_does_not_record_that_a_family_agreed()
    {
        Guid session, student;
        using (var scope = api.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var amira = await db.Users.IgnoreQueryFilters().Where(u => u.NormalizedEmail == Accounts.Amira.ToUpperInvariant()).Select(u => u.Id).SingleAsync();
            var row = await db.SessionParticipants.IgnoreQueryFilters().Where(p => p.Session!.TeacherId == amira && p.Session.Status != Domain.Scheduling.SessionStatus.Cancelled)
                .OrderBy(p => p.Id).Select(p => new { p.SessionId, p.StudentId }).FirstAsync();
            (session, student) = (row.SessionId, row.StudentId);
        }
        var teacher = await api.LoginAsync(Accounts.Amira);
        var grant = new GiveConsentRequest(student, ConsentType.AiProcessing, true);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.PostRaw($"sessions/{session}/consent", grant)).StatusCode);
        // Taking consent away is always safe, and the admin records a signed form.
        Assert.Equal(HttpStatusCode.NoContent, (await teacher.PostRaw($"sessions/{session}/consent", grant with { Granted = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await (await api.LoginAsync(Accounts.Admin)).PostRaw($"sessions/{session}/consent", grant with { Granted = false })).StatusCode);
    }

    [Fact]
    public async Task Nobody_enters_a_commission_for_themselves_and_the_plan_list_is_the_admins()
    {
        var tag = Tag();
        var admin = await api.LoginAsync(Accounts.Admin);
        var email = $"accounts-{tag}@horizon.example.test";
        var created = await admin.Post<CreatedPersonResponse>("hr/team", new CreateHrUserRequest($"Accounts {tag} (Demo)", email));
        var first = await api.LoginAsync(email, created.TemporaryPassword);
        await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, $"Accounts-{tag}-Pw1"));
        var hr = await api.LoginAsync(email, $"Accounts-{tag}-Pw1");

        Assert.Equal(HttpStatusCode.Forbidden, (await hr.PostRaw("hr/commissions", new SaveCommissionRequest(hr.UserId, 500, $"For me {tag}"))).StatusCode);
        var forTeacher = await hr.PostRaw("hr/commissions", new SaveCommissionRequest((await api.LoginAsync(Accounts.Daniel)).UserId, 50, $"Referral {tag}"));
        Assert.True(forTeacher.IsSuccessStatusCode);

        // The same for a commission that is already theirs: not cancelled, deleted or un-paid by themselves
        // (taking the payment back would let it be paid a second time).
        var own = (await admin.Post<IdResponse>("hr/commissions", new SaveCommissionRequest(hr.UserId, 75, $"Own {tag}"))).Id;
        Assert.Equal(HttpStatusCode.Forbidden, (await hr.PostRaw($"hr/commissions/{own}/cancel", new CancelCommissionRequest("mine"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await hr.DeleteRaw($"hr/commissions/{own}")).StatusCode);
        await admin.Post($"hr/commissions/{own}/pay", new PayCommissionRequest());
        Assert.Equal(HttpStatusCode.Forbidden, (await hr.PostRaw($"hr/commissions/{own}/undo-payment", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await hr.GetRaw("plans")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.LoginAsync(Accounts.Aisha)).GetRaw("plans")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetRaw("plans")).StatusCode);
    }
}
