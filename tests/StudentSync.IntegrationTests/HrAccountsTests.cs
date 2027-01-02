using System.Net;
using System.Net.Http.Json;
using StudentSync.Contracts;
using StudentSync.Domain.Fees;
using StudentSync.Domain.Hr;
using StudentSync.Domain.Marketing;

namespace StudentSync.IntegrationTests;

/// <summary>
/// HR &amp; accounts (owner decision 2026-12-22): the admin creates the team's accounts; the team works with money and HR
/// records and nothing else; leave is asked for, answered and audited; a commission is created once per admitted lead
/// and paid once; other roles and other institutions are shut out.
/// </summary>
public sealed class HrAccountsTests(ApiFixture api)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private async Task<(Client Admin, Client Hr, Guid HrId)> TeamAsync(string tag)
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var email = $"hr-{tag}@horizon.example.test";
        var created = await admin.Post<CreatedPersonResponse>("hr/team", new CreateHrUserRequest($"Accounts {tag} (Demo)", email));
        var first = await api.LoginAsync(email, created.TemporaryPassword);
        await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, "AccountsPass123"));
        return (admin, await api.LoginAsync(email, "AccountsPass123"), created.Id);
    }

    private async Task<(Client Marketer, Guid Id)> MarketerAsync(Client admin, string tag)
    {
        var email = $"mkc-{tag}@horizon.example.test";
        var created = await admin.Post<CreatedPersonResponse>("marketing/team", new CreateMarketingUserRequest($"Marketer {tag} (Demo)", email));
        var first = await api.LoginAsync(email, created.TemporaryPassword);
        await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, "MarketingPass123"));
        return (await api.LoginAsync(email, "MarketingPass123"), created.Id);
    }

    [Fact]
    public async Task Hr_and_accounts_sees_money_and_hr_records_only()
    {
        var (admin, hr, _) = await TeamAsync(Tag());
        Assert.Equal(Domain.Identity.UserRole.HrAccounts, hr.Auth.User.Role);
        var aisha = (await api.LoginAsync(Accounts.Aisha)).UserId;
        var amira = (await api.LoginAsync(Accounts.Amira)).UserId;

        // Their own section works: money, payouts, attendance figures, leave.
        foreach (var path in new[] { "hr/overview", "hr/attendance", "hr/leave", "hr/commissions", "hr/ad-spend", "hr/teachers", $"hr/people/{aisha}", $"hr/people/{amira}",
                     "fees/due", "finance/summary", "finance/entries", "finance/former", $"salaries?month={Today:yyyy-MM-01}", $"students/{aisha}/fees", $"teachers/{amira}/pay", "me/leave" })
            Assert.True((await hr.GetRaw(path)).StatusCode == HttpStatusCode.OK, $"GET {path} should work for HR & accounts");

        // Nothing about profiles, classes, learning, messages, marketing leads or settings.
        var leaks = new List<string>();
        foreach (var path in new[] { "students", $"students/{aisha}", "students/lookup", $"students/{aisha}/hours", $"students/{aisha}/progress", "teachers",
                     "institution/settings", "institution/audit", "institution/branding", "reports/institution", "reports/students", "dashboard/admin", "dashboard/teacher",
                     "dashboard/student", "marketing/team", "marketing/leads", "marketing/overview", "marketing/campaigns", "hr/team", "academics/grades", "academics/subjects",
                     "academics/batches", "contacts", "conversations", "questions", "exams", "assignments", "doubts", "materials", "videos", "library/notes", "library/recordings",
                     "my/subjects", "me/learning-plan", "class-requests", "progress-reports", "ai/usage", "automations" })
        {
            var r = await hr.GetRaw(path);
            if (r.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound) continue;
            var body = (await r.Content.ReadAsStringAsync()).Trim();
            if (r.IsSuccessStatusCode && (body == "[]" || body.Contains("\"items\":[]"))) continue;
            leaks.Add($"GET {path} → {(int)r.StatusCode} {body[..Math.Min(body.Length, 80)]}");
        }
        Assert.True(leaks.Count == 0, string.Join("\n", leaks));
        var sessions = await hr.GetRaw("sessions?limit=50");
        Assert.True(sessions.StatusCode == HttpStatusCode.Forbidden || (await sessions.Content.ReadFromJsonAsync<List<SessionListItemDto>>(ApiFixture.Json))!.Count == 0);

        // They cannot create accounts of any kind, and the person lookup gives no contact details.
        Assert.Equal(HttpStatusCode.Forbidden, (await hr.PostRaw("hr/team", new CreateHrUserRequest("X", $"x-{Tag()}@horizon.example.test"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await hr.PostRaw("marketing/team", new CreateMarketingUserRequest("X", $"x-{Tag()}@horizon.example.test"))).StatusCode);
        var person = await (await hr.GetRaw($"hr/people/{aisha}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("@", person);
        Assert.DoesNotContain("phone", person, StringComparison.OrdinalIgnoreCase);

        // Teachers, students and the marketing team cannot open the section; another institution sees none of it.
        var (marketer, _) = await MarketerAsync(admin, Tag());
        foreach (var client in new[] { await api.LoginAsync(Accounts.Amira), await api.LoginAsync(Accounts.Aisha), marketer })
            foreach (var path in new[] { "hr/overview", "hr/attendance", "hr/leave", "hr/commissions", "hr/ad-spend", "hr/teachers", $"hr/people/{aisha}", "finance/summary", "fees/due" })
                Assert.Equal(HttpStatusCode.Forbidden, (await client.GetRaw(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.LoginAsync(Accounts.Aisha)).GetRaw("me/leave")).StatusCode);
        var other = await api.LoginAsync(Accounts.OtherAdmin);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetRaw($"hr/people/{aisha}")).StatusCode);
        Assert.DoesNotContain((await other.Get<LeaveListDto>("hr/leave")).Staff, s => s.UserId == amira);
    }

    [Fact]
    public async Task Hr_and_accounts_records_money()
    {
        var tag = Tag();
        var (admin, hr, _) = await TeamAsync(tag);
        var student = (await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Fees {tag} (Demo Student)", $"hrf-{tag}@horizon.example.test", $"HF-{tag}", null, null, "Asia/Dubai"))).Id;

        // Sells hours and takes a payment; the money shows in Finance.
        var package = (await hr.Post<IdResponse>($"students/{student}/packages", new SavePackageRequest(10, 4000))).Id;
        await hr.Post<IdResponse>($"students/{student}/packages/{package}/payments", new RecordPaymentRequest(1500));
        var fees = await hr.Get<StudentFeesDto>($"students/{student}/fees");
        Assert.Equal((1500m, 2500m), (fees.Paid, fees.Due));

        // Records an expense; cannot type in a commission as an expense.
        var expense = (await hr.Post<IdResponse>("finance/expenses", new SaveExpenseRequest(Today, ExpenseCategory.Supplies, 120, $"Markers {tag}"))).Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await hr.PostRaw("finance/expenses", new SaveExpenseRequest(Today, ExpenseCategory.Commission, 50, "typed in"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await hr.DeleteRaw($"finance/expenses/{expense}")).StatusCode);

        // Still cannot touch what is the admin's: the student record, fee-plan setup, settings.
        Assert.Equal(HttpStatusCode.Forbidden, (await hr.DeleteRaw($"students/{student}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await hr.PostRaw("fee-plans", new { name = "X", hours = 10, price = 100 })).StatusCode);
    }

    [Fact]
    public async Task Leave_is_asked_for_answered_and_kept_apart()
    {
        var (admin, hr, hrId) = await TeamAsync(Tag());
        var teacher = await api.LoginAsync(Accounts.Daniel);
        var from = Today.AddDays(200 + Random.Shared.Next(0, 100));

        // A teacher asks; it waits. Bad dates and overlaps are refused; a student cannot ask.
        var id = (await teacher.Post<IdResponse>("me/leave", new SaveLeaveRequest(null, from, from.AddDays(2), false, LeaveKind.Casual, "Family function"))).Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PostRaw("me/leave", new SaveLeaveRequest(null, from.AddDays(1), from.AddDays(1), false, LeaveKind.Sick, null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PostRaw("me/leave", new SaveLeaveRequest(null, from.AddDays(9), from.AddDays(8), false, LeaveKind.Sick, null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await teacher.PostRaw("me/leave", new SaveLeaveRequest(null, Today.AddDays(-3), Today.AddDays(-3), false, LeaveKind.Sick, null))).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await (await api.LoginAsync(Accounts.Aisha)).PostRaw("me/leave", new SaveLeaveRequest(null, from, from, false, LeaveKind.Sick, null))).StatusCode);
        // Sending someone else's id through the own-leave route still makes it the caller's own.
        var mine = await teacher.Get<List<LeaveDto>>("me/leave");
        var row = Assert.Single(mine, l => l.Id == id);
        Assert.Equal((LeaveStatus.Pending, 3m), (row.Status, row.Days));

        // The teacher cannot answer it or see the office list; another teacher cannot cancel it.
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.PostRaw($"hr/leave/{id}/decide", new DecideLeaveRequest(true, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.GetRaw("hr/leave")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await api.LoginAsync(Accounts.Priya)).PostRaw($"me/leave/{id}/cancel", null)).StatusCode);

        // HR & accounts approves; the teacher sees the answer and is notified.
        Assert.Contains((await hr.Get<LeaveListDto>("hr/leave?status=Pending")).Items, l => l.Id == id);
        await hr.Post($"hr/leave/{id}/decide", new DecideLeaveRequest(true, "Enjoy"));
        row = Assert.Single(await teacher.Get<List<LeaveDto>>("me/leave"), l => l.Id == id);
        Assert.Equal((LeaveStatus.Approved, "Enjoy"), (row.Status, row.DecisionNote));
        Assert.Contains((await teacher.Get<PagedResult<NotificationDto>>("notifications?pageSize=50")).Items, n => n.Title == "Leave approved");

        // It counts in that month's attendance figures.
        var month = await hr.Get<AttendanceMonthDto>($"hr/attendance?month={from:yyyy-MM-01}");
        var expected = LeaveRequest.DaysWithin(from, from.AddDays(2), false, new DateOnly(from.Year, from.Month, 1), new DateOnly(from.Year, from.Month, 1).AddMonths(1).AddDays(-1));
        Assert.Equal(expected, month.Teachers.Single(t => t.TeacherId == teacher.UserId).LeaveDays);

        // HR & accounts records leave for someone (approved at once) but cannot answer their own request.
        var recorded = (await hr.Post<IdResponse>("hr/leave", new SaveLeaveRequest(teacher.UserId, from.AddDays(20), from.AddDays(20), true, LeaveKind.Sick, null))).Id;
        Assert.Equal((LeaveStatus.Approved, 0.5m), (await hr.Get<LeaveListDto>("hr/leave")).Items.Where(l => l.Id == recorded).Select(l => (l.Status, l.Days)).Single());
        var own = (await hr.Post<IdResponse>("me/leave", new SaveLeaveRequest(null, from.AddDays(30), from.AddDays(30), false, LeaveKind.Casual, null))).Id;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await hr.PostRaw($"hr/leave/{own}/decide", new DecideLeaveRequest(true, null))).StatusCode);
        await admin.Post($"hr/leave/{own}/decide", new DecideLeaveRequest(false, null));

        // The teacher cancels their own leave before it starts; the decisions are in the audit log.
        await teacher.Post($"me/leave/{id}/cancel");
        Assert.Equal(LeaveStatus.Cancelled, (await teacher.Get<List<LeaveDto>>("me/leave")).Single(l => l.Id == id).Status);
        var audit = await admin.Get<PagedResult<AuditEntryDto>>("institution/audit?pageSize=100");
        Assert.Contains(audit.Items, a => a.Action == "hr.leave_decided");
        Assert.Contains(audit.Items, a => a.Action == "hr.leave_cancelled");
        _ = hrId;
    }

    [Fact]
    public async Task A_commission_is_created_once_per_admission_and_paid_once()
    {
        var tag = Tag();
        var (admin, hr, _) = await TeamAsync(tag);
        var (marketer, marketerId) = await MarketerAsync(admin, tag);

        // A fixed amount per admission, from today.
        await hr.Put($"hr/commission-rules/{marketerId}", new SaveCommissionRuleRequest(CommissionBasis.PerAdmission, 500, Today.AddDays(-1)));
        Assert.Equal(HttpStatusCode.BadRequest, (await hr.PutRaw($"hr/commission-rules/{marketerId}", new SaveCommissionRuleRequest(CommissionBasis.PercentOfFirstFee, 150, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await marketer.PutRaw($"hr/commission-rules/{marketerId}", new SaveCommissionRuleRequest(CommissionBasis.PerAdmission, 9000, null))).StatusCode);

        var lead = (await marketer.Post<IdResponse>("marketing/leads", new SaveLeadRequest($"Commission {tag}", "+91 90000 22222", LeadSource.WalkIn, AssignedToUserId: marketerId))).Id;
        Assert.DoesNotContain((await hr.Get<CommissionsDto>("hr/commissions?status=Due")).Items, c => c.UserId == marketerId);
        // Marking the lead Admitted is something its owner can do alone, so it earns nothing yet…
        await marketer.Put($"marketing/leads/{lead}", new SaveLeadRequest($"Commission {tag}", "+91 90000 22222", LeadSource.WalkIn, AssignedToUserId: marketerId, Status: LeadStatus.Admitted));
        Assert.DoesNotContain((await hr.Get<CommissionsDto>("hr/commissions")).Items, c => c.UserId == marketerId);
        // …until the admin links it to the student who was admitted.
        var admitted = (await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Commission {tag} (Demo Student)", $"cm-{tag}@horizon.example.test", $"CM-{tag}", null, null, "Asia/Dubai"))).Id;
        await admin.Post($"marketing/leads/{lead}/student", new LinkLeadStudentRequest(admitted));

        // Opening the page several times (even at once) creates exactly one commission.
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => hr.GetRaw("hr/commissions")));
        var due = (await hr.Get<CommissionsDto>("hr/commissions?status=Due")).Items.Where(c => c.UserId == marketerId).ToList();
        var commission = Assert.Single(due);
        Assert.Equal((500m, true, CommissionStatus.Due), (commission.Amount, commission.Automatic, commission.Status));

        // Paying twice at once pays once, and the money is one Commission expense in Finance.
        var pays = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => hr.PostRaw($"hr/commissions/{commission.Id}/pay", new PayCommissionRequest(Today, PaymentMethod.BankTransfer, $"C-{tag}"))));
        Assert.Equal(1, pays.Count(p => p.StatusCode == HttpStatusCode.NoContent));
        var entries = await hr.Get<FinanceEntriesDto>($"finance/entries?kind=Expense&search=C-{tag}&from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}");
        var entry = Assert.Single(entries.Page.Items);
        Assert.Equal((500m, ExpenseCategory.Commission), (entry.Amount, entry.Category));
        // The expense cannot be edited or deleted on its own.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await hr.DeleteRaw($"finance/expenses/{entry.RecordId}")).StatusCode);

        // Undoing the payment removes the expense and the commission is to pay again.
        await hr.Post($"hr/commissions/{commission.Id}/undo-payment");
        Assert.Empty((await hr.Get<FinanceEntriesDto>($"finance/entries?kind=Expense&search=C-{tag}&from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}")).Page.Items);
        Assert.Contains((await hr.Get<CommissionsDto>("hr/commissions?status=Due")).Items, c => c.Id == commission.Id);

        // Reopening the lead cancels the unpaid commission. Once the lead is linked to the admitted student that is the
        // admin's to do: the marketing owner cannot reopen it (or hand it to somebody else) themselves.
        var reopen = new SaveLeadRequest($"Commission {tag}", "+91 90000 22222", LeadSource.WalkIn, AssignedToUserId: marketerId, Status: LeadStatus.Contacted);
        Assert.Equal(HttpStatusCode.Forbidden, (await marketer.PutRaw($"marketing/leads/{lead}", reopen)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await marketer.DeleteRaw($"marketing/leads/{lead}")).StatusCode);
        await admin.Put($"marketing/leads/{lead}", reopen);
        Assert.Equal(CommissionStatus.Cancelled, (await hr.Get<CommissionsDto>("hr/commissions")).Items.Single(c => c.Id == commission.Id).Status);

        // A commission added by hand for a teacher, cancelled with a reason.
        var daniel = (await api.LoginAsync(Accounts.Daniel)).UserId;
        var manual = (await hr.Post<IdResponse>("hr/commissions", new SaveCommissionRequest(daniel, 250, $"Referred a student {tag}"))).Id;
        Assert.False((await hr.Get<CommissionsDto>("hr/commissions?status=Due")).Items.Single(c => c.Id == manual).Automatic);
        await hr.Post($"hr/commissions/{manual}/cancel", new CancelCommissionRequest("Entered twice"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await hr.PostRaw($"hr/commissions/{manual}/pay", new PayCommissionRequest())).StatusCode);
        // A student is never a payee.
        var aisha = (await api.LoginAsync(Accounts.Aisha)).UserId;
        Assert.Equal(HttpStatusCode.BadRequest, (await hr.PostRaw("hr/commissions", new SaveCommissionRequest(aisha, 10, "no"))).StatusCode);
    }

    [Fact]
    public async Task A_percentage_commission_waits_for_the_first_fee()
    {
        var tag = Tag();
        var (admin, hr, _) = await TeamAsync(tag);
        var (marketer, marketerId) = await MarketerAsync(admin, tag);
        await hr.Put($"hr/commission-rules/{marketerId}", new SaveCommissionRuleRequest(CommissionBasis.PercentOfFirstFee, 10, Today.AddDays(-1)));

        var lead = (await marketer.Post<IdResponse>("marketing/leads", new SaveLeadRequest($"Percent {tag}", "+91 90000 33333", LeadSource.Referral, AssignedToUserId: marketerId))).Id;
        var student = (await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Percent {tag} (Demo Student)", $"pc-{tag}@horizon.example.test", $"PC-{tag}", null, null, "Asia/Dubai"))).Id;
        await admin.Post($"marketing/leads/{lead}/student", new LinkLeadStudentRequest(student));

        var waiting = Assert.Single((await hr.Get<CommissionsDto>("hr/commissions?status=Waiting")).Items, c => c.UserId == marketerId);
        Assert.Equal(0m, waiting.Amount);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await hr.PostRaw($"hr/commissions/{waiting.Id}/pay", new PayCommissionRequest())).StatusCode);

        // The first payment sets the amount; a later payment does not change it.
        var package = (await admin.Post<IdResponse>($"students/{student}/packages", new SavePackageRequest(10, 6000))).Id;
        await admin.Post<IdResponse>($"students/{student}/packages/{package}/payments", new RecordPaymentRequest(2000));
        var due = Assert.Single((await hr.Get<CommissionsDto>("hr/commissions?status=Due")).Items, c => c.Id == waiting.Id);
        Assert.Equal(200m, due.Amount);
        await admin.Post<IdResponse>($"students/{student}/packages/{package}/payments", new RecordPaymentRequest(4000));
        Assert.Equal(200m, (await hr.Get<CommissionsDto>("hr/commissions?status=Due")).Items.Single(c => c.Id == waiting.Id).Amount);
    }

    /// <summary>
    /// Owner request 2026-12-22: the admin and the accounts staff can both add, change and delete every accounts and HR
    /// entry — expenses (also staff pay and campaign spend), commissions and leave — and nobody else can.
    /// </summary>
    [Fact]
    public async Task Admin_and_accounts_staff_add_change_and_delete_every_entry()
    {
        var tag = Tag();
        var (admin, hr, hrId) = await TeamAsync(tag);
        var teacher = await api.LoginAsync(Accounts.Daniel);

        foreach (var who in new[] { admin, hr })
        {
            // Expense: add, change, delete.
            var expense = (await who.Post<IdResponse>("finance/expenses", new SaveExpenseRequest(Today, ExpenseCategory.Rent, 900, $"Rent {tag}"))).Id;
            await who.Put($"finance/expenses/{expense}", new SaveExpenseRequest(Today, ExpenseCategory.Utilities, 950, $"Power {tag}", "Utility Co"));
            var saved = await who.Get<ExpenseDto>($"finance/expenses/{expense}");
            Assert.Equal((ExpenseCategory.Utilities, 950m, "Utility Co"), (saved.Category, saved.Amount, saved.PaidTo));
            Assert.Equal(HttpStatusCode.NoContent, (await who.DeleteRaw($"finance/expenses/{expense}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await who.GetRaw($"finance/expenses/{expense}")).StatusCode);

            // Commission added by hand: add, change, delete. A paid one is changed only after undoing the payment.
            var commission = (await who.Post<IdResponse>("hr/commissions", new SaveCommissionRequest(teacher.UserId, 200, $"Referral {tag}"))).Id;
            await who.Put($"hr/commissions/{commission}", new UpdateCommissionRequest(teacher.UserId, 250, $"Referral corrected {tag}"));
            var row = (await who.Get<CommissionsDto>("hr/commissions?status=Due")).Items.Single(c => c.Id == commission);
            Assert.Equal((250m, $"Referral corrected {tag}"), (row.Amount, row.Reason));
            Assert.Equal(HttpStatusCode.BadRequest, (await who.PutRaw($"hr/commissions/{commission}", new UpdateCommissionRequest(teacher.UserId, 0, "x"))).StatusCode);
            await who.Post($"hr/commissions/{commission}/pay", new PayCommissionRequest());
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await who.PutRaw($"hr/commissions/{commission}", new UpdateCommissionRequest(teacher.UserId, 300, "x"))).StatusCode);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await who.DeleteRaw($"hr/commissions/{commission}")).StatusCode);
            await who.Post($"hr/commissions/{commission}/undo-payment");
            Assert.Equal(HttpStatusCode.NoContent, (await who.DeleteRaw($"hr/commissions/{commission}")).StatusCode);
            Assert.DoesNotContain((await who.Get<CommissionsDto>("hr/commissions")).Items, c => c.Id == commission);

            // Leave recorded for a teacher: add, change, delete.
            var from = Today.AddDays(120 + Random.Shared.Next(0, 200));
            var leave = (await who.Post<IdResponse>("hr/leave", new SaveLeaveRequest(teacher.UserId, from, from, false, LeaveKind.Casual, null))).Id;
            await who.Put($"hr/leave/{leave}", new SaveLeaveRequest(teacher.UserId, from, from.AddDays(1), false, LeaveKind.Sick, "Changed"));
            var l = (await who.Get<LeaveListDto>("hr/leave")).Items.Single(x => x.Id == leave);
            Assert.Equal((2m, LeaveKind.Sick, LeaveStatus.Approved, teacher.UserId), (l.Days, l.Kind, l.Status, l.UserId));
            Assert.Equal(HttpStatusCode.BadRequest, (await who.PutRaw($"hr/leave/{leave}", new SaveLeaveRequest(teacher.UserId, from.AddDays(3), from, false, LeaveKind.Sick, null))).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await who.DeleteRaw($"hr/leave/{leave}")).StatusCode);
            Assert.DoesNotContain((await who.Get<LeaveListDto>("hr/leave")).Items, x => x.Id == leave);
        }

        // Office staff pay is an expense in "Other staff pay", added up per person.
        var payDay = Today;
        await hr.Post<IdResponse>("finance/expenses", new SaveExpenseRequest(payDay, ExpenseCategory.StaffSalaries, 3000, $"Salary {tag}", $"Clerk {tag}"));
        await admin.Post<IdResponse>("finance/expenses", new SaveExpenseRequest(payDay, ExpenseCategory.StaffSalaries, 500, $"Bonus {tag}", $"clerk {tag}"));
        var pay = await hr.Get<StaffPayDto>($"finance/staff-pay?from={payDay:yyyy-MM-dd}&to={payDay:yyyy-MM-dd}");
        var person = Assert.Single(pay.People, p => p.Name.Equals($"Clerk {tag}", StringComparison.OrdinalIgnoreCase));
        Assert.Equal((3500m, 2), (person.Amount, person.Payments));
        Assert.Contains(await hr.Get<List<StaffDto>>("hr/office-staff"), s => s.UserId == hrId);
        Assert.DoesNotContain(await hr.Get<List<StaffDto>>("hr/office-staff"), s => s.UserId == teacher.UserId);

        // Campaign spend: the accounts staff change and delete an entry; it stays a marketing expense of that campaign.
        var campaign = (await admin.Post<IdResponse>("marketing/campaigns", new SaveCampaignRequest($"Flyers {tag}", Enum.GetValues<LeadSource>()[0], Today.AddDays(-5), null, 1000))).Id;
        var spend = (await hr.Post<IdResponse>($"hr/ad-spend/{campaign}", new AddCampaignSpendRequest(400, Today, "Printing"))).Id;
        await hr.Put($"finance/expenses/{spend}", new SaveExpenseRequest(Today, ExpenseCategory.Rent, 450, "Printing, corrected"));
        var entry = Assert.Single(await hr.Get<List<CampaignSpendDto>>($"marketing/campaigns/{campaign}/spend"));
        Assert.Equal((450m, "Printing, corrected"), (entry.Amount, entry.Description));
        Assert.Equal(ExpenseCategory.Marketing, (await hr.Get<ExpenseDto>($"finance/expenses/{spend}")).Category);
        Assert.Equal(HttpStatusCode.NoContent, (await hr.DeleteRaw($"finance/expenses/{spend}")).StatusCode);
        Assert.Empty(await hr.Get<List<CampaignSpendDto>>($"marketing/campaigns/{campaign}/spend"));

        // Own leave: changed by the person only while it waits; never by themselves once answered, and never deleted by themselves.
        var day = Today.AddDays(330 + Random.Shared.Next(0, 30));
        var own = (await hr.Post<IdResponse>("me/leave", new SaveLeaveRequest(null, day, day, false, LeaveKind.Casual, null))).Id;
        await hr.Put($"me/leave/{own}", new SaveLeaveRequest(null, day, day, true, LeaveKind.Casual, "Half"));
        Assert.Equal(0.5m, (await hr.Get<List<LeaveDto>>("me/leave")).Single(x => x.Id == own).Days);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await hr.DeleteRaw($"hr/leave/{own}")).StatusCode);
        await admin.Post($"hr/leave/{own}/decide", new DecideLeaveRequest(true, null));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await hr.PutRaw($"hr/leave/{own}", new SaveLeaveRequest(null, day, day.AddDays(5), false, LeaveKind.Casual, null))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await hr.PutRaw($"me/leave/{own}", new SaveLeaveRequest(null, day, day.AddDays(5), false, LeaveKind.Casual, null))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteRaw($"hr/leave/{own}")).StatusCode);

        // Nobody else: a teacher cannot change or delete any of it, nor read the staff pay.
        var foreign = (await hr.Post<IdResponse>("finance/expenses", new SaveExpenseRequest(Today, ExpenseCategory.Other, 10, $"Keep {tag}"))).Id;
        var keptCommission = (await hr.Post<IdResponse>("hr/commissions", new SaveCommissionRequest(teacher.UserId, 10, $"Keep {tag}"))).Id;
        var keptLeave = (await hr.Post<IdResponse>("hr/leave", new SaveLeaveRequest((await api.LoginAsync(Accounts.Priya)).UserId, day, day, false, LeaveKind.Casual, null))).Id;
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.PutRaw($"finance/expenses/{foreign}", new SaveExpenseRequest(Today, ExpenseCategory.Other, 1, "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.DeleteRaw($"finance/expenses/{foreign}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.GetRaw("finance/staff-pay")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.GetRaw("hr/office-staff")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.PutRaw($"hr/commissions/{keptCommission}", new UpdateCommissionRequest(teacher.UserId, 9999, "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.DeleteRaw($"hr/commissions/{keptCommission}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await teacher.PutRaw($"hr/leave/{keptLeave}", new SaveLeaveRequest(null, day, day, false, LeaveKind.Sick, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await teacher.DeleteRaw($"hr/leave/{keptLeave}")).StatusCode);
        // Another institute's admin cannot reach them either.
        var other = await api.LoginAsync(Accounts.OtherAdmin);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteRaw($"hr/commissions/{keptCommission}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteRaw($"hr/leave/{keptLeave}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteRaw($"finance/expenses/{foreign}")).StatusCode);

        // Every change is in the audit log.
        var audit = await admin.Get<PagedResult<AuditEntryDto>>("institution/audit?pageSize=200");
        foreach (var action in new[] { "finance.expense_updated", "finance.expense_deleted", "hr.commission_updated", "hr.commission_deleted", "hr.leave_updated", "hr.leave_deleted" })
            Assert.Contains(audit.Items, a => a.Action == action);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteRaw($"finance/expenses/{foreign}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteRaw($"hr/commissions/{keptCommission}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteRaw($"hr/leave/{keptLeave}")).StatusCode);
    }
}
