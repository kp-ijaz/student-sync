using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Contracts;
using StudentSync.Domain.Communication;
using StudentSync.Infrastructure.Persistence;
using StudentSync.Infrastructure.Services;

namespace StudentSync.IntegrationTests;

/// <summary>
/// Notifications on devices (Web Push, 2026-12-29): a signed-in person's browser or installed app registers its
/// subscription; every notification is then also sent there, once, with its link; a device belongs to one person at a
/// time and stops hearing after sign-out; a subscription the push service no longer knows is forgotten; a person's
/// "off" switch is obeyed; and the server can only ever be pointed at a real browser push service.
/// </summary>
public sealed class PushTests(ApiFixture api)
{
    private static string Tag() => Guid.NewGuid().ToString("N")[..8];
    private static string Endpoint() => $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}";
    private static RegisterDeviceRequest Device(string endpoint) =>
        new("web", endpoint, WebPushCrypto.GenerateKeys().PublicKey, WebPushCrypto.Base64Url(RandomNumberGenerator.GetBytes(16)));

    private async Task<T> Db<T>(Func<AppDbContext, Task<T>> read)
    {
        using var scope = api.Factory.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task<Guid?> OwnerOf(string endpoint) => Db(db => db.Devices.Where(d => d.Token == endpoint).Select(d => (Guid?)d.UserId).FirstOrDefaultAsync());

    /// <summary>The record of sending one notification to devices, once it is no longer waiting.</summary>
    private Task<NotificationDelivery?> PushDeliveryOf(Guid notificationId) => Db(async db =>
    {
        for (var i = 0; ; i++)
        {
            var d = await db.NotificationDeliveries.AsNoTracking().FirstOrDefaultAsync(x => x.NotificationId == notificationId && x.Channel == DeliveryChannel.Push);
            if (d is { Status: not DeliveryStatus.Pending } || i == 50) return d;
            await Task.Delay(100);
        }
    });

    /// <summary>Delivery runs after the request has finished, so wait for it (a few seconds at most).</summary>
    private async Task<List<Application.Common.PushMessage>> Arrived(string endpoint, string tag, int expected = 1)
    {
        for (var i = 0; i < 50; i++)
        {
            var got = api.Push.To(endpoint).Where(m => m.Title.Contains(tag)).ToList();
            if (got.Count >= expected) return got;
            await Task.Delay(100);
        }
        return api.Push.To(endpoint).Where(m => m.Title.Contains(tag)).ToList();
    }

    private static Task<IdResponse> Announce(Client admin, string tag) =>
        admin.Post<IdResponse>("announcements", new CreateAnnouncementRequest($"Notice {tag}", "Closed Friday.", AnnouncementAudience.Students, null));

    [Fact]
    public async Task A_notification_reaches_the_persons_device_once_with_its_link()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var aisha = await api.LoginAsync(Accounts.Aisha);
        Assert.Equal("test-public-key", (await aisha.Get<PushSetupDto>("notifications/push")).PublicKey);
        var (phone, laptop) = (Endpoint(), Endpoint());
        await aisha.Post("devices", Device(phone));
        await aisha.Post("devices", Device(laptop));
        await aisha.Post("devices", Device(phone)); // the app registers again on every visit: still one device

        var tag = Tag();
        await Announce(admin, tag);
        var onPhone = Assert.Single(await Arrived(phone, tag));
        Assert.Single(await Arrived(laptop, tag));
        Assert.Equal(($"Notice {tag}", "Closed Friday."), (onPhone.Title, onPhone.Body));
        Assert.StartsWith("/", onPhone.Link);
        Assert.True(onPhone.Unread >= 1);       // the count for the app icon
        Assert.NotNull(onPhone.Tag);            // a repeat replaces, never stacks

        var inbox = (await aisha.Get<PagedResult<NotificationDto>>("notifications?pageSize=100")).Items.Single(n => n.Title.Contains(tag));
        var delivery = await PushDeliveryOf(inbox.Id);
        Assert.Equal(DeliveryStatus.Accepted, delivery?.Status);
        await Task.Delay(300);
        Assert.Single(await Arrived(phone, tag)); // and it stays one
    }

    [Fact]
    public async Task Only_a_real_browser_push_subscription_can_be_registered()
    {
        var aisha = await api.LoginAsync(Accounts.Aisha);
        var good = Device(Endpoint());
        foreach (var bad in new[]
                 {
                     good with { Token = "https://internal.example.test/hook" },          // the server would be made to call another host
                     good with { Token = "http://fcm.googleapis.com/fcm/send/abc" },
                     good with { Token = "https://fcm.googleapis.com.example.test/x" },
                     good with { P256dh = null }, good with { Auth = null },
                     good with { P256dh = "AAAA" }, good with { Auth = "not base64 !" },
                     good with { Platform = "fridge" },
                 })
        {
            var r = await aisha.PostRaw("devices", bad);
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().PostAsJsonAsync("/api/v1/devices", good, ApiFixture.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().GetAsync("/api/v1/notifications/push")).StatusCode);
        Assert.Null(await OwnerOf(good.Token));
    }

    [Fact]
    public async Task A_device_belongs_to_whoever_signed_in_last_and_only_its_owner_can_remove_it()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var aisha = await api.LoginAsync(Accounts.Aisha);
        var amira = await api.LoginAsync(Accounts.Amira); // a teacher: gets no notice for students
        var shared = Endpoint();
        var phone = Device(shared); // one browser: the same address and the same keys, whoever is signed in
        await aisha.Post("devices", phone);
        Assert.Equal(aisha.UserId, await OwnerOf(shared));

        // Somebody who only knows the address (other keys) cannot take the device over.
        Assert.Equal(HttpStatusCode.BadRequest, (await amira.PostRaw("devices", Device(shared))).StatusCode);
        Assert.Equal(aisha.UserId, await OwnerOf(shared));

        // The teacher signs in on the same phone: it is hers now, and the student's notifications stop arriving there.
        await amira.Post("devices", phone);
        Assert.Equal(amira.UserId, await OwnerOf(shared));
        var tag = Tag();
        await Announce(admin, tag);
        Assert.NotNull((await aisha.Get<PagedResult<NotificationDto>>("notifications?pageSize=100")).Items.FirstOrDefault(n => n.Title.Contains(tag)));
        await Task.Delay(1000);
        Assert.Empty(await Arrived(shared, tag, 0));

        // Someone else cannot remove it, by either route.
        await aisha.Post("devices/remove", new UnregisterDeviceRequest(shared));
        await api.Anonymous().PostAsJsonAsync("/api/v1/auth/logout", new LogoutRequest(aisha.Auth.RefreshToken, shared), ApiFixture.Json);
        Assert.Equal(amira.UserId, await OwnerOf(shared));
        await amira.Post("devices/remove", new UnregisterDeviceRequest(shared));
        Assert.Null(await OwnerOf(shared));
    }

    [Fact]
    public async Task Signing_out_stops_notifications_on_that_device()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var ben = await api.LoginAsync(Accounts.Ben);
        var (phone, tablet) = (Endpoint(), Endpoint());
        await ben.Post("devices", Device(phone));
        await ben.Post("devices", Device(tablet));

        var r = await api.Anonymous().PostAsJsonAsync("/api/v1/auth/logout", new LogoutRequest(ben.Auth.RefreshToken, phone), ApiFixture.Json);
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        Assert.Null(await OwnerOf(phone));
        Assert.Equal(ben.UserId, await OwnerOf(tablet)); // the other device stays signed in

        var tag = Tag();
        await Announce(admin, tag);
        Assert.Single(await Arrived(tablet, tag));
        Assert.Empty(await Arrived(phone, tag, 0));
    }

    [Fact]
    public async Task A_subscription_the_push_service_no_longer_knows_is_forgotten()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var hiro = await api.LoginAsync(Accounts.Hiro);
        var (removed, kept) = (Endpoint(), Endpoint());
        await hiro.Post("devices", Device(removed));
        await hiro.Post("devices", Device(kept));
        api.Push.Gone[removed] = true; // the app was removed from that phone

        var tag = Tag();
        await Announce(admin, tag);
        Assert.Single(await Arrived(kept, tag));
        for (var i = 0; i < 50 && await OwnerOf(removed) is not null; i++) await Task.Delay(100);
        Assert.Null(await OwnerOf(removed));
        Assert.Equal(hiro.UserId, await OwnerOf(kept));
    }

    [Fact]
    public async Task Turning_device_notifications_off_is_obeyed_and_the_inbox_still_fills()
    {
        var admin = await api.LoginAsync(Accounts.Admin);
        var fatima = await api.LoginAsync(Accounts.Fatima);
        var phone = Endpoint();
        await fatima.Post("devices", Device(phone));
        var before = await fatima.Get<NotificationPreferencesDto>("notifications/preferences");
        Assert.True(before.PushProviderConfigured);
        try
        {
            await fatima.Put("notifications/preferences", new UpdateNotificationPreferencesRequest(before.EmailEnabled, false, null, null, []));
            var tag = Tag();
            await Announce(admin, tag);
            var inbox = (await fatima.Get<PagedResult<NotificationDto>>("notifications?pageSize=100")).Items.Single(n => n.Title.Contains(tag));
            var delivery = await PushDeliveryOf(inbox.Id);
            Assert.Equal(DeliveryStatus.Skipped, delivery?.Status);
            Assert.Empty(await Arrived(phone, tag, 0));

            // On again: the next one arrives.
            await fatima.Put("notifications/preferences", new UpdateNotificationPreferencesRequest(before.EmailEnabled, true, null, null, []));
            var next = Tag();
            await Announce(admin, next);
            Assert.Single(await Arrived(phone, next));
        }
        finally
        {
            await fatima.Put("notifications/preferences", new UpdateNotificationPreferencesRequest(before.EmailEnabled, before.PushEnabled, before.QuietHoursStart, before.QuietHoursEnd, before.MutedTypes.ToList()));
            await fatima.Post("devices/remove", new UnregisterDeviceRequest(phone));
        }
    }

    [Fact]
    public async Task The_test_message_goes_to_the_persons_own_devices_only()
    {
        var daniel = await api.LoginAsync(Accounts.Daniel);
        var priya = await api.LoginAsync(Accounts.Priya);
        var (his, hers) = (Endpoint(), Endpoint());
        await daniel.Post("devices", Device(his));
        await priya.Post("devices", Device(hers));

        var sent = await daniel.Post<PushTestResult>("notifications/push/test", null);
        Assert.Equal(1, sent.Devices);
        Assert.Single(api.Push.To(his), m => m.Title == "Notifications are on");
        Assert.Empty(api.Push.To(hers));

        // A device that has gone is reported as not receiving, and forgotten.
        api.Push.Gone[his] = true;
        Assert.Equal(0, (await daniel.Post<PushTestResult>("notifications/push/test", null)).Devices);
        Assert.Null(await OwnerOf(his));
        await priya.Post("devices/remove", new UnregisterDeviceRequest(hers));
    }
}
