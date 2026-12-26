using System.Net;
using System.Net.Http.Json;
using StudentSync.Contracts;
using StudentSync.Domain.Scheduling;

namespace StudentSync.IntegrationTests;

/// <summary>
/// Owner request 2026-12-26: a booked class can be changed where the admin sees it (Add classes, the student's page):
/// date, time, length and, for admins, the teacher; and the same change can be applied to the later classes of the weekly
/// plan on that weekday. Everything is checked first (clashes, hours): all classes change, or none.
/// </summary>
public sealed class ChangeClassTests(ApiFixture api)
{
    private sealed record Setup(Client Admin, Guid Student, TeacherDto Amira, TeacherDto Priya, Guid Subject, DateOnly Sunday, List<SessionListItemDto> Classes);

    /// <summary>A new student with 6 h and one weekly plan: Sundays and Tuesdays at 03:00 UAE time for three weeks (6 classes, one series).</summary>
    private async Task<Setup> SetupAsync(int weeksAhead)
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var student = (await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Change Class {tag} (Demo Student)",
            $"change-{tag}@horizon.example.test", $"CC-{tag}", null, null, "Asia/Riyadh"))).Id;
        await admin.Post<IdResponse>($"students/{student}/packages", new SavePackageRequest(6, 3000));
        var teachers = (await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100")).Items;
        var amira = teachers.Single(t => t.Email == Accounts.Amira);
        var priya = teachers.Single(t => t.Email == Accounts.Priya);
        var sunday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7 * weeksAhead);
        while (sunday.DayOfWeek != DayOfWeek.Sunday) sunday = sunday.AddDays(1);
        var plan = new CreateSessionRequest("Maths · Change class (demo)", SessionType.OneToOne, amira.Id, null, null, null, amira.Subjects.First().Id, null, [student],
            "Asia/Dubai", sunday, new TimeOnly(3, 0), 60, DeliveryMode.InPerson, null, null, null,
            new RecurrenceRequest(RecurrenceFrequency.Weekly, 1, WeekDays.Sunday | WeekDays.Tuesday, sunday.AddDays(20), null));
        var created = await admin.Post<CreateSessionResponse>("sessions/batch", new CreateSessionBatchRequest([plan]));
        Assert.Equal(6, created.SessionIds.Count);
        return new Setup(admin, student, amira, priya, amira.Subjects.First().Id, sunday, await ClassesAsync(admin, student));
    }

    private static async Task<List<SessionListItemDto>> ClassesAsync(Client client, Guid student) =>
        (await client.Get<List<SessionListItemDto>>($"sessions?studentId={student}&fromUtc={DateTime.UtcNow:O}&toUtc={DateTime.UtcNow.AddDays(900):O}"))
            .Where(s => s.Status == SessionStatus.Scheduled).OrderBy(s => s.StartUtc).ToList();

    private static TimeOnly UaeTime(SessionListItemDto s) => TimeOnly.FromDateTime(s.StartUtc.AddHours(4));
    private static DayOfWeek UaeDay(SessionListItemDto s) => s.StartUtc.AddHours(4).DayOfWeek;

    private static async Task<HttpResponseMessage> ChangeAsync(Client client, SessionListItemDto s, RescheduleSessionRequest request)
    {
        var detail = await client.Get<SessionDetailDto>($"sessions/{s.Id}");
        return await client.PostRaw($"sessions/{s.Id}/reschedule", request with { RowVersion = detail.RowVersion });
    }

    [Fact]
    public async Task A_new_time_can_be_given_to_the_later_classes_of_the_same_weekday()
    {
        var x = await SetupAsync(96);
        var firstSunday = x.Classes.First(c => UaeDay(c) == DayOfWeek.Sunday);

        // One class only: the other Sundays keep 03:00.
        var one = await ChangeAsync(x.Admin, firstSunday, new RescheduleSessionRequest("Asia/Dubai", x.Sunday, new TimeOnly(4, 30), 60, "One class (test)", ""));
        Assert.Equal(1, (await one.Content.ReadFromJsonAsync<RescheduleSessionResponse>(ApiFixture.Json))!.Changed);
        Assert.Equal([new TimeOnly(4, 30), new TimeOnly(3, 0), new TimeOnly(3, 0)], (await ClassesAsync(x.Admin, x.Student)).Where(c => UaeDay(c) == DayOfWeek.Sunday).Select(UaeTime));

        // This and the later Sundays: all three move to 05:15; Tuesdays are untouched; each moved class has its history.
        var all = await ChangeAsync(x.Admin, firstSunday, new RescheduleSessionRequest("Asia/Dubai", x.Sunday, new TimeOnly(5, 15), 60, "Every Sunday (test)", "", ApplyToLaterInSeries: true));
        Assert.Equal(3, (await all.Content.ReadFromJsonAsync<RescheduleSessionResponse>(ApiFixture.Json))!.Changed);
        var after = await ClassesAsync(x.Admin, x.Student);
        Assert.All(after.Where(c => UaeDay(c) == DayOfWeek.Sunday), c => Assert.Equal(new TimeOnly(5, 15), UaeTime(c)));
        Assert.All(after.Where(c => UaeDay(c) == DayOfWeek.Tuesday), c => Assert.Equal(new TimeOnly(3, 0), UaeTime(c)));
        var lastSunday = after.Last(c => UaeDay(c) == DayOfWeek.Sunday);
        Assert.Contains(await x.Admin.Get<List<ScheduleChangeDto>>($"sessions/{lastSunday.Id}/history"), h => h.ChangeType == ScheduleChangeType.Rescheduled && h.Reason == "Every Sunday (test)");

        // Moving the weekday moves the later ones by the same number of days (Sunday → Monday).
        var moved = await ChangeAsync(x.Admin, after.First(c => UaeDay(c) == DayOfWeek.Sunday),
            new RescheduleSessionRequest("Asia/Dubai", x.Sunday.AddDays(1), new TimeOnly(5, 15), 60, null, "", ApplyToLaterInSeries: true));
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal(3, (await ClassesAsync(x.Admin, x.Student)).Count(c => UaeDay(c) == DayOfWeek.Monday));
    }

    [Fact]
    public async Task Longer_classes_for_the_whole_plan_must_fit_the_hours_or_nothing_changes()
    {
        var x = await SetupAsync(104);
        var firstSunday = x.Classes.First(c => UaeDay(c) == DayOfWeek.Sunday);

        // 6 h bought, 6 h booked: three Sundays of 90 minutes need 1.5 h more.
        var longer = await ChangeAsync(x.Admin, firstSunday, new RescheduleSessionRequest("Asia/Dubai", x.Sunday, new TimeOnly(3, 0), 90, null, "", ApplyToLaterInSeries: true));
        Assert.Equal(HttpStatusCode.Conflict, longer.StatusCode);
        Assert.Contains("hours_exceeded", await longer.Content.ReadAsStringAsync());
        Assert.All(await ClassesAsync(x.Admin, x.Student), c => Assert.Equal(60, (c.EndUtc - c.StartUtc).TotalMinutes));

        // Shorter always fits, and the hours are free again afterwards.
        var shorter = await ChangeAsync(x.Admin, firstSunday, new RescheduleSessionRequest("Asia/Dubai", x.Sunday, new TimeOnly(3, 0), 30, null, "", ApplyToLaterInSeries: true));
        Assert.Equal(HttpStatusCode.OK, shorter.StatusCode);
        Assert.Equal(1.5m, (await x.Admin.Get<HoursCheckDto>($"sessions/student-hours/{x.Student}")).Free);
    }

    [Fact]
    public async Task An_admin_can_give_classes_to_another_teacher_and_a_teacher_cannot()
    {
        var x = await SetupAsync(112);
        var tuesdays = x.Classes.Where(c => UaeDay(c) == DayOfWeek.Tuesday).ToList();
        var keep = new RescheduleSessionRequest("Asia/Dubai", DateOnly.FromDateTime(tuesdays[0].StartUtc.AddHours(4)), new TimeOnly(3, 0), 60, "Amira is away (test)", "");

        // A teacher manages her own classes but cannot hand them to someone else.
        var amira = await api.LoginAsync(Accounts.Amira);
        Assert.Equal(HttpStatusCode.Forbidden, (await ChangeAsync(amira, tuesdays[0], keep with { TeacherId = x.Priya.Id })).StatusCode);
        // An unknown teacher is refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeAsync(x.Admin, tuesdays[0], keep with { TeacherId = Guid.NewGuid() })).StatusCode);

        // The admin gives every Tuesday to Priya: same times, new teacher, and the history names both.
        var given = await ChangeAsync(x.Admin, tuesdays[0], keep with { TeacherId = x.Priya.Id, ApplyToLaterInSeries = true });
        Assert.Equal(3, (await given.Content.ReadFromJsonAsync<RescheduleSessionResponse>(ApiFixture.Json))!.Changed);
        var after = await ClassesAsync(x.Admin, x.Student);
        Assert.All(after.Where(c => UaeDay(c) == DayOfWeek.Tuesday), c => Assert.Equal((x.Priya.Id, new TimeOnly(3, 0)), (c.TeacherId, UaeTime(c))));
        Assert.All(after.Where(c => UaeDay(c) == DayOfWeek.Sunday), c => Assert.Equal(x.Amira.Id, c.TeacherId));
        var history = await x.Admin.Get<List<ScheduleChangeDto>>($"sessions/{tuesdays[2].Id}/history");
        var change = Assert.Single(history, h => h.ChangeType == ScheduleChangeType.TeacherChanged);
        Assert.Contains("Amira", change.Reason);
        Assert.Contains("Priya", change.Reason);
        Assert.DoesNotContain(history, h => h.ChangeType == ScheduleChangeType.Rescheduled);

        // The class is now Priya's to manage and no longer Amira's.
        var priya = await api.LoginAsync(Accounts.Priya);
        Assert.True((await priya.Get<SessionDetailDto>($"sessions/{tuesdays[0].Id}")).CanManage);
        Assert.Equal(HttpStatusCode.NotFound, (await amira.GetRaw($"sessions/{tuesdays[1].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await amira.PostRaw($"sessions/{tuesdays[1].Id}/reschedule", keep with { LocalDate = keep.LocalDate.AddDays(7), RowVersion = "AAAAAAAAAAA=" })).StatusCode);

        // A teacher who is busy at that time cannot be given the class: Priya now teaches Tuesdays 03:00, so Sunday → Tuesday 03:30 with Priya clashes.
        var sunday = after.First(c => UaeDay(c) == DayOfWeek.Sunday);
        var busy = await ChangeAsync(x.Admin, sunday, new RescheduleSessionRequest("Asia/Dubai", keep.LocalDate, new TimeOnly(3, 30), 60, null, "", AcknowledgeConflicts: true, TeacherId: x.Priya.Id));
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Contains("teacher_conflict", await busy.Content.ReadAsStringAsync());
        Assert.Equal(x.Amira.Id, (await x.Admin.Get<SessionDetailDto>($"sessions/{sunday.Id}")).TeacherId);
    }

    [Fact]
    public async Task A_weekly_plan_with_two_teachers_keeps_each_teachers_classes_apart()
    {
        var x = await SetupAsync(80);
        var tuesdays = x.Classes.Where(c => UaeDay(c) == DayOfWeek.Tuesday).ToList();
        var keep = new RescheduleSessionRequest("Asia/Dubai", DateOnly.FromDateTime(tuesdays[0].StartUtc.AddHours(4)), new TimeOnly(3, 0), 60, null, "");
        var priya = await api.LoginAsync(Accounts.Priya);
        var amira = await api.LoginAsync(Accounts.Amira);
        async Task<int> Told(Client who, string title) => (await who.Get<PagedResult<NotificationDto>>("notifications?pageSize=100")).Items.Count(n => n.Title.Contains(title) && n.CreatedAtUtc > DateTime.UtcNow.AddMinutes(-5));
        var before = await Told(priya, "for you: Maths · Change class (demo)");

        // The first Tuesday alone goes to Priya; saving the same again changes nothing and says so.
        var one = await ChangeAsync(x.Admin, tuesdays[0], keep with { TeacherId = x.Priya.Id });
        Assert.Equal(1, (await one.Content.ReadFromJsonAsync<RescheduleSessionResponse>(ApiFixture.Json))!.Changed);
        var again = await ChangeAsync(x.Admin, tuesdays[0], keep with { TeacherId = x.Priya.Id });
        Assert.Equal(0, (await again.Content.ReadFromJsonAsync<RescheduleSessionResponse>(ApiFixture.Json))!.Changed);

        // Then "also the later Tuesdays" with Priya as the teacher: the two that were still Amira's follow.
        var rest = await ChangeAsync(x.Admin, tuesdays[0], keep with { TeacherId = x.Priya.Id, ApplyToLaterInSeries = true });
        Assert.Equal(2, (await rest.Content.ReadFromJsonAsync<RescheduleSessionResponse>(ApiFixture.Json))!.Changed);
        Assert.All((await ClassesAsync(x.Admin, x.Student)).Where(c => UaeDay(c) == DayOfWeek.Tuesday), c => Assert.Equal(x.Priya.Id, c.TeacherId));
        // Each change is told, also the second one about the same class (both to the new teacher and to the one who lost the classes).
        Assert.Equal(before + 2, await Told(priya, "for you: Maths · Change class (demo)"));
        Assert.True(await Told(amira, "given to another teacher: Maths · Change class (demo)") >= 2);

        // Amira cancels her Sunday "and all later classes of the plan": only her own classes go; Priya's Tuesdays stay.
        var sunday = x.Classes.First(c => UaeDay(c) == DayOfWeek.Sunday);
        Assert.Equal(HttpStatusCode.OK, (await amira.PostRaw($"sessions/{sunday.Id}/cancel", new CancelSessionRequest("Amira is away (test)", true))).StatusCode);
        var left = await ClassesAsync(x.Admin, x.Student);
        Assert.Equal(3, left.Count);
        Assert.All(left, c => Assert.Equal((DayOfWeek.Tuesday, x.Priya.Id), (UaeDay(c), c.TeacherId)));

        // Moving Priya's Tuesdays is checked against Priya's calendar, and when the office cancels one she is told.
        var moved = await ChangeAsync(x.Admin, left[0], keep with { LocalStartTime = new TimeOnly(4, 0), ApplyToLaterInSeries = true });
        Assert.Equal(3, (await moved.Content.ReadFromJsonAsync<RescheduleSessionResponse>(ApiFixture.Json))!.Changed);
        Assert.True(await Told(priya, "Class rescheduled: Maths · Change class (demo)") >= 1);
        Assert.Equal(HttpStatusCode.OK, (await x.Admin.PostRaw($"sessions/{left[2].Id}/cancel", new CancelSessionRequest("Holiday (test)"))).StatusCode);
        Assert.True(await Told(priya, "Class cancelled: Maths · Change class (demo)") >= 1);
    }

    [Fact]
    public async Task The_subject_can_be_changed_for_one_class_or_for_the_later_classes_too()
    {
        var x = await SetupAsync(76);
        // The plan was booked as "Maths · Change class (demo)" in Amira's first subject; Priya's first subject is another one.
        var other = x.Priya.Subjects.First(su => x.Amira.Subjects.All(a => a.Id != su.Id));
        var sundays = x.Classes.Where(c => UaeDay(c) == DayOfWeek.Sunday).ToList();
        var keep = new RescheduleSessionRequest("Asia/Dubai", x.Sunday, new TimeOnly(3, 0), 60, "Needs help there (test)", "");

        // One class: only that class has the new subject; time and teacher stay; history says what it was.
        var one = await ChangeAsync(x.Admin, sundays[0], keep with { SubjectId = other.Id });
        var changed = (await one.Content.ReadFromJsonAsync<RescheduleSessionResponse>(ApiFixture.Json))!;
        Assert.Equal(1, changed.Changed);
        Assert.Contains(changed.Warnings, w => w.Contains("is not listed as a teacher of"));
        var detail = await x.Admin.Get<SessionDetailDto>($"sessions/{sundays[0].Id}");
        Assert.Equal((other.Id, x.Amira.Id, sundays[0].StartUtc), (detail.SubjectId!.Value, detail.TeacherId, detail.StartUtc));
        Assert.Null(detail.ChapterId);
        Assert.Equal(x.Subject, (await x.Admin.Get<SessionDetailDto>($"sessions/{sundays[1].Id}")).SubjectId);
        Assert.Contains(await x.Admin.Get<List<ScheduleChangeDto>>($"sessions/{sundays[0].Id}/history"),
            h => h.ChangeType == ScheduleChangeType.SubjectChanged && h.Reason!.Contains("→") && h.Reason.Contains("Needs help there (test)"));

        // Saving the same again changes nothing.
        var again = await ChangeAsync(x.Admin, sundays[0], keep with { SubjectId = other.Id });
        Assert.Equal(0, (await again.Content.ReadFromJsonAsync<RescheduleSessionResponse>(ApiFixture.Json))!.Changed);

        // Subject and teacher together, for this and the later Sundays: all three are Priya's classes in her subject.
        var all = await ChangeAsync(x.Admin, sundays[0], keep with { SubjectId = other.Id, TeacherId = x.Priya.Id, ApplyToLaterInSeries = true });
        Assert.Equal(3, (await all.Content.ReadFromJsonAsync<RescheduleSessionResponse>(ApiFixture.Json))!.Changed);
        foreach (var c in sundays)
        {
            var d = await x.Admin.Get<SessionDetailDto>($"sessions/{c.Id}");
            Assert.Equal((other.Id, x.Priya.Id), (d.SubjectId!.Value, d.TeacherId));
        }
        // Tuesdays are untouched.
        Assert.All(x.Classes.Where(c => UaeDay(c) == DayOfWeek.Tuesday), c => Assert.Equal(x.Amira.Id, c.TeacherId));

        // A teacher may change her own class only into a subject she teaches; an unknown subject is refused.
        var amira = await api.LoginAsync(Accounts.Amira);
        var tuesday = x.Classes.First(c => UaeDay(c) == DayOfWeek.Tuesday);
        var tuesdayTime = new RescheduleSessionRequest("Asia/Dubai", x.Sunday.AddDays(2), new TimeOnly(3, 0), 60, null, "");
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeAsync(amira, tuesday, tuesdayTime with { SubjectId = other.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeAsync(x.Admin, tuesday, tuesdayTime with { SubjectId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(x.Subject, (await x.Admin.Get<SessionDetailDto>($"sessions/{tuesday.Id}")).SubjectId);
    }

    [Fact]
    public async Task A_title_that_names_the_subject_follows_the_new_subject()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var student = (await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Subject Change {tag} (Demo Student)", $"subject-{tag}@horizon.example.test", $"SC-{tag}", null, null, "Asia/Dubai"))).Id;
        await admin.Post<IdResponse>($"students/{student}/packages", new SavePackageRequest(2, 1000));
        var teachers = (await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100")).Items;
        var amira = teachers.Single(t => t.Email == Accounts.Amira);
        var from = amira.Subjects.First();
        var to = teachers.Single(t => t.Email == Accounts.Priya).Subjects.First(su => su.Id != from.Id);
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7 * 74);
        var created = await admin.Post<CreateSessionResponse>("sessions/batch", new CreateSessionBatchRequest([new CreateSessionRequest($"{from.Name} · Tag{tag}", SessionType.OneToOne,
            amira.Id, null, null, null, from.Id, null, [student], "Asia/Dubai", day, new TimeOnly(1, 5), 60, DeliveryMode.InPerson, null, null, null, null)]));
        var id = created.SessionIds.Single();
        var detail = await admin.Get<SessionDetailDto>($"sessions/{id}");

        var response = await admin.PostRaw($"sessions/{id}/reschedule", new RescheduleSessionRequest("Asia/Dubai", day, new TimeOnly(1, 5), 60, null, detail.RowVersion, SubjectId: to.Id));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        detail = await admin.Get<SessionDetailDto>($"sessions/{id}");
        Assert.Equal($"{to.Name} · Tag{tag}", detail.Title);
        Assert.Equal(to.Name, detail.SubjectName);
        // The teacher is told that the office changed the subject of her class.
        var inbox = await (await api.LoginAsync(Accounts.Amira)).Get<PagedResult<NotificationDto>>("notifications?pageSize=50");
        Assert.Contains(inbox.Items, n => n.Link == $"/sessions/{id}" && n.Title.StartsWith("Subject changed"));
    }

    [Fact]
    public async Task Classes_changed_together_cannot_land_on_each_other()
    {
        var x = await SetupAsync(88);
        var sundays = x.Classes.Where(c => UaeDay(c) == DayOfWeek.Sunday).ToList();
        var tuesdays = x.Classes.Where(c => UaeDay(c) == DayOfWeek.Tuesday).ToList();

        // The first Tuesday was moved by hand to the second Sunday, 10:00 (so that Sunday now has two classes of the plan).
        var byHand = await ChangeAsync(x.Admin, tuesdays[0], new RescheduleSessionRequest("Asia/Dubai", x.Sunday.AddDays(7), new TimeOnly(10, 0), 60, null, ""));
        Assert.Equal(HttpStatusCode.OK, byHand.StatusCode);

        // "Every later Sunday at 05:15" would put both of them at 05:15: refused, and nothing moves.
        var all = await ChangeAsync(x.Admin, sundays[0], new RescheduleSessionRequest("Asia/Dubai", x.Sunday, new TimeOnly(5, 15), 60, null, "", ApplyToLaterInSeries: true));
        Assert.False(all.IsSuccessStatusCode);
        Assert.Contains("classes_overlap", await all.Content.ReadAsStringAsync());
        Assert.Equal(new TimeOnly(3, 0), UaeTime((await ClassesAsync(x.Admin, x.Student)).First(c => c.Id == sundays[0].Id)));
    }
}
