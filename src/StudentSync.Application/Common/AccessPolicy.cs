using Microsoft.EntityFrameworkCore;
using StudentSync.Domain.Identity;
using StudentSync.Domain.Scheduling;

namespace StudentSync.Application.Common;

/// <summary>
/// Resource-level authorization shared by all modules. Tenant isolation is already applied by query filters;
/// these rules restrict access further to the records a user is entitled to within their institution.
/// </summary>
public sealed class AccessPolicy(IAppDbContext db, ICurrentUser user, IClock clock)
{
    private HashSet<Guid>? _children;

    public bool IsAdmin => user.Role == UserRole.InstitutionAdmin;
    public bool IsTeacher => user.Role == UserRole.Teacher;
    public bool IsStudent => user.Role == UserRole.Student;
    public bool IsParent => user.Role == UserRole.Parent;
    public Guid UserId => user.UserId;

    public void Require(string permission)
    {
        if (!user.Has(permission)) throw new ForbiddenException();
    }

    /// <summary>
    /// A teacher works only in the subjects on their profile (TeacherSubjects, set by the admin): classes, exams,
    /// assignments and questions. Admins are not limited. No subject (null) is always allowed.
    /// </summary>
    public async Task EnsureTeachesSubjectAsync(Guid? subjectId, string what, CancellationToken ct)
    {
        if (!IsTeacher || subjectId is not { } id) return;
        if (!await db.TeacherSubjects.AnyAsync(t => t.SubjectId == id && t.TeacherId == user.UserId, ct))
            throw RequestValidationException.For("subjectId", $"You can {what} only in the subjects you teach. Ask the admin to add this subject to your profile.");
    }

    /// <summary>
    /// Verified children of the current parent (empty for other roles). A deleted student is nobody's child here: like
    /// everyone else, the parent no longer sees them.
    /// </summary>
    public async Task<HashSet<Guid>> ChildIdsAsync(CancellationToken ct)
    {
        if (!IsParent) return [];
        return _children ??= (await db.ParentLinks
            .Where(l => l.ParentId == user.UserId && l.IsVerified && l.Student!.Status != Domain.People.PersonStatus.Archived)
            .Select(l => l.StudentId).ToListAsync(ct)).ToHashSet();
    }

    /// <summary>The student a family action is about: the student themself, or a parent's verified child. Anyone else: not found.</summary>
    public async Task<Guid> FamilyStudentAsync(Guid? studentId, CancellationToken ct)
    {
        if (IsStudent && (studentId is null || studentId == user.UserId)) return user.UserId;
        if (IsParent && studentId is { } id && (await ChildIdsAsync(ct)).Contains(id)) return id;
        throw new NotFoundException("Student");
    }

    /// <summary>Sessions the current user may see.</summary>
    public async Task<IQueryable<LearningSession>> VisibleSessionsAsync(CancellationToken ct)
    {
        var q = db.Sessions.AsQueryable();
        if (user.Has(Permissions.SessionsManageAll)) return q;
        if (IsTeacher) return q.Where(s => s.TeacherId == user.UserId);
        if (IsStudent)
            return q.Where(s => s.Participants.Any(p => p.StudentId == user.UserId && p.Status == ParticipantStatus.Active));
        if (IsParent)
        {
            var children = await ChildIdsAsync(ct);
            return q.Where(s => s.Participants.Any(p => children.Contains(p.StudentId) && p.Status == ParticipantStatus.Active));
        }
        return q.Where(_ => false);
    }

    public async Task<LearningSession> GetVisibleSessionAsync(Guid sessionId, CancellationToken ct)
    {
        var sessions = await VisibleSessionsAsync(ct);
        return await sessions.FirstOrDefaultAsync(s => s.Id == sessionId, ct) ?? throw new NotFoundException("Session");
    }

