using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Application.Common;
using StudentSync.Contracts;
using StudentSync.Domain.Communication;
using StudentSync.Domain.People;
using StudentSync.Infrastructure.Persistence;

namespace StudentSync.IntegrationTests;

/// <summary>
/// A monthly progress report as a page to read and print (owner request 2026-12-29: progress a family can see without
/// a parent sign-in). A student sees their own reports once sent; the teacher who wrote one and admins can open it;
/// nobody else is told it exists.
/// </summary>
public sealed class ProgressReportPageTests(ApiFixture api)
{
    [Fact]
    public async Task A_report_is_opened_by_its_student_once_sent_its_teacher_and_admins_only()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var priya = await api.LoginAsync(Accounts.Priya);
        var fatima = await api.LoginAsync(Accounts.Fatima);
        var month = new DateOnly(2021, 3, 1); // a month no other test prepares

        Guid id;
        using (var scope = api.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenantId = await db.Tenants.Where(t => t.Slug == "horizon-demo").Select(t => t.Id).SingleAsync();
            using var _ = scope.ServiceProvider.GetRequiredService<ITenantContext>().BeginScope(tenantId);
            var report = await db.ProgressReports.FirstOrDefaultAsync(r => r.StudentId == fatima.Auth.User.Id && r.Month == month);
            if (report is null)
            {
                report = new ProgressReport { StudentId = fatima.Auth.User.Id, TeacherId = priya.Auth.User.Id, Month = month };
                db.ProgressReports.Add(report);
            }
            (report.ClassesAttended, report.ClassesMissed, report.HoursAttended, report.HoursLeft, report.AssignmentsGraded, report.AverageMarkPercent) = (7, 1, 7m, 12.5m, 2, 84.5m);
            (report.Status, report.Remark, report.SentAtUtc, report.SentByUserId) = (ProgressReportStatus.Draft, null, null, null);
            await db.SaveChangesAsync();
            id = report.Id;
        }

        // A draft is the teacher's working paper: the student neither lists nor opens it.
        Assert.DoesNotContain(await fatima.Get<List<ProgressReportDto>>("progress-reports/mine"), r => r.Id == id);
        Assert.Equal(HttpStatusCode.NotFound, (await fatima.GetRaw($"progress-reports/{id}")).StatusCode);
        Assert.Equal("Draft", (await priya.Get<ProgressReportPageDto>($"progress-reports/{id}")).Report.Status);

        await priya.Post($"progress-reports/{id}/send", new SendProgressReportRequest("Balancing equations is now secure (test)."));

        var mine = Assert.Single(await fatima.Get<List<ProgressReportDto>>("progress-reports/mine"), r => r.Id == id);
        Assert.Equal((month, 7, 1, 84.5m), (mine.Month, mine.ClassesAttended, mine.ClassesMissed, mine.AverageMarkPercent));
        var page = await fatima.Get<ProgressReportPageDto>($"progress-reports/{id}");
        Assert.Equal("Balancing equations is now secure (test).", page.Report.Remark);
        Assert.Equal(priya.Auth.User.FullName, page.Report.TeacherName);
        Assert.False(string.IsNullOrWhiteSpace(page.InstituteName));
        Assert.Equal(id, (await admin.Get<ProgressReportPageDto>($"progress-reports/{id}")).Report.Id);

        // Another student, another teacher and another institute are told it does not exist.
        var aisha = await api.LoginAsync(Accounts.Aisha);
        Assert.Equal(HttpStatusCode.NotFound, (await aisha.GetRaw($"progress-reports/{id}")).StatusCode);
        Assert.DoesNotContain(await aisha.Get<List<ProgressReportDto>>("progress-reports/mine"), r => r.Id == id);
        Assert.Equal(HttpStatusCode.NotFound, (await (await api.LoginAsync(Accounts.Amira)).GetRaw($"progress-reports/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await api.LoginAsync(Accounts.OtherAdmin)).GetRaw($"progress-reports/{id}")).StatusCode);
        // "My reports" is a student's list.
        Assert.Equal(HttpStatusCode.Forbidden, (await priya.GetRaw("progress-reports/mine")).StatusCode);

        // The notification opens the report itself.
        using var check = api.Factory.Services.CreateScope();
        var note = await check.ServiceProvider.GetRequiredService<AppDbContext>().Notifications.IgnoreQueryFilters()
            .SingleAsync(n => n.UserId == fatima.Auth.User.Id && n.Type == NotificationType.ProgressReport && n.DedupeKey == $"progress:{id}");
        Assert.Equal($"/progress/reports/{id}", note.Link);
    }
}
