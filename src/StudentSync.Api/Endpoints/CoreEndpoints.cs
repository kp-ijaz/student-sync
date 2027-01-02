using StudentSync.Application.Reporting;
using Microsoft.AspNetCore.Mvc;
using StudentSync.Api.Hosting;
using StudentSync.Application.Academics;
using StudentSync.Application.Common;
using StudentSync.Application.Fees;
using StudentSync.Application.People;
using StudentSync.Application.Platform;
using StudentSync.Contracts;
using StudentSync.Domain.Identity;
using StudentSync.Domain.People;
using StudentSync.Infrastructure.Identity;

namespace StudentSync.Api.Endpoints;

public static class CoreEndpoints
{
    public static void MapAuth(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Authentication");
        auth.MapPost("/login", (LoginRequest r, AuthService s, HttpContext http, CancellationToken ct) => s.LoginAsync(r, http.Connection.RemoteIpAddress?.ToString(), ct)).AllowAnonymous().RequireRateLimiting("auth");
        auth.MapPost("/refresh", (RefreshRequest r, AuthService s, HttpContext http, CancellationToken ct) => s.RefreshAsync(r, http.Connection.RemoteIpAddress?.ToString(), ct)).AllowAnonymous().RequireRateLimiting("session");
        auth.MapPost("/logout", async (LogoutRequest r, AuthService s, CancellationToken ct) => { await s.LogoutAsync(r, ct); return Results.NoContent(); }).AllowAnonymous().RequireRateLimiting("session");

        var me = api.MapGroup("/me").WithTags("Authentication");
        me.MapGet("/", (AuthService s, ICurrentUser u, CancellationToken ct) => s.MeAsync(u.UserId, ct));
        me.MapPut("/profile", (UpdateProfileRequest r, AuthService s, CancellationToken ct) => s.UpdateProfileAsync(r, ct));
        me.MapPut("/time-zone", (DeviceTimeZoneRequest r, AuthService s, CancellationToken ct) => s.UseDeviceTimeZoneAsync(r, ct));
        me.MapPost("/password", async (ChangePasswordRequest r, AuthService s, CancellationToken ct) => { await s.ChangePasswordAsync(r, ct); return Results.NoContent(); });
        me.MapPut("/photo", async (IFormFile? file, ProfilePhotoService photos, AuthService s, ICurrentUser u, CancellationToken ct) =>
        {
            var (stream, name, type, length) = PhotoFile(file);
            await using (stream) await photos.SetOwnAsync(stream, name, type, length, ct);
            return await s.MeAsync(u.UserId, ct);
        }).DisableAntiforgery();
        me.MapDelete("/photo", async (ProfilePhotoService photos, AuthService s, ICurrentUser u, CancellationToken ct) => { await photos.RemoveOwnAsync(ct); return await s.MeAsync(u.UserId, ct); });
        me.MapGet("/children", (PeopleService s, CancellationToken ct) => s.MyChildrenAsync(ct)).RequirePermission(Permissions.ChildrenView);
        // A student's own learning plan and self-reported weak subjects (addendum C).
        var plan = api.MapGroup("/my").WithTags("Learning").RequirePermission(Permissions.LearningNeedsSelf);
        plan.MapGet("/learning-plan", (LearningProfileService s, CancellationToken ct) => s.MyPlanAsync(ct));
        plan.MapPost("/learning-needs", (AddLearningNeedRequest r, LearningProfileService s, ICurrentUser u, CancellationToken ct) => s.AddNeedAsync(u.UserId, r, ct));
        plan.MapDelete("/learning-needs/{needId:guid}", async (Guid needId, LearningProfileService s, CancellationToken ct) => { await s.WithdrawOwnNeedAsync(needId, ct); return Results.NoContent(); });
    }

    /// <summary>Multipart field "file". Size and type are enforced by FileService (JPEG/PNG up to 5 MB).</summary>
    private static (Stream, string, string, long) PhotoFile(IFormFile? file)
    {
        if (file is null || file.Length == 0) throw RequestValidationException.For("file", "Choose a photo to upload.");
        return (file.OpenReadStream(), file.FileName, file.ContentType ?? "", file.Length);
    }

