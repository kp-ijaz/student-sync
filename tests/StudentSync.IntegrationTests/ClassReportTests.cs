using System.Net;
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
/// The teacher's report after a class (addendum F): one per class, written by its teacher or an admin once the class
/// has started; a draft is theirs alone; sharing tells the student once and puts it on the monthly progress report.
/// </summary>
public sealed class ClassReportTests(ApiFixture api)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private sealed record World(Client Admin, Client Teacher, Client Student, Client Outsider, Guid TeacherId, Guid StudentId, Guid OutsiderId, Guid Subject, string Tag);

    private async Task<World> SetUp()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Tag();
        var subject = (await admin.Post<IdResponse>("academics/centre-subjects", new CentreSubjectRequest($"Report {tag}"))).Id;
        async Task<(Client Client, Guid Id)> Person(string kind, string name)
        {
            var email = $"{name.ToLowerInvariant()}-{tag}@horizon.example.test";
            var created = kind == "teacher"
                ? await admin.Post<CreatedPersonResponse>("teachers", new CreateTeacherRequest($"{name} {tag} (Demo Teacher)", email, null, null, null, "Asia/Dubai", [subject]))
                : await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"{name} {tag} (Demo Student)", email, $"{name[..2].ToUpperInvariant()}-{tag}", null, null, "Asia/Dubai"));
            var first = await api.LoginAsync(email, created.TemporaryPassword);
            await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, $"Report-{tag}-Pw1"));
            return (await api.LoginAsync(email, $"Report-{tag}-Pw1"), created.Id);
        }
        var teacher = await Person("teacher", "Writer");
        var student = await Person("student", "Reader");
        var outsider = await Person("student", "Outsider");
        // Classes are booked against prepaid hours.
        await admin.Post<IdResponse>($"students/{student.Id}/packages", new SavePackageRequest(10, 3000, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-350)), PaidNow: 3000));
        return new World(admin, teacher.Client, student.Client, outsider.Client, teacher.Id, student.Id, outsider.Id, subject, tag);
    }

    private static async Task<Guid> Class(World w, DateOnly day, int hour, Guid? teacher = null) =>
        (await w.Admin.Post<CreateSessionResponse>("sessions", new CreateSessionRequest($"Report class {w.Tag}", SessionType.OneToOne, teacher ?? w.TeacherId, null, null, null, w.Subject, null,
            [w.StudentId], "Asia/Dubai", day, new TimeOnly(hour, 0), 60, DeliveryMode.Online, null, null, null, null))).SessionIds.Single();

    [Fact]
    public async Task A_class_report_is_a_draft_until_shared_and_only_the_people_of_the_class_read_it()
    {
        var w = await SetUp();
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-Random.Shared.Next(40, 300)));
        var id = await Class(w, day, 9);
        var path = $"sessions/{id}/report";

        // Nothing written yet: the teacher may write, the student may only read (and there is nothing to read).
        var empty = await w.Teacher.Get<ClassReportViewDto>(path);
        Assert.True(empty is { Report: null, CanWrite: true, CanRateUnderstanding: true });
        Assert.True(await w.Student.Get<ClassReportViewDto>(path) is { Report: null, CanWrite: false, CanRateUnderstanding: false });
        var write = new SaveClassReportRequest("Solving linear equations with brackets (test).", "Exercise 4.2, questions 1 to 8.", "Word problems.", ClassUnderstanding.Developing, false, null);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Student.PutRaw(path, write with { Share = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Teacher.PutRaw(path, write with { Covered = "  " })).StatusCode);

        // A draft is the teacher's and the admin's; the student is told nothing.
        await w.Teacher.Put(path, write);
        var draft = (await w.Teacher.Get<ClassReportViewDto>(path)).Report!;
        Assert.Equal((PublicationStatus.Draft, ClassUnderstanding.Developing, "Word problems."), (draft.Status, draft.Understanding, draft.NextSteps));
        Assert.Equal(draft.Id, (await w.Admin.Get<ClassReportViewDto>(path)).Report!.Id);
        Assert.Null((await w.Student.Get<ClassReportViewDto>(path)).Report);
        Assert.Equal(0, await Notices(w, draft.Id));

        // Shared: the student reads it and is told once, even when it is corrected afterwards.
        await w.Teacher.Put(path, write with { Share = true, RowVersion = draft.RowVersion });
        var shared = (await w.Student.Get<ClassReportViewDto>(path)).Report!;
        Assert.Equal((PublicationStatus.Published, "Solving linear equations with brackets (test).", "Exercise 4.2, questions 1 to 8."), (shared.Status, shared.Covered, shared.Homework));
        Assert.NotNull(shared.PublishedAtUtc);
        await w.Teacher.Put(path, write with { Share = true, Covered = "Linear equations with brackets, corrected (test).", RowVersion = shared.RowVersion });
        Assert.Equal("Linear equations with brackets, corrected (test).", (await w.Student.Get<ClassReportViewDto>(path)).Report!.Covered);
        Assert.Equal(1, await Notices(w, draft.Id));
        // An old copy of the report cannot overwrite a newer one.
        Assert.Equal(HttpStatusCode.Conflict, (await w.Teacher.PutRaw(path, write with { Share = true, RowVersion = draft.RowVersion })).StatusCode);
        // Nor can a page that still thinks there is no report (an admin and the teacher writing at the same time).
        Assert.Equal(HttpStatusCode.Conflict, (await w.Admin.PutRaw(path, write with { Covered = "Written blind (test).", RowVersion = null })).StatusCode);
        Assert.Equal("Linear equations with brackets, corrected (test).", (await w.Student.Get<ClassReportViewDto>(path)).Report!.Covered);

        // Nobody outside the class is told the class exists: another student, another teacher, another institute.
        Assert.Equal(HttpStatusCode.NotFound, (await w.Outsider.GetRaw(path)).StatusCode);
        var otherTeacher = await api.LoginAsync(Accounts.Amira);
        Assert.Equal(HttpStatusCode.NotFound, (await otherTeacher.GetRaw(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherTeacher.PutRaw(path, write)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await api.LoginAsync(Accounts.OtherAdmin)).GetRaw(path)).StatusCode);

        // The same month: a class with another teacher (shared report), and one the student missed (shared report too).
        var otherTeacher2 = (await w.Admin.Post<CreatedPersonResponse>("teachers",
            new CreateTeacherRequest($"Other {w.Tag} (Demo Teacher)", $"other-{w.Tag}@horizon.example.test", null, null, null, "Asia/Dubai", [w.Subject]))).Id;
        var withOther = await Class(w, day, 13, otherTeacher2);
        await w.Admin.Put($"sessions/{withOther}/report", write with { Covered = "Another teacher's class (test).", Understanding = null, Share = true });
        var missed = await Class(w, day, 16);
        await w.Teacher.Put($"sessions/{missed}/attendance", new MarkAttendanceRequest([new AttendanceEntry(w.StudentId, AttendanceStatus.Absent, null)]));
        await w.Teacher.Put($"sessions/{missed}/report", write with { Covered = "Missed by the student (test).", Understanding = null, Share = true });

        // The monthly progress report lists what the month's shared class reports covered, and the month before.
        var month = new DateOnly(day.Year, day.Month, 1);
        Guid reportId;
        using (var scope = api.Factory.Services.CreateScope())
        {
            var tenantId = w.Admin.Auth.User.TenantId!.Value;
            using var _ = scope.ServiceProvider.GetRequiredService<ITenantContext>().BeginScope(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            ProgressReport Monthly(DateOnly m, Guid teacher, int attended, string? remark) => new()
            {
                TenantId = tenantId,
                StudentId = w.StudentId,
                TeacherId = teacher,
                Month = m,
                ClassesAttended = attended,
                HoursAttended = attended,
                Remark = remark,
                Status = ProgressReportStatus.Sent,
                SentAtUtc = DateTime.UtcNow,
            };
            var current = Monthly(month, w.TeacherId, 1, null);
            db.ProgressReports.AddRange(current, Monthly(month.AddMonths(-1), otherTeacher2, 3, "The other teacher's remark (test)."));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            reportId = current.Id;
        }
        // The student and the admin: every class the student was at. The class they missed is not "covered".
        var page = await w.Student.Get<ProgressReportPageDto>($"progress-reports/{reportId}");
        Assert.Equal([id, withOther], page.Classes.Select(c => c.SessionId));
        var covered = page.Classes[0];
        Assert.Equal(("Linear equations with brackets, corrected (test).", "Exercise 4.2, questions 1 to 8.", $"Report {w.Tag}", day), (covered.Covered, covered.Homework, covered.SubjectName, covered.Day));
        Assert.Equal(2, (await w.Admin.Get<ProgressReportPageDto>($"progress-reports/{reportId}")).Classes.Count);
        // The month before: its figures only. The remark was another teacher's.
        Assert.Equal((month.AddMonths(-1), 3, null), (page.Previous!.Month, page.Previous.ClassesAttended, page.Previous.Remark));
        // The teacher who wrote the report reads their own classes only, as everywhere else.
        var asTeacher = await w.Teacher.Get<ProgressReportPageDto>($"progress-reports/{reportId}");
        Assert.Equal(id, Assert.Single(asTeacher.Classes).SessionId);
        Assert.Null(asTeacher.Previous!.Remark);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Teacher.GetRaw($"sessions/{withOther}/report")).StatusCode);

        // Sharing can be stopped: the report is kept as a draft and leaves the student's page and monthly report.
        var latest = (await w.Teacher.Get<ClassReportViewDto>(path)).Report!;
        await w.Teacher.Put(path, write with { Share = false, RowVersion = latest.RowVersion });
        Assert.Null((await w.Student.Get<ClassReportViewDto>(path)).Report);
        var kept = (await w.Teacher.Get<ClassReportViewDto>(path)).Report!;
        Assert.Equal(PublicationStatus.Draft, kept.Status);
        Assert.DoesNotContain((await w.Student.Get<ProgressReportPageDto>($"progress-reports/{reportId}")).Classes, c => c.SessionId == id);
        // Shared again: the student is not told a second time.
        await w.Teacher.Put(path, write with { Share = true, RowVersion = kept.RowVersion });
        Assert.NotNull((await w.Student.Get<ClassReportViewDto>(path)).Report);
        Assert.Equal(1, await Notices(w, draft.Id));
    }

    [Fact]
    public async Task A_class_report_needs_a_class_that_has_started_and_rates_understanding_for_one_student_only()
    {
        var w = await SetUp();
        var write = new SaveClassReportRequest("Atoms and ions (test).", null, null, null, true, null);

        // A class still to come, and a cancelled one, have no report.
        var future = await Class(w, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(400 + Random.Shared.Next(300))), 10);
        Assert.False((await w.Teacher.Get<ClassReportViewDto>($"sessions/{future}/report")).CanWrite);
        var early = await w.Teacher.PutRaw($"sessions/{future}/report", write);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, early.StatusCode);
        Assert.Equal("class_report_closed", await Client.Code(early));
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-Random.Shared.Next(40, 300)));
        var cancelled = await Class(w, day, 7);
        await w.Admin.Post($"sessions/{cancelled}/cancel", new CancelSessionRequest("Teacher away (test)"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await w.Teacher.PutRaw($"sessions/{cancelled}/report", write)).StatusCode);

        // A class with two students (older group classes): how it went is not offered, and is refused if sent. One written
        // while the class had one student is no longer shown to anyone once a second student is in it.
        var group = await Class(w, day, 11);
        await w.Teacher.Put($"sessions/{group}/report", write with { Understanding = ClassUnderstanding.NeedsPractice });
        Assert.Equal(ClassUnderstanding.NeedsPractice, (await w.Student.Get<ClassReportViewDto>($"sessions/{group}/report")).Report!.Understanding);
        using (var scope = api.Factory.Services.CreateScope())
        {
            var tenantId = w.Admin.Auth.User.TenantId!.Value;
            using var _ = scope.ServiceProvider.GetRequiredService<ITenantContext>().BeginScope(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.SessionParticipants.Add(new SessionParticipant { TenantId = tenantId, SessionId = group, StudentId = w.OutsiderId });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        Assert.True(await w.Teacher.Get<ClassReportViewDto>($"sessions/{group}/report") is { CanWrite: true, CanRateUnderstanding: false });
        var rated = await w.Teacher.PutRaw($"sessions/{group}/report", write with { Understanding = ClassUnderstanding.NeedsPractice });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rated.StatusCode);
        Assert.Equal("understanding_one_student", await Client.Code(rated));
        var before = (await w.Outsider.Get<ClassReportViewDto>($"sessions/{group}/report")).Report!;
        Assert.Equal(("Atoms and ions (test).", null), (before.Covered, before.Understanding));
        Assert.Null((await w.Teacher.Get<ClassReportViewDto>($"sessions/{group}/report")).Report!.Understanding);
        // One report per class: saving again changes it, it does not add a second.
        var again = (await w.Teacher.Get<ClassReportViewDto>($"sessions/{group}/report")).Report!;
        await w.Admin.Put($"sessions/{group}/report", write with { Covered = "Atoms, ions and isotopes (test).", RowVersion = again.RowVersion });
        using var check = api.Factory.Services.CreateScope();
        Assert.Equal(1, await check.ServiceProvider.GetRequiredService<AppDbContext>().ClassReports.IgnoreQueryFilters().CountAsync(r => r.SessionId == group, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_teachers_home_reminds_about_a_held_class_until_its_report_is_shared()
    {
        var w = await SetUp();
        // Yesterday's class: not yet a reminder (nobody was marked present), then held, then reported.
        var id = await Class(w, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)), 3);
        async Task<bool> Reminded() => (await w.Teacher.Get<TeacherDashboardDto>("dashboard/teacher")).ClassesWithoutReport!.Any(c => c.SessionId == id);
        Assert.False(await Reminded());
        await w.Teacher.Put($"sessions/{id}/attendance", new MarkAttendanceRequest([new AttendanceEntry(w.StudentId, AttendanceStatus.Present, null)]));
        Assert.True(await Reminded());
        var write = new SaveClassReportRequest("Moles and molar mass (test).", null, null, ClassUnderstanding.Secure, false, null);
        await w.Teacher.Put($"sessions/{id}/report", write);
        Assert.True(await Reminded()); // a draft is not yet the student's
        Assert.True((await w.Teacher.Get<TeacherDashboardDto>("dashboard/teacher")).ClassesWithoutReport!.Single(c => c.SessionId == id).HasDraft);
        Assert.Null((await w.Student.Get<StudentDashboardDto>("dashboard/student")).LastHomework);
        var draft = (await w.Teacher.Get<ClassReportViewDto>($"sessions/{id}/report")).Report!;
        await w.Teacher.Put($"sessions/{id}/report", write with { Share = true, RowVersion = draft.RowVersion });
        Assert.False(await Reminded());

        // The student's home shows the homework of their latest shared report, and the notification leads with it.
        var shared = (await w.Teacher.Get<ClassReportViewDto>($"sessions/{id}/report")).Report!;
        Assert.Null((await w.Student.Get<StudentDashboardDto>("dashboard/student")).LastHomework); // none was set
        await w.Teacher.Put($"sessions/{id}/report", write with { Share = true, Homework = "Questions 1 to 5 (test).", RowVersion = shared.RowVersion });
        var home = (await w.Student.Get<StudentDashboardDto>("dashboard/student")).LastHomework!;
        Assert.Equal((id, "Questions 1 to 5 (test)."), (home.SessionId, home.Homework));
        Assert.Null((await w.Outsider.Get<StudentDashboardDto>("dashboard/student")).LastHomework);
    }

    [Fact]
    public async Task A_cancelled_class_keeps_its_report_on_record_but_the_student_no_longer_reads_it()
    {
        var w = await SetUp();
        var id = await Class(w, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-Random.Shared.Next(40, 300))), 8);
        var path = $"sessions/{id}/report";
        await w.Teacher.Put(path, new SaveClassReportRequest("Periodic table trends (test).", "Read chapter 3 (test).", null, ClassUnderstanding.Secure, true, null));
        Assert.Equal(ClassUnderstanding.Secure, (await w.Student.Get<ClassReportViewDto>(path)).Report!.Understanding);
        using (var scope = api.Factory.Services.CreateScope())
        {
            var note = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Notifications.IgnoreQueryFilters()
                .SingleAsync(n => n.UserId == w.StudentId && n.Type == NotificationType.NotesPublished && n.Link == $"/sessions/{id}?tab=report", cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("Homework: Read chapter 3 (test).", note.Body);
        }

        await w.Admin.Post($"sessions/{id}/cancel", new CancelSessionRequest("Booked by mistake (test)"));
        Assert.Null((await w.Student.Get<ClassReportViewDto>(path)).Report);
        var kept = await w.Teacher.Get<ClassReportViewDto>(path);
        Assert.True(kept is { CanWrite: false, Report.Covered: "Periodic table trends (test)." });
    }

    [Fact]
    public async Task Other_roles_long_answers_and_blank_answers_are_handled()
    {
        var w = await SetUp();
        var id = await Class(w, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-Random.Shared.Next(40, 300))), 6);
        var path = $"sessions/{id}/report";
        var write = new SaveClassReportRequest("Acids and bases (test).", "   ", "", null, false, null);

        // Too long is refused; blank optional answers are stored as nothing.
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Teacher.PutRaw(path, write with { Covered = new string('a', 601) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Teacher.PutRaw(path, write with { Homework = new string('a', 1001) })).StatusCode);
        await w.Teacher.Put(path, write with { Covered = new string('a', 600) });
        var saved = (await w.Teacher.Get<ClassReportViewDto>(path)).Report!;
        Assert.Equal((600, null, null), (saved.Covered.Length, saved.Homework, saved.NextSteps));

        // Marketing and HR & accounts have no class, so no class report and no progress report.
        var admin = w.Admin;
        async Task<Client> Staff(string kind, string route, object body)
        {
            var email = $"{kind}-{w.Tag}@horizon.example.test";
            var created = await admin.Post<CreatedPersonResponse>(route, body);
            var first = await api.LoginAsync(email, created.TemporaryPassword);
            await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, $"Staff-{w.Tag}-Pw1"));
            return await api.LoginAsync(email, $"Staff-{w.Tag}-Pw1");
        }
        var marketing = await Staff("mk", "marketing/team", new CreateMarketingUserRequest($"Mk {w.Tag} (Demo)", $"mk-{w.Tag}@horizon.example.test"));
        var accounts = await Staff("hr", "hr/team", new CreateHrUserRequest($"Hr {w.Tag} (Demo)", $"hr-{w.Tag}@horizon.example.test"));
        Guid monthly;
        using (var scope = api.Factory.Services.CreateScope())
        {
            var tenantId = w.Admin.Auth.User.TenantId!.Value;
            using var _ = scope.ServiceProvider.GetRequiredService<ITenantContext>().BeginScope(tenantId);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var report = new ProgressReport { TenantId = tenantId, StudentId = w.StudentId, TeacherId = w.TeacherId, Month = new DateOnly(2020, 2, 1), Status = ProgressReportStatus.Sent, SentAtUtc = DateTime.UtcNow };
            db.ProgressReports.Add(report);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            monthly = report.Id;
        }
        foreach (var staff in new[] { marketing, accounts })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await staff.GetRaw(path)).StatusCode);
            Assert.False((await staff.PutRaw(path, write)).IsSuccessStatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetRaw("progress-reports/mine")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await staff.GetRaw($"progress-reports/{monthly}")).StatusCode);
        }

        // A deleted student's report is off every screen, also for the admin and the teacher.
        Assert.Equal(monthly, (await w.Admin.Get<ProgressReportPageDto>($"progress-reports/{monthly}")).Report.Id);
        Assert.True((await w.Admin.DeleteRaw($"students/{w.StudentId}")).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Admin.GetRaw($"progress-reports/{monthly}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Teacher.GetRaw($"progress-reports/{monthly}")).StatusCode);
    }

    private async Task<int> Notices(World w, Guid reportId)
    {
        using var scope = api.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Notifications.IgnoreQueryFilters()
            .CountAsync(n => n.UserId == w.StudentId && n.Type == NotificationType.NotesPublished && n.DedupeKey == $"class-report:{reportId}");
    }
}
