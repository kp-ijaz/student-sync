using Microsoft.EntityFrameworkCore;
using StudentSync.Application.Common;
using StudentSync.Contracts;
using StudentSync.Domain.Communication;

namespace StudentSync.Application.Communication;

public sealed class NotificationQueryService(IAppDbContext db, ICurrentUser user, IClock clock, IEmailSender email, IPushSender push)
{
    public async Task<PagedResult<NotificationDto>> ListAsync(PageQuery q, bool unreadOnly, CancellationToken ct)
    {
        var items = db.Notifications.Where(n => n.UserId == user.UserId);
        if (unreadOnly) items = items.Where(n => n.ReadAtUtc == null);
        var total = await items.CountAsync(ct);
        var page = await items.OrderByDescending(n => n.CreatedAtUtc).Skip((q.SafePage - 1) * q.SafePageSize).Take(q.SafePageSize)
            .Select(n => new NotificationDto(n.Id, n.Type, n.Title, n.Body, n.Link, n.CreatedAtUtc, n.ReadAtUtc != null)).ToListAsync(ct);
        return new PagedResult<NotificationDto>(page, q.SafePage, q.SafePageSize, total);
    }

    /// <summary>
    /// For the admin: everyone who can sign in, and whether notifications reach a device of theirs (owner request
    /// 2026-12-30: "the notification is not getting for all"). Deleted students and teachers and switched-off accounts
    /// are left out; only a count and a date are given, never a device's address.
    /// </summary>
    public async Task<DeviceReachSummaryDto> ReachAsync(CancellationToken ct)
    {
        if (!user.Has(Domain.Identity.Permissions.UsersManage)) throw new ForbiddenException();
        var archived = Domain.People.PersonStatus.Archived;
        var people = await db.Users
            .Where(u => u.TenantId == user.TenantId && u.IsActive
                && !db.Students.Any(s => s.Id == u.Id && s.Status == archived) && !db.Teachers.Any(t => t.Id == u.Id && t.Status == archived))
            .OrderBy(u => u.FullName).ThenBy(u => u.Id)
            .Select(u => new
            {
                u.Id,
                u.FullName,
                u.Role,
                u.LastLoginAtUtc,
                Devices = db.Devices.Count(d => d.UserId == u.Id && d.Platform == "web" && d.P256dh != null && d.Auth != null),
                LastSeen = db.Devices.Where(d => d.UserId == u.Id && d.Platform == "web" && d.P256dh != null && d.Auth != null).Max(d => (DateTime?)d.LastSeenAtUtc),
                Off = db.NotificationPreferences.Any(p => p.UserId == u.Id && !p.PushEnabled),
            }).Take(2000).ToListAsync(ct);
        var items = people.Select(p => new DeviceReachDto(p.Id, p.FullName, p.Role, p.Devices, p.LastSeen, p.Off, p.LastLoginAtUtc)).ToList();
        return new DeviceReachSummaryDto(items.Count, items.Count(i => i.Reached), items);
    }

    public async Task<UnreadCountsDto> UnreadAsync(CancellationToken ct)
    {
        var me = user.UserId;
        var notifications = await db.Notifications.CountAsync(n => n.UserId == me && n.ReadAtUtc == null, ct);
        var messages = await db.Messages.CountAsync(m => m.SenderUserId != me && db.ConversationParticipants.Any(p => p.ConversationId == m.ConversationId && p.UserId == me
            && (p.LastReadAtUtc == null || m.CreatedAtUtc > p.LastReadAtUtc)), ct);
        return new UnreadCountsDto(notifications, messages);
    }

    public async Task MarkReadAsync(Guid? id, CancellationToken ct)
    {
        var q = db.Notifications.Where(n => n.UserId == user.UserId && n.ReadAtUtc == null);
        if (id is { } nid) q = q.Where(n => n.Id == nid);
        await q.ExecuteUpdateAsync(u => u.SetProperty(n => n.ReadAtUtc, clock.UtcNow), ct);
    }

    public async Task<NotificationPreferencesDto> PreferencesAsync(CancellationToken ct)
    {
        var p = await db.NotificationPreferences.FirstOrDefaultAsync(x => x.UserId == user.UserId, ct) ?? new NotificationPreference();
        return new NotificationPreferencesDto(p.EmailEnabled, p.PushEnabled, p.QuietHoursStart, p.QuietHoursEnd, ParseMuted(p.MutedTypes), email.IsConfigured, push.IsConfigured);
    }

    public async Task SavePreferencesAsync(UpdateNotificationPreferencesRequest r, CancellationToken ct)
    {
        if ((r.QuietHoursStart is null) != (r.QuietHoursEnd is null)) throw RequestValidationException.For("quietHoursStart", "Set both the start and end of quiet hours.");
        var p = await db.NotificationPreferences.FirstOrDefaultAsync(x => x.UserId == user.UserId, ct);
        if (p is null) db.NotificationPreferences.Add(p = new NotificationPreference { UserId = user.UserId });
        p.EmailEnabled = r.EmailEnabled; p.PushEnabled = r.PushEnabled; p.QuietHoursStart = r.QuietHoursStart; p.QuietHoursEnd = r.QuietHoursEnd;
        p.MutedTypes = string.Join(',', r.MutedTypes.Distinct());
        await db.SaveChangesAsync(ct);
    }