    public static void MapPlatform(this RouteGroupBuilder api)
    {
        var p = api.MapGroup("/platform").WithTags("Platform administration").RequirePermission(Permissions.PlatformTenantsManage);
        p.MapGet("/overview", (PlatformService s, CancellationToken ct) => s.OverviewAsync(ct));
        p.MapGet("/tenants", (PlatformService s, CancellationToken ct) => s.TenantsAsync(ct));
        p.MapPost("/tenants", (CreateTenantRequest r, PlatformService s, CancellationToken ct) => s.CreateTenantAsync(r, ct));
        p.MapPut("/tenants/{id:guid}/status", async (Guid id, UpdateTenantStatusRequest r, PlatformService s, CancellationToken ct) => { await s.UpdateTenantStatusAsync(id, r, ct); return Results.NoContent(); });
        p.MapGet("/plans", (PlatformService s, CancellationToken ct) => s.PlansAsync(ct));
        p.MapPost("/plans", async (SavePlanRequest r, PlatformService s, CancellationToken ct) => new IdResponse(await s.SavePlanAsync(null, r, ct)));
        p.MapPut("/plans/{id:guid}", async (Guid id, SavePlanRequest r, PlatformService s, CancellationToken ct) => new IdResponse(await s.SavePlanAsync(id, r, ct)));
        p.MapGet("/subscriptions", (PlatformService s, CancellationToken ct) => s.SubscriptionsAsync(ct));
        p.MapPut("/tenants/{id:guid}/subscription", async (Guid id, ChangeSubscriptionRequest r, PlatformService s, CancellationToken ct) => { await s.ChangeSubscriptionAsync(id, r, ct); return Results.NoContent(); });
        p.MapGet("/tenants/{id:guid}/subscription/history", (Guid id, PlatformService s, CancellationToken ct) => s.SubscriptionHistoryAsync(id, ct));
        p.MapGet("/audit", ([AsParameters] AuditQuery q, PlatformService s, CancellationToken ct) => s.AuditAsync(q, null, ct)).RequirePermission(Permissions.PlatformAuditView);
        p.MapGet("/flags", (PlatformService s, CancellationToken ct) => s.FlagsAsync(ct));
        p.MapPut("/flags/{id:guid}", async (Guid id, SetFeatureFlagRequest r, PlatformService s, CancellationToken ct) => { await s.SetFlagAsync(id, r, ct); return Results.NoContent(); });
        // Plan names and limits: for whoever manages the institute's settings or the platform's plans, nobody else.
        api.MapGet("/plans", (PlatformService s, ICurrentUser u, CancellationToken ct) =>
            u.Has(Permissions.InstitutionSettingsManage) || u.Has(Permissions.PlatformPlansManage) || u.Has(Permissions.PlatformTenantsManage)
                ? s.PlansAsync(ct) : throw new ForbiddenException()).WithTags("Platform administration");
    }

    public static void MapInstitution(this RouteGroupBuilder api)
    {
        var i = api.MapGroup("/institution").WithTags("Institution");
        i.MapGet("/settings", (InstitutionService s, CancellationToken ct) => s.SettingsAsync(ct)).RequirePermission(Permissions.InstitutionSettingsManage);
        i.MapPut("/settings", async (UpdateInstitutionSettingsRequest r, InstitutionService s, CancellationToken ct) => { await s.UpdateSettingsAsync(r, ct); return Results.NoContent(); }).RequirePermission(Permissions.InstitutionSettingsManage);
        i.MapGet("/holidays", (InstitutionService s, CancellationToken ct) => s.HolidaysAsync(ct));
        i.MapPost("/holidays", async (SaveHolidayRequest r, InstitutionService s, CancellationToken ct) => new IdResponse(await s.AddHolidayAsync(r, ct)));
        i.MapPut("/holidays/{id:guid}", async (Guid id, SaveHolidayRequest r, InstitutionService s, CancellationToken ct) => { await s.UpdateHolidayAsync(id, r, ct); return Results.NoContent(); });
        i.MapDelete("/holidays/{id:guid}", async (Guid id, InstitutionService s, CancellationToken ct) => { await s.DeleteHolidayAsync(id, ct); return Results.NoContent(); });
        i.MapGet("/subscription", (InstitutionService s, CancellationToken ct) => s.SubscriptionAsync(ct));
        i.MapGet("/permissions", (InstitutionService s) => s.PermissionMatrix()).RequirePermission(Permissions.InstitutionSettingsManage);
        i.MapGet("/audit", ([AsParameters] AuditQuery q, InstitutionService s, CancellationToken ct) => s.AuditAsync(q, ct));
        i.MapGet("/integrations", (PlatformService s) => s.IntegrationStatuses()).RequirePermission(Permissions.InstitutionSettingsManage);
        // The institute's own connections (SMTP, SMS, payment gateway). Secrets are write-only.
        var c = i.MapGroup("/connections").RequirePermission(Permissions.InstitutionSettingsManage);
        c.MapGet("", (IntegrationSettingsService s, CancellationToken ct) => s.GetAsync(ct));
        c.MapPut("/email", async (SaveEmailIntegrationRequest r, IntegrationSettingsService s, CancellationToken ct) => { await s.SaveEmailAsync(r, ct); return Results.NoContent(); });
        c.MapPost("/email/test", (TestEmailRequest r, IntegrationSettingsService s, CancellationToken ct) => s.TestEmailAsync(r, ct));
        c.MapPut("/sms", async (SaveSmsIntegrationRequest r, IntegrationSettingsService s, CancellationToken ct) => { await s.SaveSmsAsync(r, ct); return Results.NoContent(); });
        c.MapPost("/sms/test", (TestSmsRequest r, IntegrationSettingsService s, CancellationToken ct) => s.TestSmsAsync(r, ct));
        c.MapPut("/payments", async (SavePaymentIntegrationRequest r, IntegrationSettingsService s, CancellationToken ct) => { await s.SavePaymentsAsync(r, ct); return Results.NoContent(); });
        c.MapPost("/payments/verify", (IntegrationSettingsService s, CancellationToken ct) => s.VerifyPaymentsAsync(ct));
    }

