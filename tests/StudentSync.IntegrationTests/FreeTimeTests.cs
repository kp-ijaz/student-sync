using System.Net;
using System.Net.Http.Json;
using StudentSync.Contracts;
using StudentSync.Domain.Scheduling;

namespace StudentSync.IntegrationTests;

/// <summary>
/// Owner request 2026-12-26: when a class is cancelled or moved away, the teacher's other classes of that day can be moved
/// into the free time. The server says which classes can go there (it fits before the next class, the student is free)
/// and to whom: admins for any teacher, a teacher for their own day, nobody else.
/// </summary>
public sealed class FreeTimeTests(ApiFixture api)
{
    private sealed record Day(Client Admin, TeacherDto Amira, TeacherDto Priya, DateOnly Sunday, Guid[] Students, SessionListItemDto First, SessionListItemDto Weekly, SessionListItemDto Long);

    /// <summary>
    /// Amira's Sunday (UAE time): 03:00–04:00 with one student, 04:10–05:10 with a second (weekly, three Sundays) and
    /// 05:20–06:50 with a third.
    /// </summary>
    private async Task<Day> SetupAsync(int weeksAhead)
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var teachers = (await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100")).Items;
        var amira = teachers.Single(t => t.Email == Accounts.Amira);
        var priya = teachers.Single(t => t.Email == Accounts.Priya);
        var sunday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7 * weeksAhead);
        while (sunday.DayOfWeek != DayOfWeek.Sunday) sunday = sunday.AddDays(1);
        var students = new List<Guid>();
        var classes = new List<SessionListItemDto>();
        foreach (var (time, minutes, weekly) in new[] { (new TimeOnly(3, 0), 60, false), (new TimeOnly(4, 10), 60, true), (new TimeOnly(5, 20), 90, false) })
        {
            var tag = Guid.NewGuid().ToString("N")[..8];
            var student = (await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Free Time {tag} (Demo Student)",
                $"free-{tag}@horizon.example.test", $"FT-{tag}", null, null, "Asia/Dubai"))).Id;
            await admin.Post<IdResponse>($"students/{student}/packages", new SavePackageRequest(8, 4000));
            var created = await admin.Post<CreateSessionResponse>("sessions/batch", new CreateSessionBatchRequest([Class(amira, student, sunday, time, minutes,
                weekly ? new RecurrenceRequest(RecurrenceFrequency.Weekly, 1, WeekDays.Sunday, sunday.AddDays(14), null) : null)]));
            Assert.Equal(weekly ? 3 : 1, created.SessionIds.Count);
            students.Add(student);
            classes.Add((await ClassesAsync(admin, student))[0]);
        }
        return new Day(admin, amira, priya, sunday, [.. students], classes[0], classes[1], classes[2]);
    }

    private static CreateSessionRequest Class(TeacherDto teacher, Guid student, DateOnly date, TimeOnly time, int minutes, RecurrenceRequest? weekly = null) =>
        new($"{teacher.Subjects.First().Name} · Free time (demo)", SessionType.OneToOne, teacher.Id, null, null, null, teacher.Subjects.First().Id, null, [student],
            "Asia/Dubai", date, time, minutes, DeliveryMode.InPerson, null, null, null, weekly);

    private static async Task<List<SessionListItemDto>> ClassesAsync(Client client, Guid student) =>
        (await client.Get<List<SessionListItemDto>>($"sessions?studentId={student}&fromUtc={DateTime.UtcNow.AddDays(200):O}&toUtc={DateTime.UtcNow.AddDays(1000):O}"))
            .Where(s => s.Status == SessionStatus.Scheduled).OrderBy(s => s.StartUtc).ToList();

    private static string Url(Guid teacher, DateTime startUtc, DateTime endUtc, string zone = "Asia/Dubai") =>
        $"sessions/free-time?teacherId={teacher}&startUtc={startUtc:O}&endUtc={endUtc:O}&timeZoneId={Uri.EscapeDataString(zone)}";

    private static TimeOnly UaeTime(SessionListItemDto s) => TimeOnly.FromDateTime(s.StartUtc.AddHours(4));

    [Fact]
    public async Task A_freed_time_is_offered_to_the_teachers_other_classes_of_that_day()
    {
        var x = await SetupAsync(116);
        var slot = Url(x.Amira.Id, x.First.StartUtc, x.First.EndUtc);

        // While the class is still there, the time is not free.
        Assert.False((await x.Admin.Get<FreeTimeDto>(slot)).IsFree);

        await x.Admin.Post<object>($"sessions/{x.First.Id}/cancel", new CancelSessionRequest("Not attending (test)", false, CancellationKind.StudentAbsent));
        var free = await x.Admin.Get<FreeTimeDto>(slot);
        Assert.True(free.IsFree);
        // Later classes of that day, in order. The 1 h class fits; the 1½ h one would run into the 04:10 class.
        Assert.Equal([x.Weekly.Id, x.Long.Id], free.Classes.Select(c => c.SessionId));
        var weekly = free.Classes[0];
        Assert.True(weekly.Fits);
        Assert.False(weekly.StudentBusy);
        Assert.Equal(2, weekly.LaterInPlan);
        Assert.Contains("Free Time", weekly.Students);
        Assert.False(free.Classes[1].Fits);
        Assert.Equal(0, free.Classes[1].LaterInPlan);

        // The teacher sees the same for her own day; another teacher, a student and a visitor do not.
        var amira = await api.LoginAsync(Accounts.Amira);
        Assert.Equal([x.Weekly.Id, x.Long.Id], (await amira.Get<FreeTimeDto>(slot)).Classes.Select(c => c.SessionId));
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.LoginAsync(Accounts.Priya)).GetRaw(slot)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.LoginAsync(Accounts.Aisha)).GetRaw(slot)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await api.LoginAsync(Accounts.OtherAdmin)).GetRaw(slot)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await x.Admin.GetRaw(Url(Guid.NewGuid(), x.First.StartUtc, x.First.EndUtc))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await x.Admin.GetRaw(Url(x.Amira.Id, x.First.StartUtc, x.First.EndUtc, "Nowhere/Land"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await x.Admin.GetRaw(Url(x.Amira.Id, x.First.EndUtc, x.First.StartUtc))).StatusCode);

        // A time that has passed cannot be moved into; another teacher cannot move her class.
        Assert.Equal(HttpStatusCode.BadRequest, (await amira.PostRaw($"sessions/{weekly.SessionId}/move-to", new MoveSessionRequest(DateTime.UtcNow.AddHours(-1), weekly.RowVersion))).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await (await api.LoginAsync(Accounts.Priya)).PostRaw($"sessions/{weekly.SessionId}/move-to", new MoveSessionRequest(x.First.StartUtc, weekly.RowVersion))).StatusCode);

        // The teacher moves her weekly class there with the row version she was given: this Sunday only.
        var moved = await amira.PostRaw($"sessions/{weekly.SessionId}/move-to", new MoveSessionRequest(x.First.StartUtc, weekly.RowVersion));
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var after = await ClassesAsync(x.Admin, x.Students[1]);
        Assert.Equal([new TimeOnly(3, 0), new TimeOnly(4, 10), new TimeOnly(4, 10)], after.Select(UaeTime));
        Assert.Equal(60, (after[0].EndUtc - after[0].StartUtc).TotalMinutes);
        // History says why, and the student is told the new time in the class's own time zone.
        Assert.Contains(await x.Admin.Get<List<ScheduleChangeDto>>($"sessions/{weekly.SessionId}/history"), h => h.ChangeType == ScheduleChangeType.Rescheduled && h.Reason == "Moved into a time that became free");

        // The time is taken again; the time that class left is free, and now the 1½ h class fits there.
        Assert.False((await x.Admin.Get<FreeTimeDto>(slot)).IsFree);
        var next = await x.Admin.Get<FreeTimeDto>(Url(x.Amira.Id, x.Weekly.StartUtc, x.Weekly.EndUtc));
        var longClass = next.Classes.Single(c => c.SessionId == x.Long.Id);
        Assert.True(longClass.Fits);
        // The class moved earlier is offered last (it would be going back).
        Assert.Equal(x.Weekly.Id, next.Classes[^1].SessionId);

        // A time that has passed is never offered.
        Assert.False((await x.Admin.Get<FreeTimeDto>(Url(x.Amira.Id, DateTime.UtcNow.AddHours(-2), DateTime.UtcNow.AddHours(-1)))).IsFree);
    }

    [Fact]
    public async Task A_weekly_class_can_take_the_free_time_for_the_later_weeks_too_when_they_are_free()
    {
        var x = await SetupAsync(120);
        // A fourth student has 03:00 every Sunday for three weeks with the same teacher; the first Sunday is cancelled alone.
        var tag = Guid.NewGuid().ToString("N")[..8];
        var other = (await x.Admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Free Time {tag} (Demo Student)", $"free-{tag}@horizon.example.test", $"FT-{tag}", null, null, "Asia/Dubai"))).Id;
        await x.Admin.Post<IdResponse>($"students/{other}/packages", new SavePackageRequest(8, 4000));
        await x.Admin.Post<object>($"sessions/{x.First.Id}/cancel", new CancelSessionRequest("Left (test)"));
        await x.Admin.Post<CreateSessionResponse>("sessions/batch", new CreateSessionBatchRequest([Class(x.Amira, other, x.Sunday, new TimeOnly(3, 0), 60,
            new RecurrenceRequest(RecurrenceFrequency.Weekly, 1, WeekDays.Sunday, x.Sunday.AddDays(14), null))]));
        var theirs = await ClassesAsync(x.Admin, other);
        await x.Admin.Post<object>($"sessions/{theirs[0].Id}/cancel", new CancelSessionRequest("Away this week (test)"));

        var weekly = (await x.Admin.Get<FreeTimeDto>(Url(x.Amira.Id, theirs[0].StartUtc, theirs[0].EndUtc))).Classes.Single(c => c.SessionId == x.Weekly.Id);
        var request = new MoveSessionRequest(theirs[0].StartUtc, weekly.RowVersion, LaterInPlan: true);

        // 03:00 is still the other student's in the later weeks: nothing moves.
        var refused = await x.Admin.PostRaw($"sessions/{weekly.SessionId}/move-to", request);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("teacher_conflict", await refused.Content.ReadAsStringAsync());
        Assert.All(await ClassesAsync(x.Admin, x.Students[1]), c => Assert.Equal(new TimeOnly(4, 10), UaeTime(c)));

        // That student stops coming (the whole plan is cancelled): now the weekly class takes 03:00 on all three Sundays.
        await x.Admin.Post<object>($"sessions/{theirs[1].Id}/cancel", new CancelSessionRequest("Stopped (test)", true));
        var all = await x.Admin.PostRaw($"sessions/{weekly.SessionId}/move-to", request);
        Assert.Equal(3, (await all.Content.ReadFromJsonAsync<RescheduleSessionResponse>(ApiFixture.Json))!.Changed);
        Assert.All(await ClassesAsync(x.Admin, x.Students[1]), c => Assert.Equal(new TimeOnly(3, 0), UaeTime(c)));
    }

    [Fact]
    public async Task Later_weeks_follow_only_for_the_same_teacher()
    {
        var x = await SetupAsync(128);
        // The last Sunday of the weekly plan was given to another teacher.
        var plan = await ClassesAsync(x.Admin, x.Students[1]);
        var last = await x.Admin.Get<SessionDetailDto>($"sessions/{plan[2].Id}");
        var given = await x.Admin.PostRaw($"sessions/{last.Id}/reschedule", new RescheduleSessionRequest("Asia/Dubai", x.Sunday.AddDays(14), new TimeOnly(4, 10), 60, "Cover (test)", last.RowVersion, TeacherId: x.Priya.Id));
        Assert.Equal(HttpStatusCode.OK, given.StatusCode);
        await x.Admin.Post<object>($"sessions/{x.First.Id}/cancel", new CancelSessionRequest("Not attending (test)"));

        // What is offered counts only the classes that would really move: one later Sunday, not two.
        var weekly = (await x.Admin.Get<FreeTimeDto>(Url(x.Amira.Id, x.First.StartUtc, x.First.EndUtc))).Classes.Single(c => c.SessionId == x.Weekly.Id);
        Assert.Equal(1, weekly.LaterInPlan);
        var moved = await x.Admin.PostRaw($"sessions/{weekly.SessionId}/move-to", new MoveSessionRequest(x.First.StartUtc, weekly.RowVersion, LaterInPlan: true));
        Assert.Equal(2, (await moved.Content.ReadFromJsonAsync<RescheduleSessionResponse>(ApiFixture.Json))!.Changed);
        // The other teacher's class stays where it is, on her calendar.
        Assert.Equal([new TimeOnly(3, 0), new TimeOnly(3, 0), new TimeOnly(4, 10)], (await ClassesAsync(x.Admin, x.Students[1])).Select(UaeTime));
    }

    [Fact]
    public async Task A_class_keeps_its_own_time_zone_whoever_moves_it_and_the_teacher_on_leave_is_not_free()
    {
        var x = await SetupAsync(44); // leave can only be asked for within a year
        // An admin working from another zone changes the 04:10 class by typing her own time (08:40 India is 07:10 UAE).
        var detail = await x.Admin.Get<SessionDetailDto>($"sessions/{x.Weekly.Id}");
        Assert.Equal("Asia/Dubai", detail.TimeZoneId);
        var changed = await x.Admin.PostRaw($"sessions/{x.Weekly.Id}/reschedule", new RescheduleSessionRequest("Asia/Kolkata", x.Sunday, new TimeOnly(8, 40), 60, "Own time (test)", detail.RowVersion));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        detail = await x.Admin.Get<SessionDetailDto>($"sessions/{x.Weekly.Id}");
        Assert.Equal("Asia/Dubai", detail.TimeZoneId);
        Assert.Equal(new TimeOnly(7, 10), TimeOnly.FromDateTime(detail.StartUtc.AddHours(4)));

        // The day is the asker's: asked from India the same Sunday's classes are offered (03:00 UAE is 04:30 there).
        await x.Admin.Post<object>($"sessions/{x.First.Id}/cancel", new CancelSessionRequest("Not attending (test)"));
        var slot = Url(x.Amira.Id, x.First.StartUtc, x.First.EndUtc, "Asia/Kolkata");
        Assert.Contains((await x.Admin.Get<FreeTimeDto>(slot)).Classes, c => c.SessionId == x.Weekly.Id);
        var moved = await x.Admin.PostRaw($"sessions/{x.Weekly.Id}/move-to", new MoveSessionRequest(x.First.StartUtc, detail.RowVersion));
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal("Asia/Dubai", (await x.Admin.Get<SessionDetailDto>($"sessions/{x.Weekly.Id}")).TimeZoneId);

        // The teacher's approved leave that day: the time the next cancelled class leaves is not offered.
        var amira = await api.LoginAsync(Accounts.Amira);
        await x.Admin.Post<object>($"sessions/{x.Long.Id}/cancel", new CancelSessionRequest("Not attending (test)"));
        var gap = Url(x.Amira.Id, x.Long.StartUtc, x.Long.EndUtc);
        Assert.True((await x.Admin.Get<FreeTimeDto>(gap)).IsFree);
        var leave = (await amira.Post<IdResponse>("me/leave", new SaveLeaveRequest(null, x.Sunday, x.Sunday, false, Domain.Hr.LeaveKind.Casual, "Free time test (demo)"))).Id;
        Assert.True((await x.Admin.Get<FreeTimeDto>(gap)).IsFree); // only asked for, not yet approved
        await x.Admin.Post($"hr/leave/{leave}/decide", new DecideLeaveRequest(true, null));
        Assert.False((await x.Admin.Get<FreeTimeDto>(gap)).IsFree);
    }

    [Fact]
    public async Task A_student_who_is_busy_at_the_free_time_is_said_so_before_the_move()
    {
        var x = await SetupAsync(124);
        // The student of the 04:10 class also has 03:00–04:00 with another teacher that Sunday.
        await x.Admin.Post<CreateSessionResponse>("sessions/batch", new CreateSessionBatchRequest([Class(x.Priya, x.Students[1], x.Sunday, new TimeOnly(3, 0), 60)]));
        await x.Admin.Post<object>($"sessions/{x.First.Id}/cancel", new CancelSessionRequest("Not attending (test)"));

        var weekly = (await x.Admin.Get<FreeTimeDto>(Url(x.Amira.Id, x.First.StartUtc, x.First.EndUtc))).Classes.Single(c => c.SessionId == x.Weekly.Id);
        Assert.True(weekly.Fits);
        Assert.True(weekly.StudentBusy);

        // The move is refused until it is confirmed, exactly like any other reschedule.
        var request = new MoveSessionRequest(x.First.StartUtc, weekly.RowVersion);
        var refused = await x.Admin.PostRaw($"sessions/{weekly.SessionId}/move-to", request);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("student_conflict", await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await x.Admin.PostRaw($"sessions/{weekly.SessionId}/move-to", request with { AcknowledgeConflicts = true })).StatusCode);
    }
}