    /// <summary>Loads a session the user may manage (admin: any; teacher: own). Others get 404/403.</summary>
    public async Task<LearningSession> GetManageableSessionAsync(Guid sessionId, CancellationToken ct, bool includeParticipants = false)
    {
        var q = db.Sessions.AsQueryable();
        if (includeParticipants) q = q.Include(s => s.Participants);
        var session = await q.FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null) throw new NotFoundException("Session");
        if (CanManageSession(session)) return session;
        // Do not reveal existence of sessions the user cannot see at all.
        var visible = await (await VisibleSessionsAsync(ct)).AnyAsync(s => s.Id == sessionId, ct);
        throw visible ? new ForbiddenException() : new NotFoundException("Session");
    }

    public bool CanManageSession(LearningSession s)
        => user.Has(Permissions.SessionsManageAll) || (user.Has(Permissions.SessionsManageOwn) && s.TeacherId == user.UserId);

    /// <summary>Students taught by a teacher through any session, batch or private arrangement, or assessed by them in a published exam/diagnostic.</summary>
    /// <remarks>Deleted students are never included: a teacher no longer sees or counts a student who was deleted.</remarks>
    public IQueryable<Guid> StudentsTaughtBy(Guid teacherId)
    {
        var taught = EverTaughtBy(teacherId);
        return db.Students.Where(s => s.Status != Domain.People.PersonStatus.Archived && taught.Contains(s.Id)).Select(s => s.Id);
    }

    /// <summary>How long after their last class together a teacher still opens a student's record (reports, marking, hand-over).</summary>
    public const int TeachingWindowDays = 90;

    /// <remarks>
    /// A class counts while it is coming up or ended within <see cref="TeachingWindowDays"/>; a cancelled class never
    /// counts. So booking and cancelling a class opens nothing, and a teacher who no longer teaches a student loses the
    /// record after the window instead of keeping it for good. An exam counts the same way, from the day it closes, so
    /// setting an exam does not keep a record open for ever. (Batches and arrangements count while the student is in
    /// them and the batch or arrangement is still in use; only an admin creates those, see AcademicsService.SaveArrangementAsync.)
    /// </remarks>
    private IQueryable<Guid> EverTaughtBy(Guid teacherId)
    {
        var since = clock.UtcNow.AddDays(-TeachingWindowDays);
        return TaughtSince(teacherId, since);
    }

    /// <summary>
    /// The students a teacher has a class, a batch or an arrangement with: the ones they may book a class with or set
    /// an exam for. An exam alone is not enough here, or one exam would be the right to set the next one, without end.
    /// </summary>
    public IQueryable<Guid> StudentsInClassWith(Guid teacherId)
    {
        var taught = TaughtSince(teacherId, clock.UtcNow.AddDays(-TeachingWindowDays), exams: false);
        return db.Students.Where(s => s.Status != Domain.People.PersonStatus.Archived && taught.Contains(s.Id)).Select(s => s.Id);
    }

    private IQueryable<Guid> TaughtSince(Guid teacherId, DateTime since, bool exams = true) =>
        db.SessionParticipants.Where(p => p.Session!.TeacherId == teacherId && p.Status == ParticipantStatus.Active
                                          && p.Session.Status != SessionStatus.Cancelled && p.Session.EndUtc >= since).Select(p => p.StudentId)
            .Union(db.ExamRecipients.Where(r => exams && db.Exams.Any(e => e.Id == r.ExamId && e.TeacherId == teacherId && e.Status != Domain.Assessments.ExamStatus.Draft
                                                                   && e.ClosesAtUtc >= since)).Select(r => r.StudentId))
            .Union(db.BatchEnrolments.Where(e => e.Batch!.TeacherId == teacherId && e.Batch.Status == Domain.Academics.CatalogStatus.Active
                                                 && e.Status == Domain.Academics.EnrolmentStatus.Active).Select(e => e.StudentId))
            .Union(db.ArrangementStudents.Where(a => db.Arrangements.Any(x => x.Id == a.ArrangementId && x.TeacherId == teacherId && x.Status == Domain.Academics.CatalogStatus.Active)
                                                     && a.Status == Domain.Academics.EnrolmentStatus.Active).Select(a => a.StudentId));

    /// <summary>Students whose records the current user may view.</summary>
    public async Task<IQueryable<Guid>> VisibleStudentIdsAsync(CancellationToken ct)
    {
        if (IsAdmin) return db.Students.Select(s => s.Id);
        if (IsTeacher) return StudentsTaughtBy(user.UserId);
        if (IsStudent) return db.Students.Where(s => s.Id == user.UserId).Select(s => s.Id);
        if (IsParent)
        {
            var children = await ChildIdsAsync(ct);
            return db.Students.Where(s => children.Contains(s.Id)).Select(s => s.Id);
        }
        return db.Students.Where(_ => false).Select(s => s.Id);
    }

    public async Task EnsureCanViewStudentAsync(Guid studentId, CancellationToken ct)
    {
        var ids = await VisibleStudentIdsAsync(ct);
        if (!await ids.AnyAsync(id => id == studentId, ct)) throw new NotFoundException("Student");
    }

    public async Task<bool> TeacherTeachesStudentAsync(Guid teacherId, Guid studentId, CancellationToken ct)
        => await StudentsTaughtBy(teacherId).AnyAsync(id => id == studentId, ct);

    /// <summary>
    /// A teacher books classes only with students they already teach; the admin books a student's first class with a
    /// teacher. Otherwise booking a class would be a way to open any student's record.
    /// </summary>
    public async Task EnsureMayBookAsync(IReadOnlyCollection<Guid> studentIds, string field, CancellationToken ct)
    {
        if (!IsTeacher || studentIds.Count == 0) return;
        var own = await StudentsInClassWith(user.UserId).Where(id => studentIds.Contains(id)).CountAsync(ct);
        if (own != studentIds.Distinct().Count())
            throw RequestValidationException.For(field, "You can book classes with your own students only. Ask the admin to book the first class with a new student.");
    }
}
