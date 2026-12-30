using System.Text;
using Microsoft.EntityFrameworkCore;
using StudentSync.Domain.Common;
using StudentSync.Domain.Communication;
using StudentSync.Domain.Platform;

namespace StudentSync.Application.Common;

/// <summary>Records semantic audit events. Entries are saved in the same transaction as the change they describe.</summary>
public sealed class AuditService(IAppDbContext db, ICurrentUser user, ITenantContext tenant, IClock clock)
{
    public void Record(string action, string entityType, Guid? entityId, string? summary)
    {
        db.AuditLogs.Add(new AuditLog
        {
            TenantId = tenant.TenantId,
            UserId = user.IsAuthenticated ? user.UserId : null,
            Action = action,
            EntityType = entityType,
            EntityId = entityId?.ToString(),
            Summary = summary is { Length: > 1000 } ? summary[..1000] : summary,
            IpAddress = user.IpAddress,
            CreatedAtUtc = clock.UtcNow,
        });
    }
}

/// <summary>
/// Creates in-app notifications. (UserId, DedupeKey) is unique so a retried event never notifies twice.
/// Real-time push and external delivery happen after the surrounding transaction commits.
/// </summary>
public sealed class NotificationService(IAppDbContext db, ITenantContext tenant, IClock clock)
{
    public async Task NotifyAsync(IEnumerable<Guid> userIds, NotificationType type, string title, string body, string? link, string dedupeKey, CancellationToken ct)
    {
        var asked = userIds.Distinct().ToList();
        if (asked.Count == 0) return;
        // One rule for every sender: a deleted person (or any account that is switched off) gets no notification.
        var people = await db.Users.Where(u => asked.Contains(u.Id) && u.IsActive).Select(u => new { u.Id, u.TimeZoneId, u.Role }).ToListAsync(ct);
        if (people.Count == 0) return;
        var zones = people.ToDictionary(u => u.Id, u => u.TimeZoneId);
        var targets = people.Select(u => u.Id).ToList();
        var parents = people.Where(u => u.Role == Domain.Identity.UserRole.Parent).Select(u => u.Id).ToHashSet();
        var key = dedupeKey.Length > 200 ? dedupeKey[..200] : dedupeKey;
        var existing = await db.Notifications.Where(n => targets.Contains(n.UserId) && n.DedupeKey == key).Select(n => n.UserId).ToListAsync(ct);
        var pending = db.Notifications.Local.Where(n => n.DedupeKey == key).Select(n => n.UserId);
        foreach (var userId in targets.Except(existing).Except(pending))
        {
            db.Notifications.Add(new Notification
            {
                TenantId = tenant.TenantId,
                UserId = userId,
                Type = type,
                // Each person reads a class time in the time zone they are in, whoever booked it and wherever.
                Title = Truncate(NotificationTimes.For(title, zones[userId]), 200),
                Body = Truncate(NotificationTimes.For(body, zones[userId]), 1000),
                Link = parents.Contains(userId) ? FamilyLink(link) : link,
                DedupeKey = key,
                CreatedAtUtc = clock.UtcNow,
            });
        }
    }

    /// <summary>
    /// Where a notification opens for a parent: their own pages, or their home. A class, assignment or exam page belongs
    /// to the student and is closed to parents, so its link would lead nowhere.
    /// </summary>
    public static string FamilyLink(string? link) =>
        link is not null && (link == "/parent" || link.StartsWith("/parent/", StringComparison.Ordinal) || link.StartsWith("/parent?", StringComparison.Ordinal)
            || link.StartsWith("/progress/reports/", StringComparison.Ordinal) || link == "/announcements") ? link : "/parent";

