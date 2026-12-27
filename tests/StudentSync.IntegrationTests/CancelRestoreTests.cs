using System.Net;
using StudentSync.Contracts;
using StudentSync.Domain.Scheduling;

namespace StudentSync.IntegrationTests;

/// <summary>
/// Owner request 2026-12-27: cancelling a class cancels that one class. The later classes of its weekly plan go with it
/// only when asked for (all of them, or the same weekday only), the plan says upfront which dates those are, and a
/// cancellation made by mistake can be put back: the class is booked again as it was, with the checks of a new class.
/// </summary>
public sealed class CancelRestoreTests(ApiFixture api)
{
    private sealed record Setup(Client Admin, Guid Student, TeacherDto Amira, TeacherDto Priya, List<SessionListItemDto> Classes);

    /// <summary>A new student with 6 h and one weekly plan: Sundays and Tuesdays at 03:00 UAE time for three weeks (6 classes, one plan).</summary>
    private async Task<Setup> SetupAsync(int weeksAhead)
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var student = (await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Cancel Restore {tag} (Demo Student)",
            $"cancel-{tag}@horizon.example.test", $"CR-{tag}", null, null, "Asia/Riyadh"))).Id;
        await admin.Post<IdResponse>($"students/{student}/packages", new SavePackageRequest(6, 3000));
        var teachers = (await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100")).Items;
        var amira = teachers.Single(t => t.Email == Accounts.Amira);
        var priya = teachers.Single(t => t.Email == Accounts.Priya);
        var sunday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7 * weeksAhead);
        while (sunday.DayOfWeek != DayOfWeek.Sunday) sunday = sunday.AddDays(1);
        var plan = new CreateSessionRequest("Maths · Cancel and put back (demo)", SessionType.OneToOne, amira.Id, null, null, null, amira.Subjects.First().Id, null, [student],
            "Asia/Dubai", sunday, new TimeOnly(3, 0), 60, DeliveryMode.InPerson, null, null, null,
            new RecurrenceRequest(RecurrenceFrequency.Weekly, 1, WeekDays.Sunday | WeekDays.Tuesday, sunday.AddDays(20), null));
        Assert.Equal(6, (await admin.Post<CreateSessionResponse>("sessions/batch", new CreateSessionBatchRequest([plan]))).SessionIds.Count);
        return new Setup(admin, student, amira, priya, await ScheduledAsync(admin, student));
    }

    private static async Task<List<SessionListItemDto>> ScheduledAsync(Client client, Guid student) =>
        (await client.Get<List<SessionListItemDto>>($"sessions?studentId={student}&fromUtc={DateTime.UtcNow:O}&toUtc={DateTime.UtcNow.AddDays(900):O}"))
            .Where(s => s.Status == SessionStatus.Scheduled).OrderBy(s => s.StartUtc).ToList();

    private static Task<List<CancelledClassDto>> CancelledAsync(Client client, Guid student) => client.Get<List<CancelledClassDto>>($"sessions/cancelled?studentId={student}");
    private static DayOfWeek UaeDay(DateTime utc) => utc.AddHours(4).DayOfWeek;

    /// <summary>One more class for the same student at the time of <paramref name="at"/>, with the given teacher.</summary>
    private static async Task<Guid> BookAtAsync(Setup x, SessionListItemDto at, TeacherDto teacher)
    {
        var local = at.StartUtc.AddHours(4);
        var one = new CreateSessionRequest("Extra class (demo)", SessionType.OneToOne, teacher.Id, null, null, null, teacher.Subjects.First().Id, null, [x.Student],
            "Asia/Dubai", DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local), 60, DeliveryMode.InPerson, null, null, null, null);
        return (await x.Admin.Post<CreateSessionResponse>("sessions/batch", new CreateSessionBatchRequest([one]))).SessionIds.Single();
    }

    [Fact]
    public async Task Cancelling_a_class_cancels_that_class_only()
    {
        var x = await SetupAsync(40);
        var first = x.Classes[0];

        // The plan says what a wider choice would touch before anything is cancelled.
        var plan = await x.Admin.Get<SessionPlanDto>($"sessions/{first.Id}/plan?timeZoneId=Asia/Dubai");
        Assert.Equal(5, plan.Later.Count);
        Assert.Equal(2, plan.Later.Count(c => c.SameWeekday));
        Assert.All(plan.Later.Where(c => c.SameWeekday), c => Assert.Equal(DayOfWeek.Sunday, UaeDay(c.StartUtc)));

        var cancelled = await x.Admin.Post<System.Text.Json.JsonElement>($"sessions/{first.Id}/cancel", new CancelSessionRequest("Away that day (test)"));
        Assert.Equal(1, cancelled.GetProperty("cancelled").GetInt32());
        var left = await ScheduledAsync(x.Admin, x.Student);
        Assert.Equal(5, left.Count);
        Assert.DoesNotContain(left, s => s.Id == first.Id);
        // A class counted from the middle of the plan: only what comes after it.
        Assert.Equal(2, (await x.Admin.Get<SessionPlanDto>($"sessions/{left[2].Id}/plan")).Later.Count);
    }

    [Fact]
    public async Task Later_classes_go_only_when_asked_for_the_same_weekday_or_all()
    {
        var x = await SetupAsync(60);
        var sunday = x.Classes.First(s => UaeDay(s.StartUtc) == DayOfWeek.Sunday);

        var sundays = await x.Admin.Post<System.Text.Json.JsonElement>($"sessions/{sunday.Id}/cancel",
            new CancelSessionRequest("Sundays are taken (test)", true, CancellationKind.Other, SameWeekdayOnly: true, TimeZoneId: "Asia/Dubai"));
        Assert.Equal(3, sundays.GetProperty("cancelled").GetInt32());
        var left = await ScheduledAsync(x.Admin, x.Student);
        Assert.Equal(3, left.Count);
        Assert.All(left, s => Assert.Equal(DayOfWeek.Tuesday, UaeDay(s.StartUtc)));

        var rest = await x.Admin.Post<System.Text.Json.JsonElement>($"sessions/{left[0].Id}/cancel", new CancelSessionRequest("Leaving (test)", true));
        Assert.Equal(3, rest.GetProperty("cancelled").GetInt32());
        Assert.Empty(await ScheduledAsync(x.Admin, x.Student));

        // What was cancelled together is known: the three Sundays, and the three Tuesdays.
        var gone = await CancelledAsync(x.Admin, x.Student);
        Assert.Equal(6, gone.Count);
        Assert.All(gone, c => { Assert.Equal(2, c.Together); Assert.True(c.CanRestore); });
    }

    [Fact]
    public async Task A_cancelled_class_is_put_back_alone_or_with_the_classes_cancelled_with_it()
    {
        var x = await SetupAsync(48);
        var first = x.Classes[0];
        await x.Admin.Post<object>($"sessions/{first.Id}/cancel", new CancelSessionRequest("Whole plan by mistake (test)", true));
        Assert.Empty(await ScheduledAsync(x.Admin, x.Student));

        // One class.
        var one = await x.Admin.Post<RestoreSessionResponse>($"sessions/{x.Classes[1].Id}/restore", new RestoreSessionRequest());
        Assert.Equal(1, one.Restored);
        Assert.Equal(x.Classes[1].Id, Assert.Single(await ScheduledAsync(x.Admin, x.Student)).Id);
        Assert.Equal(4, (await CancelledAsync(x.Admin, x.Student)).First(c => c.Id == first.Id).Together);

        // The rest of what was cancelled in that action, as it was.
        var others = await x.Admin.Post<RestoreSessionResponse>($"sessions/{first.Id}/restore", new RestoreSessionRequest(WithOthers: true));
        Assert.Equal(5, others.Restored);
        var back = await ScheduledAsync(x.Admin, x.Student);
        Assert.Equal(x.Classes.Select(c => (c.Id, c.StartUtc, c.EndUtc, c.TeacherId)), back.Select(c => (c.Id, c.StartUtc, c.EndUtc, c.TeacherId)));
        Assert.Empty(await CancelledAsync(x.Admin, x.Student));

        var detail = await x.Admin.Get<SessionDetailDto>($"sessions/{first.Id}");
        Assert.Equal(SessionStatus.Scheduled, detail.Status);
        Assert.Null(detail.CancellationReason);
        // Both steps stay in the class's history.
        var history = await x.Admin.Get<List<ScheduleChangeDto>>($"sessions/{first.Id}/history");
        Assert.Contains(history, h => h.ChangeType == ScheduleChangeType.Cancelled);
        Assert.Contains(history, h => h.ChangeType == ScheduleChangeType.Restored);

        // Only a cancelled class can be put back.
        Assert.False((await x.Admin.PostRaw($"sessions/{first.Id}/restore", new RestoreSessionRequest())).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Put_back_together_means_the_same_action_and_a_second_cancellation_is_told_again()
    {
        var x = await SetupAsync(64);
        var (a, b, c) = (x.Classes[0], x.Classes[1], x.Classes[2]);
        // Two separate actions with the same note, moments apart, then the rest of the plan in one action.
        await x.Admin.Post<object>($"sessions/{a.Id}/cancel", new CancelSessionRequest("Same note (test)"));
        await x.Admin.Post<object>($"sessions/{b.Id}/cancel", new CancelSessionRequest("Same note (test)"));
        await x.Admin.Post<object>($"sessions/{c.Id}/cancel", new CancelSessionRequest("Same note (test)", true));

        var gone = await CancelledAsync(x.Admin, x.Student);
        Assert.Equal(0, gone.Single(g => g.Id == a.Id).Together);
        Assert.Equal(3, gone.Single(g => g.Id == c.Id).Together);
        // The class's own page is told the same, and a class that is not cancelled has nothing to put back.
        Assert.Equal(new RestoreInfoDto(true, 3), await x.Admin.Get<RestoreInfoDto>($"sessions/{c.Id}/restore"));
        Assert.Equal(new RestoreInfoDto(true, 0), await x.Admin.Get<RestoreInfoDto>($"sessions/{a.Id}/restore"));

        Assert.Equal(1, (await x.Admin.Post<RestoreSessionResponse>($"sessions/{a.Id}/restore", new RestoreSessionRequest(WithOthers: true))).Restored);
        Assert.Equal(4, (await x.Admin.Post<RestoreSessionResponse>($"sessions/{c.Id}/restore", new RestoreSessionRequest(WithOthers: true))).Restored);
        Assert.Equal(b.Id, Assert.Single(await CancelledAsync(x.Admin, x.Student)).Id);
        Assert.Equal(new RestoreInfoDto(false, 0), await x.Admin.Get<RestoreInfoDto>($"sessions/{a.Id}/restore"));

        // Cancelled again after being put back: the teacher is told again (not silently dropped as a repeat).
        var amira = await api.LoginAsync(Accounts.Amira);
        async Task<int> Told() => (await amira.Get<PagedResult<NotificationDto>>("notifications?pageSize=100")).Items
            .Count(n => n.Title.StartsWith("Class cancelled") && n.Link == $"/sessions/{a.Id}");
        var before = await Told();
        await x.Admin.Post<object>($"sessions/{a.Id}/cancel", new CancelSessionRequest("For real this time (test)"));
        Assert.Equal(before + 1, await Told());
    }

    [Fact]
    public async Task A_class_is_not_put_back_for_a_student_on_hold_and_a_long_note_does_not_block_it()
    {
        var x = await SetupAsync(68);
        var first = x.Classes[0];
        await x.Admin.Post<object>($"sessions/{first.Id}/cancel", new CancelSessionRequest(new string('n', 500)));

        var student = (await x.Admin.Get<PagedResult<StudentDto>>("students?search=Cancel%20Restore&pageSize=100")).Items.Single(i => i.Id == x.Student);
        await x.Admin.Put($"students/{x.Student}", new UpdateStudentRequest(student.FullName, student.StudentCode, null, null, Domain.People.PersonStatus.OnHold, "Asia/Riyadh"));
        var held = await x.Admin.PostRaw($"sessions/{first.Id}/restore", new RestoreSessionRequest());
        Assert.False(held.IsSuccessStatusCode);
        Assert.Contains("student_on_hold", await held.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        await x.Admin.Put($"students/{x.Student}", new UpdateStudentRequest(student.FullName, student.StudentCode, null, null, Domain.People.PersonStatus.Active, "Asia/Riyadh"));
        Assert.Equal(1, (await x.Admin.Post<RestoreSessionResponse>($"sessions/{first.Id}/restore", new RestoreSessionRequest())).Restored);
    }

    [Fact]
    public async Task Putting_back_is_a_new_booking_teacher_student_and_hours_are_checked()
    {
        var x = await SetupAsync(52);
        var first = x.Classes[0];
        await x.Admin.Post<object>($"sessions/{first.Id}/cancel", new CancelSessionRequest("Not that day (test)"));

        // The teacher gave the time to another class meanwhile: refused, whatever is confirmed.
        var withAmira = await BookAtAsync(x, first, x.Amira);
        var busy = await x.Admin.PostRaw($"sessions/{first.Id}/restore", new RestoreSessionRequest(AcknowledgeConflicts: true));
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Contains("teacher_conflict", await busy.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        await x.Admin.Post<object>($"sessions/{withAmira}/cancel", new CancelSessionRequest("Free the time (test)"));

        // The student has another class then: asked first; and the freed hour is used, so the hours do not cover it.
        var withPriya = await BookAtAsync(x, first, x.Priya);
        var student = await x.Admin.PostRaw($"sessions/{first.Id}/restore", new RestoreSessionRequest());
        Assert.Equal(HttpStatusCode.Conflict, student.StatusCode);
        Assert.Contains("student_conflict", await student.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var hours = await x.Admin.PostRaw($"sessions/{first.Id}/restore", new RestoreSessionRequest(AcknowledgeConflicts: true));
        Assert.Equal(HttpStatusCode.Conflict, hours.StatusCode);
        Assert.Contains("hours_exceeded", await hours.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(SessionStatus.Cancelled, (await x.Admin.Get<SessionDetailDto>($"sessions/{first.Id}")).Status);

        await x.Admin.Post<object>($"sessions/{withPriya}/cancel", new CancelSessionRequest("Free the time (test)"));
        Assert.Equal(1, (await x.Admin.Post<RestoreSessionResponse>($"sessions/{first.Id}/restore", new RestoreSessionRequest())).Restored);
        Assert.Equal(6, (await ScheduledAsync(x.Admin, x.Student)).Count);
    }

    [Fact]
    public async Task A_teacher_puts_back_only_what_they_cancelled_and_other_people_nothing()
    {
        var x = await SetupAsync(56);
        var amira = await api.LoginAsync(Accounts.Amira);
        var priya = await api.LoginAsync(Accounts.Priya);
        var (mine, office) = (x.Classes[0], x.Classes[1]);
        await amira.Post<object>($"sessions/{mine.Id}/cancel", new CancelSessionRequest("Unwell (test)", false, CancellationKind.TeacherAbsent));
        await x.Admin.Post<object>($"sessions/{office.Id}/cancel", new CancelSessionRequest("Office decision (test)"));

        var seen = await CancelledAsync(amira, x.Student);
        Assert.True(seen.Single(c => c.Id == mine.Id).CanRestore);
        Assert.False(seen.Single(c => c.Id == office.Id).CanRestore);
        Assert.Equal(HttpStatusCode.Forbidden, (await amira.PostRaw($"sessions/{office.Id}/restore", new RestoreSessionRequest())).StatusCode);
        // Another teacher, the student and another institute: never.
        Assert.False((await priya.PostRaw($"sessions/{mine.Id}/restore", new RestoreSessionRequest())).IsSuccessStatusCode);
        Assert.False((await priya.GetRaw($"sessions/{mine.Id}/plan")).IsSuccessStatusCode);
        var other = await api.LoginAsync(Accounts.OtherAdmin);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostRaw($"sessions/{mine.Id}/restore", new RestoreSessionRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetRaw($"sessions/{mine.Id}/plan")).StatusCode);
        Assert.False((await other.GetRaw($"sessions/cancelled?studentId={x.Student}")).IsSuccessStatusCode);
        var pupil = await api.LoginAsync(Accounts.Aisha);
        Assert.False((await pupil.PostRaw($"sessions/{mine.Id}/restore", new RestoreSessionRequest())).IsSuccessStatusCode);
        Assert.False((await pupil.GetRaw($"sessions/cancelled?studentId={x.Student}")).IsSuccessStatusCode);

        // The class's own page: the button is offered only where it would work.
        Assert.True((await amira.Get<RestoreInfoDto>($"sessions/{mine.Id}/restore")).CanRestore);
        Assert.False((await amira.Get<RestoreInfoDto>($"sessions/{office.Id}/restore")).CanRestore);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetRaw($"sessions/{mine.Id}/restore")).StatusCode);

        Assert.Equal(1, (await amira.Post<RestoreSessionResponse>($"sessions/{mine.Id}/restore", new RestoreSessionRequest())).Restored);
        Assert.Equal(1, (await x.Admin.Post<RestoreSessionResponse>($"sessions/{office.Id}/restore", new RestoreSessionRequest())).Restored);
        Assert.Equal(6, (await ScheduledAsync(x.Admin, x.Student)).Count);
    }
}