    public static void MapPeople(this RouteGroupBuilder api)
    {
        var t = api.MapGroup("/teachers").WithTags("People");
        // One teacher's profile, hours and pay: admins any teacher, a teacher only themselves (enforced in the services).
        t.MapGet("/{id:guid}/overview", (Guid id, HoursService s, CancellationToken ct) => s.TeacherAsync(id, ct));
        t.MapGet("/{id:guid}/pay", (Guid id, TeacherPayService s, CancellationToken ct) => s.PayAsync(id, ct));
        t.MapPut("/{id:guid}/pay/rate", async (Guid id, SetTeacherRateRequest r, TeacherPayService s, CancellationToken ct) => { await s.SetRateAsync(id, r, ct); return Results.NoContent(); });
        t.MapPost("/{id:guid}/pay/payments", async (Guid id, AddTeacherPaymentRequest r, TeacherPayService s, CancellationToken ct) => new IdResponse(await s.AddPaymentAsync(id, r, ct))).AddEndpointFilter<IdempotencyFilter>();
        t.MapPut("/{id:guid}/pay/payments/{paymentId:guid}", async (Guid id, Guid paymentId, AddTeacherPaymentRequest r, TeacherPayService s, CancellationToken ct) => { await s.UpdatePaymentAsync(id, paymentId, r, ct); return Results.NoContent(); });
        t.MapPost("/{id:guid}/pay/payments/{paymentId:guid}/void", async (Guid id, Guid paymentId, VoidTeacherPaymentRequest r, TeacherPayService s, CancellationToken ct) => { await s.VoidPaymentAsync(id, paymentId, r, ct); return Results.NoContent(); });
        t.MapGet("/", ([AsParameters] PersonQuery q, PeopleService s, CancellationToken ct) => s.TeachersAsync(q, ct));
        t.MapPost("/", (CreateTeacherRequest r, PeopleService s, CancellationToken ct) => s.CreateTeacherAsync(r, ct));
        t.MapGet("/me/class-link", (PeopleService s, CancellationToken ct) => s.MyClassLinkAsync(ct));
        t.MapPut("/me/class-link", (ClassLinkDto r, PeopleService s, CancellationToken ct) => s.SetMyClassLinkAsync(r, ct));
        t.MapPut("/{id:guid}", async (Guid id, UpdateTeacherRequest r, PeopleService s, CancellationToken ct) => { await s.UpdateTeacherAsync(id, r, ct); return Results.NoContent(); });
        t.MapPost("/{id:guid}/password-reset", (Guid id, PeopleService s, CancellationToken ct) => s.ResetTeacherPasswordAsync(id, ct));
        // Delete: permanent when nothing is recorded for the teacher, otherwise archived (history kept). Admin only.
        t.MapDelete("/{id:guid}", (Guid id, PeopleService s, CancellationToken ct) => s.DeleteTeacherAsync(id, ct));
        t.MapPost("/{id:guid}/restore", async (Guid id, PeopleService s, CancellationToken ct) => { await s.RestoreTeacherAsync(id, ct); return Results.NoContent(); });
        t.MapDelete("/{id:guid}/pay/rates/{rateId:guid}", async (Guid id, Guid rateId, TeacherPayService s, CancellationToken ct) => { await s.RemoveRateAsync(id, rateId, ct); return Results.NoContent(); });
        t.MapPut("/{id:guid}/photo", async (Guid id, IFormFile? file, ProfilePhotoService s, CancellationToken ct) =>
        {
            var (stream, name, type, length) = PhotoFile(file);
            await using (stream) await s.SetTeacherAsync(id, stream, name, type, length, ct);
            return Results.NoContent();
        }).DisableAntiforgery();
        t.MapDelete("/{id:guid}/photo", async (Guid id, ProfilePhotoService s, CancellationToken ct) => { await s.RemoveTeacherAsync(id, ct); return Results.NoContent(); });

        var st = api.MapGroup("/students").WithTags("People");
        st.MapGet("/", ([AsParameters] PersonQuery q, PeopleService s, CancellationToken ct) => s.StudentsAsync(q, ct));
        st.MapGet("/lookup", (string? search, PeopleService s, CancellationToken ct) => s.StudentLookupAsync(search, ct));
        st.MapGet("/{id:guid}", (Guid id, PeopleService s, CancellationToken ct) => s.StudentProfileAsync(id, ct));
        st.MapPost("/", (CreateStudentRequest r, PeopleService s, CancellationToken ct) => s.CreateStudentAsync(r, ct));
        st.MapPut("/{id:guid}", async (Guid id, UpdateStudentRequest r, PeopleService s, CancellationToken ct) => { await s.UpdateStudentAsync(id, r, ct); return Results.NoContent(); });
        // Admin-only credential issuance (addendum B): a new one-time temporary password that must be changed at the next sign-in.
        st.MapPost("/{id:guid}/password-reset", (Guid id, PeopleService s, CancellationToken ct) => s.ResetStudentPasswordAsync(id, ct));
        // Delete: permanent when nothing is recorded for the student, otherwise archived (history kept). Admin only.
        st.MapDelete("/{id:guid}", (Guid id, PeopleService s, CancellationToken ct) => s.DeleteStudentAsync(id, ct));
        st.MapPost("/{id:guid}/restore", async (Guid id, PeopleService s, CancellationToken ct) => { await s.RestoreStudentAsync(id, ct); return Results.NoContent(); });
        st.MapPut("/{id:guid}/photo", async (Guid id, IFormFile? file, ProfilePhotoService s, CancellationToken ct) =>
        {
            var (stream, name, type, length) = PhotoFile(file);
            await using (stream) await s.SetStudentAsync(id, stream, name, type, length, ct);
            return Results.NoContent();
        }).DisableAntiforgery();
        st.MapDelete("/{id:guid}/photo", async (Guid id, ProfilePhotoService s, CancellationToken ct) => { await s.RemoveStudentAsync(id, ct); return Results.NoContent(); });
        // Curriculum: core subjects (from course enrolment), language choices and additional subjects of one student.
        st.MapGet("/{id:guid}/subjects", (Guid id, StudentCurriculumService s, CancellationToken ct) => s.GetForStudentAsync(id, ct));
        st.MapGet("/{id:guid}/school-reports", (Guid id, SchoolReportService s, CancellationToken ct) => s.ListAsync(id, ct));
        st.MapPost("/{id:guid}/school-reports", async (Guid id, SaveSchoolReportRequest r, SchoolReportService s, CancellationToken ct) => new IdResponse(await s.AddAsync(id, r, ct)));
        st.MapPut("/{id:guid}/school-reports/{reportId:guid}", async (Guid id, Guid reportId, SaveSchoolReportRequest r, SchoolReportService s, CancellationToken ct) => { await s.UpdateAsync(id, reportId, r, ct); return Results.NoContent(); });
        st.MapDelete("/{id:guid}/school-reports/{reportId:guid}", async (Guid id, Guid reportId, SchoolReportService s, CancellationToken ct) => { await s.DeleteAsync(id, reportId, ct); return Results.NoContent(); });
        // Fees (addendum A): prepaid hour packages and payments. Admin only (enforced in the service); POSTs replay on Idempotency-Key.
        st.MapGet("/{id:guid}/fees", (Guid id, FeeService s, CancellationToken ct) => s.ForStudentAsync(id, ct));
        st.MapGet("/{id:guid}/parents", (Guid id, PeopleService s, CancellationToken ct) => s.ParentsOfAsync(id, ct));
        st.MapPut("/{id:guid}/mentor", async (Guid id, SetMentorRequest r, FamilyService s, CancellationToken ct) => { await s.SetMentorAsync(id, r, ct); return Results.NoContent(); });
        // Chapter-wise progress from shared class reports; who may see the student is decided in the service.
        st.MapGet("/{id:guid}/chapters", (Guid id, StudentSync.Application.Content.ClassReportService s, CancellationToken ct) => s.ChaptersForAsync(id, ct));
        st.MapPost("/{id:guid}/packages", async (Guid id, SavePackageRequest r, FeeService s, CancellationToken ct) => new IdResponse(await s.AddPackageAsync(id, r, ct))).AddEndpointFilter<IdempotencyFilter>();
        st.MapPut("/{id:guid}/packages/{packageId:guid}", async (Guid id, Guid packageId, UpdatePackageRequest r, FeeService s, CancellationToken ct) => { await s.UpdatePackageAsync(id, packageId, r, ct); return Results.NoContent(); });
        st.MapPost("/{id:guid}/packages/{packageId:guid}/cancel", async (Guid id, Guid packageId, FeeService s, CancellationToken ct) => { await s.CancelPackageAsync(id, packageId, ct); return Results.NoContent(); });
        st.MapPost("/{id:guid}/packages/{packageId:guid}/payments", async (Guid id, Guid packageId, RecordPaymentRequest r, FeeService s, CancellationToken ct) => new IdResponse(await s.RecordPaymentAsync(id, packageId, r, ct))).AddEndpointFilter<IdempotencyFilter>();
        st.MapPut("/{id:guid}/payments/{paymentId:guid}", async (Guid id, Guid paymentId, RecordPaymentRequest r, FeeService s, CancellationToken ct) => { await s.UpdatePaymentAsync(id, paymentId, r, ct); return Results.NoContent(); });
        st.MapPost("/{id:guid}/payments/{paymentId:guid}/void", async (Guid id, Guid paymentId, VoidPaymentRequest r, FeeService s, CancellationToken ct) => { await s.VoidPaymentAsync(id, paymentId, r, ct); return Results.NoContent(); });
        st.MapPut("/{id:guid}/rate", async (Guid id, SetStudentRateRequest r, FeeService s, CancellationToken ct) => { await s.SetRateAsync(id, r, ct); return Results.NoContent(); });
        // Attendance and hours (attended / missed, this month and all time) and the teacher of each subject; scope in the service.
        st.MapGet("/{id:guid}/hours", (Guid id, HoursService s, CancellationToken ct) => s.StudentAsync(id, ct));
        api.MapGet("/fees/due", (int? take, FeeService s, CancellationToken ct) => s.DueAsync(take, ct)).WithTags("Fees");
        // The centre's fee plans (packages it offers, optionally per class/syllabus). Admin only (checked in the service).
        // Finance (income, salaries, expenses, profit) and balances left by people who are no longer active. Admin only (service).
        var fin = api.MapGroup("/finance").WithTags("Finance");
        fin.MapGet("/summary", (DateOnly? from, DateOnly? to, FinanceService s, CancellationToken ct) => s.SummaryAsync(from, to, ct));
        fin.MapGet("/former", (FinanceService s, CancellationToken ct) => s.FormerAsync(ct));
        fin.MapGet("/entries", ([AsParameters] FinanceEntryQuery q, FinanceService s, CancellationToken ct) => s.EntriesAsync(q, ct));
        fin.MapGet("/entries.csv", async ([AsParameters] FinanceEntryQuery q, FinanceService s, CancellationToken ct) =>
            Results.File(System.Text.Encoding.UTF8.GetBytes(await s.EntriesCsvAsync(q, ct)), "text/csv", "finance.csv"));
        fin.MapGet("/staff-pay", (DateOnly? from, DateOnly? to, FinanceService s, CancellationToken ct) => s.StaffPayAsync(from, to, ct));
        fin.MapGet("/expenses/{id:guid}", (Guid id, FinanceService s, CancellationToken ct) => s.ExpenseAsync(id, ct));
        fin.MapPost("/expenses", async (SaveExpenseRequest r, FinanceService s, CancellationToken ct) => new IdResponse(await s.SaveExpenseAsync(null, r, ct))).AddEndpointFilter<IdempotencyFilter>();
        fin.MapPut("/expenses/{id:guid}", async (Guid id, SaveExpenseRequest r, FinanceService s, CancellationToken ct) => new IdResponse(await s.SaveExpenseAsync(id, r, ct)));
        fin.MapDelete("/expenses/{id:guid}", async (Guid id, FinanceService s, CancellationToken ct) => { await s.DeleteExpenseAsync(id, ct); return Results.NoContent(); });
        var fp = api.MapGroup("/fee-plans").WithTags("Fees");
        fp.MapGet("/", (Guid? studentId, FeePlanService s, CancellationToken ct) => s.ListAsync(studentId, ct));
        fp.MapPost("/", async (SaveFeePlanRequest r, FeePlanService s, CancellationToken ct) => new IdResponse(await s.SaveAsync(null, r, ct)));
        fp.MapPut("/{id:guid}", async (Guid id, SaveFeePlanRequest r, FeePlanService s, CancellationToken ct) => new IdResponse(await s.SaveAsync(id, r, ct)));
        fp.MapDelete("/{id:guid}", async (Guid id, FeePlanService s, CancellationToken ct) => { await s.DeleteAsync(id, ct); return Results.NoContent(); });
        st.MapPut("/{id:guid}/subjects", (Guid id, SaveStudentSubjectsRequest r, StudentCurriculumService s, CancellationToken ct) => s.SaveForStudentAsync(id, r, ct));
        // Learning profile (addendum C): weak subjects and staff notes. Scope (admin / teacher-of-student / self) is enforced in the service.
        var lp = st.MapGroup("/{id:guid}").RequirePermission(Permissions.LearningNeedsManage);
        lp.MapGet("/learning-needs", (Guid id, bool? includeResolved, LearningProfileService s, CancellationToken ct) => s.NeedsAsync(id, includeResolved == true, ct));
        lp.MapPost("/learning-needs", (Guid id, AddLearningNeedRequest r, LearningProfileService s, CancellationToken ct) => s.AddNeedAsync(id, r, ct));
        lp.MapPost("/learning-needs/{needId:guid}/resolve", async (Guid id, Guid needId, ResolveLearningNeedRequest r, LearningProfileService s, CancellationToken ct) => { await s.ResolveNeedAsync(id, needId, r, ct); return Results.NoContent(); });
        lp.MapGet("/notes", (Guid id, LearningProfileService s, CancellationToken ct) => s.NotesAsync(id, ct));
        lp.MapPost("/notes", (Guid id, AddStudentNoteRequest r, LearningProfileService s, CancellationToken ct) => s.AddNoteAsync(id, r, ct));
        lp.MapPut("/notes/{noteId:guid}", (Guid id, Guid noteId, AddStudentNoteRequest r, LearningProfileService s, CancellationToken ct) => s.UpdateNoteAsync(id, noteId, r, ct));
        lp.MapDelete("/notes/{noteId:guid}", async (Guid id, Guid noteId, LearningProfileService s, CancellationToken ct) => { await s.DeleteNoteAsync(id, noteId, ct); return Results.NoContent(); });

        var pa = api.MapGroup("/parents").WithTags("People");
        pa.MapGet("/", ([AsParameters] PersonQuery q, PeopleService s, CancellationToken ct) => s.ParentsAsync(q, ct));
        pa.MapPost("/", (CreateParentAccountRequest r, PeopleService s, CancellationToken ct) => s.CreateParentAsync(r, ct));
        pa.MapPut("/{id:guid}", async (Guid id, UpdateParentRequest r, PeopleService s, CancellationToken ct) => { await s.UpdateParentAsync(id, r, ct); return Results.NoContent(); });
        pa.MapPost("/{id:guid}/reset-password", (Guid id, PeopleService s, CancellationToken ct) => s.ResetParentPasswordAsync(id, ct));
        pa.MapDelete("/{id:guid}", (Guid id, PeopleService s, CancellationToken ct) => s.DeleteParentAsync(id, ct));
        pa.MapPost("/{id:guid}/children", async (Guid id, LinkChildRequest r, PeopleService s, CancellationToken ct) => new IdResponse(await s.LinkChildAsync(id, r, ct)));
        pa.MapDelete("/{id:guid}/children/{linkId:guid}", async (Guid id, Guid linkId, PeopleService s, CancellationToken ct) => { await s.UnlinkChildAsync(id, linkId, ct); return Results.NoContent(); });
    }

