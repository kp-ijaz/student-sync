using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StudentSync.Application.Assessments;
using StudentSync.Application.Assignments;
using StudentSync.Application.Common;
using StudentSync.Application.Communication;
using StudentSync.Application.Content;
using StudentSync.Application.Doubts;
using StudentSync.Application.Scheduling;
using StudentSync.Domain.Communication;
using StudentSync.Domain.Scheduling;
using StudentSync.Domain.Tenancy;

namespace StudentSync.Application.Jobs;

/// <summary>Delivers a notification through external channels after it has been committed.</summary>
public sealed class NotificationDeliveryJob(IAppDbContext db, IEmailSender email, IPushSender push, IClock clock, IBackgroundJobs jobs, ILogger<NotificationDeliveryJob> logger,
    Branding.BrandingService branding)
{
    private static readonly HashSet<NotificationType> EmailTypes =
    [
        NotificationType.SessionScheduled, NotificationType.SessionRescheduled, NotificationType.SessionCancelled,
        NotificationType.AssignmentPublished, NotificationType.ExamPublished, NotificationType.ExamResultsReleased,
        NotificationType.DoubtReplied, NotificationType.DoubtConfirmationRequested, NotificationType.WeeklyDigest,
        NotificationType.AttendanceMarked, NotificationType.Announcement, NotificationType.AiDraftReady,
    ];

    /// <summary>Kinds that are sent at once whatever the person's quiet hours: reminders of their own class, which are useless later.</summary>
    public static bool IgnoresQuietHours(NotificationType type) => type == NotificationType.SessionReminder;

    public async Task DeliverAsync(Guid notificationId, CancellationToken ct)
    {
        // Notifications are not tenant-filtered, so this job needs no tenant scope.
        var n = await db.Notifications.FirstOrDefaultAsync(x => x.Id == notificationId, ct);
        if (n is null) return;
        var u = await db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == n.UserId, ct);
        if (u is null || !u.IsActive) return;
        var prefs = await db.NotificationPreferences.FirstOrDefaultAsync(p => p.UserId == u.Id, ct) ?? new NotificationPreference();
        var muted = NotificationQueryService.ParseMuted(prefs.MutedTypes).Contains(n.Type);

        // A reminder of the person's own class is never held back: after quiet hours it would arrive when the class is over.
        if (!IgnoresQuietHours(n.Type) && InQuietHours(prefs, u.TimeZoneId, clock.UtcNow, out var resumeIn) && !muted)
        {
            jobs.Schedule<NotificationDeliveryJob>(j => j.DeliverAsync(notificationId, CancellationToken.None), resumeIn);
            return;
        }

        if (EmailTypes.Contains(n.Type))
            await DeliverEmailAsync(n, u.Email!, u.FullName, !await email.IsConfiguredForAsync(n.TenantId, ct) ? "Email provider not configured" : muted || !prefs.EmailEnabled ? "Disabled by user preference" : u.IsDemo ? "Demo account" : null, ct);

        // Browsers and installed web apps (Web Push). Rows of other platforms have no sender in this phase.
        var devices = await db.Devices.Where(d => d.UserId == u.Id && d.Platform == "web" && d.P256dh != null && d.Auth != null).ToListAsync(ct);
        if (devices.Count > 0)
        {
            var skip = !push.IsConfigured ? "Push provider not configured" : muted || !prefs.PushEnabled ? "Disabled by user preference" : null;
            var delivery = await GetDeliveryAsync(n.Id, DeliveryChannel.Push, ct);
            if (delivery.Status is DeliveryStatus.Pending)
            {
                if (skip is not null) Complete(delivery, DeliveryStatus.Skipped, null, skip);
                else await DeliverPushAsync(n, delivery, devices, ct);
            }
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// One message per device. Accepted once any device took it; a device the push service no longer knows is forgotten.
    /// When every device failed for a passing reason it is tried again (the tag makes a repeat replace, not stack).
    /// </summary>
    private async Task DeliverPushAsync(Notification n, NotificationDelivery delivery, List<DeviceRegistration> devices, CancellationToken ct)
    {
        delivery.Attempts++;
        var unread = await db.Notifications.CountAsync(x => x.UserId == n.UserId && x.ReadAtUtc == null, ct);
        var message = new PushMessage(n.Title, n.Body, n.Link, n.Id.ToString("N"), unread);
        var accepted = 0;
        string? error = null;
        // All devices at once: a phone that answers slowly does not hold the others back.
        var results = await Task.WhenAll(devices.Select(d => push.SendAsync(new PushTarget(d.Token, d.P256dh!, d.Auth!), message, ct)));
        foreach (var (d, result) in devices.Zip(results))
        {
            if (result.Accepted) accepted++;
            else if (result.Gone) db.Devices.Remove(d);
            else error = result.Error;
        }
        if (accepted > 0) Complete(delivery, DeliveryStatus.Accepted, null, null);
        else if (error is null) Complete(delivery, DeliveryStatus.Skipped, null, "No device is subscribed any more");
        else if (delivery.Attempts >= 3) Complete(delivery, DeliveryStatus.Failed, null, error);
        else
        {
            delivery.LastError = error;
            logger.LogWarning("Push delivery attempt {Attempt} failed for notification {Id}", delivery.Attempts, n.Id);
            jobs.Schedule<NotificationDeliveryJob>(j => j.DeliverAsync(n.Id, CancellationToken.None), TimeSpan.FromMinutes(2 * delivery.Attempts));
        }
    }

    private async Task DeliverEmailAsync(Notification n, string address, string name, string? skipReason, CancellationToken ct)
    {
        var delivery = await GetDeliveryAsync(n.Id, DeliveryChannel.Email, ct);
        if (delivery.Status is not DeliveryStatus.Pending) return; // idempotent
        if (skipReason is not null) { Complete(delivery, DeliveryStatus.Skipped, null, skipReason); return; }
        delivery.Attempts++;
        var brand = await branding.NameAsync(n.TenantId, ct);
        var body = $"{n.Body}\n\n{(n.Link is null ? "" : $"Open {brand}: {n.Link}\n\n")}You can change email preferences in your {brand} profile.";
        var result = await email.SendAsync(new EmailMessage(address, name, $"{brand}: {n.Title}", body, n.TenantId), ct);
        if (result.Accepted) Complete(delivery, DeliveryStatus.Accepted, result.ProviderMessageId, null);
        else if (delivery.Attempts >= 3) Complete(delivery, DeliveryStatus.Failed, null, result.Error);
        else
        {
            delivery.LastError = result.Error;
            logger.LogWarning("Email delivery attempt {Attempt} failed for notification {Id}", delivery.Attempts, n.Id);
            jobs.Schedule<NotificationDeliveryJob>(j => j.DeliverAsync(n.Id, CancellationToken.None), TimeSpan.FromMinutes(5 * delivery.Attempts));
        }
    }

    private async Task<NotificationDelivery> GetDeliveryAsync(Guid notificationId, DeliveryChannel channel, CancellationToken ct)
    {
        var d = await db.NotificationDeliveries.FirstOrDefaultAsync(x => x.NotificationId == notificationId && x.Channel == channel, ct);
        if (d is null) db.NotificationDeliveries.Add(d = new NotificationDelivery { NotificationId = notificationId, Channel = channel, Status = DeliveryStatus.Pending, CreatedAtUtc = clock.UtcNow });
        return d;
    }

    private void Complete(NotificationDelivery d, DeliveryStatus status, string? providerId, string? error)
    {
        d.Status = status;
        d.ProviderMessageId = providerId;
        d.LastError = error;
        d.CompletedAtUtc = clock.UtcNow;
    }

    public static bool InQuietHours(NotificationPreference p, string timeZoneId, DateTime utcNow, out TimeSpan resumeIn)
    {
        resumeIn = TimeSpan.Zero;
        if (p.QuietHoursStart is not { } start || p.QuietHoursEnd is not { } end || start == end) return false;
        var local = ZonedTime.TryFind(timeZoneId, out _) ? ZonedTime.ToLocal(utcNow, timeZoneId) : utcNow;
        var now = TimeOnly.FromDateTime(local);
        var inside = start < end ? now >= start && now < end : now >= start || now < end;
        if (!inside) return false;
        var wait = end - now; // TimeOnly subtraction wraps around midnight
        resumeIn = wait <= TimeSpan.Zero ? TimeSpan.FromMinutes(1) : wait;
        return true;
    }
}

/// <summary>Recurring maintenance jobs. Each runs once per active tenant inside its own DI scope and tenant scope.</summary>
public sealed class MaintenanceJobs(TenantJobRunner runner)
{
    private Task ForEachTenantAsync(string name, Func<IServiceProvider, CancellationToken, Task<int>> work, CancellationToken ct) =>
        runner.ForEachTenantAsync(name, work, ct);

    public Task SessionRemindersAsync(CancellationToken ct) => ForEachTenantAsync("session-reminders", async (sp, c) =>
    {
        var db = sp.GetRequiredService<IAppDbContext>();
        var notify = sp.GetRequiredService<NotificationService>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        var sessions = await db.Sessions.Where(s => s.Status == SessionStatus.Scheduled && s.StartUtc > now && s.StartUtc <= now.AddMinutes(60))
            .Select(s => new
            {
                s.Id,
                s.Title,
                s.TeacherId,
                s.StartUtc,
                s.TimeZoneId,
                s.DeliveryMode,
                HasLink = s.MeetingUrl != null || (s.Teacher!.Status != Domain.People.PersonStatus.Archived && s.Teacher.MeetingUrl != null),
                Students = s.Participants.Where(p => p.Status == ParticipantStatus.Active).Select(p => p.StudentId).ToList(),
            })
            .ToListAsync(c);
        foreach (var s in sessions)
        {
            await notify.NotifyAsync(s.Students.Append(s.TeacherId), NotificationType.SessionReminder, $"Starting soon: {s.Title}",
                SchedulingService.DescribeLocal(s.StartUtc, s.TimeZoneId), $"/sessions/{s.Id}", $"session-reminder:{s.Id}", c);
            // Again when it can be joined, so the class is on the phone at class time ("Join" opens with it). The words
            // say what the person will find: a class with no link is never announced as "open it to join".
            if (s.StartUtc > now.AddMinutes(10)) continue;
            // One rule whatever the class was booked as: classes are booked "in person" unless a box is ticked, so the
            // mode says nothing about whether a student is waiting online.
            var (forStudents, forTeacher) = s.HasLink ? ("Open it to join.", "Open it to join.")
                : ("Your teacher has not added the class link yet. Message them.", "No class link yet: if your student joins online, add your class link on your Profile.");
            await notify.NotifyAsync(s.Students, NotificationType.SessionReminder, $"Your class is starting: {s.Title}", forStudents, $"/sessions/{s.Id}", $"session-starting:{s.Id}", c);
            await notify.NotifyAsync([s.TeacherId], NotificationType.SessionReminder, $"Your class is starting: {s.Title}", forTeacher,
                s.HasLink ? $"/sessions/{s.Id}" : "/profile#class-link", $"session-starting:{s.Id}", c);
        }
        await db.SaveChangesAsync(c);
        return sessions.Count;
    }, ct);

    public Task DoubtFollowUpAsync(CancellationToken ct) => ForEachTenantAsync("doubt-follow-up", async (sp, c) =>
    {
        var db = sp.GetRequiredService<IAppDbContext>();
        var tenantId = sp.GetRequiredService<ITenantContext>().TenantId;
        if (!await db.Tenants.AnyAsync(t => t.Id == tenantId && t.DoubtFollowUpEnabled, c)) return 0;
        return await sp.GetRequiredService<DoubtService>().RunFollowUpAsync(c);
    }, ct);

    public Task AssignmentRemindersAsync(CancellationToken ct) =>
        ForEachTenantAsync("assignment-reminders", (sp, c) => sp.GetRequiredService<AssignmentService>().SendDueRemindersAsync(c), ct);

    public Task FinaliseExpiredExamsAsync(CancellationToken ct) =>
        ForEachTenantAsync("exam-finalise", (sp, c) => sp.GetRequiredService<ExamService>().FinaliseExpiredAsync(c), ct);

    public Task RecordingRetentionAsync(CancellationToken ct) =>
        ForEachTenantAsync("recording-retention", async (sp, c) =>
            await sp.GetRequiredService<ContentService>().ApplyRetentionAsync(sp.GetRequiredService<IFileStorage>(), c)
            + await OldRecords.RemoveAsync(sp.GetRequiredService<IAppDbContext>(), sp.GetRequiredService<IClock>().UtcNow, c), ct);

    /// <summary>
    /// The weekly summary for families (Friday afternoon), built only from the week's records of each student: classes
    /// attended, what the latest shared class report covered, homework set, classes booked for next week. It goes to the
    /// parents who sign in; with "Also SMS" on, a short version goes to the family's phone number too. A student with
    /// nothing marked, reported or booked gets no summary, and a deleted student never does.
    /// </summary>
    public Task WeeklyDigestAsync(CancellationToken ct) => ForEachTenantAsync("weekly-digest", async (sp, c) =>
    {
        var db = sp.GetRequiredService<IAppDbContext>();
        var notify = sp.GetRequiredService<NotificationService>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        var bySms = (await sp.GetRequiredService<Automation.AutomationSettingsService>().CurrentAsync(c)).WeeklySummarySms;
        var sms = sp.GetRequiredService<Automation.SmsOutbox>();
        var weekAgo = now.AddDays(-7);
        var week = $"{ISOWeek.GetYear(now)}-W{ISOWeek.GetWeekOfYear(now):00}";
        var links = await db.ParentLinks.Where(l => l.IsVerified && l.Student!.Status != Domain.People.PersonStatus.Archived).Select(l => new { l.ParentId, l.StudentId }).ToListAsync(c);
        var students = await db.Students.Where(s => s.Status == Domain.People.PersonStatus.Active || s.Status == Domain.People.PersonStatus.OnHold)
            .Where(s => bySms || db.ParentLinks.Any(l => l.StudentId == s.Id && l.IsVerified))
            .Select(s => new { s.Id, Name = s.User!.FullName }).ToListAsync(c);
        var sent = 0;
        foreach (var student in students)
        {
            var summary = await WeeklySummary.BuildAsync(db, student.Id, student.Name, weekAgo, now, c);
            if (summary is null) continue;
            await notify.NotifyAsync(links.Where(l => l.StudentId == student.Id).Select(l => l.ParentId), NotificationType.WeeklyDigest,
                $"{Automation.Fmt.FirstName(student.Name)}'s week", summary, "/parent", $"digest:{student.Id}:{week}", c);
            if (bySms) await sms.QueueFamilyAsync(student.Id, "weekly-summary", WeeklySummary.Shorten(summary, 300), $"sms-weekly:{student.Id}:{week}", c);
            sent++;
        }
        await db.SaveChangesAsync(c);
        return sent;
    }, ct);
}

/// <summary>The words of a family's weekly summary. Every figure is counted from that student's own records of the week.</summary>
public static class WeeklySummary
{
    public static async Task<string?> BuildAsync(IAppDbContext db, Guid studentId, string name, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        var marks = await db.Attendance.Where(a => a.StudentId == studentId && a.Session!.Status != SessionStatus.Cancelled && a.Session.StartUtc >= fromUtc && a.Session.StartUtc < toUtc)
            .Select(a => a.Status).ToListAsync(ct);
        var reports = await (from r in db.ClassReports
                             join s in db.Sessions on r.SessionId equals s.Id
                             where r.Status == Domain.Content.PublicationStatus.Published && s.Status != SessionStatus.Cancelled && s.StartUtc >= fromUtc && s.StartUtc < toUtc
                                 && s.Participants.Any(p => p.StudentId == studentId && p.Status == ParticipantStatus.Active)
                                 && !db.Attendance.Any(a => a.SessionId == s.Id && a.StudentId == studentId && a.Status == AttendanceStatus.Absent)
                             orderby s.StartUtc descending
                             select new { r.Covered, HasHomework = r.Homework != null }).ToListAsync(ct);
        var upcoming = await db.Sessions.CountAsync(s => s.Status == SessionStatus.Scheduled && s.StartUtc >= toUtc && s.StartUtc < toUtc.AddDays(7)
            && s.Participants.Any(p => p.StudentId == studentId && p.Status == ParticipantStatus.Active), ct);
        return Compose(Automation.Fmt.FirstName(name), marks, reports.Select(r => r.Covered).FirstOrDefault(), reports.Count(r => r.HasHomework), upcoming);
    }

    /// <summary>Null when the week has nothing to say.</summary>
    public static string? Compose(string firstName, IReadOnlyCollection<AttendanceStatus> marks, string? latestCovered, int classesWithHomework, int classesNextWeek)
    {
        if (marks.Count == 0 && latestCovered is null && classesNextWeek == 0) return null;
        var parts = new List<string>();
        if (marks.Count > 0)
        {
            var attended = marks.Count(m => m is AttendanceStatus.Present or AttendanceStatus.Late);
            var absent = marks.Count(m => m == AttendanceStatus.Absent);
            parts.Add($"{firstName} attended {attended} of {marks.Count} {Plural(marks.Count, "class", "classes")} this week" + (absent > 0 ? $" ({absent} missed)." : "."));
        }
        else parts.Add($"{firstName} had no class marked this week.");
        if (latestCovered is not null) parts.Add($"Latest class: {Shorten(latestCovered, 160)}");
        if (classesWithHomework > 0) parts.Add($"Homework was set in {classesWithHomework} {Plural(classesWithHomework, "class", "classes")}.");
        parts.Add(classesNextWeek == 0 ? "No class is booked for next week yet." : $"{classesNextWeek} {Plural(classesNextWeek, "class is", "classes are")} booked for next week.");
        return string.Join(" ", parts);
    }

    private static string Plural(int n, string one, string many) => n == 1 ? one : many;

    public static string Shorten(string text, int max)
    {
        text = text.ReplaceLineEndings(" ").Trim();
        if (text.Length > max) text = text[..(max - 1)].TrimEnd() + "…";
        return text.EndsWith('.') || text.EndsWith('…') || text.EndsWith('!') || text.EndsWith('?') ? text : text + ".";
    }
}

/// <summary>
/// Rows that are only needed for a while and would otherwise grow for ever: sign-in sessions that ended (one row is
/// written each time a session is renewed) and the remembered answers that stop a request from being saved twice.
/// The audit log is never touched here.
/// </summary>
public static class OldRecords
{
    public static readonly TimeSpan EndedSessionsKept = TimeSpan.FromDays(14);
    public static readonly TimeSpan RepeatAnswersKept = TimeSpan.FromDays(7);

    public static async Task<int> RemoveAsync(IAppDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        var sessionsBefore = nowUtc - EndedSessionsKept;
        var answersBefore = nowUtc - RepeatAnswersKept;
        return await db.RefreshTokens.Where(t => t.ExpiresAtUtc < sessionsBefore || (t.RevokedAtUtc != null && t.RevokedAtUtc < sessionsBefore)).ExecuteDeleteAsync(ct)
               + await db.IdempotencyRecords.Where(r => r.CreatedAtUtc < answersBefore).ExecuteDeleteAsync(ct);
    }
}
