using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Application.Common;
using StudentSync.Contracts;
using StudentSync.Domain.Communication;
using StudentSync.Domain.Content;
using StudentSync.Domain.People;
using StudentSync.Domain.Scheduling;
using StudentSync.Infrastructure.Persistence;

namespace StudentSync.IntegrationTests;

/// <summary>
/// Parents sign in (owner decision 2026-12-29): created by the admin with a one-time password, they read about their own
/// verified child and nothing else, and change nothing. Students and parents rate a teacher and ask the centre for
/// another teacher; parents ask to meet a teacher; the admin answers. Chapter-wise progress comes from class reports.
/// </summary>
public sealed class FamilyTests(ApiFixture api)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private sealed record World(Client Admin, Client Teacher, Client Student, Client Other, Guid TeacherId, Guid StudentId, Guid OtherId, Guid Subject, string Tag);

    private async Task<Client> FirstSignIn(string email, string temporary, string tag)
    {
        var first = await api.LoginAsync(email, temporary);
        await first.Post("me/password", new ChangePasswordRequest(temporary, $"Family-{tag}-Pw1"));
        return await api.LoginAsync(email, $"Family-{tag}-Pw1");
    }

    private async Task<World> SetUp()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Tag();
        var subject = (await admin.Post<IdResponse>("academics/centre-subjects", new CentreSubjectRequest($"Family {tag}"))).Id;
        async Task<(Client Client, Guid Id)> Person(string kind, string name)
        {
            var email = $"{name.ToLowerInvariant()}-{tag}@horizon.example.test";
            var created = kind == "teacher"
                ? await admin.Post<CreatedPersonResponse>("teachers", new CreateTeacherRequest($"{name} {tag} (Demo Teacher)", email, null, null, null, "Asia/Dubai", [subject]))
                : await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"{name} {tag} (Demo Student)", email, $"{name[..2].ToUpperInvariant()}-{tag}", null, null, "Asia/Dubai"));
            return (await FirstSignIn(email, created.TemporaryPassword, tag), created.Id);
        }
        var teacher = await Person("teacher", "Tutor");
        var student = await Person("student", "Child");
        var other = await Person("student", "Other");
        foreach (var id in new[] { student.Id, other.Id })
            await admin.Post<IdResponse>($"students/{id}/packages", new SavePackageRequest(10, 3000, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-350)), PaidNow: 1000));
        return new World(admin, teacher.Client, student.Client, other.Client, teacher.Id, student.Id, other.Id, subject, tag);
    }

    private static async Task<Guid> Class(World w, Guid studentId, DateOnly day, int hour) =>
        (await w.Admin.Post<CreateSessionResponse>("sessions", new CreateSessionRequest($"Family class {w.Tag}", SessionType.OneToOne, w.TeacherId, null, null, null, w.Subject, null,
            [studentId], "Asia/Dubai", day, new TimeOnly(hour, 0), 60, DeliveryMode.Online, "https://meet.example.test/room", null, null, null))).SessionIds.Single();

    private async Task<(Client Parent, Guid Id, string Email)> Parent(World w, Guid? studentId, string name = "Parent")
    {
        var email = $"{name.ToLowerInvariant()}-{w.Tag}@horizon.example.test";
        var created = await w.Admin.Post<CreatedPersonResponse>("parents", new CreateParentAccountRequest($"{name} {w.Tag} (Demo Parent)", email, studentId, GuardianRelationship.Mother));
        return (await FirstSignIn(email, created.TemporaryPassword, w.Tag), created.Id, email);
    }

    private static DateOnly PastDay(int from = 5, int to = 60) => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-Random.Shared.Next(from, to)));

    [Fact]
    public async Task A_parent_created_with_the_student_signs_in_with_a_one_time_password_and_sees_only_their_child()
    {
        var w = await SetUp();
        var email = $"parent-{w.Tag}@horizon.example.test";
        var created = await w.Admin.Post<CreatedPersonResponse>("parents", new CreateParentAccountRequest($"Parent {w.Tag} (Demo Parent)", email, w.StudentId, GuardianRelationship.Father));

        // The one-time password only opens the account's own pages until it is changed.
        var first = await api.LoginAsync(email, created.TemporaryPassword);
        Assert.True(first.Auth.User.MustChangePassword);
        Http.Status(HttpStatusCode.Forbidden, await first.GetRaw("family"));
        await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, $"Family-{w.Tag}-Pw1"));
        var parent = await api.LoginAsync(email, $"Family-{w.Tag}-Pw1");

        // A past class with attendance and a shared class report, and one to come.
        var past = await Class(w, w.StudentId, PastDay(), 9);
        await w.Teacher.Put($"sessions/{past}/attendance", new MarkAttendanceRequest([new AttendanceEntry(w.StudentId, AttendanceStatus.Present, null)]));
        await w.Teacher.Put($"sessions/{past}/report", new SaveClassReportRequest("Fractions: adding unlike denominators (test).", "Worksheet 3.", null, ClassUnderstanding.Secure, true, null, null, 4, 5));
        var next = await Class(w, w.StudentId, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)), 10);
        await Class(w, w.OtherId, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)), 12);

        var home = await parent.Get<FamilyHomeDto>("family");
        Assert.Equal(w.StudentId, Assert.Single(home.Children).Id);
        var child = home.Child!;
        Assert.Equal(next, Assert.Single(child.NextClasses).SessionId);
        var report = Assert.Single(child.ClassReports);
        Assert.Equal(("Fractions: adding unlike denominators (test).", "Worksheet 3.", ClassUnderstanding.Secure, 4, 5), (report.Covered, report.Homework, report.Understanding, report.QuickCheckScore, report.QuickCheckOutOf));
        Assert.Equal(AttendanceStatus.Present, Assert.Single(child.Attendance.Recent).Status);
        // Money: hours left and what is still to pay, nothing else. 10 hours bought, 1 attended; 3000 billed, 1000 paid.
        Assert.Equal((true, 9m, 2000m), (child.Money.HasPackage, child.Money.HoursLeft, child.Money.Due));
        Assert.Contains(child.Teachers, t => t.TeacherId == w.TeacherId);
        // No joining link anywhere in what a parent receives.
        Assert.DoesNotContain("meet.example.test", await (await parent.GetRaw("family")).Content.ReadAsStringAsync());

        // Another student is never theirs, by id either.
        Http.Status(HttpStatusCode.NotFound, await parent.GetRaw($"family?childId={w.OtherId}"));
        // The parent is told about the class report, and the link opens their own home (the class page is not theirs).
        using var scope = api.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var notice = await db.Notifications.IgnoreQueryFilters().Where(n => n.UserId == parent.UserId && n.Type == NotificationType.NotesPublished).SingleAsync();
        Assert.Equal("/parent", notice.Link);
        // Creating the account and linking the child are on the audit trail, without the password.
        var audit = await db.AuditLogs.IgnoreQueryFilters().Where(a => a.EntityId == created.Id.ToString() && a.Action == "parent.created").SingleAsync();
        Assert.DoesNotContain(created.TemporaryPassword, audit.Summary ?? "");
    }

    [Fact]
    public async Task A_parent_account_reaches_nothing_outside_the_family_area_and_changes_nothing()
    {
        var w = await SetUp();
        var (parent, _, _) = await Parent(w, w.StudentId);
        var session = await Class(w, w.StudentId, PastDay(), 9);

        // Everything a student or member of staff uses is closed to a parent, whatever the service behind it would allow.
        foreach (var path in new[]
                 {
                     "sessions", $"sessions/{session}", $"sessions/{session}/report", $"sessions/{session}/attendance", "sessions/calendar.ics",
                     $"students/{w.StudentId}", $"students/{w.StudentId}/fees", $"students/{w.StudentId}/hours", $"students/{w.StudentId}/progress", $"students/{w.StudentId}/chapters",
                     "students", "teachers", "parents", "assignments", "exams", "doubts", "conversations", "messages/contacts", "videos", "library", "fees/due", "finance/summary",
                     "institution/settings", "marketing/leads", "hr/team", "play", "dashboard/student", "dashboard/admin", "family/admin/requests", "family/admin/feedback",
                     "progress-reports/mine",
                 })
        {
            var status = (await parent.GetRaw(path)).StatusCode;
            Assert.True(status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, $"GET {path} gave {(int)status}");
        }
        // No writes about the child or the centre.
        Http.Status(HttpStatusCode.Forbidden, await parent.PutRaw($"sessions/{session}/attendance", new MarkAttendanceRequest([new AttendanceEntry(w.StudentId, AttendanceStatus.Present, null)])));
        Http.Status(HttpStatusCode.Forbidden, await parent.PostRaw("announcements", new { title = "x", body = "y" }));
        Http.Status(HttpStatusCode.Forbidden, await parent.PostRaw("conversations", new { }));
        Http.Status(HttpStatusCode.Forbidden, await parent.PutRaw($"students/{w.StudentId}/mentor", new SetMentorRequest(w.TeacherId)));
        Http.Status(HttpStatusCode.Forbidden, await parent.PostRaw("parents", new CreateParentAccountRequest("Someone", $"someone-{w.Tag}@horizon.example.test", w.OtherId)));
        var form = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), "file", "a.txt" }, { new StringContent("DoubtAttachment"), "purpose" } };
        Http.Status(HttpStatusCode.Forbidden, await parent.Http.PostAsync("/api/v1/files", form));

        // Their own account still works: profile, notifications, announcements to read.
        Http.Status(HttpStatusCode.OK, await parent.GetRaw("me"));
        Http.Status(HttpStatusCode.OK, await parent.GetRaw("notifications/unread"));
        Http.Status(HttpStatusCode.OK, await parent.GetRaw("announcements"));
        // Students and staff do not reach the parent's home.
        Http.Status(HttpStatusCode.Forbidden, await w.Student.GetRaw("family"));
        Http.Status(HttpStatusCode.Forbidden, await w.Teacher.GetRaw("family"));
        // Only an admin creates, changes or removes parent accounts.
        Http.Status(HttpStatusCode.Forbidden, await w.Teacher.PostRaw("parents", new CreateParentAccountRequest("Someone", $"someone2-{w.Tag}@horizon.example.test", w.StudentId)));
        Http.Status(HttpStatusCode.Forbidden, await w.Teacher.GetRaw($"students/{w.StudentId}/parents"));
        // Another institute's admin does not see this student's parents.
        Http.Status(HttpStatusCode.NotFound, await (await api.LoginAsync(Accounts.OtherAdmin)).GetRaw($"students/{w.StudentId}/parents"));
    }

    [Fact]
    public async Task Unlinking_switching_off_or_deleting_the_student_closes_the_parents_view()
    {
        var w = await SetUp();
        var (parent, parentId, email) = await Parent(w, w.StudentId);
        Assert.NotNull((await parent.Get<FamilyHomeDto>("family")).Child);

        // A parent with no account email clash: the student's email cannot be reused.
        Http.Status(HttpStatusCode.BadRequest, await w.Admin.PostRaw("parents", new CreateParentAccountRequest("Copy", email, w.StudentId)));

        // An unverified link shows nothing.
        var accounts = await w.Admin.Get<List<ParentAccountDto>>($"students/{w.StudentId}/parents");
        var link = Assert.Single(Assert.Single(accounts, a => a.Id == parentId).Children);
        await w.Admin.Post<IdResponse>($"parents/{parentId}/children", new LinkChildRequest(w.StudentId, GuardianRelationship.Mother, false));
        Assert.Empty((await parent.Get<FamilyHomeDto>("family")).Children);
        await w.Admin.Post<IdResponse>($"parents/{parentId}/children", new LinkChildRequest(w.StudentId, GuardianRelationship.Mother, true));
        Assert.Single((await parent.Get<FamilyHomeDto>("family")).Children);

        // Unlinked: nothing, and the child's id gives "not found".
        Http.Status(HttpStatusCode.NoContent, await w.Admin.DeleteRaw($"parents/{parentId}/children/{link.LinkId}"));
        Assert.Empty((await parent.Get<FamilyHomeDto>("family")).Children);
        Http.Status(HttpStatusCode.NotFound, await parent.GetRaw($"family?childId={w.StudentId}"));

        // Linked again, then the student is deleted: off the parent's screen like every other.
        await w.Admin.Post<IdResponse>($"parents/{parentId}/children", new LinkChildRequest(w.StudentId, GuardianRelationship.Mother, true));
        await Class(w, w.StudentId, PastDay(), 9); // a record, so the student is archived rather than removed
        Http.Status(HttpStatusCode.OK, await w.Admin.DeleteRaw($"students/{w.StudentId}"));
        Assert.Empty((await parent.Get<FamilyHomeDto>("family")).Children);

        // Nobody is offered a parent to message: a parent could never read it.
        Assert.DoesNotContain(await w.Admin.Get<List<ContactDto>>("contacts"), c => c.UserId == parentId);
        Assert.DoesNotContain(await w.Teacher.Get<List<ContactDto>>("contacts"), c => c.UserId == parentId);
        // Switched off: signed out at once and cannot sign in; a reset gives a new one-time password after switching on.
        await w.Admin.Put($"parents/{parentId}", new UpdateParentRequest($"Parent {w.Tag} (Demo Parent)", false));
        Http.Status(HttpStatusCode.Unauthorized, await api.Anonymous().PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(parent.Auth.RefreshToken), ApiFixture.Json));
        Http.Status(HttpStatusCode.Unauthorized, await api.Anonymous().PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, $"Family-{w.Tag}-Pw1", null, null), ApiFixture.Json));
        await w.Admin.Put($"parents/{parentId}", new UpdateParentRequest($"Parent {w.Tag} (Demo Parent)", true));
        // Switched on again, the password from before no longer works: only a new one-time password does.
        Http.Status(HttpStatusCode.Unauthorized, await api.Anonymous().PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, $"Family-{w.Tag}-Pw1", null, null), ApiFixture.Json));
        var reset = await w.Admin.Post<TemporaryPasswordResponse>($"parents/{parentId}/reset-password", null);
        Assert.True((await api.LoginAsync(email, reset.TemporaryPassword)).Auth.User.MustChangePassword);

        // A parent who did nothing is deleted for good.
        var gone = await w.Admin.Http.DeleteFromJsonAsync<RemovePersonResponse>($"/api/v1/parents/{parentId}", ApiFixture.Json);
        Assert.True(gone!.Deleted);
        Http.Status(HttpStatusCode.Unauthorized, await api.Anonymous().PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, reset.TemporaryPassword, null, null), ApiFixture.Json));
    }

    [Fact]
    public async Task A_parent_opens_their_childs_sent_monthly_report_and_no_other()
    {
        var w = await SetUp();
        var (parent, _, _) = await Parent(w, w.StudentId);
        var month = new DateOnly(2021, 5, 1);
        Guid mine, draft, others;
        using (var scope = api.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantId = await db.Tenants.Where(t => t.Slug == "horizon-demo").Select(t => t.Id).SingleAsync();
            using var _ = scope.ServiceProvider.GetRequiredService<ITenantContext>().BeginScope(tenantId);
            ProgressReport Report(Guid student, DateOnly m, ProgressReportStatus status) =>
                new() { StudentId = student, TeacherId = w.TeacherId, Month = m, ClassesAttended = 4, ClassesMissed = 1, HoursAttended = 4, Status = status, SentAtUtc = status == ProgressReportStatus.Sent ? DateTime.UtcNow : null };
            var a = Report(w.StudentId, month, ProgressReportStatus.Sent);
            var b = Report(w.StudentId, month.AddMonths(1), ProgressReportStatus.Draft);
            var c = Report(w.OtherId, month, ProgressReportStatus.Sent);
            db.ProgressReports.AddRange(a, b, c);
            await db.SaveChangesAsync();
            (mine, draft, others) = (a.Id, b.Id, c.Id);
        }
        Assert.Equal(mine, Assert.Single((await parent.Get<FamilyHomeDto>("family")).Child!.MonthlyReports).Id);
        Assert.Equal(mine, (await parent.Get<ProgressReportPageDto>($"progress-reports/{mine}")).Report.Id);
        Http.Status(HttpStatusCode.NotFound, await parent.GetRaw($"progress-reports/{draft}"));
        Http.Status(HttpStatusCode.NotFound, await parent.GetRaw($"progress-reports/{others}"));
        // Reading only: a parent cannot send or skip a report.
        Http.Status(HttpStatusCode.Forbidden, await parent.PostRaw($"progress-reports/{draft}/send", new SendProgressReportRequest("x")));
    }

    [Fact]
    public async Task Families_rate_a_teacher_once_a_month_and_only_admins_read_the_ratings()
    {
        var w = await SetUp();
        var (parent, _, _) = await Parent(w, w.StudentId);
        await Class(w, w.StudentId, PastDay(), 9);

        // Only a teacher of the student, only 1 to 5 stars, only for one's own child.
        Http.Status(HttpStatusCode.BadRequest, await parent.PostRaw("family/ratings", new RateTeacherRequest(w.TeacherId, 6, null, w.StudentId)));
        Http.Status(HttpStatusCode.NotFound, await parent.PostRaw("family/ratings", new RateTeacherRequest(w.TeacherId, 5, null, w.OtherId)));
        var stranger = (await api.LoginAsync(Accounts.Priya)).UserId;
        Http.Status(HttpStatusCode.BadRequest, await parent.PostRaw("family/ratings", new RateTeacherRequest(stranger, 5, null, w.StudentId)));
        Http.Status(HttpStatusCode.BadRequest, await w.Other.PostRaw("family/ratings", new RateTeacherRequest(w.TeacherId, 5)));
        Http.Status(HttpStatusCode.Forbidden, await w.Teacher.PostRaw("family/ratings", new RateTeacherRequest(w.TeacherId, 5)));

        await parent.Post("family/ratings", new RateTeacherRequest(w.TeacherId, 4, "Explains clearly (test).", w.StudentId));
        await parent.Post("family/ratings", new RateTeacherRequest(w.TeacherId, 5, "Explains very clearly (test).", w.StudentId)); // the same month: changed, not added
        await w.Student.Post("family/ratings", new RateTeacherRequest(w.TeacherId, 3));

        Assert.Equal(5, (await parent.Get<FamilyHomeDto>("family")).Child!.Teachers.Single(t => t.TeacherId == w.TeacherId).MyRating);
        Assert.Equal(3, (await w.Student.Get<MyTeachersDto>("family/teachers")).Teachers.Single(t => t.TeacherId == w.TeacherId).MyRating);
        var summary = await w.Admin.Get<TeacherFeedbackSummaryDto>($"family/admin/feedback?teacherId={w.TeacherId}");
        var rating = summary.Teachers.Single(t => t.TeacherId == w.TeacherId);
        Assert.Equal((4.0m, 2, 2), (rating.Average, rating.Ratings, rating.ThisMonth));
        Assert.Equal(2, summary.Latest.Count);
        Assert.Contains(summary.Latest, f => f is { ByParent: true, Rating: 5, Comment: "Explains very clearly (test)." });
        // The teacher never reads who wrote what.
        Http.Status(HttpStatusCode.Forbidden, await w.Teacher.GetRaw("family/admin/feedback"));
        Http.Status(HttpStatusCode.Forbidden, await w.Student.GetRaw("family/admin/feedback"));
    }

    [Fact]
    public async Task A_family_asks_for_another_teacher_or_a_meeting_and_the_admin_answers()
    {
        var w = await SetUp();
        var (parent, _, _) = await Parent(w, w.StudentId);
        await Class(w, w.StudentId, PastDay(), 9);

        // A meeting is the parent's to ask; the student may ask for another teacher.
        Http.Status(HttpStatusCode.Forbidden, await w.Student.PostRaw("family/requests", new AskFamilyRequest(FamilyRequestKind.Meeting, w.TeacherId, "Please")));
        Http.Status(HttpStatusCode.BadRequest, await parent.PostRaw("family/requests", new AskFamilyRequest(FamilyRequestKind.Meeting, w.TeacherId, " ", null, w.StudentId)));
        Http.Status(HttpStatusCode.NotFound, await parent.PostRaw("family/requests", new AskFamilyRequest(FamilyRequestKind.Meeting, w.TeacherId, "About another child", null, w.OtherId)));

        var meeting = (await parent.Post<IdResponse>("family/requests", new AskFamilyRequest(FamilyRequestKind.Meeting, w.TeacherId, "To talk about the exam plan (test).", "Weekdays after 6 pm", w.StudentId))).Id;
        Http.Status(HttpStatusCode.Conflict, await parent.PostRaw("family/requests", new AskFamilyRequest(FamilyRequestKind.Meeting, w.TeacherId, "Again", null, w.StudentId)));
        var change = (await w.Student.Post<IdResponse>("family/requests", new AskFamilyRequest(FamilyRequestKind.ChangeTeacher, w.TeacherId, "The pace is too fast for me (test)."))).Id;

        // The admin sees both; nobody else does. Each person sees only what they asked themselves.
        var desk = await w.Admin.Get<List<FamilyRequestDto>>("family/admin/requests?status=Open");
        var asked = desk.Single(q => q.Id == meeting);
        Assert.True(asked is { AskedByParent: true, PreferredTime: "Weekdays after 6 pm", Status: FamilyRequestStatus.Open });
        Assert.False(desk.Single(q => q.Id == change).AskedByParent);
        Assert.Equal(meeting, Assert.Single((await parent.Get<FamilyHomeDto>("family")).Child!.Requests).Id);
        Assert.Equal(change, Assert.Single((await w.Student.Get<MyTeachersDto>("family/teachers")).Requests).Id);

        // A meeting needs its time; refusing needs a reason; a parent or teacher cannot answer.
        var answer = $"family/admin/requests/{meeting}/answer";
        Http.Status(HttpStatusCode.Forbidden, await parent.PostRaw(answer, new AnswerFamilyRequest(true, null, DateTime.UtcNow.AddDays(2), null)));
        Http.Status(HttpStatusCode.Forbidden, await w.Teacher.PostRaw(answer, new AnswerFamilyRequest(true, null, DateTime.UtcNow.AddDays(2), null)));
        Http.Status(HttpStatusCode.BadRequest, await w.Admin.PostRaw(answer, new AnswerFamilyRequest(true, null, null, asked.RowVersion)));
        Http.Status(HttpStatusCode.BadRequest, await w.Admin.PostRaw($"family/admin/requests/{change}/answer", new AnswerFamilyRequest(false, " ", null, null)));
        var at = DateTime.UtcNow.AddDays(2);
        await w.Admin.Post(answer, new AnswerFamilyRequest(true, "At the centre's office (test).", at, asked.RowVersion));
        Http.Status(HttpStatusCode.Conflict, await w.Admin.PostRaw(answer, new AnswerFamilyRequest(false, "Changed my mind", null, null)));
        await w.Admin.Post($"family/admin/requests/{change}/answer", new AnswerFamilyRequest(false, "We will slow the pace first (test).", null, null));

        var mine = Assert.Single((await parent.Get<FamilyHomeDto>("family")).Child!.Requests);
        Assert.Equal(FamilyRequestStatus.Accepted, mine.Status);
        Assert.True(Math.Abs((mine.MeetingAtUtc!.Value - at).TotalSeconds) < 1);
        Assert.Equal(FamilyRequestStatus.Declined, Assert.Single((await w.Student.Get<MyTeachersDto>("family/teachers")).Requests).Status);
        // An answered request can no longer be withdrawn; another person's never.
        Http.Status(HttpStatusCode.Conflict, await parent.DeleteRaw($"family/requests/{meeting}"));
        Http.Status(HttpStatusCode.NotFound, await parent.DeleteRaw($"family/requests/{change}"));

        // The parent and the teacher are told of the meeting; the parent's link stays inside the parent's pages.
        using var scope = api.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var told = await db.Notifications.IgnoreQueryFilters().Where(n => n.Type == NotificationType.FamilyAnswered && (n.UserId == parent.UserId || n.UserId == w.TeacherId || n.UserId == w.StudentId))
            .Select(n => new { n.UserId, n.Link }).ToListAsync();
        Assert.Equal("/parent", told.Single(n => n.UserId == parent.UserId).Link);
        Assert.Equal("/teacher", told.Single(n => n.UserId == w.TeacherId).Link);
        Assert.Equal("/my-teachers", told.Single(n => n.UserId == w.StudentId).Link);
    }

    [Fact]
    public async Task The_admin_names_a_mentor_and_the_family_sees_the_name()
    {
        var w = await SetUp();
        var (parent, _, _) = await Parent(w, w.StudentId);
        Assert.Null((await parent.Get<FamilyHomeDto>("family")).Child!.Mentor);
        Http.Status(HttpStatusCode.Forbidden, await w.Teacher.PutRaw($"students/{w.StudentId}/mentor", new SetMentorRequest(w.TeacherId)));
        Http.Status(HttpStatusCode.BadRequest, await w.Admin.PutRaw($"students/{w.StudentId}/mentor", new SetMentorRequest(w.StudentId)));

        await w.Admin.Put($"students/{w.StudentId}/mentor", new SetMentorRequest(w.TeacherId));
        Assert.Equal(w.TeacherId, (await parent.Get<FamilyHomeDto>("family")).Child!.Mentor!.TeacherId);
        Assert.Equal(w.TeacherId, (await w.Student.Get<MyTeachersDto>("family/teachers")).Mentor!.TeacherId);
        Assert.Equal(w.TeacherId, (await w.Admin.Get<StudentProfileDto>($"students/{w.StudentId}")).Student.MentorTeacherId);

        await w.Admin.Put($"students/{w.StudentId}/mentor", new SetMentorRequest(null));
        Assert.Null((await w.Student.Get<MyTeachersDto>("family/teachers")).Mentor);
    }

    [Fact]
    public async Task Chapter_wise_progress_adds_up_the_class_reports_that_name_a_chapter()
    {
        var w = await SetUp();
        var (parent, _, _) = await Parent(w, w.StudentId);
        var chapter = (await w.Admin.Post<IdResponse>($"academics/subjects/{w.Subject}/chapters", new SaveChapterRequest($"Fractions {w.Tag}", 1))).Id;
        var foreign = (await w.Admin.Post<IdResponse>($"academics/subjects/{(await w.Admin.Post<IdResponse>("academics/centre-subjects", new CentreSubjectRequest($"Else {w.Tag}"))).Id}/chapters", new SaveChapterRequest("Elsewhere", 1))).Id;

        var first = await Class(w, w.StudentId, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-20)), 9);
        var second = await Class(w, w.StudentId, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-10)), 9);
        var draft = await Class(w, w.StudentId, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-5)), 9);

        // The teacher chooses from the chapters of the class's subject, and the quick check must make sense.
        Assert.Contains((await w.Teacher.Get<ClassReportViewDto>($"sessions/{first}/report")).Chapters!, c => c.Id == chapter);
        var write = new SaveClassReportRequest("Adding fractions (test).", null, null, ClassUnderstanding.NeedsPractice, true, null, chapter, 2, 5);
        Http.Status(HttpStatusCode.BadRequest, await w.Teacher.PutRaw($"sessions/{first}/report", write with { ChapterId = foreign }));
        Http.Status(HttpStatusCode.BadRequest, await w.Teacher.PutRaw($"sessions/{first}/report", write with { QuickCheckScore = 6 }));
        Http.Status(HttpStatusCode.BadRequest, await w.Teacher.PutRaw($"sessions/{first}/report", write with { QuickCheckOutOf = null }));
        await w.Teacher.Put($"sessions/{first}/report", write);
        await w.Teacher.Put($"sessions/{second}/report", write with { Covered = "Subtracting fractions (test).", Understanding = ClassUnderstanding.Secure, QuickCheckScore = 5 });
        await w.Teacher.Put($"sessions/{draft}/report", write with { Share = false }); // a draft counts for nothing

        foreach (var chapters in new[]
                 {
                     await w.Student.Get<List<ChapterProgressDto>>($"students/{w.StudentId}/chapters"),
                     await w.Teacher.Get<List<ChapterProgressDto>>($"students/{w.StudentId}/chapters"),
                     await w.Admin.Get<List<ChapterProgressDto>>($"students/{w.StudentId}/chapters"),
                     (await parent.Get<FamilyHomeDto>("family")).Child!.Chapters,
                 })
        {
            var c = Assert.Single(chapters);
            Assert.Equal((chapter, 2, ClassUnderstanding.Secure, 7, 10), (c.ChapterId, c.Classes, c.LatestUnderstanding, c.QuickCheckRight, c.QuickCheckAsked));
        }
        // The student reads the chapter and quick check on the class report; another student reads nothing of it.
        var read = (await w.Student.Get<ClassReportViewDto>($"sessions/{second}/report")).Report!;
        Assert.Equal(($"Fractions {w.Tag}", 5, 5), (read.ChapterTitle, read.QuickCheckScore, read.QuickCheckOutOf));
        Http.Status(HttpStatusCode.NotFound, await w.Other.GetRaw($"students/{w.StudentId}/chapters"));
    }

    [Fact]
    public void The_weekly_summary_says_only_what_the_weeks_records_say()
    {
        Assert.Null(StudentSync.Application.Jobs.WeeklySummary.Compose("Aisha", [], null, 0, 0));
        Assert.Equal("Aisha attended 2 of 3 classes this week (1 missed). Latest class: Adding fractions. Homework was set in 1 class. 2 classes are booked for next week.",
            StudentSync.Application.Jobs.WeeklySummary.Compose("Aisha", [AttendanceStatus.Present, AttendanceStatus.Late, AttendanceStatus.Absent], "Adding fractions", 1, 2));
        Assert.Equal("Aisha had no class marked this week. 1 class is booked for next week.", StudentSync.Application.Jobs.WeeklySummary.Compose("Aisha", [], null, 0, 1));
        Assert.Equal("Aisha attended 1 of 1 class this week. No class is booked for next week yet.", StudentSync.Application.Jobs.WeeklySummary.Compose("Aisha", [AttendanceStatus.Present], null, 0, 0));
    }
}
