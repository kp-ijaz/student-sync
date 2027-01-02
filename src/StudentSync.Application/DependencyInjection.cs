using Microsoft.Extensions.DependencyInjection;
using StudentSync.Application.Academics;
using StudentSync.Application.AI;
using StudentSync.Application.Assessments;
using StudentSync.Application.Assignments;
using StudentSync.Application.Common;
using StudentSync.Application.Communication;
using StudentSync.Application.Content;
using StudentSync.Application.Doubts;
using StudentSync.Application.Fees;
using StudentSync.Application.Jobs;
using StudentSync.Application.People;
using StudentSync.Application.Platform;
using StudentSync.Application.Reporting;
using StudentSync.Application.Scheduling;

namespace StudentSync.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<AccessPolicy>();
        services.AddScoped<AuditService>();
        services.AddScoped<PhotoUrls>();
        services.AddScoped<NotificationService>();
        services.AddScoped<FileService>();
        services.AddScoped<ContentService>();
        services.AddScoped<VideoService>();
        services.AddScoped<SchedulingService>();
        services.AddScoped<AttendanceService>();
        services.AddScoped<AssignmentService>();
        services.AddScoped<ExamService>();
        services.AddScoped<AdmissionTestService>();
        services.AddScoped<DoubtService>();
        services.AddScoped<MessagingService>();
        services.AddScoped<NotificationQueryService>();
        services.AddScoped<AiService>();
        services.AddScoped<AiJobRunner>();
        services.AddScoped<PeopleService>();
        services.AddScoped<SchoolReportService>();
        services.AddScoped<StudentSync.Application.Fees.FeeService>();
        services.AddScoped<ProfilePhotoService>();
        services.AddScoped<LearningProfileService>();
        services.AddScoped<AcademicsService>();
        services.AddScoped<StudentCurriculumService>();
        services.AddScoped<MySubjectsService>();
        services.AddScoped<CompletedClassesService>();
        services.AddScoped<ProgressService>();
        services.AddScoped<DashboardService>();
        services.AddScoped<ReportService>();
        services.AddScoped<PlatformService>();
        services.AddScoped<InstitutionService>();
        services.AddScoped<IntegrationSettingsService>();
        services.AddScoped<Automation.AutomationSettingsService>();
        services.AddScoped<Automation.SmsOutbox>();
        services.AddScoped<DefaultCatalogue>();
        services.AddScoped<TeacherPayService>();
        services.AddScoped<HoursService>();
        services.AddScoped<NotificationDeliveryJob>();
        services.AddScoped<MaintenanceJobs>();
        services.AddScoped<TenantJobRunner>();
        services.AddScoped<AutomationJobs>();
        services.AddScoped<Automation.DailyAutomations>();
        services.AddScoped<Fees.SalaryService>();
        services.AddScoped<CentreService>();
        services.AddScoped<Fees.FeePlanService>();
        services.AddScoped<Fees.FinanceService>();
        services.AddScoped<Marketing.MarketingService>();
        services.AddScoped<Marketing.PublicEnquiryService>();
        services.AddScoped<Website.SitePostService>();
        services.AddScoped<Website.WebsiteService>();
        services.AddScoped<Branding.BrandingService>();
        services.AddScoped<Hr.CommissionService>();
        services.AddScoped<Hr.HrService>();
        services.AddScoped<Play.PlayService>();
        services.AddScoped<Play.GameService>();
        services.AddScoped<Fees.HoursBudgetService>();
        services.AddScoped<Fees.PaymentLinkService>();
        services.AddScoped<Fees.ReceiptService>();
        services.AddScoped<People.ProgressReportService>();
        services.AddScoped<Content.ClassReportService>();
        services.AddScoped<People.FamilyService>();
        services.AddScoped<Scheduling.HolidayClassesService>();
        services.AddScoped<Scheduling.ClassChangeService>();
        return services;
    }
}
