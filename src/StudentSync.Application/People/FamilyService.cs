using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Application.Content;
using StudentSync.Application.Fees;
using StudentSync.Contracts;
using StudentSync.Domain.Assessments;
using StudentSync.Domain.Common;
using StudentSync.Domain.Communication;
using StudentSync.Domain.Content;
using StudentSync.Domain.Identity;
using StudentSync.Domain.People;
using StudentSync.Domain.Scheduling;

namespace StudentSync.Application.People;

/// <summary>
/// The family side of the centre (owner decision 2026-12-29). A parent signs in to read about their own verified
/// child: classes to come, attendance, class reports and homework, monthly reports, hours left and fees to pay. They
/// change nothing about the child. A student or parent can rate a teacher once a month and ask the centre for another
/// teacher; a parent can ask to meet a teacher. The admin answers; nothing happens by itself.
/// </summary>
public sealed class FamilyService(IAppDbContext db, ICurrentUser user, AccessPolicy access, IClock clock, AuditService audit, NotificationService notify,
    FeeService fees, ClassReportService classReports, CentreService centre, PhotoUrls photos)
{
    /// <summary>Open requests a student may have at once, so the office is not flooded.</summary>
    public const int MaxOpenRequests = 3;
    /// <summary>A teacher counts as "the student's teacher" for this long after their last class together.</summary>
    private static readonly TimeSpan TeacherWindow = TimeSpan.FromDays(90);

    // ---------------- The parent's home ----------------

    public async Task<FamilyHomeDto> HomeAsync(Guid? childId, CancellationToken ct)
    {
        if (!access.IsParent) throw new ForbiddenException();
        var ids = await access.ChildIdsAsync(ct);
        if (childId is { } asked && !ids.Contains(asked)) throw new NotFoundException("Student");
        var children = await db.Students.Where(s => ids.Contains(s.Id)).OrderBy(s => s.User!.FullName)
            .Select(s => new LookupItem(s.Id, s.User!.FullName, s.StudentCode)).ToListAsync(ct);
        if ((childId ?? children.FirstOrDefault()?.Id) is not { } sid) return new FamilyHomeDto(children, null);

        var now = clock.UtcNow;
        var (_, zone) = await centre.GetAsync(ct);
        var child = await db.Students.Where(s => s.Id == sid).Select(s => new
        {
            Name = s.User!.FullName,
            Grade = db.GradeLevels.Where(g => g.Id == s.GradeLevelId).Select(g => g.Name).FirstOrDefault(),
        }).FirstAsync(ct);

        var mine = db.Sessions.Where(s => s.Participants.Any(p => p.StudentId == sid && p.Status == ParticipantStatus.Active));
        var next = await mine.Where(s => (s.Status == SessionStatus.Scheduled || s.Status == SessionStatus.Live) && s.EndUtc > now).OrderBy(s => s.StartUtc).Take(6)
            .Select(s => new FamilyClassDto(s.Id, s.Title, s.Subject!.Name, s.Teacher!.User!.FullName, s.StartUtc, s.EndUtc)).ToListAsync(ct);

        var today = DateOnly.FromDateTime(ZonedTime.ToLocal(now, zone));
        var monthStart = ZonedTime.ToUtc(new DateOnly(today.Year, today.Month, 1), TimeOnly.MinValue, zone).Utc;
        var marked = db.Attendance.Where(a => a.StudentId == sid && a.Session!.Status != SessionStatus.Cancelled);
        var month = await marked.Where(a => a.Session!.StartUtc >= monthStart).GroupBy(a => a.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var recent = await marked.OrderByDescending(a => a.Session!.StartUtc).Take(8)
            .Select(a => new FamilyAttendanceItemDto(a.SessionId, a.Session!.Title, a.Session.StartUtc, a.Status)).ToListAsync(ct);
        var attendance = new FamilyAttendanceDto(
            month.Where(m => m.Key is AttendanceStatus.Present or AttendanceStatus.Late).Sum(m => m.Count),
            month.Where(m => m.Key == AttendanceStatus.Absent).Sum(m => m.Count), recent);

        var reports = await db.ProgressReports.Where(r => r.StudentId == sid && r.Status == ProgressReportStatus.Sent).OrderByDescending(r => r.Month).Take(12)
            .Select(r => new ProgressReportDto(r.Id, r.StudentId, child.Name, (db.Teachers.Any(t => t.Id == r.TeacherId && t.Status == Domain.People.PersonStatus.Archived) ? DeletedPeople.TeacherName : db.Users.Where(u => u.Id == r.TeacherId).Select(u => u.FullName).FirstOrDefault() ?? "Teacher"),
                r.Month, r.ClassesAttended, r.ClassesMissed, r.HoursAttended, r.HoursLeft, r.AssignmentsGraded, r.AverageMarkPercent, r.Remark, r.Status.ToString(), r.SentAtUtc))
            .ToListAsync(ct);
        var results = await db.ExamAttempts.Where(a => a.StudentId == sid && a.Exam!.ResultsReleased && a.Status == AttemptStatus.Graded).OrderByDescending(a => a.SubmittedAtUtc).Take(6)
            .Select(a => new ExamResultItemDto(a.ExamId, a.Exam!.Title, a.SubmittedAtUtc, a.Score, a.Exam.Questions.Sum(q => q.Marks))).ToListAsync(ct);

        return new FamilyHomeDto(children, new FamilyChildDto(sid, child.Name, child.Grade, await MentorAsync(sid, ct), next,
            await fees.FamilySummaryAsync(sid, ct), attendance, await classReports.ForFamilyAsync(sid, 6, ct), await classReports.ChaptersAsync(sid, null, ct),
            reports, results, await TeachersAsync(sid, ct), await RequestsOfAsync(sid, ct)));
    }

    /// <summary>A student's own teachers: to rate them, ask for a change and read the centre's answers.</summary>
    public async Task<MyTeachersDto> MyTeachersAsync(CancellationToken ct)
    {
        if (!access.IsStudent) throw new ForbiddenException();
        return new MyTeachersDto(await MentorAsync(user.UserId, ct), await TeachersAsync(user.UserId, ct), await RequestsOfAsync(user.UserId, ct));
    }

    private async Task<FamilyMentorDto?> MentorAsync(Guid studentId, CancellationToken ct)
    {
        var m = await db.Students.Where(s => s.Id == studentId && s.MentorTeacherId != null)
            .Join(db.Teachers.Where(t => t.Status != PersonStatus.Archived), s => s.MentorTeacherId, t => t.Id, (s, t) => new { t.Id, t.User!.FullName, t.User.PhotoFileId })
            .FirstOrDefaultAsync(ct);
        return m is null ? null : new FamilyMentorDto(m.Id, m.FullName, photos.For(m.PhotoFileId));
    }

    /// <summary>Teachers the student has a class with from the last three months onwards (a deleted teacher is left out).</summary>
    private async Task<List<FamilyTeacherDto>> TeachersAsync(Guid studentId, CancellationToken ct)
    {
        var since = clock.UtcNow - TeacherWindow;
        var rows = await db.Sessions.Where(s => s.Status != SessionStatus.Cancelled && s.StartUtc >= since && s.Teacher!.Status != PersonStatus.Archived
                && s.Participants.Any(p => p.StudentId == studentId && p.Status == ParticipantStatus.Active))
            .Select(s => new { s.TeacherId, s.Teacher!.User!.FullName, s.Teacher.User.PhotoFileId, Subject = s.Subject!.Name }).Distinct().ToListAsync(ct);
        var month = await ThisMonthAsync(ct);
        var rated = await db.TeacherFeedback.Where(f => f.StudentId == studentId && f.ByUserId == user.UserId && f.Month == month)
            .ToDictionaryAsync(f => f.TeacherId, f => new { f.Rating, f.Comment }, ct);
        return rows.GroupBy(r => r.TeacherId).Select(g =>
        {
            var subjects = g.Select(x => x.Subject).Where(x => x is not null).Distinct().Order().ToList();
            var mine = rated.GetValueOrDefault(g.Key);
            return new FamilyTeacherDto(g.Key, g.First().FullName, photos.For(g.First().PhotoFileId), subjects.Count == 0 ? null : string.Join(", ", subjects), mine?.Rating, mine?.Comment);
        }).OrderBy(t => t.Name).ToList();
    }

    private async Task<DateOnly> ThisMonthAsync(CancellationToken ct)
    {
        var today = await centre.TodayAsync(ct);
        return new DateOnly(today.Year, today.Month, 1);
    }

    /// <summary>A family rates and asks only about a teacher of the student: one they had a class with lately or have one booked with.</summary>
    private async Task EnsureTeacherOfAsync(Guid studentId, Guid teacherId, CancellationToken ct)
    {
        if (!(await TeachersAsync(studentId, ct)).Any(t => t.TeacherId == teacherId))
            throw RequestValidationException.For("teacherId", "Choose one of the student's teachers.");
    }

    // ---------------- Rating a teacher ----------------

    /// <summary>One rating per teacher a month; rating again in the same month changes it.</summary>
    public async Task RateAsync(RateTeacherRequest r, CancellationToken ct)
    {
        access.Require(Permissions.FamilyUse);
        var studentId = await access.FamilyStudentAsync(r.StudentId, ct);
        if (r.Rating is < 1 or > 5) throw RequestValidationException.For("rating", "Choose 1 to 5 stars.");
        await EnsureTeacherOfAsync(studentId, r.TeacherId, ct);
        var month = await ThisMonthAsync(ct);
        var row = await db.TeacherFeedback.FirstOrDefaultAsync(f => f.StudentId == studentId && f.TeacherId == r.TeacherId && f.ByUserId == user.UserId && f.Month == month, ct);
        if (row is null) db.TeacherFeedback.Add(row = new TeacherFeedback { StudentId = studentId, TeacherId = r.TeacherId, ByUserId = user.UserId, Month = month });
        row.Rating = r.Rating;
        row.Comment = Text.Optional(r.Comment, "comment", 600);
        // The words stay out of the audit trail: they are the family's, and the admin reads them on the feedback page.
        audit.Record("teacher_feedback.saved", "Teacher", r.TeacherId, $"{r.Rating} of 5");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Ratings for the admin: each teacher's average over all time, and the latest ratings with their comments.</summary>
    public async Task<TeacherFeedbackSummaryDto> FeedbackAsync(Guid? teacherId, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var month = await ThisMonthAsync(ct);
        // A deleted teacher or student is off every working screen, their ratings included.
        var q = db.TeacherFeedback.Where(f => db.Teachers.Any(t => t.Id == f.TeacherId && t.Status != PersonStatus.Archived)
                                              && db.Students.Any(s => s.Id == f.StudentId && s.Status != PersonStatus.Archived));
        var teachers = await q.GroupBy(f => f.TeacherId).Select(g => new { g.Key, Average = g.Average(x => (decimal)x.Rating), Count = g.Count(), Month = g.Count(x => x.Month == month) }).ToListAsync(ct);
        var names = await db.Users.Where(u => teachers.Select(t => t.Key).Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        if (teacherId is { } only) q = q.Where(f => f.TeacherId == only);
        var latest = await q.OrderByDescending(f => f.UpdatedAtUtc ?? f.CreatedAtUtc).Take(100)
            .Select(f => new TeacherFeedbackItemDto(f.Id, f.TeacherId, db.Users.Where(u => u.Id == f.TeacherId).Select(u => u.FullName).FirstOrDefault() ?? "Teacher",
                f.StudentId, db.Users.Where(u => u.Id == f.StudentId).Select(u => u.FullName).FirstOrDefault() ?? "Student",
                db.Users.Where(u => u.Id == f.ByUserId).Select(u => u.FullName).FirstOrDefault() ?? "", f.ByUserId != f.StudentId, f.Month, f.Rating, f.Comment,
                f.UpdatedAtUtc ?? f.CreatedAtUtc)).ToListAsync(ct);
        return new TeacherFeedbackSummaryDto(
            teachers.Select(t => new TeacherRatingDto(t.Key, names.GetValueOrDefault(t.Key, "Teacher"), Math.Round(t.Average, 1), t.Count, t.Month)).OrderBy(t => t.TeacherName).ToList(), latest);
    }

    // ---------------- Asking the centre ----------------

    public async Task<Guid> AskAsync(AskFamilyRequest r, CancellationToken ct)
    {
        access.Require(Permissions.FamilyUse);
        if (!Enum.IsDefined(r.Kind)) throw RequestValidationException.For("kind", "Choose what you are asking for.");
        // A meeting is between a parent and a teacher; the student sees their teacher in class.
        if (r.Kind == FamilyRequestKind.Meeting && !access.IsParent) throw new ForbiddenException();
        var studentId = await access.FamilyStudentAsync(r.StudentId, ct);
        await EnsureTeacherOfAsync(studentId, r.TeacherId, ct);
        var open = await db.FamilyRequests.Where(x => x.StudentId == studentId && x.Status == FamilyRequestStatus.Open).Select(x => new { x.Kind, x.TeacherId }).ToListAsync(ct);
        if (open.Any(x => x.Kind == r.Kind && x.TeacherId == r.TeacherId))
            throw new ConflictException("This was already asked and is waiting for the centre's answer.", "already_asked");
        if (open.Count >= MaxOpenRequests)
            throw new DomainException($"{MaxOpenRequests} requests are already waiting for the centre's answer. Please wait for those first.", "too_many_requests");

        var request = new FamilyRequest
        {
            StudentId = studentId,
            RequestedByUserId = user.UserId,
            Kind = r.Kind,
            TeacherId = r.TeacherId,
            Note = Text.Required(r.Note, "note", 600),
            PreferredTime = r.Kind == FamilyRequestKind.Meeting ? Text.Optional(r.PreferredTime, "preferredTime", 200) : null,
        };
        db.FamilyRequests.Add(request);
        var student = await db.Users.Where(u => u.Id == studentId).Select(u => u.FullName).FirstAsync(ct);
        var teacher = await db.Users.Where(u => u.Id == r.TeacherId).Select(u => u.FullName).FirstAsync(ct);
        var admins = await db.Users.Where(u => u.TenantId == user.TenantId && u.Role == UserRole.InstitutionAdmin && u.IsActive).Select(u => u.Id).ToListAsync(ct);
        await notify.NotifyAsync(admins, NotificationType.FamilyRequested,
            r.Kind == FamilyRequestKind.Meeting ? "A parent asks for a meeting" : "A change of teacher is asked for",
            r.Kind == FamilyRequestKind.Meeting ? $"{student}'s parent would like to meet {teacher}." : $"{student}: a different teacher instead of {teacher}.",
            "/admin/family", $"family-request:{request.Id}", ct);
        audit.Record("family_request.asked", "Student", studentId, $"{r.Kind}: {teacher}");
        await db.SaveChangesAsync(ct);
        return request.Id;
    }

    /// <summary>Withdraws one's own request while it is still waiting.</summary>
    public async Task WithdrawAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.FamilyUse);
        var request = await db.FamilyRequests.FirstOrDefaultAsync(x => x.Id == id && x.RequestedByUserId == user.UserId, ct) ?? throw new NotFoundException("Request");
        if (request.Status != FamilyRequestStatus.Open) throw new ConflictException("The centre already answered this.", "already_answered");
        db.FamilyRequests.Remove(request);
        audit.Record("family_request.withdrawn", "Student", request.StudentId, request.Kind.ToString());
        await db.SaveChangesAsync(ct);
    }

    private Task<List<FamilyRequestDto>> RequestsOfAsync(Guid studentId, CancellationToken ct) =>
        Project(db.FamilyRequests.Where(x => x.StudentId == studentId && x.RequestedByUserId == user.UserId).OrderByDescending(x => x.CreatedAtUtc).Take(10)).ToListAsync(ct);

    /// <summary>Requests for the admin, waiting ones first. A deleted student's requests are off the list.</summary>
    public async Task<List<FamilyRequestDto>> RequestsAsync(FamilyRequestStatus? status, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var q = db.FamilyRequests.Where(x => db.Students.Any(s => s.Id == x.StudentId && s.Status != PersonStatus.Archived));
        if (status is { } st) q = q.Where(x => x.Status == st);
        return await Project(q.OrderBy(x => x.Status == FamilyRequestStatus.Open ? 0 : 1).ThenByDescending(x => x.CreatedAtUtc).Take(200)).ToListAsync(ct);
    }

    private IQueryable<FamilyRequestDto> Project(IQueryable<FamilyRequest> q) =>
        q.Select(x => new FamilyRequestDto(x.Id, x.Kind, x.StudentId,
            db.Users.Where(u => u.Id == x.StudentId).Select(u => u.FullName).FirstOrDefault() ?? "Student",
            db.Students.Where(s => s.Id == x.StudentId).Select(s => s.StudentCode).FirstOrDefault(),
            x.TeacherId, db.Users.Where(u => u.Id == x.TeacherId).Select(u => u.FullName).FirstOrDefault() ?? "Teacher",
            db.Users.Where(u => u.Id == x.RequestedByUserId).Select(u => u.FullName).FirstOrDefault() ?? "", x.RequestedByUserId != x.StudentId,
            x.Note, x.PreferredTime, x.Status, x.Answer, x.MeetingAtUtc, x.CreatedAtUtc, x.AnsweredAtUtc, RowVersions.Encode(x.RowVersion)));

    /// <summary>
    /// The admin's answer. Accepting a change of teacher records the decision only: the admin then books the classes with
    /// the new teacher as usual. Accepting a meeting needs its time; the teacher is told too.
    /// </summary>
    public async Task AnswerAsync(Guid id, AnswerFamilyRequest r, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var request = await db.FamilyRequests.FirstOrDefaultAsync(x => x.Id == id && db.Students.Any(s => s.Id == x.StudentId && s.Status != PersonStatus.Archived), ct)
            ?? throw new NotFoundException("Request");
        if (request.Status != FamilyRequestStatus.Open) throw new ConflictException("This request was already answered.", "already_answered");
        RowVersions.Apply(db, request, r.RowVersion);
        var meeting = request.Kind == FamilyRequestKind.Meeting;
        if (meeting && r.Accept)
        {
            if (r.MeetingAtUtc is not { } at) throw RequestValidationException.For("meetingAtUtc", "Choose the day and time of the meeting.");
            if (at <= clock.UtcNow) throw RequestValidationException.For("meetingAtUtc", "Choose a time that is still to come.");
            request.MeetingAtUtc = DateTime.SpecifyKind(at, DateTimeKind.Utc);
        }
        request.Answer = r.Accept ? Text.Optional(r.Answer, "answer", 600) : Text.Required(r.Answer, "answer", 600);
        (request.Status, request.AnsweredByUserId, request.AnsweredAtUtc) = (r.Accept ? FamilyRequestStatus.Accepted : FamilyRequestStatus.Declined, user.UserId, clock.UtcNow);

        var student = await db.Users.Where(u => u.Id == request.StudentId).Select(u => u.FullName).FirstAsync(ct);
        var teacher = await db.Users.Where(u => u.Id == request.TeacherId).Select(u => u.FullName).FirstAsync(ct);
        var asker = await db.Users.Where(u => u.Id == request.RequestedByUserId).Select(u => new { u.FullName, u.Role }).FirstAsync(ct);
        var when = request.MeetingAtUtc is { } m ? $" on {m:yyyy-MM-dd HH:mm:ss}Z" : "";
        var title = meeting ? (r.Accept ? "Your meeting is arranged" : "About the meeting you asked for") : (r.Accept ? "Your teacher will be changed" : "About the change of teacher you asked for");
        var body = meeting
            ? (r.Accept ? $"Meeting with {teacher}{when}." : $"The centre could not arrange the meeting with {teacher}.")
            : (r.Accept ? $"The centre agreed to a different teacher instead of {teacher} and will book the classes." : $"The centre keeps {teacher} for now.");
        if (request.Answer is { } answer) body += $" {answer}";
        await notify.NotifyAsync([request.RequestedByUserId], NotificationType.FamilyAnswered, title, body,
            asker.Role == UserRole.Parent ? "/parent" : "/my-teachers", $"family-answer:{request.Id}", ct);
        if (meeting && r.Accept)
            await notify.NotifyAsync([request.TeacherId], NotificationType.FamilyAnswered, "Meeting with a parent",
                $"{asker.FullName}, parent of {student}, will meet you{when}. They wrote: {request.Note}", "/teacher", $"family-meeting:{request.Id}", ct);
        audit.Record(r.Accept ? "family_request.accepted" : "family_request.declined", "Student", request.StudentId, $"{request.Kind}: {teacher}");
        await db.SaveChangesAsync(ct);
    }

    // ---------------- Mentor ----------------

    /// <summary>The admin names the teacher who looks after a student overall (or nobody).</summary>
    public async Task SetMentorAsync(Guid studentId, SetMentorRequest r, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var student = await db.Students.FirstOrDefaultAsync(s => s.Id == studentId && s.Status != PersonStatus.Archived, ct) ?? throw new NotFoundException("Student");
        if (r.TeacherId is { } teacherId && !await db.Teachers.AnyAsync(t => t.Id == teacherId && t.Status == PersonStatus.Active, ct))
            throw RequestValidationException.For("teacherId", "Choose an active teacher.");
        if (student.MentorTeacherId == r.TeacherId) return;
        student.MentorTeacherId = r.TeacherId;
        var name = r.TeacherId is { } t2 ? await db.Users.Where(u => u.Id == t2).Select(u => u.FullName).FirstAsync(ct) : null;
        if (name is not null)
            await notify.NotifyAsync([r.TeacherId!.Value], NotificationType.Announcement, "You are a student's mentor",
                $"The centre named you mentor of {await db.Users.Where(u => u.Id == studentId).Select(u => u.FullName).FirstAsync(ct)}.", $"/students/{studentId}", $"mentor:{studentId}:{r.TeacherId}", ct);
        audit.Record("student.mentor", "Student", studentId, name ?? "none");
        await db.SaveChangesAsync(ct);
    }
}
