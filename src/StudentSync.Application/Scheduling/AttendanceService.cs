using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Contracts;
using StudentSync.Domain.Common;
using StudentSync.Domain.Communication;
using StudentSync.Domain.Identity;
using StudentSync.Domain.Scheduling;

namespace StudentSync.Application.Scheduling;

/// <summary>Attendance works identically for one student or many; there is one row per (session, student).</summary>
public sealed class AttendanceService(IAppDbContext db, ICurrentUser user, AccessPolicy access, IClock clock, AuditService audit, NotificationService notify,
    Automation.AutomationSettingsService automations, Automation.SmsOutbox sms)
{
    public async Task<AttendanceRosterDto> RosterAsync(Guid sessionId, CancellationToken ct)
    {
        var s = await access.GetVisibleSessionAsync(sessionId, ct);
        var canEdit = access.CanManageSession(s) && user.Has(Permissions.AttendanceMark) && s.Status != SessionStatus.Cancelled;
        var participants = db.SessionParticipants.Where(p => p.SessionId == s.Id && p.Status == ParticipantStatus.Active);
        if (!access.CanManageSession(s))
        {
            var own = access.IsParent ? await access.ChildIdsAsync(ct) : [user.UserId];
            participants = participants.Where(p => own.Contains(p.StudentId));
        }
        // Deleted students are not on the register, unless the class has nobody else (it is then part of their record).
        if (await db.SessionParticipants.AnyAsync(p => p.SessionId == s.Id && p.Status == ParticipantStatus.Active && p.Student!.Status != Domain.People.PersonStatus.Archived, ct))
            participants = participants.Where(p => p.Student!.Status != Domain.People.PersonStatus.Archived);
        var rows = await participants.OrderBy(p => p.Student!.User!.FullName)
            .Select(p => new
            {
                p.StudentId,
                Name = p.Student!.User!.FullName,
                Record = db.Attendance.Where(a => a.SessionId == s.Id && a.StudentId == p.StudentId).Select(a => new { a.Status, a.Note, a.MarkedAtUtc }).FirstOrDefault(),
            }).ToListAsync(ct);
        return new AttendanceRosterDto(s.Id, s.Status, canEdit,
            rows.Select(r => new AttendanceRowDto(r.StudentId, r.Name, r.Record?.Status, canEdit ? r.Record?.Note : null, r.Record?.MarkedAtUtc)).ToList());
    }

    public async Task MarkAsync(Guid sessionId, MarkAttendanceRequest r, CancellationToken ct)
    {
        access.Require(Permissions.AttendanceMark);
        var s = await access.GetManageableSessionAsync(sessionId, ct, includeParticipants: true);
        if (s.Status == SessionStatus.Cancelled) throw new DomainException("Attendance cannot be taken for a cancelled session.", "invalid_session_state");
        if (s.StartUtc > clock.UtcNow.AddMinutes(30)) throw new DomainException("Attendance opens 30 minutes before the session starts.", "attendance_not_open");
        if (r.Entries.Count == 0) throw RequestValidationException.For("entries", "Mark at least one student.");
        if (r.Entries.Select(e => e.StudentId).Distinct().Count() != r.Entries.Count) throw RequestValidationException.For("entries", "Each student may appear only once.");
        var active = s.Participants.Where(p => p.Status == ParticipantStatus.Active).Select(p => p.StudentId).ToHashSet();
        if (r.Entries.Any(e => !active.Contains(e.StudentId))) throw RequestValidationException.For("entries", "Attendance can only be marked for session participants.");

        var existing = await db.Attendance.Where(a => a.SessionId == s.Id).ToDictionaryAsync(a => a.StudentId, ct);
        var absentees = new List<Guid>();
        var names = await db.Users.Where(u => active.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        foreach (var e in r.Entries)
        {
            if (!Enum.IsDefined(e.Status)) throw RequestValidationException.For("status", "Choose Present, Absent, Late or Excused.");
            var isNew = !existing.TryGetValue(e.StudentId, out var rec);
            if (isNew) db.Attendance.Add(rec = new AttendanceRecord { SessionId = s.Id, StudentId = e.StudentId });
            // A new record's Status is the enum's default (Present), so "newly absent" must look at isNew too.
            if (e.Status == AttendanceStatus.Absent && (isNew || rec!.Status != AttendanceStatus.Absent)) absentees.Add(e.StudentId);
            var note = Text.Optional(e.Note, "note", 500);
            // Attendance decides hours and pay, so each first mark and each correction is kept: who, what before, what after.
            // The note's words stay out of the audit trail (they can be personal); only that it changed is recorded.
            if (isNew)
                audit.Record("attendance.recorded", "Student", e.StudentId, $"{names.GetValueOrDefault(e.StudentId)} · {s.Title} · {e.Status}");
            else if (rec!.Status != e.Status || rec.Note != note)
                audit.Record("attendance.corrected", "Student", e.StudentId,
                    $"{names.GetValueOrDefault(e.StudentId)} · {s.Title} · {(rec.Status == e.Status ? $"{e.Status}, note changed" : $"{rec.Status} → {e.Status}")}");
            rec!.Status = e.Status;
            rec.Note = note;
            rec.MarkedAtUtc = clock.UtcNow;
            rec.MarkedByUserId = user.UserId;
        }
        if (s.Status == SessionStatus.Scheduled && s.EndUtc <= clock.UtcNow)
        {
            s.SetStatus(SessionStatus.Completed);
            audit.Record("session.status", "LearningSession", s.Id, $"{SessionStatus.Scheduled} → {SessionStatus.Completed} (attendance marked)");
        }
        audit.Record("attendance.marked", "LearningSession", s.Id, $"{r.Entries.Count} student(s)");

        // Guardians are told about absences only.
        foreach (var studentId in absentees)
        {
            var parents = await db.ParentLinks.Where(l => l.StudentId == studentId && l.IsVerified && l.Student!.Status != StudentSync.Domain.People.PersonStatus.Archived).Select(l => l.ParentId).ToListAsync(ct);
            if (parents.Count == 0) continue;
            // A parent may have several children: say whose class it was.
            var child = (await db.Users.Where(u => u.Id == studentId).Select(u => u.FullName).FirstAsync(ct)).Split(' ')[0];
            await notify.NotifyAsync(parents, NotificationType.AttendanceMarked, $"{child}: absence recorded",
                $"{child} was marked absent from {s.Title} on {SchedulingService.DescribeLocal(s.StartUtc, s.TimeZoneId)}.", "/parent", $"absent:{s.Id}:{studentId}", ct);
        }
        if (absentees.Count > 0) await AbsenceAutomationsAsync(s, absentees, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Automations (2026-11-17): SMS the family about the absence (if on) and flag frequent absences to the admins.</summary>
    private async Task AbsenceAutomationsAsync(LearningSession s, List<Guid> absentees, CancellationToken ct)
    {
        var settings = await automations.CurrentAsync(ct);
        if (!settings.AbsenceSms && settings.AbsenceFlagAt <= 0) return;
        var centre = await db.Tenants.Where(t => t.Id == user.TenantId).Select(t => t.DefaultTimeZoneId).FirstAsync(ct);
        var local = ZonedTime.ToLocal(s.StartUtc, centre);
        var monthStart = ZonedTime.ToUtc(new DateOnly(local.Year, local.Month, 1), TimeOnly.MinValue, centre).Utc;
        var monthEnd = ZonedTime.ToUtc(new DateOnly(local.Year, local.Month, 1).AddMonths(1), TimeOnly.MinValue, centre).Utc;
        var names = await db.Users.Where(u => absentees.Contains(u.Id)).Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var admins = settings.AbsenceFlagAt > 0
            ? await db.Users.Where(u => u.TenantId == user.TenantId && u.Role == Domain.Identity.UserRole.InstitutionAdmin && u.IsActive).Select(u => u.Id).ToListAsync(ct)
            : [];
        foreach (var studentId in absentees)
        {
            var name = names.GetValueOrDefault(studentId, "Your child");
            if (settings.AbsenceSms)
                await sms.QueueFamilyAsync(studentId, "absence",
                    $"{Automation.Fmt.FirstName(name)} was absent from {s.Title} on {local:d MMM, HH:mm}.", $"sms-absent:{s.Id}:{studentId}", ct);
            if (settings.AbsenceFlagAt > 0)
            {
                // This absence is not saved yet: count the others this month, plus one.
                var count = 1 + await db.Attendance.CountAsync(a => a.StudentId == studentId && a.SessionId != s.Id && a.Status == AttendanceStatus.Absent
                                                                     && a.Session!.StartUtc >= monthStart && a.Session.StartUtc < monthEnd, ct);
                if (count >= settings.AbsenceFlagAt)
                    await notify.NotifyAsync(admins, NotificationType.AbsenceFlag, $"{name}: {count} absences this month",
                        "Worth a call to the family.", $"/students/{studentId}", $"absence-flag:{studentId}:{local:yyyy-MM}", ct);
            }
        }
    }
}