    /// <summary>
    /// The family area. <c>/family</c> is what a parent's account can reach (see ParentGate): their child's week, rating
    /// a teacher, asking the centre. A student uses the same rating and asking. The admin's side is under
    /// <c>/family/admin</c> and needs users.manage, which no parent or student holds.
    /// </summary>
    public static void MapFamily(this RouteGroupBuilder api)
    {
        var f = api.MapGroup("/family").WithTags("Families");
        f.MapGet("/", (Guid? childId, FamilyService s, CancellationToken ct) => s.HomeAsync(childId, ct)).RequirePermission(Permissions.ChildrenView);
        f.MapGet("/teachers", (FamilyService s, CancellationToken ct) => s.MyTeachersAsync(ct)).RequirePermission(Permissions.FamilyUse);
        // A child's admission test: marks and every answer once it is done (the service checks the child is theirs).
        f.MapGet("/children/{studentId:guid}/admission-test", async (Guid studentId, StudentSync.Application.Assessments.AdmissionTestService s, CancellationToken ct) =>
            new AdmissionTestAnswer(await s.ForStudentAsync(studentId, ct))).RequirePermission(Permissions.ChildrenView);
        f.MapPost("/ratings", async (RateTeacherRequest r, FamilyService s, CancellationToken ct) => { await s.RateAsync(r, ct); return Results.NoContent(); }).RequirePermission(Permissions.FamilyUse);
        f.MapPost("/requests", async (AskFamilyRequest r, FamilyService s, CancellationToken ct) => new IdResponse(await s.AskAsync(r, ct))).RequirePermission(Permissions.FamilyUse);
        f.MapDelete("/requests/{id:guid}", async (Guid id, FamilyService s, CancellationToken ct) => { await s.WithdrawAsync(id, ct); return Results.NoContent(); }).RequirePermission(Permissions.FamilyUse);

        var a = f.MapGroup("/admin").RequirePermission(Permissions.UsersManage);
        a.MapGet("/requests", (FamilyRequestStatus? status, FamilyService s, CancellationToken ct) => s.RequestsAsync(status, ct));
        a.MapPost("/requests/{id:guid}/answer", async (Guid id, AnswerFamilyRequest r, FamilyService s, CancellationToken ct) => { await s.AnswerAsync(id, r, ct); return Results.NoContent(); });
        a.MapGet("/feedback", (Guid? teacherId, FamilyService s, CancellationToken ct) => s.FeedbackAsync(teacherId, ct));
    }

