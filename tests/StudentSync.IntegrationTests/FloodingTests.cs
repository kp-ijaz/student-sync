using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using StudentSync.Application.Common;
using StudentSync.Application.Content;
using StudentSync.Contracts;
using StudentSync.Infrastructure.Identity;

namespace StudentSync.IntegrationTests;

/// <summary>
/// The serious findings of the 2027-01-02 security check, each closed on the server: a stranger's wrong passwords do not
/// lock the owner of an account out, sign-in answers do not show which emails exist, one visitor cannot use up the
/// enquiry form for everybody, and somebody who may not upload is refused before the server takes the file.
/// </summary>
public class FloodingTests(ApiFixture api)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private sealed class Clock : IClock { public DateTime UtcNow { get; set; } = new(2027, 1, 2, 9, 0, 0, DateTimeKind.Utc); }

    private async Task<HttpResponseMessage> SignIn(string email, string password, string address)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login") { Content = JsonContent.Create(new LoginRequest(email, password, null, "tests"), options: ApiFixture.Json) };
        request.Headers.Add("X-Forwarded-For", address);
        return await api.Anonymous().SendAsync(request);
    }

    private async Task<(string Email, string Password)> NewStudent(string tag)
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var email = $"flood-{tag}@horizon.example.test";
        var created = await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Flood {tag} (Demo Student)", email, $"FL-{tag}", null, null, "Asia/Dubai"));
        var first = await api.LoginAsync(email, created.TemporaryPassword);
        await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, $"Flood-{tag}-Pw1"));
        return (email, $"Flood-{tag}-Pw1");
    }

    [Fact]
    public async Task Wrong_passwords_make_that_visitor_wait_and_nobody_else()
    {
        var (email, password) = await NewStudent(Tag());
        for (var i = 0; i < SignInAttempts.PerVisitor; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(email, "not-the-password", "203.0.113.10")).StatusCode);

        // The visitor who guessed waits, even with the right password…
        var guesser = await SignIn(email, password, "203.0.113.10");
        Assert.Equal((HttpStatusCode)423, guesser.StatusCode);
        Assert.Equal("locked_out", await Client.Code(guesser));
        // …and the owner of the account, somewhere else, signs in as usual.
        Assert.Equal(HttpStatusCode.OK, (await SignIn(email, password, "198.51.100.20")).StatusCode);
    }

    [Fact]
    public async Task An_email_nobody_has_is_answered_like_a_real_one()
    {
        var email = $"nobody-{Tag()}@horizon.example.test";
        for (var i = 0; i < SignInAttempts.PerVisitor; i++)
        {
            var r = await SignIn(email, "whatever", "203.0.113.11");
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            Assert.Equal("invalid_credentials", await Client.Code(r));
        }
        Assert.Equal((HttpStatusCode)423, (await SignIn(email, "whatever", "203.0.113.11")).StatusCode);
        // A zero character is refused as a wrong sign-in, not a server error.
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn("a\0b@horizon.example.test", "x\0", "203.0.113.12")).StatusCode);
    }

    [Fact]
    public async Task A_new_password_from_the_admin_ends_the_wait()
    {
        var tag = Tag();
        var (email, _) = await NewStudent(tag);
        for (var i = 0; i < SignInAttempts.PerVisitor; i++) await SignIn(email, "not-the-password", "203.0.113.13");
        Assert.Equal((HttpStatusCode)423, (await SignIn(email, "not-the-password", "203.0.113.13")).StatusCode);

        var admin = await api.LoginAsync(Accounts.Admin);
        var student = Assert.Single((await admin.Get<PagedResult<StudentDto>>($"students?search=FL-{tag}")).Items);
        var reset = await admin.Post<CreatedPersonResponse>($"students/{student.Id}/password-reset", null);
        Assert.Equal(HttpStatusCode.OK, (await SignIn(email, reset.TemporaryPassword, "203.0.113.13")).StatusCode);
    }

    [Fact]
    public void Many_addresses_together_make_the_account_wait_and_the_wait_ends()
    {
        var clock = new Clock();
        var attempts = new SignInAttempts(clock);
        const string email = "SOMEONE@HORIZON.EXAMPLE.TEST";

        // One address is stopped at its own limit and never reaches the account's.
        for (var i = 0; i < 40; i++) if (!attempts.MustWait(email, "203.0.113.1")) attempts.Failed(email, "203.0.113.1");
        Assert.True(attempts.MustWait(email, "203.0.113.1"));
        Assert.False(attempts.MustWait(email, "198.51.100.1"));

        // Guessing from many addresses at once: everybody waits for that email, for a quarter of an hour.
        for (var i = 0; i < SignInAttempts.PerAccount; i++) attempts.Failed(email, $"192.0.2.{i}");
        Assert.True(attempts.MustWait(email, "198.51.100.1"));
        Assert.False(attempts.MustWait("OTHER@HORIZON.EXAMPLE.TEST", "198.51.100.1"));
        clock.UtcNow += SignInAttempts.Wait + TimeSpan.FromSeconds(1);
        Assert.False(attempts.MustWait(email, "198.51.100.1"));
        Assert.False(attempts.MustWait(email, "203.0.113.1"));
    }

    [Fact]
    public async Task One_visitor_cannot_use_up_the_enquiry_form_for_everybody()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var code = (await admin.Get<EnquiryFormDto>("marketing/enquiry-form")).Code;
        await admin.Put("marketing/enquiry-form", new SetEnquiryFormRequest(true));
        // A host with the real allowance (the shared test host lets the other tests send as many as they need).
        using var factory = api.Factory.WithWebHostBuilder(b => b.UseSetting("RateLimits:EnquiryBurst", "3"));
        var http = factory.CreateClient();
        var tag = Tag();
        async Task<HttpStatusCode> Send(string address, int n)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/public/enquiry/{code}")
            { Content = JsonContent.Create(new PublicEnquiryRequest($"Flood {tag} {address} {n}", $"97{Random.Shared.Next(10000000, 99999999)}"), options: ApiFixture.Json) };
            request.Headers.Add("X-Forwarded-For", address);
            return (await http.SendAsync(request)).StatusCode;
        }

        for (var n = 0; n < 3; n++) Assert.Equal(HttpStatusCode.NoContent, await Send("203.0.113.30", n));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Send("203.0.113.30", 3));
        // Another family, and the form's own page (class list), are not affected.
        Assert.Equal(HttpStatusCode.NoContent, await Send("198.51.100.31", 0));
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"/api/v1/public/enquiry/{code}")).StatusCode);
    }

    [Fact]
    public async Task Somebody_who_may_not_upload_is_refused_before_the_file_is_taken()
    {
        var student = await api.LoginAsync(Accounts.Hiro);
        foreach (var path in new[] { $"sessions/{Guid.NewGuid()}/videos", $"sessions/{Guid.NewGuid()}/recordings", "notes/attachments" })
        {
            using var form = new MultipartFormDataContent();
            var content = new ByteArrayContent(new byte[64]);
            content.Headers.ContentType = new("video/mp4");
            form.Add(content, "file", "clip.mp4");
            form.Add(new StringContent("Clip"), "title");
            Assert.Equal(HttpStatusCode.Forbidden, (await student.Http.PostAsync("/api/v1/" + path, form)).StatusCode);
        }
    }

    [Fact]
    public async Task A_student_has_a_daily_allowance_of_files()
    {
        var (email, password) = await NewStudent(Tag());
        var student = await api.LoginAsync(email, password);
        async Task<HttpResponseMessage> Upload()
        {
            using var form = new MultipartFormDataContent();
            var content = new ByteArrayContent("%PDF-1.4 test"u8.ToArray());
            content.Headers.ContentType = new("application/pdf");
            form.Add(content, "file", "work.pdf");
            form.Add(new StringContent("DoubtAttachment"), "purpose");
            return await student.Http.PostAsync("/api/v1/files", form);
        }
        for (var i = 0; i < FileService.DailyFilesPerPerson; i++) Assert.True((await Upload()).IsSuccessStatusCode);
        var refused = await Upload();
        Assert.False(refused.IsSuccessStatusCode);
        Assert.Equal("upload_allowance", await Client.Code(refused));

        // People who teach are not limited this way.
        var teacher = await api.LoginAsync(Accounts.Priya);
        using var note = new MultipartFormDataContent();
        var pdf = new ByteArrayContent("%PDF-1.4 test"u8.ToArray());
        pdf.Headers.ContentType = new("application/pdf");
        note.Add(pdf, "file", "sheet.pdf");
        Assert.True((await teacher.Http.PostAsync("/api/v1/notes/attachments", note)).IsSuccessStatusCode);
    }
}
