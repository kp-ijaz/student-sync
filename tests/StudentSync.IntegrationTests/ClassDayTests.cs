using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Contracts;
using StudentSync.Domain.Communication;
using StudentSync.Domain.Doubts;
using StudentSync.Domain.Scheduling;
using StudentSync.Infrastructure.Persistence;

namespace StudentSync.IntegrationTests;

/// <summary>
/// The class day as each person sees it (owner request 2026-12-29): times follow the device a person is using, a
/// notification words a class time in the reader's own zone, every class of a teacher can be joined at the teacher's
/// class link, and a doubt always has someone who is told about it and a clear "whose turn".
/// </summary>
public sealed class ClassDayTests(ApiFixture api)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];

    private async Task<T> Db<T>(Func<AppDbContext, Task<T>> read)
    {
        using var scope = api.Factory.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static async Task<TeacherDto> TeacherAsync(Client admin, Guid id) =>
        (await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100&search=Room")).Items.Single(t => t.Id == id);

    private static DateOnly NextMonday(int weeksAhead)
    {
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7 * weeksAhead);
        while (day.DayOfWeek != DayOfWeek.Monday) day = day.AddDays(1);
        return day;
    }

    /// <summary>A new student in the given zone with hours to book, and one class with the teacher at 15:00 UAE time.</summary>
    private static async Task<(Guid Student, Guid Session)> BookAsync(Client admin, TeacherDto teacher, string studentZone, string tag, int weeksAhead, string? meetingUrl = null)
    {
        var student = (await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Class Day {tag} (Demo Student)",
            $"classday-{tag}@horizon.example.test", $"CD-{tag}", null, null, studentZone))).Id;
        await admin.Post<IdResponse>($"students/{student}/packages", new SavePackageRequest(4, 2000));
        var one = new CreateSessionRequest($"Class day {tag} (demo)", SessionType.OneToOne, teacher.Id, null, null, null, teacher.Subjects.First().Id, null, [student],
            "Asia/Dubai", NextMonday(weeksAhead), new TimeOnly(15, 0), 60, DeliveryMode.InPerson, meetingUrl, null, null, null);
        return (student, (await admin.Post<CreateSessionResponse>("sessions/batch", new CreateSessionBatchRequest([one]))).SessionIds.Single());
    }

    [Fact]
    public async Task The_account_takes_the_time_zone_of_the_device_in_use()
    {
        var hiro = await api.LoginAsync(Accounts.Hiro);
        var before = (await hiro.Get<CurrentUserDto>("me")).TimeZoneId;
        try
        {
            var moved = await hiro.Put<CurrentUserDto>("me/time-zone", new DeviceTimeZoneRequest("Asia/Riyadh"));
            Assert.Equal("Asia/Riyadh", moved.TimeZoneId);
            Assert.Equal("Asia/Riyadh", (await hiro.Get<CurrentUserDto>("me")).TimeZoneId);

            // Only real time zones: anything else is refused and changes nothing.
            foreach (var bad in new[] { "Mars/Phobos", "", "Arabian Standard Time", new string('x', 80) })
                Assert.Equal(HttpStatusCode.BadRequest, (await hiro.PutRaw("me/time-zone", new DeviceTimeZoneRequest(bad))).StatusCode);
            Assert.Equal("Asia/Riyadh", (await hiro.Get<CurrentUserDto>("me")).TimeZoneId);
        }
        finally { await hiro.Put<CurrentUserDto>("me/time-zone", new DeviceTimeZoneRequest(before)); }
    }

    [Fact]
    public async Task A_class_time_in_a_notification_is_in_the_readers_own_zone()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Tag();
        // A teacher of her own (in Riyadh), so this booking never clashes with another test's classes.
        var subject = (await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100")).Items.Single(t => t.Email == Accounts.Amira).Subjects.First().Id;
        var made = await admin.Post<CreatedPersonResponse>("teachers", new CreateTeacherRequest($"Room Zone {tag} (Demo Teacher)", $"zone-{tag}@horizon.example.test", null, null, null, "Asia/Riyadh", [subject]));
        var amira = await TeacherAsync(admin, made.Id);
        // Booked by the admin at 3:00 PM UAE time for a student in Kerala: the student reads 4:30 PM.
        var (student, session) = await BookAsync(admin, amira, "Asia/Kolkata", tag, 30);

        var theirs = await Db(db => db.Notifications.Where(n => n.UserId == student && n.Type == NotificationType.SessionScheduled).Select(n => n.Body).ToListAsync());
        var body = Assert.Single(theirs);
        Assert.Contains("4:30 PM India time", body); // and it says whose time it is
        Assert.DoesNotContain("Asia/", body);
        Assert.DoesNotContain("15:00", body);

        // The teacher reads the same class in her own zone.
        var hers = await Db(db => db.Notifications.Where(n => n.UserId == amira.Id && n.Link == $"/sessions/{session}").Select(n => n.Body).ToListAsync());
        var start = (await admin.Get<SessionDetailDto>($"sessions/{session}")).StartUtc;
        var expected = ZonedTime.ToLocal(start, amira.TimeZoneId).ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("2:00 PM", expected);
        Assert.All(hers, b => { Assert.Contains(expected, b); Assert.DoesNotContain("Asia/", b); });
        Assert.NotEmpty(hers);
    }

    [Fact]
    public async Task Every_class_is_joined_at_the_teachers_class_link_unless_it_has_its_own()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Tag();
        var subject = (await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100")).Items.Single(t => t.Email == Accounts.Amira).Subjects.First().Id;
        var room = $"https://meet.example.test/room-{tag}";
        var created = await admin.Post<CreatedPersonResponse>("teachers", new CreateTeacherRequest($"Room {tag} (Demo Teacher)", $"room-{tag}@horizon.example.test", null, null, null, "Asia/Dubai", [subject]));
        var teacher = await TeacherAsync(admin, created.Id);
        Assert.Null(teacher.MeetingUrl);

        // Booked without any link, as the front desk does: nothing to join yet.
        var (_, session) = await BookAsync(admin, teacher, "Asia/Kolkata", tag, 31);
        Assert.Null((await admin.Get<SessionDetailDto>($"sessions/{session}")).JoinUrl);
        Assert.False((await admin.Get<List<SessionListItemDto>>($"sessions?teacherId={teacher.Id}&fromUtc={DateTime.UtcNow:O}&toUtc={DateTime.UtcNow.AddDays(900):O}")).Single(s => s.Id == session).HasMeetingLink);

        // The teacher's own class link makes that class (and every other one) joinable; nothing is copied onto the class.
        await admin.Put($"teachers/{teacher.Id}", new UpdateTeacherRequest(teacher.FullName, null, null, null, teacher.Status, "Asia/Dubai", MeetingUrl: room));
        Assert.Equal(room, (await TeacherAsync(admin, teacher.Id)).MeetingUrl);
        var detail = await admin.Get<SessionDetailDto>($"sessions/{session}");
        Assert.Equal(room, detail.JoinUrl);
        Assert.Null(detail.MeetingUrl);
        Assert.True((await admin.Get<List<SessionListItemDto>>($"sessions?teacherId={teacher.Id}&fromUtc={DateTime.UtcNow:O}&toUtc={DateTime.UtcNow.AddDays(900):O}")).Single(s => s.Id == session).HasMeetingLink);

        // The teacher's link is their permanent room: a class that is over no longer hands it out, in the class or the calendar file.
        var (_, old) = await BookAsync(admin, teacher, "Asia/Kolkata", Tag(), -3);
        Assert.Null((await admin.Get<SessionDetailDto>($"sessions/{old}")).JoinUrl);
        var calendar = await (await admin.GetRaw("calendar.ics")).Content.ReadAsStringAsync();
        var past = Assert.Single(calendar.Split("END:VEVENT"), e => e.Contains($"UID:{old}@"));
        Assert.DoesNotContain(room, past);

        // A class with its own link keeps it.
        var own = $"https://meet.example.test/own-{tag}";
        var (_, special) = await BookAsync(admin, teacher, "Asia/Kolkata", Tag(), 32, own);
        Assert.Equal(own, (await admin.Get<SessionDetailDto>($"sessions/{special}")).JoinUrl);

        // Not a link: refused. An empty link removes it, and the class is back to "no link yet".
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutRaw($"teachers/{teacher.Id}", new UpdateTeacherRequest(teacher.FullName, null, null, null, teacher.Status, "Asia/Dubai", MeetingUrl: "javascript:alert(1)"))).StatusCode);
        await admin.Put($"teachers/{teacher.Id}", new UpdateTeacherRequest(teacher.FullName, null, null, null, teacher.Status, "Asia/Dubai", MeetingUrl: ""));
        Assert.Null((await admin.Get<SessionDetailDto>($"sessions/{session}")).JoinUrl);
    }

    [Fact]
    public async Task A_teacher_sets_their_own_class_link_and_a_student_cannot()
    {
        var priya = await api.LoginAsync(Accounts.Priya);
        var fatima = await api.LoginAsync(Accounts.Fatima);
        var before = (await priya.Get<ClassLinkDto>("teachers/me/class-link")).MeetingUrl;
        var room = $"https://meet.example.test/priya-{Tag()}";
        try
        {
            Assert.Equal(room, (await priya.Put<ClassLinkDto>("teachers/me/class-link", new ClassLinkDto(room))).MeetingUrl);
            Assert.Equal(room, (await priya.Get<ClassLinkDto>("teachers/me/class-link")).MeetingUrl);

            // Her student joins their one-to-one classes there (classes without a link of their own).
            var classes = await fatima.Get<List<SessionListItemDto>>($"sessions?fromUtc={DateTime.UtcNow:O}&toUtc={DateTime.UtcNow.AddDays(400):O}");
            var withPriya = classes.Where(s => s.TeacherId == priya.UserId && s.Status == SessionStatus.Scheduled).ToList();
            Assert.NotEmpty(withPriya); // the demo data books Fatima weekly with Priya; without it the next line proves nothing
            Assert.All(withPriya, s => Assert.True(s.HasMeetingLink));

            Assert.Equal(HttpStatusCode.Forbidden, (await fatima.GetRaw("teachers/me/class-link")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await fatima.PutRaw("teachers/me/class-link", new ClassLinkDto("https://evil.example.test/"))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await priya.PutRaw("teachers/me/class-link", new ClassLinkDto("not a link"))).StatusCode);
            Assert.Equal(room, (await priya.Get<ClassLinkDto>("teachers/me/class-link")).MeetingUrl);
        }
        finally { await priya.Put<ClassLinkDto>("teachers/me/class-link", new ClassLinkDto(before)); }
    }

    [Fact]
    public async Task A_doubt_says_whose_turn_it_is_and_both_sides_are_told()
    {
        var fatima = await api.LoginAsync(Accounts.Fatima);
        var priya = await api.LoginAsync(Accounts.Priya);
        var tag = Tag();
        var chemistry = (await fatima.Get<List<SubjectDto>>("academics/subjects")).First(s => s.Name == "Chemistry");
        var id = (await fatima.Post<IdResponse>("doubts", new CreateDoubtRequest($"Turn {tag} (test)", "Why is water polar?", chemistry.Id, null, null, null, null, true, null))).Id;

        async Task<DoubtListItemDto> Row(Client who) => (await who.Get<PagedResult<DoubtListItemDto>>($"doubts?search=Turn%20{tag}")).Items.Single();
        Task<List<string>> Told(Guid user) => Db(db => db.Notifications.Where(n => n.UserId == user && n.Link == $"/doubts/{id}").OrderBy(n => n.CreatedAtUtc).Select(n => n.Title).ToListAsync());

        // Asked: the teacher's turn, and she was told.
        Assert.Equal(DoubtTurn.Teacher, DoubtTurns.Of(await Row(fatima)));
        Assert.Contains("New doubt to answer", await Told(priya.UserId));
        Assert.True((await priya.Get<DoubtSummaryDto>("doubts/summary?assignedToMe=true")).WaitingForTeacher >= 1);
        Assert.True((await fatima.Get<DoubtSummaryDto>("doubts/summary")).WaitingForTeacher >= 1);

        // A reply that is not yet the answer: still being discussed, now the student's turn to read.
        await priya.Post($"doubts/{id}/replies", new ReplyDoubtRequest("Which part is unclear?", null, false));
        var row = await Row(fatima);
        Assert.Equal(DoubtStatus.InProgress, row.Status);
        Assert.True(row.LastReplyByTeacher);
        Assert.Equal(DoubtTurn.Student, DoubtTurns.Of(row));
        Assert.Contains("Your teacher replied", await Told(fatima.UserId));

        // The student writes back: the teacher's turn again.
        await fatima.Post($"doubts/{id}/replies", new ReplyDoubtRequest("The charges.", null, false));
        row = await Row(priya);
        Assert.False(row.LastReplyByTeacher);
        Assert.Equal(DoubtTurn.Teacher, DoubtTurns.Of(row));
        Assert.Contains("Follow-up on a doubt", await Told(priya.UserId));

        // Answered: the student's turn; her count of answers to read includes it.
        await priya.Post($"doubts/{id}/replies", new ReplyDoubtRequest("Oxygen pulls the shared electrons closer.", null, true));
        Assert.Equal(DoubtTurn.Student, DoubtTurns.Of(await Row(fatima)));
        Assert.True((await fatima.Get<DoubtSummaryDto>("doubts/summary")).WaitingForStudent >= 1);

        // Solved: nobody's turn, and the teacher is told.
        var solvedBefore = (await fatima.Get<DoubtSummaryDto>("doubts/summary")).Solved;
        await fatima.Post($"doubts/{id}/confirm", new ConfirmDoubtRequest(true, null));
        Assert.Equal(DoubtTurn.Done, DoubtTurns.Of(await Row(fatima)));
        Assert.Contains("Doubt solved", await Told(priya.UserId));
        Assert.True((await fatima.Get<DoubtSummaryDto>("doubts/summary")).Solved > solvedBefore);
    }

    [Fact]
    public async Task A_doubt_with_no_teacher_is_not_lost()
    {
        // Hiro names no subject and asks outside a class, so the doubt has no teacher when it is asked.
        var hiro = await api.LoginAsync(Accounts.Hiro);
        var admin = await api.LoginAsync(Accounts.Admin);
        var id = (await hiro.Post<IdResponse>("doubts", new CreateDoubtRequest($"Nobody {Tag()} (test)", "Who can help me?", null, null, null, null, null, true, null))).Id;
        try
        {
            Assert.Null((await hiro.Get<DoubtDetailDto>($"doubts/{id}")).AssignedTeacherId);
            // Someone is always told: the teachers who teach him if he has any, otherwise the administrators. Never nobody, never himself.
            var told = await Db(db => db.Notifications.IgnoreQueryFilters().Where(n => n.DedupeKey == $"doubt-new:{id}").Select(n => n.UserId).ToListAsync());
            Assert.NotEmpty(told);
            Assert.DoesNotContain(hiro.UserId, told);
            var staff = (await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100")).Items.Select(t => t.Id).Append(admin.UserId).ToList();
            Assert.All(told, userId => Assert.Contains(userId, staff));
        }
        finally { Assert.True((await admin.DeleteRaw($"doubts/{id}")).IsSuccessStatusCode); }
    }

    [Fact]
    public async Task A_doubt_with_no_teacher_goes_to_the_students_teachers_and_the_one_who_takes_it_keeps_it()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Tag();
        // A new student taught by two new teachers (one class each), all with their own sign-in.
        var subject = (await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100")).Items.Single(t => t.Email == Accounts.Amira).Subjects.First().Id;
        async Task<(Guid Id, Client Client)> NewTeacher(string name)
        {
            var made = await admin.Post<CreatedPersonResponse>("teachers", new CreateTeacherRequest($"Room {name} {tag} (Demo Teacher)", $"room-{name}-{tag}@horizon.example.test", null, null, null, "Asia/Dubai", [subject]));
            return (made.Id, await FirstSignInAsync($"room-{name}-{tag}@horizon.example.test", made.TemporaryPassword));
        }
        var (first, firstClient) = await NewTeacher("a");
        var (second, secondClient) = await NewTeacher("b");
        var madeStudent = await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Class Day {tag} (Demo Student)", $"classday-{tag}@horizon.example.test", $"CD-{tag}", null, null, "Asia/Kolkata"));
        await admin.Post<IdResponse>($"students/{madeStudent.Id}/packages", new SavePackageRequest(4, 2000));
        var student = await FirstSignInAsync($"classday-{tag}@horizon.example.test", madeStudent.TemporaryPassword);
        var hour = 9;
        foreach (var teacher in new[] { first, second })
            await admin.Post<CreateSessionResponse>("sessions/batch", new CreateSessionBatchRequest([new CreateSessionRequest($"Two teachers {tag} (demo)", SessionType.OneToOne, teacher, null, null, null, subject, null,
                [madeStudent.Id], "Asia/Dubai", NextMonday(40), new TimeOnly(hour++, 0), 60, DeliveryMode.Online, null, null, null, null)]));

        // Asked without a subject: no teacher yet, and both teachers are told (the admins are not needed).
        var id = (await student.Post<IdResponse>("doubts", new CreateDoubtRequest($"Whose {tag} (test)", "Either of you?", null, null, null, null, null, true, null))).Id;
        async Task<List<Guid>> Holders() => await Db(db => db.Notifications.IgnoreQueryFilters().Where(n => n.Link == $"/doubts/{id}").Select(n => n.UserId).ToListAsync());
        Assert.Equal(new[] { first, second }.Order(), (await Holders()).Order());

        // Each sees it as theirs to answer: on Doubt Centre's count and on their home, which agree.
        foreach (var teacher in new[] { firstClient, secondClient })
        {
            Assert.Equal(1, (await teacher.Get<DoubtSummaryDto>("doubts/summary")).WaitingForTeacher);
            var home = await teacher.Get<TeacherDashboardDto>("dashboard/teacher");
            Assert.Single(home.UnresolvedDoubts, d => d.Id == id);
            Assert.Equal("1", home.Stats.Single(x => x.Key == "doubts").Value);
        }

        // The first teacher answers and so takes it. The other can no longer open it, and is not left with a notification that leads nowhere.
        await firstClient.Post($"doubts/{id}/replies", new ReplyDoubtRequest("Mine. Which part?", null, false));
        Assert.Equal(HttpStatusCode.NotFound, (await secondClient.GetRaw($"doubts/{id}")).StatusCode);
        var holders = await Holders();
        Assert.DoesNotContain(second, holders);
        Assert.Contains(madeStudent.Id, holders); // the student's "Your teacher replied"

        // Asked back: it is the student's turn, so it has left both teachers' to-do.
        Assert.Equal(0, (await firstClient.Get<DoubtSummaryDto>("doubts/summary")).WaitingForTeacher);
        Assert.Equal("0", (await firstClient.Get<TeacherDashboardDto>("dashboard/teacher")).Stats.Single(x => x.Key == "doubts").Value);
        Assert.Equal("0", (await secondClient.Get<TeacherDashboardDto>("dashboard/teacher")).Stats.Single(x => x.Key == "doubts").Value);

        // The student writes again: the teacher's turn again, and only the teacher who has it hears.
        await student.Post($"doubts/{id}/replies", new ReplyDoubtRequest("The second part.", null, false));
        Assert.Equal("1", (await firstClient.Get<TeacherDashboardDto>("dashboard/teacher")).Stats.Single(x => x.Key == "doubts").Value);
        Assert.DoesNotContain(second, await Holders());
    }

    [Fact]
    public async Task A_teachers_today_is_the_day_of_the_device_asking()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var (teacher, session) = await StartingSoonAsync(admin, Tag(), null, DeliveryMode.Online, startsInMinutes: 12 * 60);
        var client = await FirstSignInAsync(teacher.Email, _passwords[teacher.Id]);

        // Twelve hours from now is still "today" on one side of the world and "tomorrow" on the other.
        foreach (var zone in new[] { "Etc/GMT", "Etc/GMT-12" })
        {
            var offset = zone == "Etc/GMT" ? 0 : 12;
            var today = DateTime.UtcNow.AddHours(offset).Date == DateTime.UtcNow.AddHours(offset + 12).Date;
            var home = await client.Get<TeacherDashboardDto>($"dashboard/teacher?timeZoneId={Uri.EscapeDataString(zone)}");
            Assert.Equal(today, home.TodaySessions.Any(s => s.Id == session));
        }
        // Not a time zone: the account's own zone is used, never an error.
        Assert.True((await client.GetRaw("dashboard/teacher?timeZoneId=Mars%2FPhobos")).IsSuccessStatusCode);
    }

    /// <summary>Signs in someone the admin just created: the one-time password must be changed before anything else works.</summary>
    private async Task<Client> FirstSignInAsync(string email, string temporaryPassword)
    {
        const string chosen = "ChosenByTheTest123";
        await (await api.LoginAsync(email, temporaryPassword)).Post("me/password", new ChangePasswordRequest(temporaryPassword, chosen));
        return await api.LoginAsync(email, chosen);
    }

    private readonly Dictionary<Guid, string> _passwords = [];

    /// <summary>A new teacher (with or without a class link) and a new student with a class starting in a few minutes.</summary>
    private async Task<(TeacherDto Teacher, Guid Session)> StartingSoonAsync(Client admin, string tag, string? teacherLink, DeliveryMode mode, int startsInMinutes = 8)
    {
        var subject = (await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100")).Items.Single(t => t.Email == Accounts.Amira).Subjects.First().Id;
        var created = await admin.Post<CreatedPersonResponse>("teachers", new CreateTeacherRequest($"Room {tag} (Demo Teacher)", $"room-{tag}@horizon.example.test", null, null, null, "Asia/Dubai", [subject]));
        var teacher = await TeacherAsync(admin, created.Id);
        _passwords[teacher.Id] = created.TemporaryPassword;
        if (teacherLink is not null) await admin.Put($"teachers/{teacher.Id}", new UpdateTeacherRequest(teacher.FullName, null, null, null, teacher.Status, "Asia/Dubai", MeetingUrl: teacherLink));
        var student = (await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Class Day {tag} (Demo Student)",
            $"classday-{tag}@horizon.example.test", $"CD-{tag}", null, null, "Asia/Kolkata"))).Id;
        await admin.Post<IdResponse>($"students/{student}/packages", new SavePackageRequest(4, 2000));
        var start = DateTime.UtcNow.AddMinutes(startsInMinutes).AddHours(4); // the wall clock in the UAE
        var one = new CreateSessionRequest($"Starting {tag} (demo)", SessionType.OneToOne, teacher.Id, null, null, null, subject, null, [student],
            "Asia/Dubai", DateOnly.FromDateTime(start), new TimeOnly(start.Hour, start.Minute), 30, mode, null, null, null, null);
        return (teacher, (await admin.Post<CreateSessionResponse>("sessions/batch", new CreateSessionBatchRequest([one]))).SessionIds.Single());
    }

    [Fact]
    public async Task The_class_starting_notice_says_what_the_person_will_find()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var (withLink, joinable) = await StartingSoonAsync(admin, Tag(), "https://meet.example.test/starting", DeliveryMode.Online);
        var (noLink, stuck) = await StartingSoonAsync(admin, Tag(), null, DeliveryMode.Online);
        var (_, room) = await StartingSoonAsync(admin, Tag(), null, DeliveryMode.InPerson);

        // The front desk is told which teachers' students cannot join, and the notice opens exactly those teachers.
        Assert.Contains((await admin.Get<AdminDashboardDto>("dashboard/admin")).Alerts, a => a.Message.Contains("no class link") && a.Link == "/admin/teachers?show=no-link");
        var listed = (await admin.Get<PagedResult<TeacherDto>>("teachers?noClassLink=true&pageSize=100&search=Room")).Items.Select(t => t.Id).ToList();
        Assert.Contains(noLink.Id, listed);
        Assert.DoesNotContain(withLink.Id, listed);

        for (var run = 0; run < 2; run++) // twice: nobody is told twice
        {
            using var scope = api.Factory.Services.CreateScope();
            await ActivatorUtilities.CreateInstance<StudentSync.Application.Jobs.MaintenanceJobs>(scope.ServiceProvider).SessionRemindersAsync(CancellationToken.None);
        }

        async Task<List<(Guid User, string Body, string? Link)>> Told(Guid session) => await Db(async db =>
            (await db.Notifications.IgnoreQueryFilters().Where(n => n.DedupeKey == "session-starting:" + session).Select(n => new { n.UserId, n.Body, n.Link }).ToListAsync())
            .Select(n => (n.UserId, n.Body, n.Link)).ToList());

        var open = await Told(joinable);
        Assert.Equal(2, open.Count); // the student and the teacher, once each
        Assert.All(open, n => { Assert.Equal("Open it to join.", n.Body); Assert.Equal($"/sessions/{joinable}", n.Link); });

        // No link anywhere: the student is not sent to a Join that is not there, and the teacher is sent to add theirs.
        var blocked = await Told(stuck);
        Assert.Equal(2, blocked.Count);
        var teacherNote = Assert.Single(blocked, n => n.User == noLink.Id);
        Assert.Equal("/profile#class-link", teacherNote.Link);
        Assert.Contains("add your class link", teacherNote.Body);
        var studentNote = Assert.Single(blocked, n => n.User != noLink.Id);
        Assert.Contains("has not added the class link", studentNote.Body);
        Assert.Equal($"/sessions/{stuck}", studentNote.Link);

        // A class booked as "in person" (the default on Add classes) with no link is worded the same way: the mode does not
        // say whether a student is waiting online.
        var booked = await Told(room);
        Assert.Equal(2, booked.Count);
        Assert.Single(booked, n => n.Link == "/profile#class-link");
        Assert.Single(booked, n => n.Body.Contains("has not added the class link"));
    }

    [Fact]
    public async Task A_doubt_whose_teacher_has_left_still_reaches_someone()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var fatima = await api.LoginAsync(Accounts.Fatima);
        var tag = Tag();
        var chemistry = (await fatima.Get<List<SubjectDto>>("academics/subjects")).First(s => s.Name == "Chemistry");
        var id = (await fatima.Post<IdResponse>("doubts", new CreateDoubtRequest($"Left {tag} (test)", "Who answers now?", chemistry.Id, null, null, null, null, true, null))).Id;
        try
        {
            // The admin gives it to a teacher, who is then switched off.
            var subject = (await admin.Get<PagedResult<TeacherDto>>("teachers?pageSize=100")).Items.Single(t => t.Email == Accounts.Amira).Subjects.First().Id;
            var gone = await admin.Post<CreatedPersonResponse>("teachers", new CreateTeacherRequest($"Room {tag} (Demo Teacher)", $"room-{tag}@horizon.example.test", null, null, null, "Asia/Dubai", [subject]));
            var detail = await admin.Get<DoubtDetailDto>($"doubts/{id}");
            await admin.Put($"doubts/{id}", new UpdateDoubtRequest(gone.Id, detail.Priority, null, detail.FollowUpSessionId, detail.RowVersion));
            await admin.Put($"teachers/{gone.Id}", new UpdateTeacherRequest($"Room {tag} (Demo Teacher)", null, null, null, StudentSync.Domain.People.PersonStatus.Inactive, "Asia/Dubai"));

            // The student writes again: the administrators hear it (only they can see it and hand it on), not the teacher who left.
            await fatima.Post($"doubts/{id}/replies", new ReplyDoubtRequest("Still stuck.", null, false));
            var told = await Db(db => db.Notifications.IgnoreQueryFilters().Where(n => n.Link == $"/doubts/{id}" && n.Title == "Follow-up on a doubt").Select(n => n.UserId).ToListAsync());
            Assert.Contains(admin.UserId, told);
            Assert.DoesNotContain(gone.Id, told);
            Assert.DoesNotContain(fatima.UserId, told);
        }
        finally { await admin.DeleteRaw($"doubts/{id}"); }
    }
}
