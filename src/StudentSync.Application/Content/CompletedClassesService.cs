using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Contracts;
using StudentSync.Domain.Assignments;
using StudentSync.Domain.Common;
using StudentSync.Domain.Content;
using StudentSync.Domain.People;
using StudentSync.Domain.Scheduling;

namespace StudentSync.Application.Content;

/// <summary>
/// A student's classes that are over, latest first, each with what it left behind: the shared class report, published
/// notes, materials, videos, recordings and assignments. One list, so a student finds an old class and its notes without
/// paging back through the timetable. A class is over when it was completed, or when its time has passed and it was not
/// cancelled (a class the teacher has not closed yet still happened for the student).
/// Only the student's own classes are listed (<see cref="AccessPolicy.VisibleSessionsAsync"/>) and every count follows
/// the rule of the class page itself, so the list never promises something the class page would not show.
/// </summary>
public sealed class CompletedClassesService(IAppDbContext db, ICurrentUser user, AccessPolicy access, IClock clock)
{
    public async Task<CompletedClassesDto> MineAsync(CompletedClassQuery q, CancellationToken ct)
    {
        if (!access.IsStudent) throw new ForbiddenException();
        var me = user.UserId;
        var now = clock.UtcNow;
        var done = (await access.VisibleSessionsAsync(ct))
            .Where(s => s.Status == SessionStatus.Completed || (s.Status != SessionStatus.Cancelled && s.EndUtc <= now));

        // The subjects to choose from are those of all the student's finished classes, not of the current selection.
        var all = done;
        var subjects = await db.Subjects.Where(x => all.Any(s => s.SubjectId == x.Id)).OrderBy(x => x.Name)
            .Select(x => new LookupItem(x.Id, x.Name, null)).Take(100).ToListAsync(ct);

        if (q.SubjectId is { } subject) done = done.Where(s => s.SubjectId == subject);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var term = q.Search.Trim().ToLowerInvariant();
            if (term.Length > 100) term = term[..100];
            // Found by the class, its subject, what the shared report says was covered, or the title of a published note.
            done = done.Where(s => s.Title.ToLower().Contains(term)
                || (s.Subject != null && s.Subject.Name.ToLower().Contains(term))
                || db.ClassReports.Any(r => r.SessionId == s.Id && r.Status == PublicationStatus.Published && r.Covered.ToLower().Contains(term))
                || db.Notes.Any(n => n.SessionId == s.Id && n.Status == PublicationStatus.Published && n.Visibility == NoteVisibility.Participants && n.Title.ToLower().Contains(term)));
        }

        var total = await done.CountAsync(ct);
        var items = await done.OrderByDescending(s => s.StartUtc).ThenBy(s => s.Id).Skip((q.SafePage - 1) * q.SafePageSize).Take(q.SafePageSize)
            .Select(s => new CompletedClassDto(s.Id, s.Title, s.StartUtc, s.EndUtc, s.SubjectId, s.Subject != null ? s.Subject.Name : null,
                s.Chapter != null ? s.Chapter.Title : null,
                s.Teacher!.Status == PersonStatus.Archived ? DeletedPeople.TeacherName : s.Teacher.User!.FullName,
                db.Attendance.Where(a => a.SessionId == s.Id && a.StudentId == me).Select(a => (AttendanceStatus?)a.Status).FirstOrDefault(),
                db.ClassReports.Where(r => r.SessionId == s.Id && r.Status == PublicationStatus.Published).Select(r => r.Covered).FirstOrDefault(),
                db.ClassReports.Where(r => r.SessionId == s.Id && r.Status == PublicationStatus.Published).Select(r => r.Homework).FirstOrDefault(),
                db.Notes.Count(n => n.SessionId == s.Id && n.Status == PublicationStatus.Published && n.Visibility == NoteVisibility.Participants),
                db.Materials.Count(m => m.SessionId == s.Id),
                db.PrerecordedVideos.Count(v => v.SessionId == s.Id && v.DeletedAtUtc == null),
                db.Recordings.Count(r => r.SessionId == s.Id && r.Status == RecordingStatus.Available),
                db.Assignments.Count(a => a.SessionId == s.Id && a.Status != AssignmentStatus.Draft && a.Recipients.Any(r => r.StudentId == me))))
            .ToListAsync(ct);
        return new CompletedClassesDto(new PagedResult<CompletedClassDto>(items, q.SafePage, q.SafePageSize, total), subjects);
    }
}
