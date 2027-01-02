using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Application.Fees;
using StudentSync.Application.Marketing;
using StudentSync.Contracts;
using StudentSync.Domain.Common;
using StudentSync.Domain.Communication;
using StudentSync.Domain.Fees;
using StudentSync.Domain.Hr;
using StudentSync.Domain.Identity;
using StudentSync.Domain.Marketing;
using StudentSync.Domain.People;
using StudentSync.Domain.Scheduling;

namespace StudentSync.Application.Hr;

/// <summary>
/// HR &amp; accounts (owner decision 2026-12-22): the team's sign-in accounts, leave of teachers and staff, monthly
/// attendance figures and the section's home. Leave and attendance need <see cref="Permissions.HrManage"/> (admins and
/// the HR &amp; accounts team); a person's own leave needs only a staff sign-in. Nothing here returns marks, notes,
/// messages or contact details: attendance is names and counts.
/// </summary>
public sealed class HrService(IAppDbContext db, ICurrentUser user, AccessPolicy access, IClock clock, AuditService audit, CentreService centre,
    NotificationService notifications, FinanceService finance, MarketingService marketing, CommissionService commissions)
{
    /// <summary>Roles whose people take leave here. Students and parents are not staff.</summary>
    private static readonly UserRole[] StaffRoles = [UserRole.Teacher, UserRole.Marketing, UserRole.HrAccounts];

    public static string RoleName(UserRole role) => role switch
    {
        UserRole.Teacher => "Teacher",
        UserRole.Marketing => "Marketing",
        UserRole.HrAccounts => "HR & accounts",
        UserRole.InstitutionAdmin => "Admin",
        _ => role.ToString(),
    };

    /// <summary>Active teachers and staff of this institute (deleted teachers are left out).</summary>
    public async Task<List<StaffDto>> StaffAsync(CancellationToken ct)
    {
        var rows = await db.Users.Where(u => u.TenantId == user.TenantId && u.IsActive && StaffRoles.Contains(u.Role)
                && (u.Role != UserRole.Teacher || db.Teachers.Any(t => t.Id == u.Id && t.Status != PersonStatus.Archived)))
            .OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName, u.Role }).ToListAsync(ct);
        return rows.Select(u => new StaffDto(u.Id, u.FullName, RoleName(u.Role))).ToList();
    }

    /// <summary>Teachers to choose from when recording a salary payment (deleted teachers are left out).</summary>
    public async Task<List<LookupItem>> TeachersAsync(CancellationToken ct)
    {
        access.Require(Permissions.FinanceManage);
        return await db.Teachers.Where(t => t.Status != PersonStatus.Archived).OrderBy(t => t.User!.FullName).Select(t => new LookupItem(t.Id, t.User!.FullName, null)).ToListAsync(ct);
    }

    /// <summary>Whose fees or salary is open: name, code, class and status only.</summary>
    public async Task<HrPersonDto> PersonAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.FinanceManage);
        return await db.Students.Where(s => s.Id == id).Select(s => new HrPersonDto(s.Id, s.User!.FullName, false, s.StudentCode,
                    db.GradeLevels.Where(g => g.Id == s.GradeLevelId).Select(g => g.Name).FirstOrDefault(), s.Status)).FirstOrDefaultAsync(ct)
            ?? await db.Teachers.Where(t => t.Id == id).Select(t => new HrPersonDto(t.Id, t.User!.FullName, true, t.EmployeeCode, null, t.Status)).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Person");
    }

    // ---------------- Team accounts (admin only) ----------------

    public async Task<List<HrUserDto>> TeamAsync(CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        return await db.Users.Where(u => u.TenantId == user.TenantId && u.Role == UserRole.HrAccounts).OrderBy(u => u.FullName)
            .Select(u => new HrUserDto(u.Id, u.FullName, u.Email!, u.IsActive, u.LastLoginAtUtc)).ToListAsync(ct);
    }

    private async Task<AppUser> TeamMemberAsync(Guid id, CancellationToken ct) =>
        await db.Users.FirstOrDefaultAsync(u => u.Id == id && u.TenantId == user.TenantId && u.Role == UserRole.HrAccounts, ct) ?? throw new NotFoundException("Team member");

    public async Task<CreatedPersonResponse> CreateTeamMemberAsync(CreateHrUserRequest r, IUserAccountService accounts, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var (_, tz) = await centre.GetAsync(ct);
        var account = await accounts.CreateAsync(user.TenantId, r.Email, Text.Required(r.FullName, "fullName", 150), UserRole.HrAccounts, tz, null, false, ct);
        audit.Record("hr.team_added", "User", account.UserId, r.FullName);
        await db.SaveChangesAsync(ct);
        return new CreatedPersonResponse(account.UserId, account.TemporaryPassword!);
    }

    public async Task UpdateTeamMemberAsync(Guid id, UpdateHrUserRequest r, IUserAccountService accounts, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var member = await TeamMemberAsync(id, ct);
        member.FullName = Text.Required(r.FullName, "fullName", 150);
        if (member.IsActive != r.IsActive)
        {
            await accounts.SetActiveAsync(id, r.IsActive, ct);
            audit.Record("hr.team_status", "User", id, r.IsActive ? "Active" : "Inactive");
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<TemporaryPasswordResponse> ResetTeamPasswordAsync(Guid id, IUserAccountService accounts, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        await TeamMemberAsync(id, ct);
        var password = await accounts.ResetPasswordAsync(id, ct);
        audit.Record("hr.team_password_reset", "User", id, null);
        await db.SaveChangesAsync(ct);
        return new TemporaryPasswordResponse(password);
    }

    /// <summary>
    /// Removes a team member. Someone whose name is on money or leave records is kept as a switched-off account; someone
    /// who recorded nothing is deleted for good.
    /// </summary>
    public async Task<RemovePersonResponse> DeleteTeamMemberAsync(Guid id, IUserAccountService accounts, CancellationToken ct)
    {
        access.Require(Permissions.UsersManage);
        var member = await TeamMemberAsync(id, ct);
        var name = member.FullName;
        var hasHistory = await db.FeePayments.AnyAsync(p => p.RecordedByUserId == id, ct) || await db.TeacherPayments.AnyAsync(p => p.RecordedByUserId == id, ct)
            || await db.Expenses.AnyAsync(e => e.RecordedByUserId == id, ct) || await db.Commissions.AnyAsync(c => c.RecordedByUserId == id || c.UserId == id, ct)
            || await db.LeaveRequests.AnyAsync(l => l.DecidedByUserId == id || l.RequestedByUserId == id, ct);
        if (hasHistory)
        {
            if (member.IsActive) await accounts.SetActiveAsync(id, false, ct);
            audit.Record("hr.team_deactivated", "User", id, "Deleted by admin; kept because their name is on records");
            await db.SaveChangesAsync(ct);
            return new RemovePersonResponse(false, $"{name} recorded payments or leave, so the account was switched off instead: they can no longer sign in and their name stays on those records.");
        }
        await accounts.DeleteAsync(id, ct);
        audit.Record("hr.team_deleted", "User", id, name);
        await db.SaveChangesAsync(ct);
        return new RemovePersonResponse(true, $"{name} was deleted.");
    }

    // ---------------- Leave ----------------

    private bool IsStaff => StaffRoles.Contains(user.Role);

    /// <summary>Leave for HR &amp; accounts: newest first, with how many classes a teacher has booked on those days.</summary>
    public async Task<LeaveListDto> LeaveAsync(LeaveStatus? status, DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        access.Require(Permissions.HrManage);
        var today = await centre.TodayAsync(ct);
        var q = db.LeaveRequests.AsQueryable();
        if (status is { } s) q = q.Where(l => l.Status == s);
        if (from is { } f) q = q.Where(l => l.ToDay >= f);
        if (to is { } t) q = q.Where(l => l.FromDay <= t);
        var rows = await q.OrderByDescending(l => l.FromDay).ThenByDescending(l => l.CreatedAtUtc).Take(300).ToListAsync(ct);
        return new LeaveListDto(await ToDtosAsync(rows, today, ct),
            await db.LeaveRequests.CountAsync(l => l.Status == LeaveStatus.Pending, ct),
            await db.LeaveRequests.CountAsync(l => l.Status == LeaveStatus.Approved && l.FromDay <= today && l.ToDay >= today, ct),
            await StaffAsync(ct));
    }

    /// <summary>The signed-in teacher's or staff member's own leave.</summary>
    public async Task<List<LeaveDto>> MyLeaveAsync(CancellationToken ct)
    {
        if (!IsStaff) throw new ForbiddenException();
        var rows = await db.LeaveRequests.Where(l => l.UserId == user.UserId).OrderByDescending(l => l.FromDay).Take(100).ToListAsync(ct);
        return await ToDtosAsync(rows, await centre.TodayAsync(ct), ct);
    }

    private async Task<List<LeaveDto>> ToDtosAsync(List<LeaveRequest> rows, DateOnly today, CancellationToken ct)
    {
        var ids = rows.SelectMany(l => new[] { l.UserId, l.DecidedByUserId ?? l.UserId }).Distinct().ToList();
        var people = await db.Users.Where(u => u.TenantId == user.TenantId && ids.Contains(u.Id)).Select(u => new { u.Id, u.FullName, u.Role }).ToDictionaryAsync(u => u.Id, ct);
        var booked = await BookedClassesAsync(rows.Where(l => l.ToDay >= today && l.Status is LeaveStatus.Pending or LeaveStatus.Approved).ToList(), ct);
        return rows.Select(l =>
        {
            var p = people.GetValueOrDefault(l.UserId);
            return new LeaveDto(l.Id, l.UserId, p?.FullName ?? "—", p is null ? "" : RoleName(p.Role), l.FromDay, l.ToDay, l.HalfDay, l.Days, l.Kind, l.Reason, l.Status,
                l.DecisionNote, l.DecidedByUserId is { } d ? people.GetValueOrDefault(d)?.FullName : null, l.CreatedAtUtc, booked.GetValueOrDefault(l.Id));
        }).ToList();
    }

    /// <summary>For each leave, the teacher's classes still booked on those days (centre's calendar days).</summary>
    private async Task<Dictionary<Guid, int>> BookedClassesAsync(List<LeaveRequest> leaves, CancellationToken ct)
    {
        if (leaves.Count == 0) return [];
        var (_, tz) = await centre.GetAsync(ct);
        var teachers = leaves.Select(l => l.UserId).Distinct().ToList();
        // A day either side covers every time zone; the exact day is compared after converting.
        var lo = leaves.Min(l => l.FromDay).AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var hi = leaves.Max(l => l.ToDay).AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var classes = (await db.Sessions.Where(s => teachers.Contains(s.TeacherId) && s.Status == SessionStatus.Scheduled && s.StartUtc >= lo && s.StartUtc < hi)
                .Select(s => new { s.TeacherId, s.StartUtc }).ToListAsync(ct))
            .Select(s => (s.TeacherId, Day: DateOnly.FromDateTime(ZonedTime.ToLocal(s.StartUtc, tz)))).ToList();
        return leaves.ToDictionary(l => l.Id, l => classes.Count(c => c.TeacherId == l.UserId && c.Day >= l.FromDay && c.Day <= l.ToDay));
    }

    /// <summary>A person asks for their own leave (waits for an answer), or HR &amp; accounts records leave for someone (approved at once).</summary>
    public async Task<Guid> SaveLeaveAsync(SaveLeaveRequest r, CancellationToken ct)
    {
        var forOther = r.UserId is { } id && id != user.UserId;
        if (forOther) access.Require(Permissions.HrManage);
        else if (!IsStaff) throw RequestValidationException.For("userId", "Choose whose leave this is.");
        var personId = r.UserId ?? user.UserId;
        var person = await db.Users.Where(u => u.Id == personId && u.TenantId == user.TenantId && u.IsActive && StaffRoles.Contains(u.Role))
            .Select(u => new { u.FullName }).FirstOrDefaultAsync(ct) ?? throw RequestValidationException.For("userId", "Choose a teacher or staff member.");
        if (!Enum.IsDefined(r.Kind)) throw RequestValidationException.For("kind", "Choose the kind of leave.");
        try { LeaveRequest.Validate(r.FromDay, r.ToDay, r.HalfDay); }
        catch (DomainException ex) { throw RequestValidationException.For("toDay", ex.Message); }
        var today = await centre.TodayAsync(ct);
        if (Math.Abs(r.FromDay.DayNumber - today.DayNumber) > 366) throw RequestValidationException.For("fromDay", "Choose a day within a year of today.");
        if (!forOther && r.ToDay < today) throw RequestValidationException.For("fromDay", "Leave you ask for cannot be in the past. Ask the office to record past leave.");
        if (await db.LeaveRequests.AnyAsync(l => l.UserId == personId && (l.Status == LeaveStatus.Pending || l.Status == LeaveStatus.Approved) && l.FromDay <= r.ToDay && l.ToDay >= r.FromDay, ct))
            throw RequestValidationException.For("fromDay", "There is already leave on some of these days.");

        var leave = new LeaveRequest
        {
            UserId = personId,
            FromDay = r.FromDay,
            ToDay = r.ToDay,
            HalfDay = r.HalfDay,
            Kind = r.Kind,
            Reason = Text.Optional(r.Reason, "reason", 300),
            RequestedByUserId = user.UserId,
            Status = forOther ? LeaveStatus.Approved : LeaveStatus.Pending,
        };
        if (forOther) (leave.DecidedByUserId, leave.DecidedAtUtc) = (user.UserId, clock.UtcNow);
        db.LeaveRequests.Add(leave);
        var days = $"{r.FromDay:yyyy-MM-dd} to {r.ToDay:yyyy-MM-dd} ({HrLabels.Days(leave.Days)})";
        audit.Record(forOther ? "hr.leave_recorded" : "hr.leave_requested", "LeaveRequest", leave.Id, $"{person.FullName} · {r.Kind} · {days}");
        if (forOther)
            await notifications.NotifyAsync([personId], NotificationType.LeaveAnswered, "Leave recorded", $"The office recorded leave for you: {days}.", "/leave", $"leave-recorded:{leave.Id}", ct);
        else
            await notifications.NotifyAsync(await DecidersAsync(ct), NotificationType.LeaveRequested, "Leave request", $"{person.FullName} asks for leave: {days}.", "/hr/leave", $"leave-requested:{leave.Id}", ct);
        await db.SaveChangesAsync(ct);
        return leave.Id;
    }

    /// <summary>Everyone who can answer a leave request: the HR &amp; accounts team and the admins.</summary>
    private Task<List<Guid>> DecidersAsync(CancellationToken ct) =>
        db.Users.Where(u => u.TenantId == user.TenantId && u.IsActive && (u.Role == UserRole.HrAccounts || u.Role == UserRole.InstitutionAdmin)).Select(u => u.Id).ToListAsync(ct);

    public async Task DecideLeaveAsync(Guid id, DecideLeaveRequest r, CancellationToken ct)
    {
        access.Require(Permissions.HrManage);
        var leave = await db.LeaveRequests.FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Leave");
        if (leave.UserId == user.UserId) throw new DomainException("Someone else has to answer your own leave.", "own_leave");
        if (leave.Status is LeaveStatus.Cancelled) throw new DomainException("This leave was cancelled.", "leave_closed");
        // An answer is changed by the admin only: answering again would skip the checks made when it was asked for.
        if (leave.Status is not LeaveStatus.Pending && !access.IsAdmin) throw new DomainException("This leave is already answered. Ask the admin to change the answer.", "leave_answered");
        var before = leave.Status;
        leave.Status = r.Approve ? LeaveStatus.Approved : LeaveStatus.Refused;
        leave.DecisionNote = Text.Optional(r.Note, "note", 300);
        (leave.DecidedByUserId, leave.DecidedAtUtc) = (user.UserId, clock.UtcNow);
        var days = $"{leave.FromDay:yyyy-MM-dd} to {leave.ToDay:yyyy-MM-dd}";
        audit.Record("hr.leave_decided", "LeaveRequest", id, $"{before} -> {leave.Status} · {days}");
        await notifications.NotifyAsync([leave.UserId], NotificationType.LeaveAnswered, r.Approve ? "Leave approved" : "Leave refused",
            $"Your leave {days} was {(r.Approve ? "approved" : "refused")}.{(leave.DecisionNote is { } n ? " " + n : "")}", "/leave", $"leave-answered:{id}:{leave.Status}", ct);
        if (r.Approve)
        {
            // Classes are the admin's to move: tell the admins when an approved leave leaves classes booked.
            var booked = (await BookedClassesAsync([leave], ct)).GetValueOrDefault(id);
            if (booked > 0)
            {
                var name = await db.Users.Where(u => u.Id == leave.UserId).Select(u => u.FullName).FirstAsync(ct);
                var admins = await db.Users.Where(u => u.TenantId == user.TenantId && u.IsActive && u.Role == UserRole.InstitutionAdmin).Select(u => u.Id).ToListAsync(ct);
                await notifications.NotifyAsync(admins, NotificationType.LeaveAnswered, "Classes during approved leave",
                    $"{name} is on leave {days} and has {booked} class{(booked == 1 ? "" : "es")} booked on those days. Move or cancel them.", "/sessions", $"leave-classes:{id}", ct);
            }
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The person cancels their own leave that has not started; HR &amp; accounts can cancel any.</summary>
    public async Task CancelLeaveAsync(Guid id, CancellationToken ct)
    {
        var leave = await db.LeaveRequests.FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Leave");
        var own = leave.UserId == user.UserId;
        if (!own && !user.Has(Permissions.HrManage)) throw new NotFoundException("Leave");
        if (leave.Status is LeaveStatus.Cancelled or LeaveStatus.Refused) throw new DomainException("This leave is already closed.", "leave_closed");
        // Nobody changes their own answered leave once it has started, HR & accounts included (only the admin does).
        if ((!user.Has(Permissions.HrManage) || (own && !access.IsAdmin)) && leave.Status == LeaveStatus.Approved && leave.FromDay <= await centre.TodayAsync(ct))
            throw new DomainException("This leave has started. Ask the office to change it.", "leave_started");
        var before = leave.Status;
        leave.Status = LeaveStatus.Cancelled;
        audit.Record("hr.leave_cancelled", "LeaveRequest", id, $"{before} -> Cancelled · {leave.FromDay:yyyy-MM-dd} to {leave.ToDay:yyyy-MM-dd}");
        if (!own)
            await notifications.NotifyAsync([leave.UserId], NotificationType.LeaveAnswered, "Leave cancelled", $"Your leave {leave.FromDay:yyyy-MM-dd} to {leave.ToDay:yyyy-MM-dd} was cancelled by the office.", "/leave", $"leave-cancelled:{id}", ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Changes the days, kind or reason of a leave that is waiting or approved. HR &amp; accounts can change anyone's but
    /// their own; a person can change their own only while it is still waiting for an answer.
    /// </summary>
    public async Task UpdateLeaveAsync(Guid id, SaveLeaveRequest r, CancellationToken ct)
    {
        var leave = await db.LeaveRequests.FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Leave");
        var own = leave.UserId == user.UserId;
        if (!own && !user.Has(Permissions.HrManage)) throw new NotFoundException("Leave");
        if (leave.Status is not (LeaveStatus.Pending or LeaveStatus.Approved)) throw new DomainException("This leave is closed and cannot be changed.", "leave_closed");
        if (own && leave.Status != LeaveStatus.Pending) throw new DomainException("This leave is already answered. Someone else has to change it.", "own_leave");
        if (!Enum.IsDefined(r.Kind)) throw RequestValidationException.For("kind", "Choose the kind of leave.");
        try { LeaveRequest.Validate(r.FromDay, r.ToDay, r.HalfDay); }
        catch (DomainException ex) { throw RequestValidationException.For("toDay", ex.Message); }
        var today = await centre.TodayAsync(ct);
        if (Math.Abs(r.FromDay.DayNumber - today.DayNumber) > 366) throw RequestValidationException.For("fromDay", "Choose a day within a year of today.");
        if (own && r.ToDay < today) throw RequestValidationException.For("fromDay", "Leave you ask for cannot be in the past. Ask the office to record past leave.");
        if (await db.LeaveRequests.AnyAsync(l => l.Id != id && l.UserId == leave.UserId && (l.Status == LeaveStatus.Pending || l.Status == LeaveStatus.Approved) && l.FromDay <= r.ToDay && l.ToDay >= r.FromDay, ct))
            throw RequestValidationException.For("fromDay", "There is already leave on some of these days.");
        var before = $"{leave.FromDay:yyyy-MM-dd} to {leave.ToDay:yyyy-MM-dd} ({HrLabels.Days(leave.Days)}) {leave.Kind}";
        (leave.FromDay, leave.ToDay, leave.HalfDay, leave.Kind, leave.Reason) = (r.FromDay, r.ToDay, r.HalfDay, r.Kind, Text.Optional(r.Reason, "reason", 300));
        var now = $"{leave.FromDay:yyyy-MM-dd} to {leave.ToDay:yyyy-MM-dd} ({HrLabels.Days(leave.Days)}) {leave.Kind}";
        audit.Record("hr.leave_updated", "LeaveRequest", id, $"{before} -> {now}");
        if (!own)
            await notifications.NotifyAsync([leave.UserId], NotificationType.LeaveAnswered, "Leave changed", $"The office changed your leave. It is now {leave.FromDay:yyyy-MM-dd} to {leave.ToDay:yyyy-MM-dd}.", "/leave", $"leave-changed:{id}:{clock.UtcNow.Ticks}", ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Deletes a leave entered by mistake (the audit log keeps a note). Nobody deletes their own.</summary>
    public async Task DeleteLeaveAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.HrManage);
        var leave = await db.LeaveRequests.FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw new NotFoundException("Leave");
        if (leave.UserId == user.UserId) throw new DomainException("Someone else has to delete your own leave.", "own_leave");
        var name = await db.Users.Where(u => u.Id == leave.UserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        db.LeaveRequests.Remove(leave);
        audit.Record("hr.leave_deleted", "LeaveRequest", id, $"{name} · {leave.Status} · {leave.FromDay:yyyy-MM-dd} to {leave.ToDay:yyyy-MM-dd}");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Office staff (not teachers) to choose from when recording staff pay.</summary>
    public async Task<List<StaffDto>> OfficeStaffAsync(CancellationToken ct)
    {
        access.Require(Permissions.FinanceManage);
        return (await StaffAsync(ct)).Where(s => s.Role != RoleName(UserRole.Teacher)).ToList();
    }

    // ---------------- Attendance (one month, figures only) ----------------

    public async Task<AttendanceMonthDto> AttendanceAsync(DateOnly? monthDay, CancellationToken ct)
    {
        access.Require(Permissions.HrManage);
        var (_, tz) = await centre.GetAsync(ct);
        var today = await centre.TodayAsync(ct);
        var month = monthDay is { } m ? new DateOnly(m.Year, m.Month, 1) : new DateOnly(today.Year, today.Month, 1);
        if (Math.Abs(month.DayNumber - today.DayNumber) > 366 * 5) throw RequestValidationException.For("month", "Choose a month within five years of today.");
        var last = month.AddMonths(1).AddDays(-1);
        var lo = month.AddDays(-1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var hi = last.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var sessions = (await db.Sessions.Where(s => s.StartUtc >= lo && s.StartUtc < hi)
                .Select(s => new { s.Id, s.TeacherId, s.Status, s.CancelledBecause, s.StartUtc, s.EndUtc }).ToListAsync(ct))
            .Where(s => DateOnly.FromDateTime(ZonedTime.ToLocal(s.StartUtc, tz)) is var day && day >= month && day <= last).ToList();
        var leave = await db.LeaveRequests.Where(l => l.Status == LeaveStatus.Approved && l.FromDay <= last && l.ToDay >= month)
            .Select(l => new { l.UserId, l.FromDay, l.ToDay, l.HalfDay }).ToListAsync(ct);
        decimal LeaveDays(Guid id) => leave.Where(l => l.UserId == id).Sum(l => LeaveRequest.DaysWithin(l.FromDay, l.ToDay, l.HalfDay, month, last));

        // Deleted teachers and students are off every working figure (kept only under ▸ Deleted).
        var teachers = await db.Teachers.Where(t => t.Status != PersonStatus.Archived).Select(t => new { t.Id, t.User!.FullName }).ToListAsync(ct);
        var teacherRows = teachers.Select(t =>
        {
            var mine = sessions.Where(s => s.TeacherId == t.Id).ToList();
            var taken = mine.Where(s => s.Status == SessionStatus.Completed).ToList();
            return new TeacherAttendanceDto(t.Id, t.FullName, mine.Count, taken.Count, mine.Count(s => s.Status is SessionStatus.Scheduled or SessionStatus.Live),
                mine.Count(s => s.Status == SessionStatus.Cancelled), mine.Count(s => s.Status == SessionStatus.Cancelled && s.CancelledBecause == CancellationKind.TeacherAbsent),
                taken.Sum(s => TeacherPayRules.Hours(s.StartUtc, s.EndUtc)), LeaveDays(t.Id));
        }).Where(r => r.Booked > 0 || r.LeaveDays > 0).OrderBy(r => r.Name).ToList();

        var completed = sessions.Where(s => s.Status == SessionStatus.Completed).Select(s => s.Id).ToList();
        var seats = await db.SessionParticipants.Where(p => completed.Contains(p.SessionId) && p.Status == ParticipantStatus.Active)
            .Select(p => new { p.SessionId, p.StudentId }).ToListAsync(ct);
        var marks = (await db.Attendance.Where(a => completed.Contains(a.SessionId)).Select(a => new { a.SessionId, a.StudentId, a.Status }).ToListAsync(ct))
            .ToDictionary(a => (a.SessionId, a.StudentId), a => a.Status);
        var studentIds = seats.Select(p => p.StudentId).Distinct().ToList();
        var students = await db.Students.Where(s => studentIds.Contains(s.Id) && s.Status != PersonStatus.Archived)
            .Select(s => new { s.Id, s.User!.FullName, Class = db.GradeLevels.Where(g => g.Id == s.GradeLevelId).Select(g => g.Name).FirstOrDefault() }).ToListAsync(ct);
        var studentRows = students.Select(s =>
        {
            var mine = seats.Where(p => p.StudentId == s.Id).Select(p => marks.TryGetValue((p.SessionId, s.Id), out var st) ? st : (AttendanceStatus?)null).ToList();
            return new StudentAttendanceDto(s.Id, s.FullName, s.Class, mine.Count, mine.Count(x => x == AttendanceStatus.Present), mine.Count(x => x == AttendanceStatus.Late),
                mine.Count(x => x == AttendanceStatus.Absent), mine.Count(x => x == AttendanceStatus.Excused), mine.Count(x => x is null));
        }).OrderBy(r => r.Name).ToList();

        var staff = (await db.Users.Where(u => u.TenantId == user.TenantId && (u.Role == UserRole.Marketing || u.Role == UserRole.HrAccounts) && u.IsActive)
                .OrderBy(u => u.FullName).Select(u => new { u.Id, u.FullName, u.Role }).ToListAsync(ct))
            .Select(u => new StaffAttendanceDto(u.Id, u.FullName, RoleName(u.Role), LeaveDays(u.Id))).ToList();
        return new AttendanceMonthDto(month, teacherRows, studentRows, staff);
    }

    // ---------------- Home ----------------

    public async Task<HrOverviewDto> OverviewAsync(CancellationToken ct)
    {
        access.Require(Permissions.HrManage);
        var today = await centre.TodayAsync(ct);
        var from = new DateOnly(today.Year, today.Month, 1);
        var money = await finance.SummaryAsync(from, null, ct);
        var ads = await marketing.AdSpendAsync(from, money.To, ct);
        var com = await commissions.TotalsAsync(from, money.To, ct);
        var away = await db.LeaveRequests.Where(l => l.Status == LeaveStatus.Approved && l.FromDay <= today && l.ToDay >= today)
            .Join(db.Users.Where(u => u.TenantId == user.TenantId), l => l.UserId, u => u.Id, (l, u) => new { u.FullName, u.Role, l.ToDay, l.HalfDay })
            .OrderBy(x => x.FullName).Take(50).ToListAsync(ct);
        // "From admissions": students whose first day falls in the month (deleted students are not counted).
        var joined = await db.Students.CountAsync(s => s.Status != PersonStatus.Archived && s.JoinedOn >= from && s.JoinedOn <= money.To, ct);
        return new HrOverviewDto(from, money.To, money.CurrencyCode, money.Income, money.Salaries, money.Expenses, money.Profit, ads.Spent + ads.OtherMarketing, com.Paid,
            money.FeesToCollect, money.SalariesOwed, com.Due, await db.LeaveRequests.CountAsync(l => l.Status == LeaveStatus.Pending, ct),
            away.Select(a => new HrLeaveTodayDto(a.FullName, RoleName(a.Role), a.ToDay, a.HalfDay)).ToList(), joined);
    }
}
