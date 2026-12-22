using StudentSync.Domain.Common;
using StudentSync.Domain.Fees;

namespace StudentSync.Domain.Hr;

public enum LeaveKind { Casual, Sick, Unpaid, Other }
public enum LeaveStatus { Pending, Approved, Refused, Cancelled }

/// <summary>
/// Leave of a teacher or staff member (owner decision 2026-12-22). The person asks in their portal (Pending) and HR &amp;
/// accounts answers; HR can also record leave for anyone, which is approved at once. Days are calendar days, both ends
/// included; a half day is always a single day.
/// </summary>
public class LeaveRequest : TenantEntity
{
    public Guid UserId { get; set; }
    public DateOnly FromDay { get; set; }
    public DateOnly ToDay { get; set; }
    public bool HalfDay { get; set; }
    public LeaveKind Kind { get; set; }
    public string? Reason { get; set; }
    public LeaveStatus Status { get; set; } = LeaveStatus.Pending;
    public Guid RequestedByUserId { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public string? DecisionNote { get; set; }

    public const int MaxDays = 60;

    public decimal Days => Count(FromDay, ToDay, HalfDay);

    public static decimal Count(DateOnly from, DateOnly to, bool halfDay) => halfDay ? 0.5m : to.DayNumber - from.DayNumber + 1;

    /// <summary>The part of this leave that falls inside a period (for monthly figures).</summary>
    public static decimal DaysWithin(DateOnly from, DateOnly to, bool halfDay, DateOnly periodFrom, DateOnly periodTo)
    {
        var a = from > periodFrom ? from : periodFrom;
        var b = to < periodTo ? to : periodTo;
        return b < a ? 0 : Count(a, b, halfDay);
    }

    public static void Validate(DateOnly from, DateOnly to, bool halfDay)
    {
        if (to < from) throw new DomainException("The last day is before the first day.", "invalid_leave_dates");
        if (to.DayNumber - from.DayNumber + 1 > MaxDays) throw new DomainException($"One leave can cover at most {MaxDays} days.", "leave_too_long");
        if (halfDay && to != from) throw new DomainException("A half day is a single day.", "invalid_half_day");
    }
}

/// <summary>How an automatic commission is worked out when a lead owned by this person is admitted.</summary>
public enum CommissionBasis
{
    /// <summary>A fixed amount for each admission.</summary>
    PerAdmission,
    /// <summary>A percentage of the first fee payment received from the admitted student.</summary>
    PercentOfFirstFee,
}

/// <summary>One person's commission rule. Applies to leads closed as admitted on or after <see cref="StartsOn"/>.</summary>
public class CommissionRule : TenantEntity
{
    public Guid UserId { get; set; }
    public CommissionBasis Basis { get; set; }
    /// <summary>The amount (PerAdmission) or the percentage 0–100 (PercentOfFirstFee).</summary>
    public decimal Value { get; set; }
    public DateOnly StartsOn { get; set; }

    public static void Validate(CommissionBasis basis, decimal value)
    {
        if (basis == CommissionBasis.PercentOfFirstFee ? value is <= 0 or > 100 : value is <= 0 or > 100_000_000)
            throw new DomainException(basis == CommissionBasis.PercentOfFirstFee ? "Enter a percentage between 0 and 100." : "Enter an amount greater than zero.", "invalid_commission_rule");
    }
}

public enum CommissionStatus
{
    /// <summary>Automatic, percentage of the first fee: the student has not paid yet, so there is no amount.</summary>
    Waiting,
    Due,
    Paid,
    Cancelled,
}

/// <summary>
/// Money owed to a person for an admission or for another reason entered by hand. Paying it records one
/// <see cref="Expense"/> (category Commission), so Finance counts the money once; undoing the payment removes that expense.
/// </summary>
public class Commission : TenantEntity
{
    public Guid UserId { get; set; }
    /// <summary>Zero while <see cref="CommissionStatus.Waiting"/>.</summary>
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = "USD";
    public string Reason { get; set; } = "";
    /// <summary>Set for an automatic commission: at most one per lead.</summary>
    public Guid? LeadId { get; set; }
    public CommissionBasis? Basis { get; set; }
    /// <summary>The rule's value when the commission was created.</summary>
    public decimal? RuleValue { get; set; }
    public DateOnly EarnedOn { get; set; }
    public CommissionStatus Status { get; set; } = CommissionStatus.Due;
    public DateOnly? PaidOn { get; set; }
    public Guid? ExpenseId { get; set; }
    public string? CancelReason { get; set; }
    public Guid RecordedByUserId { get; set; }

    public static decimal PercentOf(decimal payment, decimal percent) => decimal.Round(payment * percent / 100m, 2, MidpointRounding.AwayFromZero);
}
