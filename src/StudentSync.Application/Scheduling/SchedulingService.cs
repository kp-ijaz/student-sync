using System.Text;
using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Application.Content;
using StudentSync.Contracts;
using StudentSync.Domain.Academics;
using StudentSync.Domain.Common;
using StudentSync.Domain.Communication;
using StudentSync.Domain.Identity;
using StudentSync.Domain.People;
using StudentSync.Domain.Scheduling;

namespace StudentSync.Application.Scheduling;

public sealed class SchedulingService(
    IAppDbContext db, ICurrentUser user, AccessPolicy access, IClock clock, AuditService audit, NotificationService notify, PhotoUrls photos, Fees.HoursBudgetService hours)
{
    private sealed record Occurrence(DateOnly LocalDate, DateTime StartUtc, DateTime EndUtc, LocalTimeResolution Resolution);

    private sealed record Plan(
        CreateSessionRequest Request, string Title, Teacher Teacher, Batch? Batch, TeachingArrangement? Arrangement,
        List<Student> Students, List<Occurrence> Occurrences, List<(DateOnly Date, string Name)> SkippedHolidays, List<string> Warnings);

    // ---------------- Create ----------------

    public async Task<ConflictCheckResponse> CheckAsync(CreateSessionRequest request, CancellationToken ct)
        => await CheckPlanAsync(await BuildPlanAsync(request, ct), ct);

    private async Task<ConflictCheckResponse> CheckPlanAsync(Plan plan, CancellationToken ct)
    {
        var conflicts = await FindConflictsAsync(plan.Teacher.Id, plan.Students.Select(s => s.Id).ToList(),
            plan.Occurrences.Select(o => (o.StartUtc, o.EndUtc)).ToList(), excludeSessionIds: [], ct);
        var preview = plan.Occurrences.Select(o => new OccurrencePreviewDto(o.LocalDate, o.StartUtc, o.EndUtc, o.Resolution.ToString(), false))
            .Concat(plan.SkippedHolidays.Select(h => new OccurrencePreviewDto(h.Date, default, default, $"Skipped: {h.Name}", true)))
            .OrderBy(o => o.LocalDate).ToList();
        var hoursCheck = await hours.CheckAsync(plan.Students.Select(x => x.Id).ToList(), plan.Occurrences.Select(o => (o.StartUtc, o.EndUtc)).ToList(), [], ct);
        return new ConflictCheckResponse(conflicts.Any(c => c.Kind == "Teacher"), conflicts, preview, plan.Warnings, hoursCheck);
    }

    /// <summary>
    /// A student's prepaid hours before any class is planned (Needed and Classes are 0), so "Add classes" can say
    /// "add hours first" as soon as the student is picked. Same audience and numbers as the plan check.
    /// </summary>
    public async Task<HoursCheckDto> StudentHoursAsync(Guid studentId, CancellationToken ct)
    {
        if (!user.Has(Permissions.SessionsManageAll) && !(user.Has(Permissions.SessionsManageOwn) && user.Role == UserRole.Teacher))
            throw new ForbiddenException();
        if (!await db.Students.AnyAsync(s => s.Id == studentId && s.Status != PersonStatus.Archived, ct)) throw new NotFoundException("Student");
        // A teacher asks about their own students only (as everywhere else); another student's id is "not found".
        if (!user.Has(Permissions.SessionsManageAll)) await access.EnsureCanViewStudentAsync(studentId, ct);
        return (await hours.CheckAsync([studentId], [], [], ct)).Single();
    }

    /// <summary>
    /// A time of a teacher's day that has become free (a class was cancelled or moved away): the teacher's other classes
    /// of that day (in the caller's time zone) that could be moved into it with <see cref="MoveToAsync"/>. Each class keeps
    /// its length; the answer says whether it fits between the teacher's other classes, whether its student is busy then,
    /// and how many later classes of its weekly plan would follow. Admins: any teacher. Teachers: their own day only.
    /// The time is not free when it has passed, something else sits in it, or the teacher is on approved leave that day.
    /// </summary>
    public async Task<FreeTimeDto> FreeTimeAsync(Guid teacherId, DateTime startUtc, DateTime endUtc, string timeZoneId, CancellationToken ct)
    {
        if (!user.Has(Permissions.SessionsManageAll) && !(user.Has(Permissions.SessionsManageOwn) && teacherId == user.UserId))
            throw new ForbiddenException();
        if (!ZonedTime.TryFind(timeZoneId, out _)) throw RequestValidationException.For("timeZoneId", "Choose a valid time zone.");
        startUtc = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc);
        endUtc = DateTime.SpecifyKind(endUtc, DateTimeKind.Utc);
        if (endUtc <= startUtc || endUtc - startUtc > TimeSpan.FromHours(12)) throw RequestValidationException.For("endUtc", "Choose a time of up to 12 hours.");
        if (!await db.Teachers.AnyAsync(t => t.Id == teacherId && t.Status != PersonStatus.Archived, ct)) throw new NotFoundException("Teacher");

        var now = clock.UtcNow;
        var date = DateOnly.FromDateTime(ZonedTime.ToLocal(startUtc, timeZoneId));
        var from = ZonedTime.ToUtc(date, TimeOnly.MinValue, timeZoneId).Utc;
        var to = ZonedTime.ToUtc(date.AddDays(1), TimeOnly.MinValue, timeZoneId).Utc;
        if (startUtc <= now) return new FreeTimeDto(false, []);
        // A teacher on approved leave that day is not free: her other classes are not pulled into the gap.
        if (await db.LeaveRequests.AnyAsync(l => l.UserId == teacherId && l.Status == Domain.Hr.LeaveStatus.Approved && l.FromDay <= date && l.ToDay >= date, ct))
            return new FreeTimeDto(false, []);

        // Everything the teacher has that day, plus what follows it closely (a class moved late in the day must not run into the next morning's).
        var until = to.AddHours(12);
        var day = await db.Sessions.AsNoTracking()
            .Where(x => x.TeacherId == teacherId && x.Status != SessionStatus.Cancelled && x.StartUtc < until && x.EndUtc > from)
            .OrderBy(x => x.StartUtc)
            .Select(x => new
            {
                x.Id, x.Title, x.Status, x.StartUtc, x.EndUtc, x.TimeZoneId, x.SeriesId, x.DeliveryMode, x.RowVersion,
                // Deleted students are on no working screen.
                Students = x.Participants.Where(p => p.Status == ParticipantStatus.Active && p.Student!.Status != PersonStatus.Archived)
                    .Select(p => new { p.StudentId, p.Student!.User!.FullName }).ToList(),
            })
            .ToListAsync(ct);
        if (day.Any(x => x.StartUtc < endUtc && startUtc < x.EndUtc)) return new FreeTimeDto(false, []);

        var movable = day.Where(x => x.Status == SessionStatus.Scheduled && x.StartUtc > now && x.StartUtc >= from && x.StartUtc < to).ToList();
        if (movable.Count == 0) return new FreeTimeDto(true, []);

        // What the students of those classes have around the free time (with any teacher).
        var studentIds = movable.SelectMany(x => x.Students.Select(p => p.StudentId)).Distinct().ToList();
        var longest = startUtc.AddMinutes(movable.Max(x => (x.EndUtc - x.StartUtc).TotalMinutes));
        var studentClasses = await db.Sessions
            .Where(x => x.Status != SessionStatus.Cancelled && x.StartUtc < longest && x.EndUtc > startUtc)
            .SelectMany(x => x.Participants.Where(p => p.Status == ParticipantStatus.Active && studentIds.Contains(p.StudentId)), (x, p) => new { x.Id, x.StartUtc, x.EndUtc, p.StudentId })
            .ToListAsync(ct);
        // Later classes of the same weekly plans with this teacher: what "also the later weeks" would move (see MoveToAsync).
        var seriesIds = movable.Where(x => x.SeriesId != null).Select(x => x.SeriesId!.Value).Distinct().ToList();
        var laterInPlans = seriesIds.Count == 0 ? [] : await db.Sessions
            .Where(x => x.SeriesId != null && seriesIds.Contains(x.SeriesId.Value) && x.Status == SessionStatus.Scheduled && x.StartUtc > from && x.TeacherId == teacherId)
            .Select(x => new { SeriesId = x.SeriesId!.Value, x.StartUtc }).ToListAsync(ct);

        var classes = movable.Select(x =>
        {
            var end = startUtc.Add(x.EndUtc - x.StartUtc);
            var ids = x.Students.Select(p => p.StudentId).ToHashSet();
            // The weekday of a weekly plan is the class's own (the zone it was booked in), as in MoveToAsync.
            var weekday = ZonedTime.ToLocal(x.StartUtc, x.TimeZoneId).DayOfWeek;
            return new FreeTimeClassDto(x.Id, x.Title, string.Join(", ", x.Students.Select(p => p.FullName).Order()), x.StartUtc, x.EndUtc, x.DeliveryMode,
                RowVersions.Encode(x.RowVersion),
                Fits: !day.Any(o => o.Id != x.Id && o.StartUtc < end && startUtc < o.EndUtc),
                StudentBusy: studentClasses.Any(o => o.Id != x.Id && ids.Contains(o.StudentId) && o.StartUtc < end && startUtc < o.EndUtc),
                LaterInPlan: x.SeriesId is { } sid ? laterInPlans.Count(l => l.SeriesId == sid && l.StartUtc > x.StartUtc && ZonedTime.ToLocal(l.StartUtc, x.TimeZoneId).DayOfWeek == weekday) : 0);
        })
        // Later classes first (pulling a class earlier is the usual wish), then the earlier ones.
        .OrderBy(c => c.StartUtc > startUtc ? 0 : 1).ThenBy(c => c.StartUtc).ToList();
        return new FreeTimeDto(true, classes);
    }

    /// <summary>
    /// Moves a class into a time that became free: same length, same teacher, and the class keeps the time zone it was
    /// booked in (whoever moves it, from whatever zone). With <c>LaterInPlan</c> the later classes of its weekly plan on
    /// that weekday follow, but only those of the same teacher. Otherwise an ordinary reschedule: clashes, hours, history
    /// and notifications apply, and all classes move or none.
    /// </summary>
    public async Task<RescheduleSessionResponse> MoveToAsync(Guid id, MoveSessionRequest r, CancellationToken ct)
    {
        var s = await access.GetManageableSessionAsync(id, ct, includeParticipants: true);
        var start = DateTime.SpecifyKind(r.StartUtc, DateTimeKind.Utc);
        if (start <= clock.UtcNow) throw RequestValidationException.For("startUtc", "That time has already passed.");
        var local = ZonedTime.ToLocal(start, s.TimeZoneId);
        return await ChangeAsync(id, new RescheduleSessionRequest(s.TimeZoneId, DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local),
            (int)(s.EndUtc - s.StartUtc).TotalMinutes, "Moved into a time that became free", r.RowVersion, r.AcknowledgeConflicts, ApplyToLaterInSeries: r.LaterInPlan), ct, sameTeacherOnly: true);
    }

    public async Task<CreateSessionResponse> CreateAsync(CreateSessionRequest request, CancellationToken ct)
    {
        var plan = await BuildPlanAsync(request, ct);
        var conflicts = await FindConflictsAsync(plan.Teacher.Id, plan.Students.Select(s => s.Id).ToList(),
            plan.Occurrences.Select(o => (o.StartUtc, o.EndUtc)).ToList(), [], ct);
        ThrowIfConflicts(conflicts, request.AcknowledgeConflicts);
        await hours.EnsureFitsAsync(plan.Students.Select(x => x.Id).ToList(), plan.Occurrences.Select(o => (o.StartUtc, o.EndUtc)).ToList(), [], ct);
        var response = await AddPlanAsync(plan, ct);
        await db.SaveChangesAsync(ct);
        return response;
    }

    // ---------------- Weekly plan: several class plans for one student, saved together ----------------

    public const int MaxBatchItems = 7;
    /// <summary>Preview resolution of a date left out on purpose (<see cref="CreateSessionRequest.SkipDates"/>); holidays read "Skipped: {name}".</summary>
    public const string SkippedByChoice = "Skipped: you chose to skip it";

    /// <summary>
    /// Previews a student's weekly plan (e.g. Monday Maths with one teacher, Tuesday Science with another) as one schedule,
    /// and for each clashing part suggests free teachers of the same subject and nearby free start times.
    /// </summary>
    public async Task<WeeklyPlanCheckResponse> CheckBatchAsync(CreateSessionBatchRequest request, CancellationToken ct)
    {
        var plans = await BuildBatchPlansAsync(request, ct);
        var results = new List<ConflictCheckResponse>();
        foreach (var plan in plans) results.Add(await CheckPlanAsync(plan, ct));

        var parts = new List<PlanPartCheckDto>();
        var studentIds = plans[0].Students.Select(s => s.Id).ToList();
        for (var i = 0; i < plans.Count; i++)
        {
            var plan = plans[i];
            var conflicts = results[i].Conflicts;
            var clashDates = plan.Occurrences.Where(o => conflicts.Any(c => c.StartUtc < o.EndUtc && o.StartUtc < c.EndUtc)).Select(o => o.LocalDate).Distinct().ToList();
            var availability = await AvailabilityRowsAsync([plan.Teacher.Id], ct);
            var outside = plan.Occurrences.Any(o => !WithinAvailability(availability, plan.Teacher.Id, o.StartUtc, o.EndUtc));
            IReadOnlyList<LookupItem> freeTeachers = [];
            IReadOnlyList<TimeOnly> freeTimes = [];
            if (conflicts.Count > 0 || outside)
            {
                var others = plans.Where((_, j) => j != i).SelectMany(p => p.Occurrences).Select(o => (o.StartUtc, o.EndUtc)).ToList();
                (freeTeachers, freeTimes) = await SuggestAsync(plan, studentIds, others, conflicts.Any(c => c.Kind == "Student"), ct);
            }
            parts.Add(new PlanPartCheckDto(i, plan.Occurrences.Count, conflicts.Any(c => c.Kind == "Teacher"), conflicts, clashDates, outside, freeTeachers, freeTimes));
        }

        // Hours are checked for the whole plan together (all parts use the same student's hours).
        var hoursCheck = await hours.CheckAsync(studentIds, plans.SelectMany(p => p.Occurrences).Select(o => (o.StartUtc, o.EndUtc)).ToList(), [], ct);
        return new WeeklyPlanCheckResponse(
            results.Any(r => r.HasBlockingConflicts),
            results.SelectMany(r => r.Conflicts).DistinctBy(c => (c.Kind, c.PersonId, c.SessionId)).Take(100).ToList(),
            results.SelectMany(r => r.Occurrences).OrderBy(o => o.LocalDate).ThenBy(o => o.StartUtc).ToList(),
            results.SelectMany(r => r.Warnings).Distinct().ToList(),
            parts, hoursCheck);
    }

    private sealed record Busy(Guid TeacherId, bool HasStudent, DateTime Start, DateTime End);

    /// <summary>
    /// Free teachers of the part's subject (no clash, within their recorded hours) and up to three nearby start times
    /// (06:00–22:00, nearest first) when the current teacher and the student are both free and the rest of the plan does not overlap.
    /// Busy times are read once; everything else is checked in memory.
    /// </summary>
    private async Task<(IReadOnlyList<LookupItem> Teachers, IReadOnlyList<TimeOnly> Times)> SuggestAsync(
        Plan plan, List<Guid> studentIds, List<(DateTime Start, DateTime End)> otherParts, bool studentBusy, CancellationToken ct)
    {
        var r = plan.Request;
        var candidates = r.SubjectId is { } subjectId
            ? await db.TeacherSubjects.Where(t => t.SubjectId == subjectId && t.TeacherId != plan.Teacher.Id && t.Teacher!.Status == PersonStatus.Active)
                .Select(t => new LookupItem(t.TeacherId, t.Teacher!.User!.FullName, null)).Distinct().ToListAsync(ct)
            : [];
        var teacherIds = candidates.Select(c => c.Id).Append(plan.Teacher.Id).ToList();
        var from = plan.Occurrences.Min(o => o.StartUtc).AddHours(-18);
        var to = plan.Occurrences.Max(o => o.EndUtc).AddHours(18);
        var busy = await db.Sessions
            .Where(s => s.Status != SessionStatus.Cancelled && s.StartUtc < to && s.EndUtc > from
                        && (teacherIds.Contains(s.TeacherId) || s.Participants.Any(p => studentIds.Contains(p.StudentId) && p.Status == ParticipantStatus.Active)))
            .Select(s => new Busy(s.TeacherId, s.Participants.Any(p => studentIds.Contains(p.StudentId) && p.Status == ParticipantStatus.Active), s.StartUtc, s.EndUtc))
            .ToListAsync(ct);
        var availability = await AvailabilityRowsAsync(teacherIds, ct);
        static bool Overlaps(DateTime s1, DateTime e1, DateTime s2, DateTime e2) => s1 < e2 && s2 < e1;
        bool StudentFree(DateTime s, DateTime e) => !busy.Any(b => b.HasStudent && Overlaps(s, e, b.Start, b.End)) && !otherParts.Any(o => Overlaps(s, e, o.Start, o.End));
        bool TeacherFree(Guid t, DateTime s, DateTime e) => !busy.Any(b => b.TeacherId == t && Overlaps(s, e, b.Start, b.End)) && WithinAvailability(availability, t, s, e);

        // Another teacher only helps when the student is free at this time.
        var teachers = studentBusy ? [] : candidates
            .Where(c => plan.Occurrences.All(o => TeacherFree(c.Id, o.StartUtc, o.EndUtc)))
            .OrderBy(c => c.Name).Take(5).ToList();

        var times = new List<TimeOnly>();
        foreach (var offset in new[] { 30, -30, 60, -60, 90, -90, 120, -120, 150, -150, 180, -180 })
        {
            var start = r.LocalStartTime.AddMinutes(offset, out var wrapped);
            if (wrapped != 0 || start < new TimeOnly(6, 0) || start.AddMinutes(r.DurationMinutes) > new TimeOnly(22, 0) || start.AddMinutes(r.DurationMinutes) < start) continue;
            var shifted = plan.Occurrences.Select(o => ZonedTime.ToUtc(o.LocalDate, start, r.TimeZoneId).Utc).Select(s => (Start: s, End: s.AddMinutes(r.DurationMinutes)));
            if (shifted.All(x => TeacherFree(plan.Teacher.Id, x.Start, x.End) && StudentFree(x.Start, x.End))) times.Add(start);
            if (times.Count == 3) break;
        }
        return (teachers, times);
    }

    private async Task<List<TeacherAvailability>> AvailabilityRowsAsync(List<Guid> teacherIds, CancellationToken ct) =>
        await db.TeacherAvailability.Where(a => teacherIds.Contains(a.TeacherId)).ToListAsync(ct);

    /// <summary>True when the teacher recorded no weekly hours, or the class fits inside one of their slots (in the slot's time zone).</summary>
    private static bool WithinAvailability(List<TeacherAvailability> rows, Guid teacherId, DateTime startUtc, DateTime endUtc)
    {
        var mine = rows.Where(a => a.TeacherId == teacherId).ToList();
        if (mine.Count == 0) return true;
        return mine.Any(a =>
        {
            if (!ZonedTime.TryFind(a.TimeZoneId, out _)) return true;
            var start = ZonedTime.ToLocal(startUtc, a.TimeZoneId);
            var end = ZonedTime.ToLocal(endUtc, a.TimeZoneId);
            return start.DayOfWeek == a.DayOfWeek && start.Date == end.Date
                   && TimeOnly.FromDateTime(start) >= a.StartLocalTime && TimeOnly.FromDateTime(end) <= a.EndLocalTime;
        });
    }

    /// <summary>Creates every plan of a student's weekly plan in one save: all classes are created, or none.</summary>
    public async Task<CreateSessionResponse> CreateBatchAsync(CreateSessionBatchRequest request, CancellationToken ct)
    {
        var plans = await BuildBatchPlansAsync(request, ct);
        var conflicts = new List<ScheduleConflictDto>();
        foreach (var plan in plans)
            conflicts.AddRange(await FindConflictsAsync(plan.Teacher.Id, plan.Students.Select(s => s.Id).ToList(),
                plan.Occurrences.Select(o => (o.StartUtc, o.EndUtc)).ToList(), [], ct));
        ThrowIfConflicts(conflicts.DistinctBy(c => (c.Kind, c.PersonId, c.SessionId)).ToList(), request.AcknowledgeConflicts);
        await hours.EnsureFitsAsync(plans[0].Students.Select(x => x.Id).ToList(), plans.SelectMany(p => p.Occurrences).Select(o => (o.StartUtc, o.EndUtc)).ToList(), [], ct);

        var responses = new List<CreateSessionResponse>();
        foreach (var plan in plans) responses.Add(await AddPlanAsync(plan, ct));
        await db.SaveChangesAsync(ct);
        return new CreateSessionResponse(
            responses.SelectMany(r => r.SessionIds).ToList(),
            responses.Count == 1 ? responses[0].SeriesId : null,
            responses.SelectMany(r => r.Warnings).Distinct().ToList());
    }

    private async Task<List<Plan>> BuildBatchPlansAsync(CreateSessionBatchRequest request, CancellationToken ct)
    {
        if (request.Items is not { Count: > 0 } items) throw RequestValidationException.For("items", "Add at least one class plan.");
        if (items.Count > MaxBatchItems) throw RequestValidationException.For("items", $"A weekly plan can have at most {MaxBatchItems} parts.");
        var studentSets = items.Select(i => string.Join(",", (i.StudentIds ?? []).Distinct().Order())).Distinct().Count();
        if (studentSets != 1) throw RequestValidationException.For("items", "Every part of a weekly plan must be for the same student.");

        var plans = new List<Plan>();
        foreach (var item in items) plans.Add(await BuildPlanAsync(item, ct));

        // The parts are not saved yet, so the database check cannot see them: make sure they do not overlap each other.
        for (var i = 0; i < plans.Count; i++)
        {
            for (var j = i + 1; j < plans.Count; j++)
            {
                var clash = plans[i].Occurrences.FirstOrDefault(a => plans[j].Occurrences.Any(b => a.StartUtc < b.EndUtc && b.StartUtc < a.EndUtc));
                if (clash is not null)
                    throw RequestValidationException.For("items", $"Two classes in this plan overlap on {clash.LocalDate:ddd d MMM yyyy}. Give each day only one class.");
            }
        }
        return plans;
    }

    /// <summary>Adds a validated plan's sessions (and series) to the context and queues notifications. The caller saves.</summary>
    private async Task<CreateSessionResponse> AddPlanAsync(Plan plan, CancellationToken ct)
    {
        var r = plan.Request;
        SessionSeries? series = null;
        if (r.Recurrence is { } rec)
        {
            series = new SessionSeries
            {
                Title = plan.Title,
                SessionType = r.SessionType,
                TeacherId = plan.Teacher.Id,
                BatchId = plan.Batch?.Id,
                ArrangementId = plan.Arrangement?.Id,
                CourseId = r.CourseId,
                SubjectId = r.SubjectId,
                TimeZoneId = r.TimeZoneId,
                LocalStartTime = r.LocalStartTime,
                DurationMinutes = r.DurationMinutes,
                Frequency = rec.Frequency,
                Interval = rec.Interval,
                Days = rec.Days,
                StartDate = r.LocalDate,
                EndDate = rec.EndDate,
                OccurrenceCount = rec.Count,
                SkipHolidays = rec.SkipHolidays,
                DeliveryMode = r.DeliveryMode,
                MeetingUrl = Text.OptionalUrl(r.MeetingUrl, "meetingUrl"),
                Location = Text.Optional(r.Location, "location", 300),
            };
            db.SessionSeries.Add(series);
        }

        var created = new List<LearningSession>();
        foreach (var o in plan.Occurrences)
        {
            var session = new LearningSession
            {
                Title = plan.Title,
                SessionType = r.SessionType,
                TeacherId = plan.Teacher.Id,
                BatchId = plan.Batch?.Id,
                ArrangementId = plan.Arrangement?.Id,
                CourseId = r.CourseId ?? plan.Batch?.CourseId,
                SubjectId = r.SubjectId ?? plan.Batch?.SubjectId ?? plan.Arrangement?.SubjectId,
                ChapterId = r.ChapterId,
                StartUtc = o.StartUtc,
                EndUtc = o.EndUtc,
                TimeZoneId = r.TimeZoneId,
                DeliveryMode = r.DeliveryMode,
                MeetingProvider = string.IsNullOrWhiteSpace(r.MeetingUrl) ? MeetingProvider.None : MeetingProvider.Manual,
                MeetingUrl = Text.OptionalUrl(r.MeetingUrl, "meetingUrl"),
                Location = Text.Optional(r.Location, "location", 300),
                Objectives = Text.Optional(r.Objectives, "objectives", 4000),
                OccurrenceDate = series is null ? null : o.LocalDate,
            };
            if (series is not null) session.SeriesId = series.Id;
            foreach (var s in plan.Students)
                session.Participants.Add(new SessionParticipant { StudentId = s.Id, Status = ParticipantStatus.Active });
            db.Sessions.Add(session);
            created.Add(session);
        }

        audit.Record("session.created", "LearningSession", created[0].Id,
            $"{r.SessionType} '{plan.Title}' x{created.Count} (batch: {(plan.Batch?.Code ?? "none")})");

        var first = created.OrderBy(s => s.StartUtc).First();
        var recipients = await notify.WithGuardiansAsync(plan.Students.Select(s => s.Id), ct);
        var when = DescribeLocal(first.StartUtc, r.TimeZoneId);
        await notify.NotifyAsync(recipients, NotificationType.SessionScheduled,
            created.Count > 1 ? $"New recurring class: {plan.Title}" : $"New class: {plan.Title}",
            created.Count > 1 ? $"{created.Count} sessions scheduled, starting {when}." : $"Scheduled for {when}.",
            $"/sessions/{first.Id}", $"session-scheduled:{series?.Id ?? first.Id}", ct);

        // When an admin books classes for a teacher, tell the teacher too (no need to post it in a group chat).
        if (plan.Teacher.Id != user.UserId)
        {
            await notify.NotifyAsync([plan.Teacher.Id], NotificationType.SessionScheduled,
                created.Count > 1 ? $"New classes for you: {plan.Title}" : $"New class for you: {plan.Title}",
                created.Count > 1 ? $"{created.Count} classes, starting {DescribeLocal(first.StartUtc, plan.Teacher.User!.TimeZoneId)}." : $"Scheduled for {DescribeLocal(first.StartUtc, plan.Teacher.User!.TimeZoneId)}.",
                $"/sessions/{first.Id}", $"session-assigned:{series?.Id ?? first.Id}", ct);
        }

        return new CreateSessionResponse(created.OrderBy(s => s.StartUtc).Select(s => s.Id).ToList(), series?.Id, plan.Warnings);
    }

    private async Task<Plan> BuildPlanAsync(CreateSessionRequest r, CancellationToken ct)
    {
        if (r.SessionType != SessionType.OneToOne)
            throw RequestValidationException.For("sessionType", "Only one-to-one classes can be scheduled. Choose one student.");
        if (r.BatchId is not null || r.StudentIds?.Distinct().Count() != 1)
            throw RequestValidationException.For("studentIds", "Choose exactly one student for a one-to-one class.");
        var title = Text.Required(r.Title, "title", 200);
        if (r.DurationMinutes is < 15 or > 720) throw RequestValidationException.For("durationMinutes", "Duration must be between 15 and 720 minutes.");
        if (!ZonedTime.TryFind(r.TimeZoneId, out _)) throw RequestValidationException.For("timeZoneId", "Choose a valid time zone.");
        var warnings = new List<string>();

        // Teacher: admins choose; teachers may only schedule themselves.
        Guid teacherId;
        if (user.Has(Permissions.SessionsManageAll))
            teacherId = r.TeacherId ?? throw RequestValidationException.For("teacherId", "Choose a teacher.");
        else if (user.Has(Permissions.SessionsManageOwn) && user.Role == UserRole.Teacher)
        {
            if (r.TeacherId is { } t && t != user.UserId) throw new ForbiddenException("Teachers can only schedule their own sessions.");
            teacherId = user.UserId;
        }
        else throw new ForbiddenException();

        var teacher = await db.Teachers.Include(t => t.User).FirstOrDefaultAsync(t => t.Id == teacherId, ct)
                      ?? throw RequestValidationException.For("teacherId", "Teacher not found.");
        if (teacher.Status != PersonStatus.Active) throw RequestValidationException.For("teacherId", "This teacher is not active.");

        Batch? batch = null;
        if (r.BatchId is { } batchId)
        {
            batch = await db.Batches.FirstOrDefaultAsync(b => b.Id == batchId, ct) ?? throw RequestValidationException.For("batchId", "Batch not found.");
            if (batch.Status != CatalogStatus.Active) throw RequestValidationException.For("batchId", "This batch is not active.");
            if (!user.Has(Permissions.SessionsManageAll) && batch.TeacherId != teacherId)
                throw new ForbiddenException("You can only schedule sessions for your own batches.");
        }

        TeachingArrangement? arrangement = null;
        if (r.ArrangementId is { } arrId)
        {
            arrangement = await db.Arrangements.Include(a => a.Students).FirstOrDefaultAsync(a => a.Id == arrId, ct)
                          ?? throw RequestValidationException.For("arrangementId", "Teaching arrangement not found.");
            if (arrangement.TeacherId != teacherId) throw RequestValidationException.For("arrangementId", "The arrangement belongs to a different teacher.");
            var expected = arrangement.Type == ArrangementType.OneToOne ? SessionType.OneToOne : SessionType.PrivateGroup;
            if (r.SessionType != expected) throw RequestValidationException.For("sessionType", $"This arrangement is {arrangement.Type}; schedule a {expected} session.");
        }

        // Participants: batch sessions use the batch roster; other types use the explicit selection (or the arrangement roster).
        List<Guid> studentIds = r.SessionType switch
        {
            SessionType.Batch when batch is not null => await db.BatchEnrolments
                .Where(e => e.BatchId == batch.Id && e.Status == EnrolmentStatus.Active).Select(e => e.StudentId).ToListAsync(ct),
            _ when r.StudentIds is { Count: > 0 } => r.StudentIds.Distinct().ToList(),
            _ when arrangement is not null => arrangement.Students.Where(s => s.Status == EnrolmentStatus.Active).Select(s => s.StudentId).ToList(),
            _ => [],
        };
        if (r.SessionType == SessionType.Batch && batch is not null && studentIds.Count == 0)
            throw RequestValidationException.For("batchId", "This batch has no active students yet.");
        var students = await db.Students.Include(s => s.User).Where(s => studentIds.Contains(s.Id)).ToListAsync(ct);
        if (students.Count != studentIds.Count) throw RequestValidationException.For("studentIds", "One or more selected students were not found.");
        if (students.Any(s => s.Status == PersonStatus.OnHold)) throw RequestValidationException.For("studentIds", "This student is on hold. Set them Active again (People ▸ Students ▸ Edit) to book classes.");
        if (students.Any(s => s.Status != PersonStatus.Active)) throw RequestValidationException.For("studentIds", "Inactive students cannot be scheduled.");
        await access.EnsureMayBookAsync(studentIds, "studentIds", ct);

        LearningSession.ValidateShape(r.SessionType, batch?.Id, students.Count);

        if (r.CourseId is { } courseId && !await db.Courses.AnyAsync(c => c.Id == courseId, ct))
            throw RequestValidationException.For("courseId", "Course not found.");
        if (r.SubjectId is { } subjectId && !await db.Subjects.AnyAsync(s => s.Id == subjectId, ct))
            throw RequestValidationException.For("subjectId", "Subject not found.");
        await access.EnsureTeachesSubjectAsync(r.SubjectId, "book classes", ct);
        if (r.ChapterId is { } chapterId)
        {
            var chapter = await db.Chapters.FirstOrDefaultAsync(c => c.Id == chapterId, ct) ?? throw RequestValidationException.For("chapterId", "Chapter not found.");
            if (r.SubjectId is { } sid && chapter.SubjectId != sid) throw RequestValidationException.For("chapterId", "The chapter belongs to a different subject.");
        }

        // Expand occurrences in local time and convert each one, so DST never moves the wall-clock time.
        var dates = new List<DateOnly>();
        var skipped = new List<(DateOnly, string)>();
        if (r.Recurrence is { } rec)
        {
            var pattern = new RecurrencePattern(rec.Frequency, rec.Interval, rec.Days, r.LocalDate, rec.EndDate, rec.Count);
            List<DateOnly> all;
            try { all = pattern.Dates().ToList(); }
            catch (DomainException ex) { throw RequestValidationException.For("recurrence", ex.Message); }
            var holidays = rec.SkipHolidays
                ? await db.Holidays.Where(h => h.Date >= r.LocalDate).ToDictionaryAsync(h => h.Date, h => h.Name, ct)
                : [];
            foreach (var d in all)
            {
                if (holidays.TryGetValue(d, out var name)) skipped.Add((d, name));
                else dates.Add(d);
            }
            if (skipped.Count > 0) warnings.Add($"{skipped.Count} occurrence(s) skipped because of institution holidays.");
        }
        else dates.Add(r.LocalDate);
        // Dates the user chose to leave out (e.g. the days a teacher is busy).
        if (r.SkipDates is { Count: > 0 } skip)
        {
            if (skip.Count > RecurrencePattern.MaxOccurrences) throw RequestValidationException.For("skipDates", "Too many dates to skip.");
            var set = skip.ToHashSet();
            foreach (var d in dates.Where(set.Contains).ToList()) { dates.Remove(d); skipped.Add((d, "you chose to skip it")); }
        }
        if (dates.Count == 0) throw RequestValidationException.For("recurrence", "The schedule produces no sessions.");

        var occurrences = new List<Occurrence>();
        foreach (var d in dates)
        {
            var zoned = ZonedTime.ToUtc(d, r.LocalStartTime, r.TimeZoneId);
            var end = zoned.Utc.AddMinutes(r.DurationMinutes);
            occurrences.Add(new Occurrence(d, zoned.Utc, end, zoned.Resolution));
            if (zoned.Resolution == LocalTimeResolution.SkippedShiftedForward)
                warnings.Add($"{d:yyyy-MM-dd}: {r.LocalStartTime:HH\\:mm} does not exist in {r.TimeZoneId} (clocks go forward); the session starts later by the DST gap.");
            if (zoned.Resolution == LocalTimeResolution.AmbiguousEarlierChosen)
                warnings.Add($"{d:yyyy-MM-dd}: {r.LocalStartTime:HH\\:mm} occurs twice in {r.TimeZoneId} (clocks go back); the first occurrence is used.");
        }
        if (occurrences.Any(o => o.StartUtc < clock.UtcNow)) warnings.Add("Some sessions are in the past.");

        return new Plan(r, title, teacher, batch, arrangement, students, occurrences, skipped, warnings);
    }

    // ---------------- Conflicts ----------------

    /// <param name="excludeSessionIds">Classes being moved: they do not clash with themselves or with each other's old times.</param>
    private async Task<List<ScheduleConflictDto>> FindConflictsAsync(Guid teacherId, List<Guid> studentIds, List<(DateTime Start, DateTime End)> slots, List<Guid> excludeSessionIds, CancellationToken ct)
    {
        if (slots.Count == 0) return [];
        var min = slots.Min(s => s.Start);
        var max = slots.Max(s => s.End);
        var candidates = await db.Sessions
            .Where(s => s.Status != SessionStatus.Cancelled && s.StartUtc < max && s.EndUtc > min && !excludeSessionIds.Contains(s.Id)
                        && (s.TeacherId == teacherId || s.Participants.Any(p => studentIds.Contains(p.StudentId) && p.Status == ParticipantStatus.Active)))
            .Select(s => new
            {
                s.Id,
                s.Title,
                s.StartUtc,
                s.EndUtc,
                s.TeacherId,
                TeacherName = s.Teacher!.User!.FullName,
                Students = s.Participants.Where(p => p.Status == ParticipantStatus.Active && studentIds.Contains(p.StudentId))
                    .Select(p => new { p.StudentId, p.Student!.User!.FullName }).ToList(),
            })
            .ToListAsync(ct);

        var conflicts = new List<ScheduleConflictDto>();
        foreach (var (start, end) in slots)
        {
            foreach (var c in candidates.Where(c => c.StartUtc < end && c.EndUtc > start))
            {
                if (c.TeacherId == teacherId)
                    conflicts.Add(new ScheduleConflictDto("Teacher", teacherId, c.TeacherName, c.Id, c.Title, c.StartUtc, c.EndUtc));
                foreach (var s in c.Students)
                    conflicts.Add(new ScheduleConflictDto("Student", s.StudentId, s.FullName, c.Id, c.Title, c.StartUtc, c.EndUtc));
            }
        }
        return conflicts.DistinctBy(c => (c.Kind, c.PersonId, c.SessionId)).Take(100).ToList();
    }

    private static void ThrowIfConflicts(List<ScheduleConflictDto> conflicts, bool acknowledged)
    {
        if (conflicts.Any(c => c.Kind == "Teacher"))
            throw new ConflictException("The teacher already has a session at this time.", "teacher_conflict", conflicts);
        if (conflicts.Count > 0 && !acknowledged)
            throw new ConflictException("Some students already have a session at this time. Review and confirm to continue.", "student_conflict", conflicts);
    }

    // ---------------- Queries ----------------

    public async Task<IReadOnlyList<SessionListItemDto>> ListAsync(SessionQuery q, CancellationToken ct)
    {
        var sessions = await access.VisibleSessionsAsync(ct);
        if (q.FromUtc is { } from) sessions = sessions.Where(s => s.EndUtc >= from);
        if (q.ToUtc is { } to) sessions = sessions.Where(s => s.StartUtc <= to);
        if (q.SessionType is { } type) sessions = sessions.Where(s => s.SessionType == type);
        if (q.Status is { } status) sessions = sessions.Where(s => s.Status == status);
        if (q.TeacherId is { } teacherId) sessions = sessions.Where(s => s.TeacherId == teacherId);
        if (q.BatchId is { } batchId) sessions = sessions.Where(s => s.BatchId == batchId);
        if (q.StudentId is { } studentId)
        {
            await access.EnsureCanViewStudentAsync(studentId, ct);
            sessions = sessions.Where(s => s.Participants.Any(p => p.StudentId == studentId && p.Status == ParticipantStatus.Active));
        }
        else
        {
            // A deleted student's classes leave the calendar and every class list; they stay on the student's own record
            // (the branch above), and the teacher's taught hours and pay are not changed by it.
            sessions = sessions.Where(CurrentClass);
        }
        var ordered = q.FromUtc is null && q.ToUtc is not null ? sessions.OrderByDescending(s => s.StartUtc) : sessions.OrderBy(s => s.StartUtc);
        return await photos.WithTeacherPhotosAsync(await Project(ordered.Take(Math.Clamp(q.Limit ?? 200, 1, 500))).ToListAsync(ct), ct);
    }

    /// <summary>A class that still belongs to someone: it has no students yet, or at least one who was not deleted.</summary>
    public static readonly System.Linq.Expressions.Expression<Func<LearningSession, bool>> CurrentClass = s =>
        !s.Participants.Any(p => p.Status == ParticipantStatus.Active)
        || s.Participants.Any(p => p.Status == ParticipantStatus.Active && p.Student!.Status != PersonStatus.Archived);

    public static IQueryable<SessionListItemDto> Project(IQueryable<LearningSession> q) => q.Select(s => new SessionListItemDto(
        s.Id, s.Title, s.SessionType, s.Status, s.StartUtc, s.EndUtc, s.TimeZoneId, s.TeacherId,
        s.Teacher!.Status == PersonStatus.Archived ? DeletedPeople.TeacherName : s.Teacher.User!.FullName,
        s.BatchId, s.Batch != null ? s.Batch.Name : null, s.Subject != null ? s.Subject.Name : null,
        // Head-count without deleted students (a class left with only deleted students keeps its count: it is their record).
        s.Participants.Any(p => p.Status == ParticipantStatus.Active && p.Student!.Status != PersonStatus.Archived)
            ? s.Participants.Count(p => p.Status == ParticipantStatus.Active && p.Student!.Status != PersonStatus.Archived)
            : s.Participants.Count(p => p.Status == ParticipantStatus.Active),
        // Joined at the class's own link, else at the teacher's class link.
        s.DeliveryMode, s.MeetingUrl != null || (s.Teacher.Status != PersonStatus.Archived && s.Teacher.MeetingUrl != null), s.SeriesId != null, null));

    public async Task<SessionDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        var s = await access.GetVisibleSessionAsync(id, ct);
        var detail = await db.Sessions.Where(x => x.Id == s.Id).Select(x => new
        {
            TeacherName = x.Teacher!.Status == PersonStatus.Archived ? DeletedPeople.TeacherName : x.Teacher.User!.FullName,
            TeacherPhotoFileId = x.Teacher.Status == PersonStatus.Archived ? null : x.Teacher.User!.PhotoFileId,
            TeacherMeetingUrl = x.Teacher.Status == PersonStatus.Archived ? null : x.Teacher.MeetingUrl,
            BatchName = x.Batch != null ? x.Batch.Name : null,
            ArrangementTitle = x.Arrangement != null ? x.Arrangement.Title : null,
            CourseName = x.Course != null ? x.Course.Name : null,
            SubjectName = x.Subject != null ? x.Subject.Name : null,
            ChapterTitle = x.Chapter != null ? x.Chapter.Title : null,
        }).FirstAsync(ct);

        var participants = db.SessionParticipants.Where(p => p.SessionId == id);
        var canManage = access.CanManageSession(s);
        if (!canManage)
        {
            // Students and parents see only their own participation; classmates are never disclosed.
            var own = access.IsParent ? await access.ChildIdsAsync(ct) : [user.UserId];
            participants = participants.Where(p => own.Contains(p.StudentId));
        }
        // Deleted students are left out of the list, unless the class has nobody else (it is then part of their record).
        var anyCurrent = await db.SessionParticipants.AnyAsync(p => p.SessionId == id && p.Status == ParticipantStatus.Active && p.Student!.Status != PersonStatus.Archived, ct);
        if (anyCurrent) participants = participants.Where(p => p.Student!.Status != PersonStatus.Archived);
        var participantDtos = await participants
            .OrderBy(p => p.Student!.User!.FullName)
            .Select(p => new ParticipantDto(p.StudentId, p.Student!.User!.FullName, p.Status,
                db.Attendance.Where(a => a.SessionId == id && a.StudentId == p.StudentId).Select(a => (AttendanceStatus?)a.Status).FirstOrDefault()))
            .ToListAsync(ct);
        var count = await db.SessionParticipants.CountAsync(p => p.SessionId == id && p.Status == ParticipantStatus.Active && (!anyCurrent || p.Student!.Status != PersonStatus.Archived), ct);

        return new SessionDetailDto(s.Id, s.Title, s.SessionType, s.Status, s.StartUtc, s.EndUtc, s.TimeZoneId, s.TeacherId, detail.TeacherName,
            s.BatchId, detail.BatchName, s.ArrangementId, detail.ArrangementTitle, s.SeriesId, s.CourseId, detail.CourseName,
            s.SubjectId, detail.SubjectName, s.ChapterId, detail.ChapterTitle, s.DeliveryMode, s.MeetingProvider,
            // The class's own link: always for whoever runs the class, for its people only while it can still be joined.
            s.Status == SessionStatus.Cancelled || !(canManage || CanStillBeJoined(s.Status, s.EndUtc, clock.UtcNow)) ? null : s.MeetingUrl,
            s.Location, s.Objectives, s.CancellationReason,
            canManage, canManage && user.Has(Permissions.AttendanceMark) && s.Status != SessionStatus.Cancelled,
            count, participantDtos, RowVersions.Encode(s.RowVersion), photos.For(detail.TeacherPhotoFileId), s.CancelledBecause,
            CanStillBeJoined(s.Status, s.EndUtc, clock.UtcNow) ? s.MeetingUrl ?? detail.TeacherMeetingUrl : null);
    }

    /// <summary>
    /// Whether a class still hands out where to join it: while it is live, or booked and not over (with half an hour's
    /// grace for a class that runs late). A teacher's class link is their permanent room, so it is not given out for
    /// classes that are finished or cancelled: a student who stopped long ago cannot fetch it from an old class.
    /// </summary>
    /// <summary>
    /// Teachers whose classes of the next two weeks nobody can join online: a class with no link of its own, taught by a
    /// current teacher who has no class link either. One rule for the admin's notice and the Teachers list it opens.
    /// </summary>
    public static IQueryable<Guid> TeachersWithNoWayToJoin(IAppDbContext db, DateTime nowUtc) =>
        db.Sessions.Where(s => s.Status == SessionStatus.Scheduled && s.StartUtc > nowUtc && s.StartUtc <= nowUtc.AddDays(14)
                && s.MeetingUrl == null && s.Teacher!.Status != PersonStatus.Archived && s.Teacher.MeetingUrl == null)
            .Select(s => s.TeacherId).Distinct();

    public static bool CanStillBeJoined(SessionStatus status, DateTime endUtc, DateTime nowUtc) =>
        status == SessionStatus.Live || (status == SessionStatus.Scheduled && endUtc > nowUtc.AddMinutes(-30));

    public async Task<IReadOnlyList<ScheduleChangeDto>> HistoryAsync(Guid id, CancellationToken ct)
    {
        var s = await access.GetVisibleSessionAsync(id, ct);
        var canManage = access.CanManageSession(s);
        return await db.SessionChanges.Where(c => c.SessionId == id)
            .Where(c => canManage || c.ChangeType == ScheduleChangeType.Rescheduled || c.ChangeType == ScheduleChangeType.Cancelled || c.ChangeType == ScheduleChangeType.Restored)
            .OrderByDescending(c => c.ChangedAtUtc)
            .Select(c => new ScheduleChangeDto(c.ChangedAtUtc, c.ChangeType, c.PreviousStartUtc, c.NewStartUtc,
                c.StudentId == null ? null : db.Users.Where(u => u.Id == c.StudentId).Select(u => u.FullName).FirstOrDefault(),
                c.Reason, db.Users.Where(u => u.Id == c.ChangedByUserId).Select(u => u.FullName).FirstOrDefault() ?? "System"))
            .ToListAsync(ct);
    }

    // ---------------- Changes ----------------

    public async Task UpdateDetailsAsync(Guid id, UpdateSessionDetailsRequest r, CancellationToken ct)
    {
        var s = await access.GetManageableSessionAsync(id, ct);
        RowVersions.Apply(db, s, r.RowVersion);
        if (s.Status == SessionStatus.Cancelled) throw new DomainException("Cancelled sessions cannot be edited.", "invalid_session_state");
        if (r.SubjectId is { } subjectId && !await db.Subjects.AnyAsync(x => x.Id == subjectId, ct)) throw RequestValidationException.For("subjectId", "Subject not found.");
        if (r.ChapterId is { } chapterId && !await db.Chapters.AnyAsync(x => x.Id == chapterId && (r.SubjectId == null || x.SubjectId == r.SubjectId), ct))
            throw RequestValidationException.For("chapterId", "Chapter not found for this subject.");
        if (r.SubjectId != s.SubjectId) await access.EnsureTeachesSubjectAsync(r.SubjectId, "teach classes", ct);
        s.Title = Text.Required(r.Title, "title", 200);
        s.SubjectId = r.SubjectId;
        s.ChapterId = r.ChapterId;
        s.DeliveryMode = r.DeliveryMode;
        s.MeetingUrl = Text.OptionalUrl(r.MeetingUrl, "meetingUrl");
        s.MeetingProvider = s.MeetingUrl is null ? MeetingProvider.None : MeetingProvider.Manual;
        s.Location = Text.Optional(r.Location, "location", 300);
        s.Objectives = Text.Optional(r.Objectives, "objectives", 4000);
        audit.Record("session.updated", "LearningSession", s.Id, s.Title);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<string>> RescheduleAsync(Guid id, RescheduleSessionRequest r, CancellationToken ct)
        => (await ChangeAsync(id, r, ct)).Warnings;

    /// <summary>
    /// Changes when a class happens (date, start, length) and, for admins, who teaches it. With
    /// <see cref="RescheduleSessionRequest.ApplyToLaterInSeries"/> the later classes of the same weekly plan on the same
    /// weekday get the same change. Clashes and the student's hours are checked for all of them first: all change, or none.
    /// </summary>
    /// <remarks>
    /// A weekly plan can hold classes of different teachers (one class may have been given away earlier), so the teacher is
    /// decided per class: the teacher named in the request for every class when one is named, otherwise each class keeps
    /// its own. Clashes, history, audit and notifications all follow that per-class teacher.
    /// </remarks>
    /// <summary>How long after a class ended its teacher may still move it (a forgotten reschedule, not a way back to a former student).</summary>
    public const int TeacherMovesPastClassDays = 7;

    public async Task<RescheduleSessionResponse> ChangeAsync(Guid id, RescheduleSessionRequest r, CancellationToken ct, bool sameTeacherOnly = false)
    {
        var s = await access.GetManageableSessionAsync(id, ct, includeParticipants: true);
        RowVersions.Apply(db, s, r.RowVersion);
        if (r.DurationMinutes is < 15 or > 720) throw RequestValidationException.For("durationMinutes", "Duration must be between 15 and 720 minutes.");
        if (!ZonedTime.TryFind(r.TimeZoneId, out _)) throw RequestValidationException.For("timeZoneId", "Choose a valid time zone.");
        // A class from long ago is not a teacher's to move: moved into the future it would count as a class that is
        // coming up and open the student's record again. The office moves it, or books a new class.
        if (!user.Has(Permissions.SessionsManageAll) && s.EndUtc < clock.UtcNow.AddDays(-TeacherMovesPastClassDays))
            throw new DomainException("This class was a while ago. Ask the office to move it, or to add a new class.", "class_in_past");
        var reason = Text.Optional(r.Reason, "reason", 500);
        var warnings = new List<string>();

        // This class, plus (when asked) the later classes of its weekly plan on the same weekday that the caller may change.
        var targets = new List<LearningSession> { s };
        var weekday = ZonedTime.ToLocal(s.StartUtc, r.TimeZoneId).DayOfWeek;
        if (r.ApplyToLaterInSeries && s.SeriesId is { } seriesId)
        {
            var later = (await db.Sessions.Include(x => x.Participants)
                .Where(x => x.SeriesId == seriesId && x.Id != s.Id && x.StartUtc > s.StartUtc && x.Status == SessionStatus.Scheduled)
                .OrderBy(x => x.StartUtc).ToListAsync(ct))
                // sameTeacherOnly: a class given to another teacher is on that teacher's calendar and is left alone.
                .Where(x => ZonedTime.ToLocal(x.StartUtc, r.TimeZoneId).DayOfWeek == weekday && (!sameTeacherOnly || x.TeacherId == s.TeacherId)).ToList();
            targets.AddRange(later.Where(access.CanManageSession));
            if (later.Count(x => !access.CanManageSession(x)) is var skipped and > 0)
                warnings.Add(skipped == 1 ? "1 later class belongs to another teacher and was not changed." : $"{skipped} later classes belong to another teacher and were not changed.");
        }
        var targetIds = targets.Select(t => t.Id).ToList();

        // Another teacher: the admin's decision only, and only someone who is working at the centre now.
        Teacher? named = null;
        if (r.TeacherId is { } wanted && targets.Any(t => t.TeacherId != wanted))
        {
            if (!user.Has(Permissions.SessionsManageAll)) throw new ForbiddenException("Only an admin can give a class to another teacher.");
            named = await db.Teachers.Include(t => t.User).FirstOrDefaultAsync(t => t.Id == wanted, ct)
                    ?? throw RequestValidationException.For("teacherId", "Teacher not found.");
            if (named.Status != PersonStatus.Active) throw RequestValidationException.For("teacherId", "Choose a teacher who is active.");
        }

        // Another subject: anyone who may change the class, but a teacher only into a subject they teach.
        Subject? subject = null;
        if (r.SubjectId is { } wantedSubject && targets.Any(t => t.SubjectId != wantedSubject))
        {
            subject = await db.Subjects.FirstOrDefaultAsync(x => x.Id == wantedSubject, ct) ?? throw RequestValidationException.For("subjectId", "Subject not found.");
            if (subject.Status != CatalogStatus.Active) throw RequestValidationException.For("subjectId", "Choose a subject that is in use.");
            await access.EnsureTeachesSubjectAsync(wantedSubject, "teach classes", ct);
        }

        var dayShift = r.LocalDate.DayNumber - DateOnly.FromDateTime(ZonedTime.ToLocal(s.StartUtc, r.TimeZoneId)).DayNumber;
        var moves = targets.Select(t =>
        {
            var date = DateOnly.FromDateTime(ZonedTime.ToLocal(t.StartUtc, r.TimeZoneId)).AddDays(dayShift);
            var zoned = ZonedTime.ToUtc(date, r.LocalStartTime, r.TimeZoneId);
            return (Session: t, Start: zoned.Utc, End: zoned.Utc.AddMinutes(r.DurationMinutes), Teacher: named?.Id ?? t.TeacherId, zoned.Resolution);
        }).ToList();

        // The moved classes must not land on each other (one of them may have been moved by hand before).
        for (var i = 0; i < moves.Count; i++)
            for (var j = i + 1; j < moves.Count; j++)
                if (moves[i].Start < moves[j].End && moves[j].Start < moves[i].End)
                    throw new DomainException($"Two of these classes would be at the same time ({DescribeLocal(moves[i].Start, r.TimeZoneId)}). Change them one by one.", "classes_overlap");

        var studentIds = targets.SelectMany(t => t.Participants).Where(p => p.Status == ParticipantStatus.Active).Select(p => p.StudentId).Distinct().ToList();
        // A class cannot be moved for someone who was deleted (that would put them back on the calendar).
        var teacherIds = moves.Select(m => m.Teacher).Distinct().ToList();
        if (await db.Teachers.AnyAsync(t => teacherIds.Contains(t.Id) && t.Status == PersonStatus.Archived, ct))
            throw new DomainException("This class's teacher was deleted. It cannot be moved.", "person_deleted");
        if (studentIds.Count > 0 && !await db.Students.AnyAsync(x => studentIds.Contains(x.Id) && x.Status != PersonStatus.Archived, ct))
            throw new DomainException("This class's student was deleted. It cannot be moved.", "person_deleted");

        // Clashes are looked up per teacher: each class is checked against the calendar of whoever will teach it.
        var conflicts = new List<ScheduleConflictDto>();
        foreach (var group in moves.GroupBy(m => m.Teacher))
        {
            var groupStudents = group.SelectMany(m => m.Session.Participants).Where(p => p.Status == ParticipantStatus.Active).Select(p => p.StudentId).Distinct().ToList();
            conflicts.AddRange(await FindConflictsAsync(group.Key, groupStudents, group.Select(m => (m.Start, m.End)).ToList(), targetIds, ct));
        }
        ThrowIfConflicts(conflicts.DistinctBy(c => (c.Kind, c.PersonId, c.SessionId)).ToList(), r.AcknowledgeConflicts);
        var slots = moves.Select(m => (m.Start, m.End)).ToList();
        if (moves.Sum(m => (m.End - m.Start).Ticks) > targets.Sum(t => (t.EndUtc - t.StartUtc).Ticks)) await hours.EnsureFitsAsync(studentIds, slots, targetIds, ct);

        // People involved, read once: names for the history, time zones for "in your time" notifications.
        var peopleIds = targets.Select(t => t.TeacherId).Concat(teacherIds).Distinct().ToList();
        var people = await db.Users.Where(u => peopleIds.Contains(u.Id)).Select(u => new { u.Id, u.FullName, u.TimeZoneId }).ToDictionaryAsync(u => u.Id, ct);
        string NameOf(Guid userId) => people.TryGetValue(userId, out var u) ? u.FullName : "Previous teacher";
        string ZoneOf(Guid userId) => people.TryGetValue(userId, out var u) && ZonedTime.TryFind(u.TimeZoneId, out _) ? u.TimeZoneId : r.TimeZoneId;

        var movedInTime = new List<(LearningSession Session, Guid Teacher)>();
        var givenAway = new List<(LearningSession Session, Guid From, Guid To)>();
        foreach (var m in moves)
        {
            var t = m.Session;
            if (m.Start != t.StartUtc || m.End != t.EndUtc)
            {
                await VideoService.PinUnlockedAsync(db, t, clock.UtcNow, ct);
                // The class keeps the time zone it was booked in: the person changing it only typed the time in their own.
                var change = t.Reschedule(m.Start, m.End, t.TimeZoneId, reason, user.UserId, clock.UtcNow);
                db.SessionChanges.Add(change);
                audit.Record("session.rescheduled", "LearningSession", t.Id, $"{change.PreviousStartUtc:u} -> {change.NewStartUtc:u}");
                movedInTime.Add((t, m.Teacher));
            }
            if (m.Teacher != t.TeacherId)
            {
                var from = t.TeacherId;
                var who = $"{NameOf(from)} → {NameOf(m.Teacher)}";
                var text = reason is null ? who : $"{who}. {reason}";
                db.SessionChanges.Add(t.ChangeTeacher(m.Teacher, text.Length > 500 ? text[..500] : text, user.UserId, clock.UtcNow));
                audit.Record("session.teacher_changed", "LearningSession", t.Id, $"{from} -> {m.Teacher}");
                givenAway.Add((t, from, m.Teacher));
            }
        }
        var newSubject = new List<LearningSession>();
        if (subject is not null)
        {
            var oldIds = targets.Where(t => t.SubjectId is not null && t.SubjectId != subject.Id).Select(t => t.SubjectId!.Value).Distinct().ToList();
            var oldNames = await db.Subjects.Where(x => oldIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            foreach (var t in targets.Where(t => t.SubjectId != subject.Id))
            {
                var old = t.SubjectId is { } o && oldNames.TryGetValue(o, out var n) ? n : null;
                var what = $"{old ?? "No subject"} → {subject.Name}";
                var text = reason is null ? what : $"{what}. {reason}";
                db.SessionChanges.Add(t.ChangeSubject(subject.Id, subject.CourseId, old, subject.Name, text.Length > 500 ? text[..500] : text, user.UserId, clock.UtcNow));
                audit.Record("session.subject_changed", "LearningSession", t.Id, what);
                newSubject.Add(t);
            }
            // Said, not refused: a substitute may take a class in a subject that is not on their profile.
            var finalTeachers = moves.Where(m => newSubject.Contains(m.Session)).Select(m => m.Teacher).Distinct().ToList();
            var listed = await db.TeacherSubjects.Where(x => x.SubjectId == subject.Id && finalTeachers.Contains(x.TeacherId)).Select(x => x.TeacherId).ToListAsync(ct);
            foreach (var teacherId in finalTeachers.Except(listed))
                warnings.Add($"{NameOf(teacherId)} is not listed as a teacher of {subject.Name}.");
        }
        var changedIds = movedInTime.Select(x => x.Session.Id).Concat(givenAway.Select(x => x.Session.Id)).Concat(newSubject.Select(x => x.Id)).Distinct().ToList();
        if (changedIds.Count == 0) return new RescheduleSessionResponse(warnings, 0);

        // A student's pending postpone/reschedule request follows the class to its new teacher, who answers it now.
        if (givenAway.Count > 0)
        {
            var movedIds = givenAway.Select(g => g.Session.Id).ToList();
            foreach (var request in await db.ClassChangeRequests.Where(q => movedIds.Contains(q.SessionId) && q.Status == ClassChangeStatus.Pending).ToListAsync(ct))
                request.TeacherId = givenAway.First(g => g.Session.Id == request.SessionId).To;
        }

        // Notifications. The key carries the moment of the change: the same class can be changed again later, and each
        // change must be told (a key without it would silently drop the second one).
        var stamp = clock.UtcNow.Ticks;
        static string Count(int n) => n == 1 ? "1 class" : $"{n} classes";
        var firstChanged = moves.First(m => changedIds.Contains(m.Session.Id));
        var more = changedIds.Count > 1 ? $" and {Count(changedIds.Count - 1)} after it" : "";
        var newTeacherText = givenAway.Count > 0 ? $" Teacher: {NameOf(givenAway[0].To)}." : "";
        await notify.NotifyAsync(await notify.WithGuardiansAsync(studentIds, ct), NotificationType.SessionRescheduled,
            movedInTime.Count > 0 ? $"Class rescheduled: {s.Title}" : givenAway.Count > 0 ? $"New teacher for your class: {s.Title}" : $"Subject changed: {s.Title}",
            $"{(movedInTime.Count > 0 ? "Now " : "")}{DescribeLocal(firstChanged.Start, firstChanged.Session.TimeZoneId)}{more}.{newTeacherText}{(newSubject.Count > 0 ? $" Subject: {subject!.Name}." : "")}", $"/sessions/{firstChanged.Session.Id}",
            $"session-changed:{s.Id}:{stamp}", ct);
        foreach (var lost in givenAway.GroupBy(g => g.From).Where(g => g.Key != user.UserId))
            await notify.NotifyAsync([lost.Key], NotificationType.SessionCancelled, $"{(lost.Count() == 1 ? "Class" : "Classes")} given to another teacher: {s.Title}",
                $"{Count(lost.Count())}, from {DescribeLocal(moves.First(m => m.Session.Id == lost.First().Session.Id).Start, ZoneOf(lost.Key))}, now with {NameOf(lost.First().To)}.",
                "/sessions", $"session-teacher-left:{s.Id}:{stamp}", ct);
        foreach (var gained in givenAway.GroupBy(g => g.To).Where(g => g.Key != user.UserId))
            await notify.NotifyAsync([gained.Key], NotificationType.SessionScheduled, gained.Count() == 1 ? $"New class for you: {s.Title}" : $"New classes for you: {s.Title}",
                $"{Count(gained.Count())}, from {DescribeLocal(moves.First(m => m.Session.Id == gained.First().Session.Id).Start, ZoneOf(gained.Key))}.",
                $"/sessions/{gained.First().Session.Id}", $"session-assigned:{s.Id}:{stamp}", ct);
        // The office moved a teacher's class (and it stays theirs): the teacher is told too, in their own time.
        var gainedIds = givenAway.Select(g => g.Session.Id).ToHashSet();
        foreach (var kept in movedInTime.Where(x => !gainedIds.Contains(x.Session.Id) && x.Teacher != user.UserId).GroupBy(x => x.Teacher))
            await notify.NotifyAsync([kept.Key], NotificationType.SessionRescheduled, $"Class rescheduled: {s.Title}",
                $"Now {DescribeLocal(kept.First().Session.StartUtc, ZoneOf(kept.Key))}{(kept.Count() > 1 ? $" and {Count(kept.Count() - 1)} after it" : "")}.",
                $"/sessions/{kept.First().Session.Id}", $"session-rescheduled-teacher:{s.Id}:{stamp}", ct);
        // The office changed only the subject of a teacher's class: the teacher is told that too.
        var movedIdSet = movedInTime.Select(x => x.Session.Id).ToHashSet();
        foreach (var same in newSubject.Where(x => !gainedIds.Contains(x.Id) && !movedIdSet.Contains(x.Id) && x.TeacherId != user.UserId).GroupBy(x => x.TeacherId))
            await notify.NotifyAsync([same.Key], NotificationType.SessionRescheduled, $"Subject changed: {s.Title}",
                $"{subject!.Name}, {DescribeLocal(same.First().StartUtc, ZoneOf(same.Key))}{(same.Count() > 1 ? $" and {Count(same.Count() - 1)} after it" : "")}.",
                $"/sessions/{same.First().Id}", $"session-subject-teacher:{s.Id}:{stamp}", ct);
        await db.SaveChangesAsync(ct);

        if (moves.Any(m => m.Resolution != LocalTimeResolution.Exact)) warnings.Add("A local time was adjusted for daylight saving.");
        return new RescheduleSessionResponse(warnings, changedIds.Count);
    }

    public async Task<int> CancelAsync(Guid id, CancelSessionRequest r, CancellationToken ct)
    {
        var s = await access.GetManageableSessionAsync(id, ct, includeParticipants: true);
        var reason = Text.Required(r.Reason, "reason", 500);
        if (!Enum.IsDefined(r.Kind)) throw RequestValidationException.For("kind", "Choose why the class is cancelled.");
        var targets = new List<LearningSession> { s };
        if (r.CancelFutureSeriesOccurrences && s.SeriesId is { } seriesId)
        {
            // A weekly plan can hold classes that were given to another teacher: a teacher cancels only their own.
            var later = await db.Sessions.Include(x => x.Participants)
                .Where(x => x.SeriesId == seriesId && x.Id != s.Id && x.StartUtc > s.StartUtc && x.Status == SessionStatus.Scheduled)
                .ToListAsync(ct);
            if (r.SameWeekdayOnly)
            {
                // "Later Thursdays": the weekday as the person cancelling sees it, like a change of time does.
                var zone = ZonedTime.TryFind(r.TimeZoneId ?? "", out _) ? r.TimeZoneId! : s.TimeZoneId;
                var weekday = ZonedTime.ToLocal(s.StartUtc, zone).DayOfWeek;
                later = later.Where(x => ZonedTime.ToLocal(x.StartUtc, zone).DayOfWeek == weekday).ToList();
            }
            targets.AddRange(later.Where(access.CanManageSession));
            // The plan is over only when nothing of it is left.
            if (!r.SameWeekdayOnly && later.All(access.CanManageSession))
            {
                var series = await db.SessionSeries.FirstAsync(x => x.Id == seriesId, ct);
                series.IsActive = false;
            }
        }
        // One moment for all of them: it is how "cancelled together" is known when they are put back.
        var cancelledAt = clock.UtcNow;
        var group = Guid.NewGuid();
        foreach (var t in targets) db.SessionChanges.Add(t.Cancel(reason, user.UserId, cancelledAt, r.Kind, group));
        // Unresolved doubts scheduled for these classes must be carried forward again (one update for the whole series).
        var cancelledIds = targets.Select(t => t.Id).ToList();
        await db.Doubts.Where(d => d.FollowUpSessionId != null && cancelledIds.Contains(d.FollowUpSessionId.Value))
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.FollowUpSessionId, (Guid?)null), ct);
        audit.Record("session.cancelled", "LearningSession", s.Id, $"{targets.Count} session(s), {r.Kind}: {reason}");
        var studentIds = targets.SelectMany(t => t.Participants).Where(p => p.Status == ParticipantStatus.Active).Select(p => p.StudentId);
        await notify.NotifyAsync(await notify.WithGuardiansAsync(studentIds, ct), NotificationType.SessionCancelled,
            $"Class cancelled: {s.Title}", targets.Count > 1 ? $"{targets.Count} sessions cancelled. Reason: {reason}" : $"{DescribeLocal(s.StartUtc, s.TimeZoneId)} — {reason}",
            $"/sessions/{s.Id}", $"session-cancelled:{s.Id}:{cancelledAt.Ticks}", ct);
        // The teacher is told when someone else (the office) cancels their class.
        foreach (var mine in targets.Where(t => t.TeacherId != user.UserId).GroupBy(t => t.TeacherId))
            await notify.NotifyAsync([mine.Key], NotificationType.SessionCancelled, $"Class cancelled: {s.Title}",
                mine.Count() > 1 ? $"{mine.Count()} classes cancelled. Reason: {reason}" : $"{DescribeLocal(mine.First().StartUtc, mine.First().TimeZoneId)} — {reason}",
                $"/sessions/{mine.First().Id}", $"session-cancelled-teacher:{mine.First().Id}:{cancelledAt.Ticks}", ct);
        await db.SaveChangesAsync(ct);
        return targets.Count;
    }

    /// <summary>What "this and later classes" would touch: the later classes of the weekly plan the caller may change.</summary>
    public async Task<SessionPlanDto> PlanAsync(Guid id, string? timeZoneId, CancellationToken ct)
    {
        var s = await access.GetManageableSessionAsync(id, ct);
        if (s.SeriesId is not { } seriesId) return new SessionPlanDto([]);
        var zone = ZonedTime.TryFind(timeZoneId ?? "", out _) ? timeZoneId! : s.TimeZoneId;
        var weekday = ZonedTime.ToLocal(s.StartUtc, zone).DayOfWeek;
        var later = await db.Sessions
            .Where(x => x.SeriesId == seriesId && x.Id != s.Id && x.StartUtc > s.StartUtc && x.Status == SessionStatus.Scheduled)
            .OrderBy(x => x.StartUtc).Take(400)
            .Select(x => new { Session = x, Subject = x.Subject != null ? x.Subject.Name : null, Teacher = x.Teacher!.User!.FullName })
            .ToListAsync(ct);
        return new SessionPlanDto(later.Where(x => access.CanManageSession(x.Session))
            .Select(x => new PlanClassDto(x.Session.Id, x.Session.StartUtc, x.Session.EndUtc, x.Subject, x.Teacher,
                ZonedTime.ToLocal(x.Session.StartUtc, zone).DayOfWeek == weekday)).ToList());
    }

    /// <summary>A student's cancelled classes that have not started yet, soonest first: each can be put back.</summary>
    public async Task<IReadOnlyList<CancelledClassDto>> CancelledAsync(Guid studentId, CancellationToken ct)
    {
        await access.EnsureCanViewStudentAsync(studentId, ct);
        var now = clock.UtcNow;
        var rows = await (await access.VisibleSessionsAsync(ct))
            .Where(x => x.Status == SessionStatus.Cancelled && x.StartUtc > now && x.Teacher!.Status != PersonStatus.Archived
                && x.Participants.Any(p => p.StudentId == studentId && p.Status == ParticipantStatus.Active))
            .OrderBy(x => x.StartUtc).Take(60)
            .Select(x => new { Session = x, Subject = x.Subject != null ? x.Subject.Name : null, Teacher = x.Teacher!.User!.FullName })
            .ToListAsync(ct);
        // "Cancelled with it" is counted over the whole plan, not only the rows listed, so the number is what a put-back does.
        var seriesIds = rows.Where(x => x.Session.SeriesId != null).Select(x => x.Session.SeriesId!.Value).Distinct().ToList();
        var mates = seriesIds.Count == 0 ? [] : await db.Sessions.AsNoTracking()
            .Where(x => x.SeriesId != null && seriesIds.Contains(x.SeriesId.Value) && x.Status == SessionStatus.Cancelled && x.StartUtc > now).ToListAsync(ct);
        var cancelledBy = await CancelledByAsync(rows.Select(x => x.Session.Id).Concat(mates.Select(m => m.Id)).Distinct().ToList(), ct);
        return rows.Select(x => new CancelledClassDto(x.Session.Id, x.Session.Title, x.Subject, x.Session.TeacherId, x.Teacher, x.Session.StartUtc, x.Session.EndUtc,
            x.Session.CancellationReason, x.Session.CancelledBecause, x.Session.CancelledAtUtc,
            mates.Count(o => o.Id != x.Session.Id && SameAction(o, x.Session) && MayRestore(o, cancelledBy)),
            MayRestore(x.Session, cancelledBy))).ToList();
    }

    /// <summary>For a cancelled class's own page: may the caller put it back, and how many classes were cancelled with it.</summary>
    public async Task<RestoreInfoDto> RestoreInfoAsync(Guid id, CancellationToken ct)
    {
        var s = await access.GetManageableSessionAsync(id, ct);
        var now = clock.UtcNow;
        if (s.Status != SessionStatus.Cancelled || s.StartUtc <= now) return new RestoreInfoDto(false, 0);
        var mates = await CancelledWithAsync(s, now, tracked: false, ct);
        var cancelledBy = await CancelledByAsync(mates.Select(m => m.Id).Append(s.Id).ToList(), ct);
        return new RestoreInfoDto(MayRestore(s, cancelledBy), mates.Count(m => MayRestore(m, cancelledBy)));
    }

    /// <summary>
    /// Classes cancelled in one action share a group id. Rows cancelled before the id existed are matched by plan, note,
    /// kind and (almost) the same moment, since they were stamped one by one.
    /// </summary>
    private static readonly TimeSpan SameActionWindow = TimeSpan.FromSeconds(5);
    private static bool SameAction(LearningSession a, LearningSession b)
    {
        if (a.SeriesId is null || a.SeriesId != b.SeriesId) return false;
        if (a.CancelGroupId is not null || b.CancelGroupId is not null) return a.CancelGroupId == b.CancelGroupId;
        return a.CancelledAtUtc is { } x && b.CancelledAtUtc is { } y && (x - y).Duration() <= SameActionWindow
            && a.CancellationReason == b.CancellationReason && a.CancelledBecause == b.CancelledBecause;
    }

    /// <summary>The other classes cancelled in the same action as <paramref name="s"/> that have not started yet.</summary>
    private async Task<List<LearningSession>> CancelledWithAsync(LearningSession s, DateTime now, bool tracked, CancellationToken ct)
    {
        if (s.SeriesId is not { } seriesId) return [];
        var q = db.Sessions.Include(x => x.Participants)
            .Where(x => x.SeriesId == seriesId && x.Id != s.Id && x.Status == SessionStatus.Cancelled && x.StartUtc > now);
        if (!tracked) q = q.AsNoTracking();
        return (await q.OrderBy(x => x.StartUtc).ToListAsync(ct)).Where(x => SameAction(x, s)).ToList();
    }

    /// <summary>Who cancelled each class (its latest cancellation).</summary>
    private async Task<Dictionary<Guid, Guid>> CancelledByAsync(List<Guid> sessionIds, CancellationToken ct) =>
        (await db.SessionChanges.Where(c => sessionIds.Contains(c.SessionId) && c.ChangeType == ScheduleChangeType.Cancelled)
            .Select(c => new { c.SessionId, c.ChangedByUserId, c.ChangedAtUtc }).ToListAsync(ct))
        .GroupBy(c => c.SessionId).ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.ChangedAtUtc).First().ChangedByUserId);

    /// <summary>An admin puts back any class; a teacher only their own class that they cancelled themselves (not one the office cancelled).</summary>
    private bool MayRestore(LearningSession s, Dictionary<Guid, Guid> cancelledBy) =>
        user.Has(Permissions.SessionsManageAll) || (access.CanManageSession(s) && cancelledBy.TryGetValue(s.Id, out var by) && by == user.UserId);

    /// <summary>
    /// Puts a cancelled class back as it was (same time, teacher, subject), and with <see cref="RestoreSessionRequest.WithOthers"/>
    /// the classes cancelled in the same action. It is booked again, so the same checks as a new class apply to all of
    /// them first: the people are still here, the teacher is free, the student is free (or it is confirmed) and the
    /// student's hours cover them. All are put back, or none.
    /// </summary>
    public async Task<RestoreSessionResponse> RestoreAsync(Guid id, RestoreSessionRequest r, CancellationToken ct)
    {
        var s = await access.GetManageableSessionAsync(id, ct, includeParticipants: true);
        if (s.Status != SessionStatus.Cancelled) throw new DomainException("This class is not cancelled.", "invalid_session_state");
        var now = clock.UtcNow;
        if (s.StartUtc <= now) throw new DomainException("This class's time has passed. Add a new class instead.", "class_in_past");
        var targets = new List<LearningSession> { s };
        if (r.WithOthers) targets.AddRange(await CancelledWithAsync(s, now, tracked: true, ct));
        var cancelledBy = await CancelledByAsync(targets.Select(t => t.Id).ToList(), ct);
        if (!MayRestore(s, cancelledBy)) throw new ForbiddenException("This class was cancelled by the office. Ask the office to put it back.");
        targets = targets.Where(t => MayRestore(t, cancelledBy)).ToList();
        // Putting a class back books it again: a teacher does that for their own students only, as for a new class.
        if (!user.Has(Permissions.SessionsManageAll))
            await access.EnsureMayBookAsync(targets.SelectMany(t => t.Participants.Select(p => p.StudentId)).Distinct().ToList(), "id", ct);
        var targetIds = targets.Select(t => t.Id).ToList();

        // The people must still be here: a class is never put back for someone who was deleted, has left or is on hold.
        var teacherIds = targets.Select(t => t.TeacherId).Distinct().ToList();
        if (await db.Teachers.AnyAsync(t => teacherIds.Contains(t.Id) && t.Status != PersonStatus.Active, ct))
            throw new DomainException("This class's teacher is no longer active. Add a new class with another teacher.", "person_inactive");
        if (targets.Any(t => !t.Participants.Any(p => p.Status == ParticipantStatus.Active)))
            throw new DomainException("This class has no student any more. Add a new class instead.", "class_without_student");
        // The subject must still be in use, and a teacher puts back only a class in a subject they teach (as for a new class).
        var subjectIds = targets.Where(t => t.SubjectId != null).Select(t => t.SubjectId!.Value).Distinct().ToList();
        if (await db.Subjects.AnyAsync(x => subjectIds.Contains(x.Id) && x.Status != CatalogStatus.Active, ct))
            throw new DomainException("This class's subject is no longer in use. Add a new class instead.", "subject_inactive");
        foreach (var subjectId in subjectIds) await access.EnsureTeachesSubjectAsync(subjectId, "put back classes", ct);
        var studentIds = targets.SelectMany(t => t.Participants).Where(p => p.Status == ParticipantStatus.Active).Select(p => p.StudentId).Distinct().ToList();
        var statuses = await db.Students.Where(x => studentIds.Contains(x.Id)).Select(x => x.Status).ToListAsync(ct);
        if (statuses.Any(x => x == PersonStatus.OnHold)) throw new DomainException("This student is on hold. Set them Active again to put the class back.", "student_on_hold");
        if (statuses.Any(x => x != PersonStatus.Active)) throw new DomainException("This class's student is no longer active. It cannot be put back.", "person_inactive");

        var conflicts = new List<ScheduleConflictDto>();
        foreach (var group in targets.GroupBy(t => t.TeacherId))
        {
            var groupStudents = group.SelectMany(t => t.Participants).Where(p => p.Status == ParticipantStatus.Active).Select(p => p.StudentId).Distinct().ToList();
            conflicts.AddRange(await FindConflictsAsync(group.Key, groupStudents, group.Select(t => (t.StartUtc, t.EndUtc)).ToList(), targetIds, ct));
        }
        ThrowIfConflicts(conflicts.DistinctBy(c => (c.Kind, c.PersonId, c.SessionId)).ToList(), r.AcknowledgeConflicts);
        await hours.EnsureFitsAsync(studentIds, targets.Select(t => (t.StartUtc, t.EndUtc)).ToList(), [], ct);

        foreach (var t in targets) db.SessionChanges.Add(t.Restore(user.UserId, now));
        if (s.SeriesId is { } plan && await db.SessionSeries.FirstOrDefaultAsync(x => x.Id == plan, ct) is { } series) series.IsActive = true;
        audit.Record("session.restored", "LearningSession", s.Id, $"{targets.Count} session(s)");
        var stamp = now.Ticks;
        await notify.NotifyAsync(await notify.WithGuardiansAsync(studentIds, ct), NotificationType.SessionScheduled,
            $"Class is on again: {s.Title}", targets.Count > 1 ? $"{targets.Count} classes are back on your timetable, from {DescribeLocal(s.StartUtc, s.TimeZoneId)}." : $"{DescribeLocal(s.StartUtc, s.TimeZoneId)} is back on your timetable.",
            $"/sessions/{s.Id}", $"session-restored:{s.Id}:{stamp}", ct);
        foreach (var mine in targets.Where(t => t.TeacherId != user.UserId).GroupBy(t => t.TeacherId))
            await notify.NotifyAsync([mine.Key], NotificationType.SessionScheduled, $"Class is on again: {s.Title}",
                mine.Count() > 1 ? $"{mine.Count()} classes are back on your timetable, from {DescribeLocal(mine.First().StartUtc, mine.First().TimeZoneId)}." : $"{DescribeLocal(mine.First().StartUtc, mine.First().TimeZoneId)} is back on your timetable.",
                $"/sessions/{mine.First().Id}", $"session-restored-teacher:{mine.First().Id}:{stamp}", ct);
        await db.SaveChangesAsync(ct);
        return new RestoreSessionResponse(targets.Count);
    }

    private static readonly TimeSpan LiveOpensBefore = TimeSpan.FromMinutes(15);

    public async Task SetStatusAsync(Guid id, SetSessionStatusRequest r, CancellationToken ct)
    {
        var s = await access.GetManageableSessionAsync(id, ct);
        // A class that has not begun cannot be finished: completed classes are what teachers are paid for.
        if (r.Status == SessionStatus.Completed && s.StartUtc > clock.UtcNow)
            throw new DomainException("This class has not started yet. It can be marked as completed once it has begun.", "class_not_started");
        if (r.Status == SessionStatus.Live && (s.StartUtc > clock.UtcNow.Add(LiveOpensBefore) || s.EndUtc <= clock.UtcNow))
            throw new DomainException("A class can be marked as live from 15 minutes before it starts until it ends.", "class_not_on_now");
        var before = s.Status;
        s.SetStatus(r.Status);
        audit.Record("session.status", "LearningSession", s.Id, $"{before} → {r.Status}");
        await db.SaveChangesAsync(ct);
    }

    public async Task AddParticipantAsync(Guid id, AddParticipantRequest r, CancellationToken ct)
    {
        var s = await access.GetManageableSessionAsync(id, ct, includeParticipants: true);
        if (s.Status is SessionStatus.Cancelled or SessionStatus.Completed) throw new DomainException("Participants cannot be changed after a session ends or is cancelled.", "invalid_session_state");
        var student = await db.Students.Include(x => x.User).FirstOrDefaultAsync(x => x.Id == r.StudentId, ct) ?? throw RequestValidationException.For("studentId", "Student not found.");
        if (student.Status == PersonStatus.OnHold) throw RequestValidationException.For("studentId", "This student is on hold. Set them Active again to add them to classes.");
        if (student.Status != PersonStatus.Active) throw RequestValidationException.For("studentId", "This student is not active.");
        await access.EnsureMayBookAsync([student.Id], "studentId", ct);
        var existing = s.Participants.FirstOrDefault(p => p.StudentId == student.Id);
        if (existing?.Status == ParticipantStatus.Active) throw new ConflictException("The student is already a participant.", "duplicate_participant");
        var activeAfter = s.Participants.Count(p => p.Status == ParticipantStatus.Active) + 1;
        LearningSession.ValidateShape(s.SessionType, s.BatchId, activeAfter);
        var conflicts = await FindConflictsAsync(Guid.Empty, [student.Id], [(s.StartUtc, s.EndUtc)], [s.Id], ct);
        if (conflicts.Count > 0) throw new ConflictException($"{student.User!.FullName} already has a session at this time.", "student_conflict", conflicts);
        if (s.Status is SessionStatus.Scheduled or SessionStatus.Live) await hours.EnsureFitsAsync([student.Id], [(s.StartUtc, s.EndUtc)], [], ct);

        if (existing is not null) { existing.Status = ParticipantStatus.Active; existing.RemovedAtUtc = null; existing.RemovalReason = null; }
        else s.Participants.Add(new SessionParticipant { TenantId = s.TenantId, SessionId = s.Id, StudentId = student.Id });
        db.SessionChanges.Add(new SessionScheduleChange { TenantId = s.TenantId, SessionId = s.Id, ChangeType = ScheduleChangeType.ParticipantAdded, StudentId = student.Id, ChangedByUserId = user.UserId, ChangedAtUtc = clock.UtcNow });
        audit.Record("session.participant_added", "LearningSession", s.Id, student.User!.FullName);
        await notify.NotifyAsync(await notify.WithGuardiansAsync([student.Id], ct), NotificationType.SessionScheduled,
            $"Added to class: {s.Title}", DescribeLocal(s.StartUtc, s.TimeZoneId), $"/sessions/{s.Id}", $"participant-added:{s.Id}:{student.Id}:{clock.UtcNow:yyyyMMddHHmm}", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task RemoveParticipantAsync(Guid id, Guid studentId, RemoveParticipantRequest r, CancellationToken ct)
    {
        var s = await access.GetManageableSessionAsync(id, ct, includeParticipants: true);
        if (s.Status is SessionStatus.Cancelled or SessionStatus.Completed) throw new DomainException("Participants cannot be changed after a session ends or is cancelled.", "invalid_session_state");
        var p = s.Participants.FirstOrDefault(x => x.StudentId == studentId && x.Status == ParticipantStatus.Active) ?? throw new NotFoundException("Participant");
        if (s.SessionType == SessionType.OneToOne) throw new DomainException("A one-to-one session needs its student. Cancel the session instead.", "one_to_one_student_count");
        LearningSession.ValidateShape(s.SessionType, s.BatchId, s.Participants.Count(x => x.Status == ParticipantStatus.Active) - 1);
        p.Status = ParticipantStatus.Removed;
        p.RemovedAtUtc = clock.UtcNow;
        p.RemovalReason = Text.Required(r.Reason, "reason", 500);
        db.SessionChanges.Add(new SessionScheduleChange { TenantId = s.TenantId, SessionId = s.Id, ChangeType = ScheduleChangeType.ParticipantRemoved, StudentId = studentId, Reason = p.RemovalReason, ChangedByUserId = user.UserId, ChangedAtUtc = clock.UtcNow });
        audit.Record("session.participant_removed", "LearningSession", s.Id, $"{studentId}: {p.RemovalReason}");
        await db.SaveChangesAsync(ct);
    }

    // ---------------- Agenda & class preparation ----------------

    public async Task<IReadOnlyList<AgendaItemDto>> AgendaAsync(Guid id, CancellationToken ct)
    {
        var s = await access.GetManageableSessionAsync(id, ct);
        return await db.AgendaItems.Where(a => a.SessionId == s.Id).OrderBy(a => a.SortOrder)
            .Select(a => new AgendaItemDto(a.Id, a.Kind, a.DoubtId, a.Title, a.IsDiscussed,
                a.DoubtId == null ? null : db.Doubts.Where(d => d.Id == a.DoubtId).Select(d => d.Student!.User!.FullName).FirstOrDefault()))
            .ToListAsync(ct);
    }

    public async Task<Guid> AddAgendaItemAsync(Guid id, AddAgendaItemRequest r, CancellationToken ct)
    {
        var s = await access.GetManageableSessionAsync(id, ct);
        var order = await db.AgendaItems.Where(a => a.SessionId == s.Id).Select(a => (int?)a.SortOrder).MaxAsync(ct) ?? 0;
        var item = new SessionAgendaItem { SessionId = s.Id, Kind = AgendaItemKind.Topic, Title = Text.Required(r.Title, "title", 300), SortOrder = order + 1 };
        db.AgendaItems.Add(item);
        await db.SaveChangesAsync(ct);
        return item.Id;
    }

    public async Task<ClassPreparationDto> PreparationAsync(Guid id, CancellationToken ct)
    {
        var detail = await GetAsync(id, ct);
        if (!detail.CanManage) throw new ForbiddenException();
        var agenda = await AgendaAsync(id, ct);
        var studentIds = detail.Participants.Where(p => p.Status == ParticipantStatus.Active).Select(p => p.StudentId).ToList();
        var since = clock.UtcNow.AddDays(-30);

        var openDoubts = await db.Doubts
            .Where(d => studentIds.Contains(d.StudentId) && Domain.Doubts.Doubt.Unresolved.Contains(d.Status)
                        && (d.AssignedTeacherId == detail.TeacherId || d.FollowUpSessionId == id || 
                            // the subject's other open doubts, unless another teacher has taken them
                            (detail.SubjectId != null && d.SubjectId == detail.SubjectId && (d.AssignedTeacherId == null || d.AssignedTeacherId == detail.TeacherId))))
            .OrderBy(d => d.CreatedAtUtc).Take(50)
            .Select(Doubts.DoubtService.ListProjection(db)).ToListAsync(ct);

        var students = new List<PrepStudentDto>();
        foreach (var p in detail.Participants.Where(p => p.Status == ParticipantStatus.Active))
        {
            var missed = await db.Attendance.CountAsync(a => a.StudentId == p.StudentId && a.Status == AttendanceStatus.Absent && a.Session!.StartUtc >= since && a.Session.TeacherId == detail.TeacherId, ct);
            var pending = await db.AssignmentRecipients.CountAsync(ar => ar.StudentId == p.StudentId
                && db.Assignments.Any(a => a.Id == ar.AssignmentId && a.TeacherId == detail.TeacherId && a.Status == Domain.Assignments.AssignmentStatus.Published)
                && !db.Submissions.Any(sub => sub.AssignmentId == ar.AssignmentId && sub.StudentId == p.StudentId && sub.Status != Domain.Assignments.SubmissionStatus.Draft), ct);
            var doubts = openDoubts.Count(d => d.StudentName == p.StudentName);
            students.Add(new PrepStudentDto(p.StudentId, p.StudentName, missed, pending, doubts));
        }
        return new ClassPreparationDto(detail, agenda, openDoubts, students);
    }

    // ---------------- Availability ----------------

    public async Task<IReadOnlyList<AvailabilityDto>> AvailabilityAsync(Guid teacherId, CancellationToken ct)
    {
        if (!access.IsAdmin && teacherId != user.UserId) throw new ForbiddenException();
        return await db.TeacherAvailability.Where(a => a.TeacherId == teacherId).OrderBy(a => a.DayOfWeek).ThenBy(a => a.StartLocalTime)
            .Select(a => new AvailabilityDto(a.Id, a.DayOfWeek, a.StartLocalTime, a.EndLocalTime, a.TimeZoneId)).ToListAsync(ct);
    }

    public async Task SaveAvailabilityAsync(Guid teacherId, SaveAvailabilityRequest r, CancellationToken ct)
    {
        if (!access.IsAdmin && teacherId != user.UserId) throw new ForbiddenException();
        if (!await db.Teachers.AnyAsync(t => t.Id == teacherId, ct)) throw new NotFoundException("Teacher");
        if (!ZonedTime.TryFind(r.TimeZoneId, out _)) throw RequestValidationException.For("timeZoneId", "Choose a valid time zone.");
        if (r.Slots.Count > 50) throw RequestValidationException.For("slots", "Too many availability slots.");
        foreach (var slot in r.Slots)
            if (slot.EndLocalTime <= slot.StartLocalTime) throw RequestValidationException.For("slots", "Each slot must end after it starts.");
        foreach (var day in r.Slots.GroupBy(s => s.DayOfWeek))
        {
            var ordered = day.OrderBy(s => s.StartLocalTime).ToList();
            for (var i = 1; i < ordered.Count; i++)
                if (ordered[i].StartLocalTime < ordered[i - 1].EndLocalTime) throw RequestValidationException.For("slots", $"Slots on {day.Key} overlap.");
        }
        await db.TeacherAvailability.Where(a => a.TeacherId == teacherId).ExecuteDeleteAsync(ct);
        foreach (var slot in r.Slots)
            db.TeacherAvailability.Add(new TeacherAvailability { TeacherId = teacherId, DayOfWeek = slot.DayOfWeek, StartLocalTime = slot.StartLocalTime, EndLocalTime = slot.EndLocalTime, TimeZoneId = r.TimeZoneId });
        await db.SaveChangesAsync(ct);
    }

    // ---------------- Calendar export ----------------

    public async Task<string> ExportIcsAsync(CancellationToken ct)
    {
        var sessions = await (await access.VisibleSessionsAsync(ct))
            .Where(s => s.EndUtc >= clock.UtcNow.AddDays(-30) && s.StartUtc <= clock.UtcNow.AddDays(180))
            .OrderBy(s => s.StartUtc).Take(1000)
            .Select(s => new { s.Id, s.Title, s.StartUtc, s.EndUtc, s.Status, s.Location, MeetingUrl = s.MeetingUrl ?? (s.Teacher!.Status == PersonStatus.Archived ? null : s.Teacher.MeetingUrl), Teacher = s.Teacher!.Status == PersonStatus.Archived ? DeletedPeople.TeacherName : s.Teacher.User!.FullName })
            .ToListAsync(ct);
        var sb = new StringBuilder();
        sb.Append("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//BellMates//Calendar//EN\r\nCALSCALE:GREGORIAN\r\n");
        foreach (var s in sessions)
        {
            sb.Append("BEGIN:VEVENT\r\n");
            sb.Append($"UID:{s.Id}@studentsync\r\n");
            sb.Append($"DTSTAMP:{clock.UtcNow:yyyyMMdd'T'HHmmss'Z'}\r\n");
            sb.Append($"DTSTART:{s.StartUtc:yyyyMMdd'T'HHmmss'Z'}\r\n");
            sb.Append($"DTEND:{s.EndUtc:yyyyMMdd'T'HHmmss'Z'}\r\n");
            sb.Append($"SUMMARY:{IcsEscape(s.Title)}\r\n");
            sb.Append($"DESCRIPTION:{IcsEscape($"Teacher: {s.Teacher}" + (s.MeetingUrl is null || !CanStillBeJoined(s.Status, s.EndUtc, clock.UtcNow) ? "" : $"\nJoin: {s.MeetingUrl}"))}\r\n");
            if (s.Location is not null) sb.Append($"LOCATION:{IcsEscape(s.Location)}\r\n");
            if (s.Status == SessionStatus.Cancelled) sb.Append("STATUS:CANCELLED\r\n");
            sb.Append("END:VEVENT\r\n");
        }
        sb.Append("END:VCALENDAR\r\n");
        return sb.ToString();
    }

    private static string IcsEscape(string s) => s.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\n");

    public static string DescribeLocal(DateTime utc, string timeZoneId)
        => $"{ZonedTime.ToLocal(utc, timeZoneId):ddd d MMM yyyy, HH:mm} ({timeZoneId})";
}
