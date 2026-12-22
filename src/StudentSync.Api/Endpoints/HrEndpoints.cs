using StudentSync.Application.Common;
using StudentSync.Application.Hr;
using StudentSync.Application.Marketing;
using StudentSync.Contracts;
using StudentSync.Domain.Hr;

namespace StudentSync.Api.Endpoints;

/// <summary>
/// HR &amp; accounts (owner decision 2026-12-22): leave, attendance figures, commissions, ad spend and the team's accounts.
/// Every route checks its permission in the service: <c>hr.manage</c> for leave and attendance, <c>finance.manage</c> for
/// commissions and ad spend (admins and the HR &amp; accounts team hold both), <c>users.manage</c> for the team's accounts
/// (admin only). A person's own leave (<c>/me/leave</c>) needs only a teacher or staff sign-in.
/// </summary>
public static class HrEndpoints
{
    public static void MapHr(this RouteGroupBuilder api)
    {
        var h = api.MapGroup("/hr").WithTags("HR & accounts");
        h.MapGet("/overview", (HrService s, CancellationToken ct) => s.OverviewAsync(ct));
        h.MapGet("/teachers", (HrService s, CancellationToken ct) => s.TeachersAsync(ct));
        h.MapGet("/people/{id:guid}", (Guid id, HrService s, CancellationToken ct) => s.PersonAsync(id, ct));
        h.MapGet("/attendance", (DateOnly? month, HrService s, CancellationToken ct) => s.AttendanceAsync(month, ct));

        h.MapGet("/leave", (LeaveStatus? status, DateOnly? from, DateOnly? to, HrService s, CancellationToken ct) => s.LeaveAsync(status, from, to, ct));
        h.MapPost("/leave", async (SaveLeaveRequest r, HrService s, CancellationToken ct) => new IdResponse(await s.SaveLeaveAsync(r, ct)));
        h.MapPut("/leave/{id:guid}", async (Guid id, SaveLeaveRequest r, HrService s, CancellationToken ct) => { await s.UpdateLeaveAsync(id, r, ct); return Results.NoContent(); });
        h.MapDelete("/leave/{id:guid}", async (Guid id, HrService s, CancellationToken ct) => { await s.DeleteLeaveAsync(id, ct); return Results.NoContent(); });
        h.MapGet("/office-staff", (HrService s, CancellationToken ct) => s.OfficeStaffAsync(ct));
        h.MapPost("/leave/{id:guid}/decide", async (Guid id, DecideLeaveRequest r, HrService s, CancellationToken ct) => { await s.DecideLeaveAsync(id, r, ct); return Results.NoContent(); });
        h.MapPost("/leave/{id:guid}/cancel", async (Guid id, HrService s, CancellationToken ct) => { await s.CancelLeaveAsync(id, ct); return Results.NoContent(); });

        h.MapGet("/commissions", (CommissionStatus? status, CommissionService s, CancellationToken ct) => s.ListAsync(status, ct));
        h.MapPost("/commissions", async (SaveCommissionRequest r, CommissionService s, CancellationToken ct) => new IdResponse(await s.AddAsync(r, ct)));
        h.MapPut("/commissions/{id:guid}", async (Guid id, UpdateCommissionRequest r, CommissionService s, CancellationToken ct) => { await s.UpdateAsync(id, r, ct); return Results.NoContent(); });
        h.MapDelete("/commissions/{id:guid}", async (Guid id, CommissionService s, CancellationToken ct) => { await s.DeleteAsync(id, ct); return Results.NoContent(); });
        h.MapPost("/commissions/{id:guid}/pay", async (Guid id, PayCommissionRequest r, CommissionService s, CancellationToken ct) => { await s.PayAsync(id, r, ct); return Results.NoContent(); });
        h.MapPost("/commissions/{id:guid}/undo-payment", async (Guid id, CommissionService s, CancellationToken ct) => { await s.UndoPayAsync(id, ct); return Results.NoContent(); });
        h.MapPost("/commissions/{id:guid}/cancel", async (Guid id, CancelCommissionRequest r, CommissionService s, CancellationToken ct) => { await s.CancelAsync(id, r, ct); return Results.NoContent(); });
        h.MapPut("/commission-rules/{userId:guid}", async (Guid userId, SaveCommissionRuleRequest r, CommissionService s, CancellationToken ct) => { await s.SaveRuleAsync(userId, r, ct); return Results.NoContent(); });

        // Ad spend: the campaigns' money. Adding an amount records one expense (category Marketing) against the campaign.
        h.MapGet("/ad-spend", async (DateOnly? from, DateOnly? to, MarketingService s, CentreService centre, CancellationToken ct) =>
        {
            var today = await centre.TodayAsync(ct);
            var (a, b) = StudentSync.Application.Fees.FinanceService.Range(from, to, today);
            return await s.AdSpendAsync(a, b, ct);
        });
        h.MapPost("/ad-spend/{campaignId:guid}", async (Guid campaignId, AddCampaignSpendRequest r, MarketingService s, CancellationToken ct) => new IdResponse(await s.AddSpendAsync(campaignId, r, ct)));

        // The team's sign-in accounts: created and managed by the admin only (no self-registration).
        h.MapGet("/team", (HrService s, CancellationToken ct) => s.TeamAsync(ct));
        h.MapPost("/team", (CreateHrUserRequest r, HrService s, IUserAccountService accounts, CancellationToken ct) => s.CreateTeamMemberAsync(r, accounts, ct));
        h.MapPut("/team/{id:guid}", async (Guid id, UpdateHrUserRequest r, HrService s, IUserAccountService accounts, CancellationToken ct) => { await s.UpdateTeamMemberAsync(id, r, accounts, ct); return Results.NoContent(); });
        h.MapPost("/team/{id:guid}/password-reset", (Guid id, HrService s, IUserAccountService accounts, CancellationToken ct) => s.ResetTeamPasswordAsync(id, accounts, ct));
        h.MapDelete("/team/{id:guid}", (Guid id, HrService s, IUserAccountService accounts, CancellationToken ct) => s.DeleteTeamMemberAsync(id, accounts, ct));

        // A teacher's or staff member's own leave.
        var mine = api.MapGroup("/me/leave").WithTags("HR & accounts");
        mine.MapGet("/", (HrService s, CancellationToken ct) => s.MyLeaveAsync(ct));
        mine.MapPost("/", async (SaveLeaveRequest r, HrService s, CancellationToken ct) => new IdResponse(await s.SaveLeaveAsync(r with { UserId = null }, ct)));
        mine.MapPut("/{id:guid}", async (Guid id, SaveLeaveRequest r, HrService s, CancellationToken ct) => { await s.UpdateLeaveAsync(id, r, ct); return Results.NoContent(); });
        mine.MapPost("/{id:guid}/cancel", async (Guid id, HrService s, CancellationToken ct) => { await s.CancelLeaveAsync(id, ct); return Results.NoContent(); });
    }
}
