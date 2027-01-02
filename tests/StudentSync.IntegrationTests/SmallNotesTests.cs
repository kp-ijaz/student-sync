using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Contracts;
using StudentSync.Domain.Communication;
using StudentSync.Infrastructure.Persistence;

namespace StudentSync.IntegrationTests;

/// <summary>
/// The small notes left from the 2027-01-02 security check: a student's name is the centre's to set, sign-in emails are
/// the admin's to see, centre-wide subject figures are the admin's, the current password cannot be guessed without end,
/// the general upload takes a file only from the people who use that kind, and a conversation follows the same rule as
/// starting one.
/// </summary>
public class SmallNotesTests(ApiFixture api)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private async Task<(Client Admin, Client Student, Guid Id, string Password)> NewStudent(string tag)
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var email = $"notes-{tag}@horizon.example.test";
        var created = await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Notes {tag} (Demo Student)", email, $"NT-{tag}", null, null, "Asia/Dubai"));
        var first = await api.LoginAsync(email, created.TemporaryPassword);
        var password = $"Notes-{tag}-Pw1";
        await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, password));
        return (admin, await api.LoginAsync(email, password), created.Id, password);
    }

    [Fact]
    public async Task A_student_cannot_rename_themselves_and_a_teacher_can()
    {
        var tag = Tag();
        var (_, student, _, _) = await NewStudent(tag);
        var after = await student.Put<CurrentUserDto>("me/profile", new UpdateProfileRequest("Amira Haddad", "Asia/Kolkata", "en"));
        Assert.Equal($"Notes {tag} (Demo Student)", after.FullName);
        Assert.Equal("Asia/Kolkata", after.TimeZoneId); // the rest of the form is still theirs

        var teacher = await api.LoginAsync(Accounts.Daniel);
        var name = teacher.Auth.User.FullName;
        var renamed = await teacher.Put<CurrentUserDto>("me/profile", new UpdateProfileRequest(name + " Jr", teacher.Auth.User.TimeZoneId, "en"));
        Assert.Equal(name + " Jr", renamed.FullName);
        await teacher.Put<CurrentUserDto>("me/profile", new UpdateProfileRequest(name, teacher.Auth.User.TimeZoneId, "en"));
    }

    [Fact]
    public async Task Sign_in_emails_are_shown_to_the_admin_only()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var teacher = await api.LoginAsync(Accounts.Amira);

        var forAdmin = await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100");
        Assert.All(forAdmin.Items, t => Assert.NotEqual("", t.Email));
        var forTeacher = await teacher.Get<PagedResult<TeacherDto>>("teachers?pageSize=100");
        Assert.All(forTeacher.Items, t => Assert.Equal(t.Id == teacher.UserId ? Accounts.Amira : "", t.Email));
        // Searching by an email finds nobody for a teacher (it would tell whose email it is).
        Assert.Empty((await teacher.Get<PagedResult<TeacherDto>>($"teachers?search={Uri.EscapeDataString(Accounts.Priya)}")).Items);
        Assert.Single((await admin.Get<PagedResult<TeacherDto>>($"teachers?search={Uri.EscapeDataString(Accounts.Priya)}")).Items);

        var students = await teacher.Get<PagedResult<StudentDto>>("students?pageSize=100");
        Assert.NotEmpty(students.Items);
        Assert.All(students.Items, s => Assert.Equal("", s.Email));
        Assert.All((await admin.Get<PagedResult<StudentDto>>("students?pageSize=100")).Items, s => Assert.NotEqual("", s.Email));
    }

    [Fact]
    public async Task Centre_wide_subject_figures_are_the_admins()
    {
        Assert.Equal(HttpStatusCode.OK, (await (await api.LoginAsync(Accounts.Admin)).GetRaw("academics/subjects/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.LoginAsync(Accounts.Aisha)).GetRaw("academics/subjects/overview")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.LoginAsync(Accounts.Amira)).GetRaw("academics/subjects/overview")).StatusCode);
    }

    [Fact]
    public async Task The_current_password_cannot_be_guessed_without_end()
    {
        var tag = Tag();
        var (_, student, _, password) = await NewStudent(tag);
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.BadRequest, (await student.PostRaw("me/password", new ChangePasswordRequest($"wrong-{i}", $"Other-{tag}-Pw2"))).StatusCode);
        // Now even the right one waits.
        var locked = await student.PostRaw("me/password", new ChangePasswordRequest(password, $"Other-{tag}-Pw2"));
        Assert.Equal((HttpStatusCode)423, locked.StatusCode);
    }

    private static async Task<HttpResponseMessage> Upload(Client who, string purpose, string type = "application/pdf", string name = "file.pdf")
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent("%PDF-1.4 test"u8.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        form.Add(content, "file", name);
        form.Add(new StringContent(purpose), "purpose");
        return await who.Http.PostAsync("/api/v1/files", form);
    }

    [Fact]
    public async Task The_general_upload_takes_each_kind_of_file_from_its_own_people()
    {
        var student = await api.LoginAsync(Accounts.Aisha);
        var admin = await api.LoginAsync(Accounts.Admin);
        Assert.Equal(HttpStatusCode.OK, (await Upload(student, "Submission")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Upload(student, "DoubtAttachment")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Upload(student, "SchoolReport")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Upload(admin, "SchoolReport")).StatusCode);
        // Kinds nothing uses through this address are refused for everybody.
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(admin, "Transcript", "text/plain", "t.txt")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(admin, "NoteImage", "image/png", "i.png")).StatusCode);
    }

    [Fact]
    public async Task A_conversation_stops_when_the_two_may_no_longer_write_to_each_other()
    {
        var tag = Tag();
        var (admin, student, id, _) = await NewStudent(tag); // has no class with anybody
        var teacher = await api.LoginAsync(Accounts.Amira);
        Guid conversation;
        using (var scope = api.Factory.Services.CreateScope())
        {
            // A conversation from the time they had classes together.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantId = await db.Users.IgnoreQueryFilters().Where(u => u.Id == id).Select(u => u.TenantId!.Value).SingleAsync();
            var c = new Conversation { TenantId = tenantId, Type = ConversationType.Direct, DirectKey = Conversation.BuildDirectKey(id, teacher.UserId), LastMessageAtUtc = DateTime.UtcNow };
            c.Participants.Add(new ConversationParticipant { TenantId = tenantId, UserId = id });
            c.Participants.Add(new ConversationParticipant { TenantId = tenantId, UserId = teacher.UserId });
            db.Conversations.Add(c);
            await db.SaveChangesAsync();
            conversation = c.Id;
        }
        Assert.Equal(HttpStatusCode.OK, (await student.GetRaw($"conversations/{conversation}/messages")).StatusCode); // still readable
        Assert.Equal(HttpStatusCode.Forbidden, (await student.PostRaw($"conversations/{conversation}/messages", new SendMessageRequest("Hello again", null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.PostRaw($"conversations/{conversation}/messages", new SendMessageRequest("Hello again", null))).StatusCode);
        // The admin is always reachable.
        var withAdmin = (await student.Post<IdResponse>("conversations", new StartConversationRequest(admin.UserId, "A question for the centre"))).Id;
        Assert.True((await student.PostRaw($"conversations/{withAdmin}/messages", new SendMessageRequest("One more", null))).IsSuccessStatusCode);
    }

    // ---------- The last small notes (2027-01-02) ----------

    [Fact]
    public async Task A_colleague_is_a_name_and_what_they_teach()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var teacher = await api.LoginAsync(Accounts.Amira);
        var forAdmin = await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100");
        Assert.Contains(forAdmin.Items, t => t.EmployeeCode is not null);
        var forTeacher = await teacher.Get<PagedResult<TeacherDto>>("teachers?pageSize=100");
        Assert.All(forTeacher.Items.Where(t => t.Id != teacher.UserId), t =>
        {
            Assert.Null(t.EmployeeCode);
            Assert.Null(t.JoinedOn);
            Assert.Empty(t.Qualifications ?? []);
        });
        // Their own record is still whole.
        var own = forTeacher.Items.Single(t => t.Id == teacher.UserId);
        Assert.Equal(forAdmin.Items.Single(t => t.Id == teacher.UserId).EmployeeCode, own.EmployeeCode);
    }

    [Fact]
    public async Task A_refusal_does_not_say_whether_a_student_exists()
    {
        var tag = Tag();
        var (_, _, stranger, _) = await NewStudent(tag); // a real student this teacher has never taught
        var teacher = await api.LoginAsync(Accounts.Amira);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.GetRaw($"students/{stranger}/subjects")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.GetRaw($"students/{Guid.NewGuid()}/subjects")).StatusCode);
    }

    [Fact]
    public async Task A_choice_that_is_not_on_the_list_is_refused()
    {
        var tag = Tag();
        var (admin, _, id, _) = await NewStudent(tag);
        // "Kind" 7 is neither Goal nor Observation; it used to be stored as it came.
        var odd = await admin.PostRaw($"students/{id}/notes", new { kind = 7, text = "Reads ahead of the class.", subjectId = (Guid?)null });
        Assert.Equal(HttpStatusCode.BadRequest, odd.StatusCode);
        Assert.Empty(await admin.Get<List<StudentNoteDto>>($"students/{id}/notes"));
    }

    [Fact]
    public async Task A_file_for_an_assignment_is_refused_before_it_is_read()
    {
        var (_, student, _, _) = await NewStudent(Tag());
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent("%PDF-1.4 test"u8.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(content, "file", "file.pdf");
        // The address itself asks for the permission, so the answer is the same for an assignment that does not exist.
        Assert.Equal(HttpStatusCode.Forbidden, (await student.Http.PostAsync($"/api/v1/assignments/{Guid.NewGuid()}/attachments", form)).StatusCode);
    }
}

public class MailServerAddressTests
{
    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.5", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fd12:3456::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("2606:4700::1111", true)]
    public void Only_a_server_on_the_public_internet_is_a_mail_server(string address, bool isPublic) =>
        Assert.Equal(isPublic, StudentSync.Infrastructure.Services.SmtpMail.IsPublic(IPAddress.Parse(address)));
}