    /// <summary>Students plus their verified parents/guardians.</summary>
    public async Task<List<Guid>> WithGuardiansAsync(IEnumerable<Guid> studentIds, CancellationToken ct)
    {
        var ids = studentIds.Distinct().ToList();
        // A deleted student's family hears nothing more either.
        var parents = await db.ParentLinks.Where(l => ids.Contains(l.StudentId) && l.IsVerified && l.Student!.Status != Domain.People.PersonStatus.Archived)
            .Select(l => l.ParentId).ToListAsync(ct);
        return ids.Concat(parents).Distinct().ToList();
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}

public static class RowVersions
{
    /// <summary>Clients receive the token as an opaque string and send it back unchanged.</summary>
    public static string Encode(uint v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Applies the client's row version so EF detects concurrent edits (409 on mismatch).</summary>
    public static void Apply(IAppDbContext db, AuditableEntity entity, string? rowVersion)
    {
        if (string.IsNullOrEmpty(rowVersion)) return;
        if (!uint.TryParse(rowVersion, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version))
            throw RequestValidationException.For("rowVersion", "Invalid version token.");
        if (version != entity.RowVersion)
            throw new ConflictException("This record was changed by someone else. Reload and try again.", "concurrency_conflict");
        ((DbContext)db).Entry(entity).Property(e => e.RowVersion).OriginalValue = version;
    }

    /// <summary>
    /// Makes this save depend on the row being unchanged since it was read, even though only its child rows change
    /// (a payment added to a package): of two requests that read the same state, the second is refused (409).
    /// </summary>
    public static void Touch(IAppDbContext db, AuditableEntity entity) =>
        ((DbContext)db).Entry(entity).Property(e => e.UpdatedAtUtc).IsModified = true;
}

public static class Text
{
    public static string Required(string? value, string field, int max)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) throw RequestValidationException.For(field, $"{Humanise(field)} is required.");
        if (v.Length > max) throw RequestValidationException.For(field, $"{Humanise(field)} must be at most {max} characters.");
        return v;
    }

    public static string? Optional(string? value, string field, int max)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v)) return null;
        if (v.Length > max) throw RequestValidationException.For(field, $"{Humanise(field)} must be at most {max} characters.");
        return v;
    }

    public static string? OptionalUrl(string? value, string field)
    {
        var v = Optional(value, field, 1000);
        if (v is null) return null;
        if (!Uri.TryCreate(v, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw RequestValidationException.For(field, "Enter a valid http(s) link.");
        return uri.ToString();
    }

    public static string Humanise(string field)
    {
        var sb = new StringBuilder();
        foreach (var c in field)
        {
            if (char.IsUpper(c) && sb.Length > 0) sb.Append(' ');
            sb.Append(sb.Length == 0 ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}

/// <summary>
/// Class times inside a notification's text. Senders word a time in one zone, as <c>SchedulingService.DescribeLocal</c>
/// does ("Tue 30 Dec 2026, 15:00 (Asia/Dubai)"), or as a bare UTC stamp ("2026-12-30 11:00:00Z"). Before the text is
/// stored for one person, each such time is rewritten in that person's zone and says which zone it is
/// ("Tue 30 Dec, 4:30 PM India time"): the account's zone is the last device used, so a person who has travelled since
/// can still see what the time means.
/// </summary>
public static partial class NotificationTimes
{
    [System.Text.RegularExpressions.GeneratedRegex(@"[A-Z][a-z]{2} (\d{1,2}) ([A-Z][a-z]{2}) (\d{4}), (\d{2}):(\d{2}) \(([A-Za-z0-9_+\-]+(?:/[A-Za-z0-9_+\-]+)*)\)")]
    private static partial System.Text.RegularExpressions.Regex Stamp();

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(\d{4})-(\d{2})-(\d{2}) (\d{2}):(\d{2}):\d{2}Z")]
    private static partial System.Text.RegularExpressions.Regex UtcStamp();

    public static string For(string text, string? recipientZone)
    {
        if (string.IsNullOrEmpty(text) || !Domain.Scheduling.ZonedTime.TryFind(recipientZone, out _)) return text;
        string Local(DateTime utc) =>
            $"{Domain.Scheduling.ZonedTime.ToLocal(utc, recipientZone!).ToString("ddd d MMM, h:mm tt", System.Globalization.CultureInfo.InvariantCulture)} {Contracts.ZoneNames.Of(recipientZone!)}";

        if (text.Contains('('))
            text = Stamp().Replace(text, m =>
            {
                if (!Domain.Scheduling.ZonedTime.TryFind(m.Groups[6].Value, out _)) return m.Value;
                if (!DateTime.TryParseExact($"{m.Groups[1].Value} {m.Groups[2].Value} {m.Groups[3].Value} {m.Groups[4].Value}:{m.Groups[5].Value}", "d MMM yyyy HH:mm",
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var local)) return m.Value;
                return Local(Domain.Scheduling.ZonedTime.ToUtc(DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local), m.Groups[6].Value).Utc);
            });
        if (text.Contains('Z'))
            text = UtcStamp().Replace(text, m => DateTime.TryParseExact($"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value} {m.Groups[4].Value}:{m.Groups[5].Value}", "yyyy-MM-dd HH:mm",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var utc) ? Local(DateTime.SpecifyKind(utc, DateTimeKind.Utc)) : m.Value);
        return text;
    }
}
