using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StudentSync.Application.Common;
using StudentSync.Infrastructure.Services;

namespace StudentSync.UnitTests;

/// <summary>
/// Notifications on devices (Web Push): the message encryption matches the standard's own worked example, the server's
/// sign-in token verifies with its public key, a message always fits, and only browser push services are ever called.
/// </summary>
public sealed class WebPushTests
{
    private static byte[] B(string s) { Assert.True(WebPushCrypto.TryFromBase64Url(s, out var b)); return b; }

    [Fact]
    public void Encryption_matches_the_worked_example_of_RFC_8291()
    {
        // RFC 8291, Appendix A.
        var receiverPublic = B("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4");
        var auth = B("BTBZMqHH6r4Tts7J_aSIgg");
        var senderPublic = B("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        using var sender = ECDiffieHellman.Create(WebPushCrypto.Parameters(senderPublic, B("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw")));
        var body = WebPushCrypto.Encrypt("When I grow up, I want to be a watermelon"u8, receiverPublic, auth, sender, B("DGv6ra1nlYgDCS1FRnbzlw"));
        Assert.Equal("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN",
            WebPushCrypto.Base64Url(body));
    }

    [Fact]
    public void Every_message_uses_a_new_key_and_salt()
    {
        var (publicKey, _) = WebPushCrypto.GenerateKeys();
        var auth = RandomNumberGenerator.GetBytes(16);
        var a = WebPushCrypto.Encrypt("same"u8, B(publicKey), auth);
        var b = WebPushCrypto.Encrypt("same"u8, B(publicKey), auth);
        Assert.NotEqual(a, b);
        Assert.Equal(86 + 4 + 1 + 16, a.Length);
    }

    [Fact]
    public void The_sign_in_token_names_the_push_service_and_verifies_with_the_public_key()
    {
        var (publicKey, privateKey) = WebPushCrypto.GenerateKeys();
        using var key = ECDsa.Create(WebPushCrypto.Parameters(B(publicKey), B(privateKey)));
        var now = new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
        var header = WebPushCrypto.VapidAuthorization("https://fcm.googleapis.com", "mailto:office@horizon.example.test", publicKey, key, now);

        Assert.StartsWith("vapid t=", header);
        Assert.EndsWith($", k={publicKey}", header);
        var parts = header["vapid t=".Length..header.IndexOf(',')].Split('.');
        Assert.Equal(3, parts.Length);
        using var verifier = ECDsa.Create(WebPushCrypto.Parameters(B(publicKey), null));
        Assert.True(verifier.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), B(parts[2]), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var claims = JsonDocument.Parse(B(parts[1])).RootElement;
        Assert.Equal("https://fcm.googleapis.com", claims.GetProperty("aud").GetString());
        Assert.Equal("mailto:office@horizon.example.test", claims.GetProperty("sub").GetString());
        // Push services refuse a token valid for more than a day.
        Assert.Equal(new DateTimeOffset(now.AddHours(12)).ToUnixTimeSeconds(), claims.GetProperty("exp").GetInt64());
    }

    [Fact]
    public void A_message_always_fits_whatever_the_script()
    {
        var long1 = new string('ക', 5000);           // Malayalam: three bytes a letter
        var payload = WebPushSender.Payload(new PushMessage(long1, long1, "/sessions/1", "tag", 3));
        Assert.True(payload.Length <= WebPushCrypto.MaxPlaintext);
        var json = JsonDocument.Parse(payload).RootElement;
        Assert.Equal("/sessions/1", json.GetProperty("link").GetString());
        Assert.Equal(3, json.GetProperty("unread").GetInt32());
        Assert.EndsWith("…", json.GetProperty("body").GetString());

        // A short message is sent whole; a cut never splits an emoji.
        var whole = JsonDocument.Parse(WebPushSender.Payload(new PushMessage("Class moved", "Maths is now at 5 pm.", null))).RootElement;
        Assert.Equal("Maths is now at 5 pm.", whole.GetProperty("body").GetString());
        var emoji = string.Concat(Enumerable.Repeat("🎉", 200));
        var title = JsonDocument.Parse(WebPushSender.Payload(new PushMessage(emoji, "", null))).RootElement.GetProperty("title").GetString()!;
        Assert.False(char.IsHighSurrogate(title[^2]));
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", true)]
    [InlineData("https://web.push.apple.com/QGk", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc", true)]
    [InlineData("https://wns2-db5p.notify.windows.com/w/?token=abc", true)]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc", false)]            // not https
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/abc", false)]     // another port
    [InlineData("https://fcm.googleapis.com.evil.example.test/x", false)]   // a look-alike host
    [InlineData("https://evilpush.apple.com.example.test/x", false)]
    [InlineData("https://user@fcm.googleapis.com/x", false)]
    [InlineData("https://localhost/x", false)]
    [InlineData("https://169.254.169.254/latest/meta-data", false)]         // the server must never be made to call inside its own network
    [InlineData("/relative", false)]
    public void Only_browser_push_services_are_called(string endpoint, bool allowed)
    {
        var (publicKey, privateKey) = WebPushCrypto.GenerateKeys();
        using var sender = Sender(publicKey, privateKey, "mailto:office@horizon.example.test");
        Assert.True(sender.IsConfigured);
        Assert.Equal(allowed, sender.IsAllowedEndpoint(endpoint));
    }

    [Fact]
    public async Task Without_a_complete_key_pair_nothing_is_sent()
    {
        var (publicKey, privateKey) = WebPushCrypto.GenerateKeys();
        using var none = Sender(null, null, null);
        using var noSubject = Sender(publicKey, privateKey, null);
        using var mismatched = Sender(publicKey, WebPushCrypto.GenerateKeys().PrivateKey, "mailto:office@horizon.example.test");
        foreach (var sender in new[] { none, noSubject, mismatched })
        {
            Assert.False(sender.IsConfigured);
            Assert.Null(sender.PublicKey);
            Assert.False((await sender.SendAsync(new PushTarget("https://fcm.googleapis.com/fcm/send/abc", publicKey, "AAAAAAAAAAAAAAAAAAAAAA"), new PushMessage("t", "b", null), CancellationToken.None)).Accepted);
        }
    }

    [Fact]
    public async Task A_subscription_with_bad_keys_or_a_foreign_address_is_dropped_without_a_call()
    {
        var (publicKey, privateKey) = WebPushCrypto.GenerateKeys();
        using var sender = Sender(publicKey, privateKey, "mailto:office@horizon.example.test"); // NoHttp throws if a call is made
        var message = new PushMessage("t", "b", null);
        var badKey = await sender.SendAsync(new PushTarget("https://fcm.googleapis.com/fcm/send/abc", "not-a-key", "AAAAAAAAAAAAAAAAAAAAAA"), message, CancellationToken.None);
        var offCurve = await sender.SendAsync(new PushTarget("https://fcm.googleapis.com/fcm/send/abc", WebPushCrypto.Base64Url([4, .. new byte[64]]), "AAAAAAAAAAAAAAAAAAAAAA"), message, CancellationToken.None);
        var foreign = await sender.SendAsync(new PushTarget("https://internal.example.test/x", publicKey, "AAAAAAAAAAAAAAAAAAAAAA"), message, CancellationToken.None);
        Assert.All(new[] { badKey, offCurve, foreign }, r => Assert.True(r is { Accepted: false, Gone: true }));
    }

    private static WebPushSender Sender(string? publicKey, string? privateKey, string? subject) =>
        new(Microsoft.Extensions.Options.Options.Create(new WebPushOptions { PublicKey = publicKey, PrivateKey = privateKey, Subject = subject }), new NoHttp(), new FixedClock(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WebPushSender>.Instance);

    private sealed class NoHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("No call may be made in this test.");
    }

    private sealed class FixedClock : IClock
    {
        public DateTime UtcNow => new(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
    }
}
