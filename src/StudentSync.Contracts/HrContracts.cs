using StudentSync.Domain.Fees;
using StudentSync.Domain.Hr;

namespace StudentSync.Contracts;

// HR & accounts (owner decision 2026-12-22): the team's accounts, leave, attendance figures, commissions and ad spend.

public sealed record HrUserDto(Guid Id, string FullName, string Email, bool IsActive, DateTime? LastLoginAtUtc);
public sealed record CreateHrUserRequest(string FullName, string Email);
public sealed record UpdateHrUserRequest(string FullName, bool IsActive);

/// <summary>The little HR &amp; accounts needs to know about a person whose money they open: no contact details, marks or notes.</summary>
public sealed record HrPersonDto(Guid Id, string Name, bool IsTeacher, string? Code, string? ClassName, StudentSync.Domain.People.PersonStatus Status);

/// <summary>A teacher or staff member who can take leave or earn a commission.</summary>
public sealed record StaffDto(Guid UserId, string Name, string Role);

public sealed record LeaveDto(Guid Id, Guid UserId, string Name, string Role, DateOnly FromDay, DateOnly ToDay, bool HalfDay, decimal Days, LeaveKind Kind,
    string? Reason, LeaveStatus Status, string? DecisionNote, string? DecidedBy, DateTime RequestedAtUtc, int ClassesBooked);
public sealed record LeaveListDto(IReadOnlyList<LeaveDto> Items, int Pending, int OnLeaveToday, IReadOnlyList<StaffDto> Staff);
/// <param name="UserId">Whose leave it is; left empty when a person asks for their own.</param>
public sealed record SaveLeaveRequest(Guid? UserId, DateOnly FromDay, DateOnly ToDay, bool HalfDay, LeaveKind Kind, string? Reason);
public sealed record DecideLeaveRequest(bool Approve, string? Note);

public sealed record TeacherAttendanceDto(Guid TeacherId, string Name, int Booked, int Taken, int Upcoming, int Cancelled, int CancelledTeacherAway, decimal HoursTaught, decimal LeaveDays);
public sealed record StudentAttendanceDto(Guid StudentId, string Name, string? ClassName, int Classes, int Present, int Late, int Absent, int Excused, int NotMarked);
public sealed record StaffAttendanceDto(Guid UserId, string Name, string Role, decimal LeaveDays);
/// <summary>One month. Teachers: classes by what happened to them. Students: completed classes by the register. Staff: approved leave days.</summary>
public sealed record AttendanceMonthDto(DateOnly Month, IReadOnlyList<TeacherAttendanceDto> Teachers, IReadOnlyList<StudentAttendanceDto> Students, IReadOnlyList<StaffAttendanceDto> Staff);

public sealed record CommissionRuleDto(Guid UserId, string Name, CommissionBasis? Basis, decimal? Value, DateOnly? StartsOn);
/// <param name="Basis">Empty removes the rule.</param>
public sealed record SaveCommissionRuleRequest(CommissionBasis? Basis, decimal? Value, DateOnly? StartsOn);
public sealed record CommissionDto(Guid Id, Guid UserId, string Name, decimal Amount, string Reason, bool Automatic, DateOnly EarnedOn, CommissionStatus Status,
    DateOnly? PaidOn, string? CancelReason);
public sealed record CommissionsDto(string CurrencyCode, decimal Due, int DueCount, decimal PaidThisMonth, int Waiting, IReadOnlyList<CommissionDto> Items,
    IReadOnlyList<CommissionRuleDto> Rules, IReadOnlyList<StaffDto> Staff);
public sealed record SaveCommissionRequest(Guid UserId, decimal Amount, string Reason, DateOnly? EarnedOn = null);
/// <summary>Corrects a commission that is still to pay. <paramref name="UserId"/> can change only for one added by hand.</summary>
public sealed record UpdateCommissionRequest(Guid UserId, decimal Amount, string Reason, DateOnly? EarnedOn = null);
public sealed record PayCommissionRequest(DateOnly? PaidOn = null, PaymentMethod Method = PaymentMethod.Cash, string? Reference = null);
public sealed record CancelCommissionRequest(string Reason);

public sealed record AdSpendRowDto(Guid CampaignId, string Name, string Channel, string Status, decimal Budget, decimal Spent, int Leads, int Admitted, decimal? CostPerLead, decimal? CostPerAdmission);
/// <param name="OtherMarketing">Marketing expenses in the period that are not tied to a campaign.</param>
public sealed record AdSpendDto(DateOnly From, DateOnly To, string CurrencyCode, decimal Spent, decimal OtherMarketing, int Leads, int Admitted, decimal? CostPerAdmission, IReadOnlyList<AdSpendRowDto> Campaigns);

public sealed record HrLeaveTodayDto(string Name, string Role, DateOnly ToDay, bool HalfDay);
/// <summary>The HR &amp; accounts home: this month's money (cash basis), what is still open and who is away.</summary>
public sealed record HrOverviewDto(DateOnly From, DateOnly To, string CurrencyCode, decimal Income, decimal Salaries, decimal Expenses, decimal Profit,
    decimal AdSpend, decimal CommissionsPaid, decimal FeesToCollect, decimal SalariesOwed, decimal CommissionsDue, int LeavePending,
    IReadOnlyList<HrLeaveTodayDto> AwayToday, int NewStudents);

public static class HrLabels
{
    public static string Kind(LeaveKind k) => k switch { LeaveKind.Casual => "Casual", LeaveKind.Sick => "Sick", LeaveKind.Unpaid => "Unpaid", _ => "Other" };
    public static string Status(LeaveStatus s) => s switch { LeaveStatus.Pending => "Waiting", LeaveStatus.Approved => "Approved", LeaveStatus.Refused => "Refused", _ => "Cancelled" };
    public static string Status(CommissionStatus s) => s switch { CommissionStatus.Waiting => "Waiting for first fee", CommissionStatus.Due => "To pay", CommissionStatus.Paid => "Paid", _ => "Cancelled" };
    public static string Basis(CommissionBasis b) => b == CommissionBasis.PerAdmission ? "Fixed amount per admission" : "% of the first fee paid";
    public static string Days(decimal d) => d == 0.5m ? "Half day" : d == 1 ? "1 day" : $"{d:0.#} days";
}
