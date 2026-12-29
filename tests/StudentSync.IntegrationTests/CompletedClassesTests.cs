using System.Net;
using StudentSync.Contracts;
using StudentSync.Domain.Content;
using StudentSync.Domain.Scheduling;

namespace StudentSync.IntegrationTests;

/// <summary>
/// A student's completed classes in one list (<c>my/completed-classes</c>): their own classes that are over, latest
/// first, with only what the class page itself would show them (shared report, published notes, materials).
/// </summary>
public sealed class CompletedClassesTests(ApiFixture api)
{
    private const string Path = "my/completed-classes";

    [Fact]
    public async Task A_student_finds_their_completed_classes_and_what_each_holds()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var maths = (await admin.Post<IdResponse>("academics/centre-subjects", new CentreSubjectRequest($"Done maths {tag}"))).Id;
        var physics = (await admin.Post<IdResponse>("academics/centre-subjects", new CentreSubjectRequest($"Done physics {tag}"))).Id;
        async Task<(Client Client, Guid Id)> Person(string kind, string name)
        {
            var email = $"{name.ToLowerInvariant()}-{tag}@horizon.example.test";
            var created = kind == "teacher"
                ? await admin.Post<CreatedPersonResponse>("teachers", new CreateTeacherRequest($"{name} {tag} (Demo Teacher)", email, null, null, null, "Asia/Dubai", [maths, physics]))
                : await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"{name} {tag} (Demo Student)", email, $"{name[..2].ToUpperInvariant()}-{tag}", null, null, "Asia/Dubai"));
            var first = await api.LoginAsync(email, created.TemporaryPassword);
            await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, $"Done-{tag}-Pw1"));
            return (await api.LoginAsync(email, $"Done-{tag}-Pw1"), created.Id);
        }
        var teacher = await Person("teacher", "Tutor");
        var student = await Person("student", "Learner");
        var outsider = await Person("student", "Stranger");
        await admin.Post<IdResponse>($"students/{student.Id}/packages", new SavePackageRequest(10, 3000, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-350)), PaidNow: 3000));

        async Task<Guid> Class(int daysFromToday, Guid subject, string title) =>
            (await admin.Post<CreateSessionResponse>("sessions", new CreateSessionRequest(title, SessionType.OneToOne, teacher.Id, null, null, null, subject, null,
                [student.Id], "Asia/Dubai", DateOnly.FromDateTime(DateTime.UtcNow.AddDays(daysFromToday)), new TimeOnly(9, 0), 60, DeliveryMode.Online, null, null, null, null))).SessionIds.Single();
        Task<CompletedClassesDto> Mine(string query = "") => student.Client.Get<CompletedClassesDto>(Path + query);

        // Nothing yet: an empty list, not an error.
        Assert.True(await Mine() is { Classes.TotalCount: 0, Subjects.Count: 0 });

        var older = await Class(-30, maths, $"Fractions {tag}");
        var newer = await Class(-10, physics, $"Forces {tag}");
        var cancelled = await Class(-20, maths, $"Cancelled {tag}");
        await admin.Post($"sessions/{cancelled}/cancel", new CancelSessionRequest("Teacher away (test)"));
        var future = await Class(5, maths, $"Still to come {tag}");

        // Over and not cancelled, latest first. A class the teacher has not closed yet still happened.
        var list = await Mine();
        Assert.Equal([newer, older], list.Classes.Items.Select(c => c.Id));
        Assert.DoesNotContain(list.Classes.Items, c => c.Id == cancelled || c.Id == future);
        Assert.Equal([$"Done maths {tag}", $"Done physics {tag}"], list.Subjects.Select(s => s.Name));
        var plain = list.Classes.Items[1];
        Assert.Equal(($"Fractions {tag}", $"Done maths {tag}", $"Tutor {tag} (Demo Teacher)"), (plain.Title, plain.SubjectName, plain.TeacherName));
        Assert.True(plain is { Attendance: null, Covered: null, Homework: null, Notes: 0, Materials: 0, Videos: 0, Recordings: 0, Assignments: 0 });

        // Drafts and the teacher's own notes are not the student's: nothing is promised that the class page would not show.
        var report = new SaveClassReportRequest("Adding unlike fractions (test).", "Worksheet 3 (test).", null, null, false, null);
        await teacher.Client.Put($"sessions/{older}/report", report);
        var note = (await teacher.Client.Post<IdResponse>($"sessions/{older}/notes", new SaveNoteRequest($"Fraction rules {tag}", "Find a common denominator.", NoteVisibility.Participants, false, null))).Id;
        var own = (await teacher.Client.Post<IdResponse>($"sessions/{older}/notes", new SaveNoteRequest($"Private {tag}", "For the teacher.", NoteVisibility.TeacherOnly, false, null))).Id;
        await teacher.Client.Post($"notes/{own}/publish");
        Assert.True((await Mine()).Classes.Items[1] is { Covered: null, Homework: null, Notes: 0 });
        Assert.Equal(0, (await Mine($"?search=unlike")).Classes.TotalCount);

        // Shared and published: the row says what was covered, the homework, and what is inside.
        var draft = (await teacher.Client.Get<ClassReportViewDto>($"sessions/{older}/report")).Report!;
        await teacher.Client.Put($"sessions/{older}/report", report with { Share = true, RowVersion = draft.RowVersion });
        await teacher.Client.Post($"notes/{note}/publish");
        await teacher.Client.Post<IdResponse>("materials/link", new CreateLinkMaterialRequest($"Worksheet {tag}", null, "https://example.test/worksheet", older, null, null, null, false));
        await teacher.Client.Put($"sessions/{older}/attendance", new MarkAttendanceRequest([new AttendanceEntry(student.Id, AttendanceStatus.Late, null)]));
        var full = (await Mine()).Classes.Items[1];
        Assert.Equal(("Adding unlike fractions (test).", "Worksheet 3 (test).", 1, 1, AttendanceStatus.Late), (full.Covered, full.Homework, full.Notes, full.Materials, full.Attendance));

        // Narrowed by subject, found by what was covered or a note's title, and paged.
        Assert.Equal(older, Assert.Single((await Mine($"?subjectId={maths}")).Classes.Items).Id);
        Assert.Equal(older, Assert.Single((await Mine("?search=UNLIKE fractions")).Classes.Items).Id);
        Assert.Equal(older, Assert.Single((await Mine($"?search=fraction rules {tag}")).Classes.Items).Id);
        Assert.Equal(newer, Assert.Single((await Mine($"?search=forces {tag}")).Classes.Items).Id);
        Assert.Equal(0, (await Mine($"?search=private {tag}")).Classes.TotalCount);
        var second = await Mine("?pageSize=1&page=2");
        Assert.Equal((older, 2), (Assert.Single(second.Classes.Items).Id, second.Classes.TotalCount));
        // The subject list stays whole while the list is narrowed.
        Assert.Equal(2, (await Mine($"?subjectId={physics}")).Subjects.Count);

        // Another student sees none of it; the list is the student's own, so staff are refused.
        Assert.True(await outsider.Client.Get<CompletedClassesDto>(Path) is { Classes.TotalCount: 0, Subjects.Count: 0 });
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.Client.GetRaw(Path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetRaw(Path)).StatusCode);
    }
}
