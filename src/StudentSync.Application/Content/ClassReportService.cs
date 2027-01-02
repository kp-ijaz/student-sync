using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Contracts;
using StudentSync.Domain.Common;
using StudentSync.Domain.Communication;
using StudentSync.Domain.Content;
using StudentSync.Domain.Identity;
using StudentSync.Domain.Scheduling;

namespace StudentSync.Application.Content;

/// <summary>
/// The teacher's short report after a class (addendum F): what was covered, how it went, homework, what comes next.
/// One per class, written by the class's teacher or an admin once the class has started. A draft is seen only by those
/// who manage the class (its teacher and admins); sharing it tells the people of the class and lets them read it. It is
/// never deleted, only no longer shared. A cancelled class shows its report to nobody but those who manage it.
/// </summary>
public sealed class ClassReportService(IAppDbContext db, ICurrentUser user, AccessPolicy access, IClock clock, AuditService audit, NotificationService notify, CentreService centre)
{
    public async Task<ClassReportViewDto> GetAsync(Guid sessionId, CancellationToken ct)
    {
        var s = await access.GetVisibleSessionAsync(sessionId, ct);
        var manage = access.CanManageSession(s);
        var q = db.ClassReports.Where(r => r.SessionId == s.Id);
        // A class cancelled after its report was shared: the report stays on record but is no longer the student's to read.
        if (!manage) q = q.Where(r => r.Status == PublicationStatus.Published && s.Status != SessionStatus.Cancelled);
        // "How it went" was written about one student. It is shown only while that student is the class's only student.
        var only = await OnlyStudentAsync(s.Id, ct);
        var report = await q.Select(r => new ClassReportDto(r.Id, r.SessionId, r.Covered, r.Homework, r.NextSteps,
            only != null && r.UnderstandingStudentId == only ? r.Understanding : null, r.Status, r.PublishedAtUtc,
            r.UpdatedAtUtc ?? r.CreatedAtUtc, (db.Teachers.Any(t => t.Id == r.AuthorUserId && t.Status == Domain.People.PersonStatus.Archived) ? DeletedPeople.TeacherName : db.Users.Where(u => u.Id == r.AuthorUserId).Select(u => u.FullName).FirstOrDefault() ?? ""), RowVersions.Encode(r.RowVersion),
            r.ChapterId, db.Chapters.Where(c => c.Id == r.ChapterId).Select(c => c.Title).FirstOrDefault(),
            only != null && r.UnderstandingStudentId == only ? r.QuickCheckScore : null, only != null && r.UnderstandingStudentId == only ? r.QuickCheckOutOf : null)).FirstOrDefaultAsync(ct);
        var canWrite = manage && user.Has(Permissions.ContentManage) && CanBeReported(s);
        var chapters = canWrite && s.SubjectId is { } subject
            ? await db.Chapters.Where(c => c.SubjectId == subject).OrderBy(c => c.SortOrder).ThenBy(c => c.Title).Select(c => new LookupItem(c.Id, c.Title, null)).Take(200).ToListAsync(ct)
            : null;
        return new ClassReportViewDto(report, canWrite, canWrite && only is not null, chapters);
    }

