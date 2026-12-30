using System.Net;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Domain.People;
using StudentSync.Infrastructure.Persistence;
using StudentSync.Contracts;
using StudentSync.Domain.Identity;
using StudentSync.Infrastructure.Services;

namespace StudentSync.IntegrationTests;

/// <summary>
/// People ▸ Notifications on devices (owner request 2026-12-30): the admin sees who receives notifications on a device
/// and who does not. Admin only; a count and a date per person, never a device's address; deleted people left out.
/// </summary>
public sealed class DeviceReachTests(ApiFixture api)
{
    [Fact]
    public async Task The_admin_sees_who_gets_notifications_on_a_device()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var tag = Guid.NewGuid().ToString("N")[..8];
        async Task<(Client Client, Guid Id)> Student(string name)
        {
            var email = $"{name.ToLowerInvariant()}-{tag}@horizon.example.test";
            var created = await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"{name} {tag} (Demo Student)", email, $"{name[..2].ToUpperInvariant()}-{tag}", null, null, "Asia/Dubai"));
            var first = await api.LoginAsync(email, created.TemporaryPassword);
            await first.Post("me/password", new ChangePasswordRequest(created.TemporaryPassword, $"Reach-{tag}-Pw1"));
            return (await api.LoginAsync(email, $"Reach-{tag}-Pw1"), created.Id);
        }
        var on = await Student("Reached");
        var off = await Student("Silent");
        var gone = await Student("Leaving");
        var never = await admin.Post<CreatedPersonResponse>("students", new CreateStudentRequest($"Waiting {tag} (Demo Student)", $"waiting-{tag}@horizon.example.test", $"WA-{tag}", null, null, "Asia/Dubai"));

        var endpoint = $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}";
        RegisterDeviceRequest Device(string address) => new("web", address, WebPushCrypto.GenerateKeys().PublicKey, WebPushCrypto.Base64Url(RandomNumberGenerator.GetBytes(16)));
        await on.Client.Post("devices", Device(endpoint));
        await on.Client.Post("devices", Device($"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}"));
        await gone.Client.Post("devices", Device($"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}"));
        // A student with a payment on record is not removed but set to Deleted: the account still exists.
        await admin.Post<IdResponse>($"students/{gone.Id}/packages", new SavePackageRequest(10, 3000, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)), PaidNow: 3000));
        Assert.Contains(await admin.Get<DeviceReachSummaryDto>("notifications/reach") is { } early ? early.Items : [], i => i.UserId == gone.Id);
        Assert.True((await admin.DeleteRaw($"students/{gone.Id}")).IsSuccessStatusCode);
        using (var scope = api.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(PersonStatus.Archived, await db.Students.IgnoreQueryFilters().Where(x => x.Id == gone.Id).Select(x => x.Status).SingleAsync());
        }

        var raw = await admin.GetRaw("notifications/reach");
        Assert.Equal(HttpStatusCode.OK, raw.StatusCode);
        var text = await raw.Content.ReadAsStringAsync();
        Assert.DoesNotContain("fcm.googleapis.com", text); // no device address leaves the server
        var reach = await admin.Get<DeviceReachSummaryDto>("notifications/reach");
        var reached = reach.Items.Single(i => i.UserId == on.Id);
        Assert.True(reached is { Devices: 2, Reached: true, SwitchedOff: false, Role: UserRole.Student } && reached.DeviceLastSeenAtUtc is not null && reached.LastLoginAtUtc is not null);
        Assert.True(reach.Items.Single(i => i.UserId == off.Id) is { Devices: 0, Reached: false, DeviceLastSeenAtUtc: null });
        Assert.True(reach.Items.Single(i => i.UserId == never.Id) is { Devices: 0, Reached: false, LastLoginAtUtc: null });
        Assert.DoesNotContain(reach.Items, i => i.UserId == gone.Id); // a deleted student is on no working screen
        Assert.Equal(reach.Items.Count, reach.People);
        Assert.Equal(reach.Items.Count(i => i.Reached), reach.Reached);

        // A person who switched device notifications off is not counted as reached, and the list says it was their choice.
        var prefs = await on.Client.Get<NotificationPreferencesDto>("notifications/preferences");
        await on.Client.Put("notifications/preferences", new UpdateNotificationPreferencesRequest(prefs.EmailEnabled, false, prefs.QuietHoursStart, prefs.QuietHoursEnd, [.. prefs.MutedTypes]));
        Assert.True((await admin.Get<DeviceReachSummaryDto>("notifications/reach")).Items.Single(i => i.UserId == on.Id) is { Devices: 2, SwitchedOff: true, Reached: false });

        // Admins only: not a student or a teacher, and never another institute's people.
        Assert.Equal(HttpStatusCode.Forbidden, (await off.Client.GetRaw("notifications/reach")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await (await api.LoginAsync(Accounts.Priya)).GetRaw("notifications/reach")).StatusCode);
        var other = await (await api.LoginAsync(Accounts.OtherAdmin)).Get<DeviceReachSummaryDto>("notifications/reach");
        Assert.DoesNotContain(other.Items, i => i.UserId == on.Id || i.UserId == off.Id);
    }
}
