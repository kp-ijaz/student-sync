using StudentSync.Domain.Common;
using StudentSync.Domain.Hr;
using StudentSync.Domain.Identity;

namespace StudentSync.UnitTests;

public sealed class HrRulesTests
{
    private static DateOnly D(int month, int day) => new(2027, month, day);

    [Fact]
    public void Leave_days_count_both_ends_and_a_half_day_is_half()
    {
        Assert.Equal(1m, LeaveRequest.Count(D(3, 10), D(3, 10), false));
        Assert.Equal(3m, LeaveRequest.Count(D(3, 10), D(3, 12), false));
        Assert.Equal(0.5m, LeaveRequest.Count(D(3, 10), D(3, 10), true));
    }

    [Fact]
    public void Leave_across_a_month_end_is_split_between_the_months()
    {
        // 30 March – 2 April: two days in March, two in April, none in May.
        Assert.Equal(2m, LeaveRequest.DaysWithin(D(3, 30), D(4, 2), false, D(3, 1), D(3, 31)));
        Assert.Equal(2m, LeaveRequest.DaysWithin(D(3, 30), D(4, 2), false, D(4, 1), D(4, 30)));
        Assert.Equal(0m, LeaveRequest.DaysWithin(D(3, 30), D(4, 2), false, D(5, 1), D(5, 31)));
    }

    [Fact]
    public void Leave_dates_are_validated()
    {
        Assert.Throws<DomainException>(() => LeaveRequest.Validate(D(3, 12), D(3, 10), false));
        Assert.Throws<DomainException>(() => LeaveRequest.Validate(D(3, 10), D(3, 11), true));
        Assert.Throws<DomainException>(() => LeaveRequest.Validate(D(1, 1), D(1, 1).AddDays(LeaveRequest.MaxDays), false));
        LeaveRequest.Validate(D(1, 1), D(1, 1).AddDays(LeaveRequest.MaxDays - 1), false);
    }

    [Fact]
    public void A_percentage_commission_is_rounded_to_the_cent()
    {
        Assert.Equal(200m, Commission.PercentOf(2000m, 10m));
        Assert.Equal(33.33m, Commission.PercentOf(333.25m, 10m));
        Assert.Equal(0.13m, Commission.PercentOf(2.5m, 5m));
    }

    [Fact]
    public void Commission_rules_must_be_positive_and_a_percentage_at_most_100()
    {
        Assert.Throws<DomainException>(() => CommissionRule.Validate(CommissionBasis.PerAdmission, 0));
        Assert.Throws<DomainException>(() => CommissionRule.Validate(CommissionBasis.PercentOfFirstFee, 100.01m));
        CommissionRule.Validate(CommissionBasis.PercentOfFirstFee, 100);
        CommissionRule.Validate(CommissionBasis.PerAdmission, 500);
    }

    [Fact]
    public void Hr_and_accounts_holds_money_and_hr_permissions_only()
    {
        Assert.Equal(new[] { Permissions.FinanceManage, Permissions.HrManage }.Order(), RolePermissions.For(UserRole.HrAccounts).Order());
        Assert.DoesNotContain(Permissions.FinanceManage, RolePermissions.For(UserRole.Marketing));
        Assert.DoesNotContain(Permissions.FinanceManage, RolePermissions.For(UserRole.Teacher));
        Assert.DoesNotContain(Permissions.HrManage, RolePermissions.For(UserRole.Teacher));
        Assert.Contains(Permissions.FinanceManage, RolePermissions.For(UserRole.InstitutionAdmin));
    }
}