    public static void MapAcademics(this RouteGroupBuilder api)
    {
        var a = api.MapGroup("/academics").WithTags("Academics");
        a.MapGet("/years", (AcademicsService s, CancellationToken ct) => s.YearsAsync(ct));
        a.MapPost("/years", async (SaveAcademicYearRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveYearAsync(null, r, ct)));
        a.MapPut("/years/{id:guid}", async (Guid id, SaveAcademicYearRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveYearAsync(id, r, ct)));
        a.MapDelete("/years/{id:guid}", async (Guid id, AcademicsService s, CancellationToken ct) => { await s.DeleteYearAsync(id, ct); return Results.NoContent(); });
        a.MapDelete("/curricula/{id:guid}", async (Guid id, AcademicsService s, CancellationToken ct) => { await s.DeleteCurriculumAsync(id, ct); return Results.NoContent(); });
        a.MapDelete("/grades/{id:guid}", async (Guid id, AcademicsService s, CancellationToken ct) => { await s.DeleteGradeAsync(id, ct); return Results.NoContent(); });
        a.MapDelete("/courses/{id:guid}", async (Guid id, AcademicsService s, CancellationToken ct) => { await s.DeleteCourseAsync(id, ct); return Results.NoContent(); });
        a.MapDelete("/subjects/{id:guid}", async (Guid id, AcademicsService s, CancellationToken ct) => { await s.DeleteSubjectAsync(id, ct); return Results.NoContent(); });
        a.MapPost("/years/{id:guid}/terms", async (Guid id, SaveTermRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.AddTermAsync(id, r, ct)));
        a.MapGet("/subjects/overview", (AcademicsService s, CancellationToken ct) => s.SubjectsOverviewAsync(ct));
        a.MapGet("/catalogue/suggest", (Guid gradeLevelId, Guid curriculumId, DefaultCatalogue s, CancellationToken ct) => s.SuggestAsync(gradeLevelId, curriculumId, ct)).RequirePermission(Permissions.AcademicsManage);
        a.MapPost("/catalogue/classes", async (QuickClassRequest r, DefaultCatalogue s, CancellationToken ct) => new IdResponse(await s.CreateClassAsync(r, ct))).RequirePermission(Permissions.AcademicsManage);
        a.MapPost("/catalogue/defaults", (DefaultCatalogue s, CancellationToken ct) => s.LoadAsync(ct)).RequirePermission(Permissions.AcademicsManage);
        a.MapGet("/curricula", (AcademicsService s, CancellationToken ct) => s.CurriculaAsync(ct));
        a.MapPost("/curricula", async (SaveCurriculumRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveCurriculumAsync(null, r, ct)));
        a.MapPut("/curricula/{id:guid}", async (Guid id, SaveCurriculumRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveCurriculumAsync(id, r, ct)));
        a.MapGet("/grades", (AcademicsService s, CancellationToken ct) => s.GradesAsync(ct));
        a.MapPost("/grades", async (SaveGradeLevelRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveGradeAsync(null, r, ct)));
        a.MapPut("/grades/{id:guid}", async (Guid id, SaveGradeLevelRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveGradeAsync(id, r, ct)));

        a.MapGet("/courses", (AcademicsService s, CancellationToken ct) => s.CoursesAsync(ct));
        a.MapPost("/courses", async (SaveCourseRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveCourseAsync(null, r, ct)));
        a.MapPut("/courses/{id:guid}", async (Guid id, SaveCourseRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveCourseAsync(id, r, ct)));
        a.MapGet("/courses/{id:guid}/enrolments", (Guid id, AcademicsService s, CancellationToken ct) => s.CourseEnrolmentsAsync(id, ct));
        a.MapPost("/courses/{id:guid}/enrolments", async (Guid id, EnrolStudentRequest r, AcademicsService s, CancellationToken ct) => { await s.EnrolInCourseAsync(id, r, ct); return Results.NoContent(); });
        a.MapDelete("/courses/{id:guid}/enrolments/{studentId:guid}", async (Guid id, Guid studentId, AcademicsService s, CancellationToken ct) => { await s.WithdrawFromCourseAsync(id, studentId, ct); return Results.NoContent(); });

        a.MapGet("/subjects", (Guid? courseId, bool? mine, AcademicsService s, CancellationToken ct) => s.SubjectsAsync(courseId, ct, mine == true));
        a.MapPost("/subjects", async (SaveSubjectRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveSubjectAsync(null, r, ct)));
        a.MapPost("/centre-subjects", async (CentreSubjectRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.AddCentreSubjectAsync(r, ct)));
        a.MapPut("/subjects/{id:guid}", async (Guid id, SaveSubjectRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveSubjectAsync(id, r, ct)));
        a.MapPost("/subjects/{id:guid}/chapters", async (Guid id, SaveChapterRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.AddChapterAsync(id, r, ct)));
        a.MapPut("/chapters/{id:guid}", async (Guid id, SaveChapterRequest r, AcademicsService s, CancellationToken ct) => { await s.UpdateChapterAsync(id, r, ct); return Results.NoContent(); });
        a.MapDelete("/chapters/{id:guid}", async (Guid id, AcademicsService s, CancellationToken ct) => { await s.DeleteChapterAsync(id, ct); return Results.NoContent(); });
        a.MapPut("/topics/{id:guid}", async (Guid id, SaveTopicRequest r, AcademicsService s, CancellationToken ct) => { await s.UpdateTopicAsync(id, r, ct); return Results.NoContent(); });
        a.MapDelete("/topics/{id:guid}", async (Guid id, AcademicsService s, CancellationToken ct) => { await s.DeleteTopicAsync(id, ct); return Results.NoContent(); });
        a.MapPut("/terms/{id:guid}", async (Guid id, SaveTermRequest r, AcademicsService s, CancellationToken ct) => { await s.UpdateTermAsync(id, r, ct); return Results.NoContent(); });
        a.MapDelete("/terms/{id:guid}", async (Guid id, AcademicsService s, CancellationToken ct) => { await s.DeleteTermAsync(id, ct); return Results.NoContent(); });
        a.MapPost("/chapters/{id:guid}/topics", async (Guid id, SaveTopicRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.AddTopicAsync(id, r, ct)));
        a.MapPost("/subjects/{id:guid}/teachers", async (Guid id, AssignTeacherRequest r, AcademicsService s, CancellationToken ct) => { await s.AssignTeacherAsync(id, r, ct); return Results.NoContent(); });
        a.MapDelete("/subjects/{id:guid}/teachers/{teacherId:guid}", async (Guid id, Guid teacherId, AcademicsService s, CancellationToken ct) => { await s.UnassignTeacherAsync(id, teacherId, ct); return Results.NoContent(); });

        a.MapGet("/batches", (AcademicsService s, CancellationToken ct) => s.BatchesAsync(ct));
        a.MapPost("/batches", async (SaveBatchRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveBatchAsync(null, r, ct)));
        a.MapPut("/batches/{id:guid}", async (Guid id, SaveBatchRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveBatchAsync(id, r, ct)));
        a.MapGet("/batches/{id:guid}/students", (Guid id, AcademicsService s, CancellationToken ct) => s.BatchStudentsAsync(id, ct));
        a.MapPost("/batches/{id:guid}/students", async (Guid id, EnrolStudentRequest r, AcademicsService s, CancellationToken ct) => { await s.AddToBatchAsync(id, r, ct); return Results.NoContent(); });
        a.MapDelete("/batches/{id:guid}/students/{studentId:guid}", async (Guid id, Guid studentId, AcademicsService s, CancellationToken ct) => { await s.RemoveFromBatchAsync(id, studentId, ct); return Results.NoContent(); });

        a.MapGet("/arrangements", (AcademicsService s, CancellationToken ct) => s.ArrangementsAsync(ct));
        a.MapPost("/arrangements", async (SaveArrangementRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveArrangementAsync(null, r, ct)));
        a.MapPut("/arrangements/{id:guid}", async (Guid id, SaveArrangementRequest r, AcademicsService s, CancellationToken ct) => new IdResponse(await s.SaveArrangementAsync(id, r, ct)));
    }
}
