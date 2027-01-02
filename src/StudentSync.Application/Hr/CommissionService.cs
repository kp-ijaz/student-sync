using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Contracts;
using StudentSync.Domain.Common;
using StudentSync.Domain.Fees;
using StudentSync.Domain.Hr;
using StudentSync.Domain.Identity;
using StudentSync.Domain.Marketing;
using StudentSync.Domain.People;
using StudentSync.Domain.Scheduling;

namespace StudentSync.Application.Hr;

/// <summary>
/// Commissions (owner decision 2026-12-22): automatic for the marketing person who owns an admitted lead (a fixed amount,
/// or a percentage of the student's first fee payment), and entered by hand for anyone else. Paying a commission records
/// one expense (category Commission), so Finance counts the money exactly once. Needs <see cref="Permissions.FinanceManage"/>.
/// </summary>
public sealed class CommissionService(IAppDbContext db, ICurrentUser user, AccessPolicy access, AuditService audit, CentreService centre)
{
    private static readonly UserRole[] PayeeRoles = [UserRole.Teacher, UserRole.Marketing, UserRole.HrAccounts];

    /// <summary>
    /// Brings automatic commissions up to date. Safe to run any number of times: a lead has at most one commission
    /// (unique in the database), and a commission is never created for a lead closed before its owner's rule started.
    /// </summary>
    private async Task SyncAsync(CancellationToken ct)
    {
        var (currency, tz) = await centre.GetAsync(ct);
        var rules = await db.CommissionRules.ToDictionaryAsync(r => r.UserId, ct);
        var changed = false;
        var added = new List<Commission>();

        // A lead that is no longer Admitted loses its unpaid commission; the lead is released so a later admission earns again.
        var open = await db.Commissions.Where(c => c.LeadId != null && (c.Status == CommissionStatus.Due || c.Status == CommissionStatus.Waiting)).ToListAsync(ct);
        var leadIds = open.Select(c => c.LeadId!.Value).ToList();
        var leads = await db.Leads.Where(l => leadIds.Contains(l.Id)).Select(l => new { l.Id, l.Status, l.ConvertedStudentId }).ToDictionaryAsync(l => l.Id, ct);
        foreach (var c in open)
        {
            var lead = leads.GetValueOrDefault(c.LeadId!.Value);
            if (lead is null || lead.Status != LeadStatus.Admitted)
            {
                (c.Status, c.CancelReason, c.LeadId) = (CommissionStatus.Cancelled, "The lead is no longer admitted.", null);
                audit.Record("hr.commission_cancelled", "Commission", c.Id, "Lead no longer admitted");
                changed = true;
            }
            else if (c.Status == CommissionStatus.Waiting && lead.ConvertedStudentId is { } studentId && c.RuleValue is { } percent)
            {
                var first = await db.FeePayments.Where(p => p.StudentId == studentId && p.VoidedAtUtc == null).OrderBy(p => p.PaidOn).ThenBy(p => p.CreatedAtUtc)
                    .Select(p => new { p.Amount, p.PaidOn }).FirstOrDefaultAsync(ct);
                if (first is null) continue;
                (c.Amount, c.Status, c.EarnedOn) = (Commission.PercentOf(first.Amount, percent), CommissionStatus.Due, first.PaidOn);
                changed = true;
            }
        }

        if (rules.Count > 0)
        {
            var owners = rules.Keys.ToList();
            // Only a lead the admin linked to the admitted student earns: marking a lead Admitted is something its owner
            // can do alone, and must not be enough to be paid.
            var admitted = await db.Leads.Where(l => l.Status == LeadStatus.Admitted && l.ConvertedStudentId != null && l.ClosedAtUtc != null && l.AssignedToUserId != null && owners.Contains(l.AssignedToUserId.Value)
                    && !db.Commissions.Any(c => c.LeadId == l.Id))
                .Select(l => new { l.Id, l.StudentName, Owner = l.AssignedToUserId!.Value, Closed = l.ClosedAtUtc!.Value }).Take(500).ToListAsync(ct);
            foreach (var l in admitted)
            {
                var rule = rules[l.Owner];
                var day = DateOnly.FromDateTime(ZonedTime.ToLocal(l.Closed, tz));
                if (day < rule.StartsOn) continue;
                var fixedAmount = rule.Basis == CommissionBasis.PerAdmission;
                var commission = new Commission
                {
                    UserId = l.Owner,
                    LeadId = l.Id,
                    Basis = rule.Basis,
                    RuleValue = rule.Value,
                    CurrencyCode = currency,
                    EarnedOn = day,
                    Amount = fixedAmount ? rule.Value : 0,
                    Status = fixedAmount ? CommissionStatus.Due : CommissionStatus.Waiting,
                    Reason = fixedAmount ? $"Admission: {l.StudentName}" : $"Admission: {l.StudentName} ({rule.Value:0.##}% of the first fee)",
                    RecordedByUserId = user.UserId,
                };
                db.Commissions.Add(commission);
                added.Add(commission);
                changed = true;
            }
        }
        if (!changed) return;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // Two people opened the page at once and the other one created the same commission first: nothing to add.
            // Removing an entity that was only added drops it from the unit of work.
            foreach (var c in added) db.Commissions.Remove(c);
            await db.SaveChangesAsync(ct);
        }
    }

    public sealed record Totals(decimal Due, decimal Paid);

    /// <summary>What is still to pay now, and what was paid in the period. The caller checks permission.</summary>
    public async Task<Totals> TotalsAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        access.Require(Permissions.FinanceManage);
        await SyncAsync(ct);
        return new Totals(
            await db.Commissions.Where(c => c.Status == CommissionStatus.Due).SumAsync(c => (decimal?)c.Amount, ct) ?? 0,
            await db.Commissions.Where(c => c.Status == CommissionStatus.Paid && c.PaidOn >= from && c.PaidOn <= to).SumAsync(c => (decimal?)c.Amount, ct) ?? 0);
    }

    public async Task<CommissionsDto> ListAsync(CommissionStatus? status, CancellationToken ct)
    {
        access.Require(Permissions.FinanceManage);
        await SyncAsync(ct);
        var (currency, _) = await centre.GetAsync(ct);
        var today = await centre.TodayAsync(ct);
        var month = new DateOnly(today.Year, today.Month, 1);
        var q = db.Commissions.AsQueryable();
        if (status is { } s) q = q.Where(c => c.Status == s);
        var rows = await q.OrderBy(c => c.Status == CommissionStatus.Due ? 0 : c.Status == CommissionStatus.Waiting ? 1 : 2).ThenByDescending(c => c.EarnedOn).ThenByDescending(c => c.CreatedAtUtc)
            .Take(300).ToListAsync(ct);
        var people = await db.Users.Where(u => u.TenantId == user.TenantId && (PayeeRoles.Contains(u.Role) || u.Role == UserRole.InstitutionAdmin))
            .Select(u => new { u.Id, u.FullName, u.Role, u.IsActive }).ToListAsync(ct);
        var names = people.ToDictionary(p => p.Id, p => p.FullName);
        var rules = await db.CommissionRules.ToDictionaryAsync(r => r.UserId, ct);
        var deleted = await db.Teachers.Where(t => t.Status == PersonStatus.Archived).Select(t => t.Id).ToListAsync(ct);
        var totals = await TotalsNowAsync(month, month.AddMonths(1).AddDays(-1), ct);
        return new CommissionsDto(currency, totals.Due, await db.Commissions.CountAsync(c => c.Status == CommissionStatus.Due, ct), totals.Paid,
            await db.Commissions.CountAsync(c => c.Status == CommissionStatus.Waiting, ct),
            rows.Select(c => new CommissionDto(c.Id, c.UserId, names.GetValueOrDefault(c.UserId, "—"), c.Amount, c.Reason, c.Basis is not null, c.EarnedOn, c.Status, c.PaidOn, c.CancelReason)).ToList(),
            people.Where(p => p.Role == UserRole.Marketing && (p.IsActive || rules.ContainsKey(p.Id))).OrderBy(p => p.FullName)
                .Select(p => rules.GetValueOrDefault(p.Id) is { } r ? new CommissionRuleDto(p.Id, p.FullName, r.Basis, r.Value, r.StartsOn) : new CommissionRuleDto(p.Id, p.FullName, null, null, null)).ToList(),
            people.Where(p => p.IsActive && PayeeRoles.Contains(p.Role) && !deleted.Contains(p.Id)).OrderBy(p => p.FullName).Select(p => new StaffDto(p.Id, p.FullName, HrService.RoleName(p.Role))).ToList());
    }

    private async Task<Totals> TotalsNowAsync(DateOnly from, DateOnly to, CancellationToken ct) => new(
        await db.Commissions.Where(c => c.Status == CommissionStatus.Due).SumAsync(c => (decimal?)c.Amount, ct) ?? 0,
        await db.Commissions.Where(c => c.Status == CommissionStatus.Paid && c.PaidOn >= from && c.PaidOn <= to).SumAsync(c => (decimal?)c.Amount, ct) ?? 0);

    /// <summary>Sets, changes or removes (empty basis) a marketing person's rule. Commissions already created keep their amount.</summary>
    public async Task SaveRuleAsync(Guid userId, SaveCommissionRuleRequest r, CancellationToken ct)
    {
        access.Require(Permissions.FinanceManage);
        var name = await db.Users.Where(u => u.Id == userId && u.TenantId == user.TenantId && u.Role == UserRole.Marketing).Select(u => u.FullName).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Team member");
        var rule = await db.CommissionRules.FirstOrDefaultAsync(x => x.UserId == userId, ct);
        if (r.Basis is not { } basis)
        {
            if (rule is null) return;
            db.CommissionRules.Remove(rule);
            audit.Record("hr.commission_rule", "User", userId, $"{name}: removed");
            await db.SaveChangesAsync(ct);
            return;
        }
        if (!Enum.IsDefined(basis)) throw RequestValidationException.For("basis", "Choose how the commission is worked out.");
        var value = decimal.Round(r.Value ?? 0, 2);
        try { CommissionRule.Validate(basis, value); }
        catch (DomainException ex) { throw RequestValidationException.For("value", ex.Message); }
        var today = await centre.TodayAsync(ct);
        var starts = r.StartsOn ?? rule?.StartsOn ?? today;
        if (Math.Abs(starts.DayNumber - today.DayNumber) > 366 * 2) throw RequestValidationException.For("startsOn", "Choose a start day within two years of today.");
        var before = rule is null ? "none" : Describe(rule);
        if (rule is null) db.CommissionRules.Add(rule = new CommissionRule { UserId = userId });
        (rule.Basis, rule.Value, rule.StartsOn) = (basis, value, starts);
        audit.Record("hr.commission_rule", "User", userId, $"{name}: {before} -> {Describe(rule)}");
        await db.SaveChangesAsync(ct);
    }

    private static string Describe(CommissionRule r) => $"{(r.Basis == CommissionBasis.PerAdmission ? $"{r.Value:0.##} per admission" : $"{r.Value:0.##}% of first fee")} from {r.StartsOn:yyyy-MM-dd}";

    /// <summary>Nobody but the admin enters, changes or pays a commission that is their own.</summary>
    private void EnsureNotOwn(Guid payeeId)
    {
        if (payeeId == user.UserId && !access.IsAdmin) throw new ForbiddenException("This commission is your own. Ask the admin to enter, change, pay, cancel or delete it.");
    }

    /// <summary>A commission entered by hand, for a teacher or staff member.</summary>
    public async Task<Guid> AddAsync(SaveCommissionRequest r, CancellationToken ct)
    {
        access.Require(Permissions.FinanceManage);
        EnsureNotOwn(r.UserId);
        var name = await db.Users.Where(u => u.Id == r.UserId && u.TenantId == user.TenantId && u.IsActive && PayeeRoles.Contains(u.Role)).Select(u => u.FullName).FirstOrDefaultAsync(ct)
            ?? throw RequestValidationException.For("userId", "Choose a teacher or staff member.");
        try { Expense.Validate(r.Amount); }
        catch (DomainException ex) { throw RequestValidationException.For("amount", ex.Message); }
        var (currency, _) = await centre.GetAsync(ct);
        var today = await centre.TodayAsync(ct);
        var day = r.EarnedOn ?? today;
        if (day > today || day < today.AddYears(-2)) throw RequestValidationException.For("earnedOn", "Choose a day in the last two years.");
        var c = new Commission
        {
            UserId = r.UserId,
            Amount = decimal.Round(r.Amount, 2),
            CurrencyCode = currency,
            Reason = Text.Required(r.Reason, "reason", 300),
            EarnedOn = day,
            Status = CommissionStatus.Due,
            RecordedByUserId = user.UserId,
        };
        db.Commissions.Add(c);
        audit.Record("hr.commission_added", "Commission", c.Id, $"{name} · {c.Amount:0.##} {currency} · {c.Reason}");
        await db.SaveChangesAsync(ct);
        return c.Id;
    }

    /// <summary>
    /// Corrects a commission that is still to pay: the amount, what it is for and the day. The person can change only on
    /// one added by hand (an automatic one belongs to the owner of its lead). A paid one is changed by undoing the payment first.
    /// </summary>
    public async Task UpdateAsync(Guid id, UpdateCommissionRequest r, CancellationToken ct)
    {
        access.Require(Permissions.FinanceManage);
        var c = await FindAsync(id, ct);
        if (c.Status != CommissionStatus.Due)
            throw new DomainException(c.Status == CommissionStatus.Paid ? "Undo the payment first, then change it." : "Only a commission that is to pay can be changed.", "commission_not_due");
        try { Expense.Validate(r.Amount); }
        catch (DomainException ex) { throw RequestValidationException.For("amount", ex.Message); }
        var today = await centre.TodayAsync(ct);
        var day = r.EarnedOn ?? c.EarnedOn;
        if (day > today || day < today.AddYears(-2)) throw RequestValidationException.For("earnedOn", "Choose a day in the last two years.");
        if (r.UserId != c.UserId)
        {
            if (c.Basis is not null) throw RequestValidationException.For("userId", "An automatic commission belongs to the person who owns the lead.");
            if (!await db.Users.AnyAsync(u => u.Id == r.UserId && u.TenantId == user.TenantId && u.IsActive && PayeeRoles.Contains(u.Role), ct))
                throw RequestValidationException.For("userId", "Choose a teacher or staff member.");
        }
        EnsureNotOwn(c.UserId);
        EnsureNotOwn(r.UserId);
        var before = $"{c.Amount:0.##} · {c.Reason} · {c.EarnedOn:yyyy-MM-dd}";
        (c.UserId, c.Amount, c.Reason, c.EarnedOn) = (r.UserId, decimal.Round(r.Amount, 2), Text.Required(r.Reason, "reason", 300), day);
        audit.Record("hr.commission_updated", "Commission", id, $"{before} -> {c.Amount:0.##} · {c.Reason} · {c.EarnedOn:yyyy-MM-dd}");
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Deletes a commission added by hand that is not paid (entered by mistake). An automatic one is cancelled instead:
    /// deleting it would let the same admission earn it again.
    /// </summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.FinanceManage);
        var c = await FindAsync(id, ct);
        EnsureNotOwn(c.UserId);
        if (c.Status == CommissionStatus.Paid) throw new DomainException("Undo the payment first.", "commission_paid");
        if (c.Basis is not null) throw new DomainException("An automatic commission cannot be deleted. Cancel it instead.", "commission_automatic");
        db.Commissions.Remove(c);
        audit.Record("hr.commission_deleted", "Commission", id, $"{c.Amount:0.##} {c.CurrencyCode} · {c.Reason}");
        await db.SaveChangesAsync(ct);
    }

    private async Task<Commission> FindAsync(Guid id, CancellationToken ct) => await db.Commissions.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Commission");

    /// <summary>Pays a commission once: the status check and the expense are saved together, and an expense belongs to at most one commission.</summary>
    public async Task PayAsync(Guid id, PayCommissionRequest r, CancellationToken ct)
    {
        access.Require(Permissions.FinanceManage);
        var c = await FindAsync(id, ct);
        EnsureNotOwn(c.UserId);
        if (c.Status != CommissionStatus.Due) throw new DomainException(c.Status == CommissionStatus.Paid ? "This commission is already paid." : "This commission cannot be paid.", "commission_not_due");
        if (!Enum.IsDefined(r.Method) || r.Method == PaymentMethod.Online) throw RequestValidationException.For("method", "Choose how it was paid.");
        var today = await centre.TodayAsync(ct);
        var day = r.PaidOn ?? today;
        if (day > today || day < today.AddYears(-2)) throw RequestValidationException.For("paidOn", "Choose a day in the last two years.");
        var name = await db.Users.Where(u => u.Id == c.UserId).Select(u => u.FullName).FirstAsync(ct);
        var expense = new Expense
        {
            SpentOn = day,
            Category = ExpenseCategory.Commission,
            Amount = c.Amount,
            CurrencyCode = c.CurrencyCode,
            Description = Truncate($"Commission · {c.Reason}", 300),
            PaidTo = Truncate(name, 150),
            Method = r.Method,
            Reference = Text.Optional(r.Reference, "reference", 100),
            RecordedByUserId = user.UserId,
        };
        // The expense and the status change commit together, and the status changes only if it is still "to pay" in the
        // database: two people pressing Pay at the same moment record one payment, not two.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Expenses.Add(expense);
        audit.Record("hr.commission_paid", "Commission", id, $"{name} · {c.Amount:0.##} {c.CurrencyCode} on {day:yyyy-MM-dd}");
        await db.SaveChangesAsync(ct);
        var claimed = await db.Commissions.Where(x => x.Id == id && x.Status == CommissionStatus.Due)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, CommissionStatus.Paid).SetProperty(x => x.PaidOn, (DateOnly?)day).SetProperty(x => x.ExpenseId, (Guid?)expense.Id), ct);
        if (claimed == 0)
        {
            await tx.RollbackAsync(ct);
            throw new DomainException("This commission is already paid.", "commission_not_due");
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>Takes a payment back (entered by mistake): the expense is removed and the commission is to pay again.</summary>
    public async Task UndoPayAsync(Guid id, CancellationToken ct)
    {
        access.Require(Permissions.FinanceManage);
        var c = await FindAsync(id, ct);
        EnsureNotOwn(c.UserId); // taking the payment back would let one's own commission be paid a second time
        if (c.Status != CommissionStatus.Paid) throw new DomainException("This commission is not paid.", "commission_not_paid");
        var expenseId = c.ExpenseId;
        (c.Status, c.PaidOn, c.ExpenseId) = (CommissionStatus.Due, null, null);
        audit.Record("hr.commission_payment_undone", "Commission", id, $"{c.Amount:0.##} {c.CurrencyCode}");
        await db.SaveChangesAsync(ct);
        if (expenseId is { } eid && await db.Expenses.FirstOrDefaultAsync(e => e.Id == eid, ct) is { } expense)
        {
            db.Expenses.Remove(expense);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task CancelAsync(Guid id, CancelCommissionRequest r, CancellationToken ct)
    {
        access.Require(Permissions.FinanceManage);
        var c = await FindAsync(id, ct);
        EnsureNotOwn(c.UserId);
        if (c.Status is CommissionStatus.Paid) throw new DomainException("Undo the payment first.", "commission_paid");
        if (c.Status is CommissionStatus.Cancelled) return;
        (c.Status, c.CancelReason) = (CommissionStatus.Cancelled, Text.Required(r.Reason, "reason", 300));
        audit.Record("hr.commission_cancelled", "Commission", id, c.CancelReason);
        await db.SaveChangesAsync(ct);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