    public async Task SaveAsync(Guid sessionId, SaveClassReportRequest r, CancellationToken ct)
    {
        access.Require(Permissions.ContentManage);
        var s = await access.GetManageableSessionAsync(sessionId, ct, includeParticipants: true);
        if (!CanBeReported(s))
            throw new DomainException(s.Status == SessionStatus.Cancelled ? "A cancelled class has no report." : "The class report opens when the class starts.", "class_report_closed");
        var students = s.Participants.Where(p => p.Status == ParticipantStatus.Active).Select(p => p.StudentId).ToList();
        // "How it went" is about one student. In a class of several it would be read by all of them.
        if (r.Understanding is not null && students.Count != 1)
            throw new DomainException("How the class went can be recorded only for a class with one student.", "understanding_one_student");
        if (r.Understanding is { } u && !Enum.IsDefined(u)) throw new DomainException("Choose how the class went from the list.", "understanding_unknown");
        // The quick check is one student's answers, so it follows the same rule.
        if ((r.QuickCheckScore is null) != (r.QuickCheckOutOf is null))
            throw RequestValidationException.For("quickCheckOutOf", "Enter both numbers of the quick check: how many right, out of how many.");
        if (r.QuickCheckOutOf is { } outOf)
        {
            if (students.Count != 1) throw new DomainException("A quick check can be recorded only for a class with one student.", "understanding_one_student");
            if (outOf is < 1 or > 100) throw RequestValidationException.For("quickCheckOutOf", "A quick check has 1 to 100 questions.");
            if (r.QuickCheckScore is < 0 || r.QuickCheckScore > outOf) throw RequestValidationException.For("quickCheckScore", $"Enter how many were right, from 0 to {outOf}.");
        }
        // The chapter is one of the class's subject: that is what chapter-wise progress is counted by.
        if (r.ChapterId is { } chapterId && !await db.Chapters.AnyAsync(c => c.Id == chapterId && c.SubjectId == s.SubjectId, ct))
            throw RequestValidationException.For("chapterId", "Choose a chapter of this class's subject.");

        var report = await db.ClassReports.FirstOrDefaultAsync(x => x.SessionId == s.Id, ct);
        var isNew = report is null;
        if (report is null) db.ClassReports.Add(report = new SessionClassReport { SessionId = s.Id, AuthorUserId = user.UserId });
        else
        {
            // Create and change share one address, so a save without a version must not overwrite a report someone else just wrote.
            if (string.IsNullOrEmpty(r.RowVersion)) throw new ConflictException("This report was written by someone else meanwhile. Reload and try again.", "concurrency_conflict");
            RowVersions.Apply(db, report, r.RowVersion);
        }
        report.Covered = Text.Required(r.Covered, "covered", 600);
        report.Homework = Text.Optional(r.Homework, "homework", 1000);
        report.NextSteps = Text.Optional(r.NextSteps, "nextSteps", 1000);
        report.Understanding = r.Understanding;
        report.UnderstandingStudentId = r.Understanding is null && r.QuickCheckOutOf is null ? null : students[0];
        report.ChapterId = r.ChapterId;
        (report.QuickCheckScore, report.QuickCheckOutOf) = (r.QuickCheckScore, r.QuickCheckOutOf);

        var wasShared = report.Status == PublicationStatus.Published;
        report.Status = r.Share ? PublicationStatus.Published : PublicationStatus.Draft;
        if (r.Share && !wasShared)
        {
            report.PublishedAtUtc = clock.UtcNow;
            // Once per report: sharing again after a correction does not notify twice.
            // Homework is what the student has to act on, so it leads the message when there is some.
            // The students' parents who sign in are told too; for them it opens their home, where class reports are listed.
            await notify.NotifyAsync(await notify.WithGuardiansAsync(students, ct), NotificationType.NotesPublished, $"Class report: {s.Title}",
                Shorten(report.Homework is { } hw ? $"Homework: {hw}" : report.Covered), $"/sessions/{s.Id}?tab=report", $"class-report:{report.Id}", ct);
        }
        audit.Record(isNew ? "class_report.created" : "class_report.updated", "SessionClassReport", report.Id, s.Title);
        if (r.Share != wasShared) audit.Record(r.Share ? "class_report.shared" : "class_report.unshared", "SessionClassReport", report.Id, s.Title);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// What a student's shared class reports say was covered between two moments, oldest first, for the monthly report.
    /// The caller has already decided the reader may see that student's report; a teacher still reads only their own
    /// classes (<paramref name="onlyTeacherId"/>), as everywhere else. A class the student was marked absent from is
    /// left out: it was not covered with them.
    /// </summary>
    public async Task<List<CoveredClassDto>> CoveredAsync(Guid studentId, DateTime fromUtc, DateTime toUtc, string timeZoneId, Guid? onlyTeacherId, CancellationToken ct)
    {
        var rows = await (from r in db.ClassReports
                          join s in db.Sessions on r.SessionId equals s.Id
                          where r.Status == PublicationStatus.Published && s.Status != SessionStatus.Cancelled && s.StartUtc >= fromUtc && s.StartUtc < toUtc
                              && (onlyTeacherId == null || s.TeacherId == onlyTeacherId)
                              && s.Participants.Any(p => p.StudentId == studentId && p.Status == ParticipantStatus.Active)
                              && !db.Attendance.Any(a => a.SessionId == s.Id && a.StudentId == studentId && a.Status == AttendanceStatus.Absent)
                          orderby s.StartUtc
                          select new { s.Id, s.StartUtc, Subject = db.Subjects.Where(x => x.Id == s.SubjectId).Select(x => x.Name).FirstOrDefault(), r.Covered, r.Homework })
            .Take(62).ToListAsync(ct);
        return rows.Select(x => new CoveredClassDto(x.Id, DateOnly.FromDateTime(ZonedTime.ToLocal(x.StartUtc, timeZoneId)), x.Subject, x.Covered, x.Homework)).ToList();
    }

    /// <summary>
    /// A student's shared class reports, the same ones the student reads: latest first, classes they were marked absent
    /// from left out. "How it went" and the quick check appear only when they were written about this student.
    /// The caller has already decided the reader may see this student.
    /// </summary>
    public async Task<List<FamilyClassReportDto>> ForFamilyAsync(Guid studentId, int take, CancellationToken ct) =>
        await (from r in Shared(studentId, null)
               join s in db.Sessions on r.SessionId equals s.Id
               orderby s.StartUtc descending
               select new FamilyClassReportDto(s.Id, s.StartUtc, db.Subjects.Where(x => x.Id == s.SubjectId).Select(x => x.Name).FirstOrDefault(),
                   db.Chapters.Where(c => c.Id == r.ChapterId).Select(c => c.Title).FirstOrDefault(), s.Teacher!.Status == Domain.People.PersonStatus.Archived ? DeletedPeople.TeacherName : s.Teacher.User!.FullName, r.Covered, r.Homework, r.NextSteps,
                   r.UnderstandingStudentId == studentId ? r.Understanding : null,
                   r.UnderstandingStudentId == studentId ? r.QuickCheckScore : null, r.UnderstandingStudentId == studentId ? r.QuickCheckOutOf : null))
            .Take(take).ToListAsync(ct);

    /// <summary>
    /// Chapter-wise progress: the syllabus chapters a student's shared class reports name, with how many classes worked on
    /// each, when last, how the latest went and the quick-check answers added up. It counts what was written down, not a
    /// share of the syllabus. A teacher counts only their own classes (<paramref name="onlyTeacherId"/>).
    /// </summary>
    public async Task<List<ChapterProgressDto>> ChaptersAsync(Guid studentId, Guid? onlyTeacherId, CancellationToken ct)
    {
        var (_, zone) = await centre.GetAsync(ct);
        var rows = await (from r in Shared(studentId, onlyTeacherId)
                          join s in db.Sessions on r.SessionId equals s.Id
                          join c in db.Chapters on r.ChapterId equals c.Id
                          orderby s.StartUtc
                          select new
                          {
                              c.Id,
                              c.Title,
                              c.SortOrder,
                              Subject = db.Subjects.Where(x => x.Id == c.SubjectId).Select(x => x.Name).FirstOrDefault(),
                              s.StartUtc,
                              Mine = r.UnderstandingStudentId == studentId,
                              r.Understanding,
                              r.QuickCheckScore,
                              r.QuickCheckOutOf,
                          }).Take(500).ToListAsync(ct);
        return rows.GroupBy(x => x.Id).Select(g =>
        {
            var checks = g.Where(x => x.Mine && x.QuickCheckOutOf is not null).ToList();
            return new
            {
                g.First().SortOrder,
                Dto = new ChapterProgressDto(g.Key, g.First().Subject ?? "", g.First().Title, g.Count(), DateOnly.FromDateTime(ZonedTime.ToLocal(g.Last().StartUtc, zone)),
                    g.LastOrDefault(x => x.Mine && x.Understanding is not null)?.Understanding,
                    checks.Count == 0 ? null : checks.Sum(x => x.QuickCheckScore), checks.Count == 0 ? null : checks.Sum(x => x.QuickCheckOutOf)),
            };
        }).OrderBy(x => x.Dto.SubjectName).ThenBy(x => x.SortOrder).ThenBy(x => x.Dto.ChapterTitle).Select(x => x.Dto).ToList();
    }

    /// <summary>Shared reports of classes the student was in and was not marked absent from; cancelled classes left out.</summary>
    private IQueryable<SessionClassReport> Shared(Guid studentId, Guid? onlyTeacherId) =>
        db.ClassReports.Where(r => r.Status == PublicationStatus.Published
            && db.Sessions.Any(s => s.Id == r.SessionId && s.Status != SessionStatus.Cancelled && (onlyTeacherId == null || s.TeacherId == onlyTeacherId)
                && s.Participants.Any(p => p.StudentId == studentId && p.Status == ParticipantStatus.Active))
            && !db.Attendance.Any(a => a.SessionId == r.SessionId && a.StudentId == studentId && a.Status == AttendanceStatus.Absent));

    /// <summary>
    /// Chapter-wise progress for whoever may see the student: the student, a parent of theirs, their teacher (own classes
    /// only) and admins.
    /// </summary>
    public async Task<List<ChapterProgressDto>> ChaptersForAsync(Guid studentId, CancellationToken ct)
    {
        await access.EnsureCanViewStudentAsync(studentId, ct);
        return await ChaptersAsync(studentId, access.IsTeacher ? user.UserId : null, ct);
    }

    /// <summary>A report is about a class that has happened or is happening: not a cancelled one, not one still to come.</summary>
    private bool CanBeReported(LearningSession s) => s.Status != SessionStatus.Cancelled && s.StartUtc <= clock.UtcNow;

    /// <summary>The class's student, when it has exactly one.</summary>
    private async Task<Guid?> OnlyStudentAsync(Guid sessionId, CancellationToken ct)
    {
        var ids = await db.SessionParticipants.Where(p => p.SessionId == sessionId && p.Status == ParticipantStatus.Active).Select(p => p.StudentId).Take(2).ToListAsync(ct);
        return ids.Count == 1 ? ids[0] : null;
    }

    /// <summary>
    /// The homework from a student's most recent shared class report of the last week, for their home screen.
    /// Null when that report set none: older homework is not brought back.
    /// </summary>
    public async Task<LastHomeworkDto?> LastHomeworkAsync(Guid studentId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var last = await (from r in db.ClassReports
                          join s in db.Sessions on r.SessionId equals s.Id
                          where r.Status == PublicationStatus.Published && s.Status != SessionStatus.Cancelled && s.StartUtc <= now && s.StartUtc >= now.AddDays(-7)
                              && s.Participants.Any(p => p.StudentId == studentId && p.Status == ParticipantStatus.Active)
                          orderby s.StartUtc descending
                          select new { s.Id, s.Title, s.StartUtc, r.Homework }).FirstOrDefaultAsync(ct);
        return last?.Homework is { } homework ? new LastHomeworkDto(last.Id, last.Title, last.StartUtc, homework) : null;
    }

    private static string Shorten(string text) => text.Length <= 140 ? text : text[..139].TrimEnd() + "…";
}
