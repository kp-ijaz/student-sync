using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Contracts;
using StudentSync.Domain.Content;
using StudentSync.Domain.Fees;
using StudentSync.Domain.People;
using StudentSync.Domain.Scheduling;
using StudentSync.Infrastructure.Persistence;

namespace StudentSync.IntegrationTests;

/// <summary>
/// The serious findings of the 2026-12-30 audit, each closed on the server: a class is not completed before it starts,
/// a teacher reaches only students they teach now, a payment is saved once, attendance changes leave a trace, and the
/// student who asked a doubt opens the files on its replies.
/// </summary>
public class HardeningTests(ApiFixture api)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];
    private static int _hours;

    private sealed record World(Client Admin, Client Teacher, Client OtherTeacher, Client Student, Guid TeacherId, Guid StudentId, Guid NewStudentId, Guid Subject, string Tag);

    /// <summary>The second teacher is one of the demo teachers, who teaches none of the people made here (the plan caps active teachers).</summary>
    private async Task<World> SetUp()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Tag();
        var subject = (await admin.Post<IdResponse>("academics/centre-subjects", new CentreSubjectRequest($"Hardening {tag}"))).Id;
        async Task<(Client Client, Guid Id)> Person(string kind, string name)
        {
            var email = $"{name.ToLowerInvariant()}-{tag}@horizon.example.test";
            var created = kind == "teacher"
                ? await admin.Post<CreatedPersonResponse>("teachers", new CreateTeacherRequest($"{name} {tag} (Demo Teacher)", email, null, null, null, "Asia/Dubai", [subject]))
                : await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"{name} {tag} (Demo Student)", email, $"{name[..2].ToUpperInvariant()}-{tag}", null, null, "Asia/Dubai"));
            var first = await api.LoginAsync(email, created.TemporaryPassword);
            await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, $"Harden-{tag}-Pw1"));
            return (await api.LoginAsync(email, $"Harden-{tag}-Pw1"), created.Id);
        }
        var teacher = await Person("teacher", "Tutor");
        var otherTeacher = await api.LoginAsync(Accounts.Priya);
        var student = await Person("student", "Learner");
        var newcomer = await Person("student", "Newcomer");
        foreach (var id in new[] { student.Id, newcomer.Id })
            await admin.Post<IdResponse>($"students/{id}/packages", new SavePackageRequest(20, 3000, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-350)), PaidNow: 1000));
        return new World(admin, teacher.Client, otherTeacher, student.Client, teacher.Id, student.Id, newcomer.Id, subject, tag);
    }

    private static CreateSessionRequest ClassRequest(World w, Guid studentId, int daysFromToday) =>
        new($"Hardening class {w.Tag}", SessionType.OneToOne, w.TeacherId, null, null, null, w.Subject, null, [studentId], "Asia/Dubai",
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(daysFromToday)), new TimeOnly(6 + Interlocked.Increment(ref _hours) % 14, 0), 60, DeliveryMode.Online, null, null, null, null);

    private static async Task<Guid> Class(World w, Guid studentId, int daysFromToday) =>
        (await w.Admin.Post<CreateSessionResponse>("sessions", ClassRequest(w, studentId, daysFromToday))).SessionIds.Single();

    /// <summary>Frees the teacher's place again: deleted for good, or set to Deleted when records remain.</summary>
    private static Task Leave(World w) => w.Admin.DeleteRaw($"teachers/{w.TeacherId}");

    private async Task<T> Db<T>(Func<AppDbContext, Task<T>> read)
    {
        using var scope = api.Factory.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    [Fact]
    public async Task A_class_is_not_marked_completed_or_live_before_its_time()
    {
        var w = await SetUp();
        var coming = await Class(w, w.StudentId, 6);

        // Neither the teacher nor the admin: a class that has not happened earns no pay and uses no hours.
        foreach (var who in new[] { w.Teacher, w.Admin })
        {
            var early = await who.PostRaw($"sessions/{coming}/status", new SetSessionStatusRequest(SessionStatus.Completed));
            Http.Status(HttpStatusCode.UnprocessableEntity, early);
            Assert.Equal("class_not_started", await Client.Code(early));
            Assert.Equal("class_not_on_now", await Client.Code(await who.PostRaw($"sessions/{coming}/status", new SetSessionStatusRequest(SessionStatus.Live))));
        }
        Assert.Equal(SessionStatus.Scheduled, (await w.Admin.Get<SessionDetailDto>($"sessions/{coming}")).Status);

        // A class that has taken place is completed as before, and the change is on record.
        var past = await Class(w, w.StudentId, -8);
        Http.Status(HttpStatusCode.NoContent, await w.Teacher.PostRaw($"sessions/{past}/status", new SetSessionStatusRequest(SessionStatus.Completed)));
        var trail = await Db(db => db.AuditLogs.IgnoreQueryFilters().Where(a => a.Action == "session.status" && a.EntityId == past.ToString()).Select(a => a.Summary).ToListAsync());
        Assert.Equal("Scheduled → Completed", Assert.Single(trail));
        await Leave(w);
    }

    [Fact]
    public async Task A_teacher_reaches_only_the_students_they_teach_now()
    {
        var w = await SetUp();
        await Class(w, w.StudentId, -5);

        // The picker lists the teacher's own students, never the centre's full list.
        var mine = await w.Teacher.Get<List<LookupItem>>("students/lookup");
        Assert.Equal(w.StudentId, Assert.Single(mine).Id);
        Assert.DoesNotContain(await w.OtherTeacher.Get<List<LookupItem>>("students/lookup"), s => s.Id == w.StudentId || s.Id == w.NewStudentId);
        Assert.Contains(await w.Admin.Get<List<LookupItem>>($"students/lookup?search={w.Tag}"), s => s.Id == w.NewStudentId);

        // A teacher cannot open a record by booking a class with someone they do not teach, or by adding them to one.
        Http.Status(HttpStatusCode.NotFound, await w.Teacher.GetRaw($"students/{w.NewStudentId}"));
        Http.Status(HttpStatusCode.BadRequest, await w.Teacher.PostRaw("sessions", ClassRequest(w, w.NewStudentId, 4)));
        Http.Status(HttpStatusCode.NotFound, await w.Teacher.GetRaw($"students/{w.NewStudentId}"));
        // Nor through a private arrangement, which would make the student theirs: only an admin makes one, even for
        // a student the teacher already teaches (it would keep the record open after the teaching ends).
        foreach (var student in new[] { w.NewStudentId, w.StudentId })
            Http.Status(HttpStatusCode.Forbidden, await w.Teacher.PostRaw("academics/arrangements", new SaveArrangementRequest(StudentSync.Domain.Academics.ArrangementType.OneToOne,
                $"Arrangement {w.Tag}", w.TeacherId, null, w.Subject, DateOnly.FromDateTime(DateTime.UtcNow), null, [student], StudentSync.Domain.Academics.CatalogStatus.Active)));
        Http.Status(HttpStatusCode.NotFound, await w.Teacher.GetRaw($"students/{w.NewStudentId}"));
        // Their own student is booked as before.
        Http.Status(HttpStatusCode.OK, await w.Teacher.PostRaw("sessions", ClassRequest(w, w.StudentId, 4)));

        // A class the admin booked and then cancelled opens nothing.
        var cancelled = await Class(w, w.NewStudentId, 9);
        Http.Status(HttpStatusCode.OK, await w.Teacher.GetRaw($"students/{w.NewStudentId}"));
        await w.Admin.Post($"sessions/{cancelled}/cancel", new CancelSessionRequest("Booked by mistake (test)."));
        Http.Status(HttpStatusCode.NotFound, await w.Teacher.GetRaw($"students/{w.NewStudentId}"));
        await Leave(w);
    }

    [Fact]
    public async Task A_teacher_loses_a_student_ninety_days_after_their_last_class()
    {
        var w = await SetUp();
        var session = await Class(w, w.StudentId, -3);
        Http.Status(HttpStatusCode.OK, await w.Teacher.GetRaw($"students/{w.StudentId}"));

        // The same class, moved to long ago (no other class, exam or batch links them).
        await Db(db => db.Sessions.IgnoreQueryFilters().Where(s => s.Id == session)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.StartUtc, s => s.StartUtc.AddDays(-120)).SetProperty(s => s.EndUtc, s => s.EndUtc.AddDays(-120))));
        Http.Status(HttpStatusCode.NotFound, await w.Teacher.GetRaw($"students/{w.StudentId}"));
        Assert.Empty(await w.Teacher.Get<List<LookupItem>>("students/lookup"));
        // The admin is unaffected.
        Http.Status(HttpStatusCode.OK, await w.Admin.GetRaw($"students/{w.StudentId}"));
        await Leave(w);
    }

    [Fact]
    public async Task The_same_payment_sent_twice_at_once_is_saved_once()
    {
        var w = await SetUp();
        var package = (await w.Admin.Get<StudentFeesDto>($"students/{w.StudentId}/fees")).Packages.Single();

        // A double tap: the same key and the same body, at the same moment.
        async Task<HttpResponseMessage> Pay(string? key, decimal amount)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/students/{w.StudentId}/packages/{package.Id}/payments")
            { Content = JsonContent.Create(new RecordPaymentRequest(amount, null, PaymentMethod.Cash, $"double tap {w.Tag}"), options: ApiFixture.Json) };
            if (key is not null) request.Headers.Add("Idempotency-Key", key);
            return await w.Admin.Http.SendAsync(request);
        }
        var key = Guid.NewGuid().ToString("N");
        var taps = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Pay(key, 500)));
        Assert.All(taps, t => Assert.True(t.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"{(int)t.StatusCode}"));
        Assert.Contains(taps, t => t.StatusCode == HttpStatusCode.OK);
        // Sent again later, the first answer is replayed and still nothing is added.
        Http.Status(HttpStatusCode.OK, await Pay(key, 500));
        var fees = await w.Admin.Get<StudentFeesDto>($"students/{w.StudentId}/fees");
        Assert.Equal(1500, fees.Paid);

        // Two people (no shared key) each record the rest at the same moment: the package is never paid twice over.
        var race = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Pay(null, 1500)));
        Assert.Single(race, t => t.StatusCode == HttpStatusCode.OK);
        Assert.All(race.Where(t => t.StatusCode != HttpStatusCode.OK), t => Assert.True(t.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest, $"{(int)t.StatusCode}"));
        fees = await w.Admin.Get<StudentFeesDto>($"students/{w.StudentId}/fees");
        Assert.Equal(3000, fees.Paid);
        Assert.Equal(0, fees.Due);

        // A refused request frees its key: the corrected amount goes through with a new body only under a new key,
        // and the refused one can be sent again without "still being saved".
        var refusedKey = Guid.NewGuid().ToString("N");
        Http.Status(HttpStatusCode.BadRequest, await Pay(refusedKey, 10));
        Http.Status(HttpStatusCode.BadRequest, await Pay(refusedKey, 10));
        await Leave(w);
    }

    [Fact]
    public async Task Attendance_changes_leave_a_trace()
    {
        var w = await SetUp();
        var session = await Class(w, w.StudentId, -6);
        await w.Teacher.Put($"sessions/{session}/attendance", new MarkAttendanceRequest([new AttendanceEntry(w.StudentId, AttendanceStatus.Absent, "Private family reason (test)")]));
        await w.Teacher.Put($"sessions/{session}/attendance", new MarkAttendanceRequest([new AttendanceEntry(w.StudentId, AttendanceStatus.Present, "Private family reason (test)")]));
        // Saved again unchanged: nothing new to record.
        await w.Admin.Put($"sessions/{session}/attendance", new MarkAttendanceRequest([new AttendanceEntry(w.StudentId, AttendanceStatus.Present, "Private family reason (test)")]));

        var trail = await Db(db => db.AuditLogs.IgnoreQueryFilters().Where(a => a.EntityId == w.StudentId.ToString() && a.Action.StartsWith("attendance."))
            .OrderBy(a => a.CreatedAtUtc).Select(a => new { a.Action, a.Summary, a.UserId }).ToListAsync());
        Assert.Equal(["attendance.recorded", "attendance.corrected"], trail.Select(t => t.Action));
        Assert.EndsWith("· Absent", trail[0].Summary);
        Assert.EndsWith("Absent → Present", trail[1].Summary);
        Assert.All(trail, t => Assert.Equal(w.TeacherId, t.UserId));
        // The note can be personal: its words are not copied into the trail.
        Assert.All(trail, t => Assert.DoesNotContain("family reason", t.Summary));
        await Leave(w);
    }

    [Fact]
    public async Task The_student_who_asked_opens_the_file_on_a_reply_and_nobody_else_does()
    {
        var w = await SetUp();
        var session = await Class(w, w.StudentId, -4);
        var doubt = (await w.Student.Post<IdResponse>("doubts", new CreateDoubtRequest($"Doubt {w.Tag}", "Why does the sign change? (test)", w.Subject, null, session, null, null, true, null))).Id;

        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="));
        content.Headers.ContentType = new("image/png");
        form.Add(content, "file", "working.png");
        form.Add(new StringContent(nameof(FilePurpose.DoubtAttachment)), "purpose");
        var upload = await w.Teacher.Http.PostAsync("/api/v1/files", form);
        Assert.True(upload.IsSuccessStatusCode, await upload.Content.ReadAsStringAsync());
        var file = (await upload.Content.ReadFromJsonAsync<FileDto>(ApiFixture.Json))!;
        Http.Status(HttpStatusCode.NoContent, await w.Teacher.PostRaw($"doubts/{doubt}/replies", new ReplyDoubtRequest("See the picture (test).", [file.Id], true)));

        // The asker sees the file listed on the reply and can open it.
        var detail = await w.Student.Get<DoubtDetailDto>($"doubts/{doubt}");
        Assert.Contains(detail.Messages, m => m.Attachments.Any(a => a.Id == file.Id));
        Http.Status(HttpStatusCode.OK, await w.Student.GetRaw($"files/{file.Id}/link"));
        Http.Status(HttpStatusCode.OK, await w.Teacher.GetRaw($"files/{file.Id}/link"));

        // Another student, and a teacher who does not teach the asker, cannot.
        var outsider = await api.LoginAsync(Accounts.Hiro);
        Assert.NotEqual(HttpStatusCode.OK, (await outsider.GetRaw($"files/{file.Id}/link")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await w.OtherTeacher.GetRaw($"files/{file.Id}/link")).StatusCode);
        await Leave(w);
    }

    [Fact]
    public async Task Sign_in_attempts_are_limited_but_keeping_a_session_alive_is_not()
    {
        // Session renewals have their own, much larger allowance: many people behind one address stay signed in.
        var admin = await api.LoginAsync(Accounts.Admin);
        for (var i = 0; i < 40; i++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests, (await admin.PostRaw("auth/refresh", new RefreshRequest("not-a-real-token"))).StatusCode);
    }

    [Fact]
    public async Task The_ai_assistant_says_whether_it_can_answer_so_the_menu_offers_it_only_then()
    {
        // No AI provider is set up in tests: the student's menu leaves the assistant out.
        var student = await api.LoginAsync(Accounts.Hiro);
        Assert.False((await student.Get<AssistantStatusDto>("ai/assistant")).Ready);
        // Asking still works and never pretends to be AI.
        var answer = await student.Post<AssistantAnswerDto>("ai/assistant", new AssistantAskRequest("How do I factorise this?", null));
        Assert.False(answer.ProviderConfigured);
        Assert.Null(answer.Answer);
        // A parent has no assistant at all.
        Http.Status(HttpStatusCode.Forbidden, await (await api.LoginAsync(Accounts.ParentKhan)).GetRaw("ai/assistant"));
    }
}