    public PushSetupDto PushSetup() => new(push.PublicKey);

    /// <summary>
    /// Remembers a device for the signed-in person. A device has one owner: registering it again (someone else signs
    /// in on the same phone) moves it, so nobody receives the previous person's notifications.
    /// </summary>
    public const int DevicesPerPerson = 20;

    public async Task RegisterDeviceAsync(RegisterDeviceRequest r, CancellationToken ct)
    {
        var token = Text.Required(r.Token, "token", 1000);
        var platform = Text.Required(r.Platform, "platform", 20).ToLowerInvariant();
        if (platform is not ("android" or "ios" or "web")) throw RequestValidationException.For("platform", "Platform must be android, ios or web.");
        string? p256dh = null, auth = null;
        if (platform == "web")
        {
            // The server will post to this address, so it must be one of the browsers' push services and nothing else.
            if (!push.IsAllowedEndpoint(token)) throw RequestValidationException.For("token", "This is not a browser push subscription.");
            p256dh = Text.Required(r.P256dh, "p256dh", 200);
            auth = Text.Required(r.Auth, "auth", 100);
            // The browser's public key is a 65-byte point, its secret 16 bytes; anything else could never be sent to.
            if (KeyBytes(p256dh) is not { Length: 65 } point || point[0] != 4) throw RequestValidationException.For("p256dh", "This is not a browser push subscription.");
            if (KeyBytes(auth) is not { Length: 16 }) throw RequestValidationException.For("auth", "This is not a browser push subscription.");
        }
        var now = clock.UtcNow;
        var me = user.UserId;
        // A device passes to whoever signs in on it next, and that browser sends the same keys. The address alone with
        // other keys is somebody naming a device that is not theirs: it stays with its owner.
        if (await db.Devices.AnyAsync(x => x.Token == token && x.UserId != me && (x.P256dh != p256dh || x.Auth != auth), ct))
            throw RequestValidationException.For("endpoint", "This device is registered to someone else.");
        // Update first, add only when it is new: two tabs registering the same device at once both succeed.
        for (var attempt = 0; ; attempt++)
        {
            var updated = await db.Devices.Where(x => x.Token == token).ExecuteUpdateAsync(u => u.SetProperty(x => x.UserId, me).SetProperty(x => x.Platform, platform)
                .SetProperty(x => x.P256dh, p256dh).SetProperty(x => x.Auth, auth).SetProperty(x => x.LastSeenAtUtc, now), ct);
            if (updated > 0) return;
            var d = new DeviceRegistration { UserId = me, Platform = platform, Token = token, P256dh = p256dh, Auth = auth, RegisteredAtUtc = now, LastSeenAtUtc = now };
            db.Devices.Add(d);
            try
            {
                await db.SaveChangesAsync(ct);
                // A person has a handful of devices. Beyond that the ones not seen for longest go, so nobody can pile
                // up thousands of made-up ones that every notification would then be sent to.
                var extra = await db.Devices.Where(x => x.UserId == me).OrderByDescending(x => x.LastSeenAtUtc).Skip(DevicesPerPerson).Select(x => x.Id).ToListAsync(ct);
                if (extra.Count > 0) await db.Devices.Where(x => extra.Contains(x.Id)).ExecuteDeleteAsync(ct);
                return;
            }
            catch (DbUpdateException) when (attempt == 0) { db.Devices.Remove(d); } // the other tab added it: update it
        }
    }

    public async Task UnregisterDeviceAsync(string token, CancellationToken ct)
        => await db.Devices.Where(d => d.Token == token && d.UserId == user.UserId).ExecuteDeleteAsync(ct);

    /// <summary>Sends "notifications are on" to the signed-in person's own devices, so they can see it arrive.</summary>
    public async Task<PushTestResult> SendTestAsync(CancellationToken ct)
    {
        if (!push.IsConfigured) throw new ConflictException("Notifications on devices are not set up on this server yet.", "push_not_configured");
        var devices = await db.Devices.Where(d => d.UserId == user.UserId && d.Platform == "web" && d.P256dh != null && d.Auth != null).ToListAsync(ct);
        var message = new PushMessage("Notifications are on", "This is how messages about classes, work and results will arrive on this device.", "/notifications", "test");
        var results = await Task.WhenAll(devices.Select(d => push.SendAsync(new PushTarget(d.Token, d.P256dh!, d.Auth!), message, ct)));
        var accepted = results.Count(r => r.Accepted);
        foreach (var (d, result) in devices.Zip(results)) if (result.Gone) db.Devices.Remove(d);
        await db.SaveChangesAsync(ct);
        return new PushTestResult(accepted);
    }

    private static byte[]? KeyBytes(string base64Url)
    {
        var s = base64Url.Replace('-', '+').Replace('_', '/');
        try { return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=')); }
        catch (FormatException) { return null; }
    }

    public static List<NotificationType> ParseMuted(string? muted) =>
        (muted ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => Enum.TryParse<NotificationType>(x, out var t) ? (NotificationType?)t : null)
            .Where(x => x is not null).Select(x => x!.Value).ToList();
}
