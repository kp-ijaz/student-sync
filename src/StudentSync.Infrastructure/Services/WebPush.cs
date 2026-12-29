using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StudentSync.Application.Common;

namespace StudentSync.Infrastructure.Services;

/// <summary>
/// Web Push settings. The key pair identifies this server to the browsers' push services (VAPID): every subscription is
/// tied to the public key, so changing the pair silently ends all existing subscriptions. Keep it for good.
/// </summary>
public sealed class WebPushOptions
{
    /// <summary>Uncompressed P-256 point, base64url (87 characters). Make a pair with the API's "push-keys" command.</summary>
    public string? PublicKey { get; set; }
    /// <summary>The matching private scalar, base64url (43 characters). A secret: environment or secret store only.</summary>
    public string? PrivateKey { get; set; }
    /// <summary>Who the push services can contact about this sender: "mailto:someone@your-domain" or an https address.</summary>
    public string? Subject { get; set; }
}

/// <summary>
/// Message encryption for Web Push (RFC 8291, "aes128gcm" content coding of RFC 8188) and the VAPID sign-in header
/// (RFC 8292). Only the receiving browser can read a message; the push service in between sees ciphertext.
/// </summary>
public static class WebPushCrypto
{
    private const int RecordSize = 4096;
    /// <summary>Push services accept at most 4096 bytes; the header (86) and the tag and padding byte (17) come off that.</summary>
    public const int MaxPlaintext = RecordSize - 86 - 17;

    public static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static bool TryFromBase64Url(string? text, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        try { bytes = Convert.FromBase64String(s); return true; }
        catch (FormatException) { return false; }
    }

    /// <summary>A new key pair: (public point, private scalar), both base64url.</summary>
    public static (string PublicKey, string PrivateKey) GenerateKeys()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = key.ExportParameters(true);
        return (Base64Url(Point(p.Q)), Base64Url(p.D!));
    }

    /// <summary>A browser's public key is a 65-byte uncompressed point on P-256 (0x04, X, Y).</summary>
    public static bool IsPublicPoint(byte[] point)
    {
        if (point.Length != 65 || point[0] != 4) return false;
        try { using var _ = ECDiffieHellman.Create(Parameters(point, null)); return true; }
        catch (CryptographicException) { return false; }
    }

    public static ECParameters Parameters(byte[] publicPoint, byte[]? privateScalar) => new()
    {
        Curve = ECCurve.NamedCurves.nistP256,
        Q = new ECPoint { X = publicPoint[1..33], Y = publicPoint[33..65] },
        D = privateScalar,
    };

    private static byte[] Point(ECPoint q) => [4, .. q.X!, .. q.Y!];

    /// <summary>
    /// Encrypts one message for one subscription. A fresh sender key and salt are used every time; they are parameters
    /// only so the published test vector of RFC 8291 can be checked.
    /// </summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> plaintext, byte[] receiverPublic, byte[] authSecret, ECDiffieHellman? senderKey = null, byte[]? salt = null)
    {
        if (plaintext.Length > MaxPlaintext) throw new ArgumentException($"A push message can be at most {MaxPlaintext} bytes.", nameof(plaintext));
        using var own = senderKey is null ? ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256) : null;
        var sender = senderKey ?? own!;
        var senderPublic = Point(sender.ExportParameters(false).Q);
        using var receiver = ECDiffieHellman.Create(Parameters(receiverPublic, null));
        var shared = sender.DeriveRawSecretAgreement(receiver.PublicKey);

        // RFC 8291 §3.3–3.4: mix the shared secret with the subscription's auth secret, then derive key and nonce.
        byte[] keyInfo = [.. "WebPush: info\0"u8, .. receiverPublic, .. senderPublic];
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, authSecret, keyInfo);
        salt ??= RandomNumberGenerator.GetBytes(16);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, "Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, "Content-Encoding: nonce\0"u8.ToArray());

        // One record: the text, then 0x02 ("last record"), encrypted; the 16-byte tag follows the ciphertext.
        var record = new byte[plaintext.Length + 1];
        plaintext.CopyTo(record);
        record[^1] = 2;
        var cipher = new byte[record.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(cek, 16)) aes.Encrypt(nonce, record, cipher, tag);

        // Header: salt (16) | record size (4) | key length (1) | sender public key (65).
        var body = new byte[86 + cipher.Length + 16];
        salt.CopyTo(body, 0);
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(16), RecordSize);
        body[20] = 65;
        senderPublic.CopyTo(body, 21);
        cipher.CopyTo(body, 86);
        tag.CopyTo(body, 86 + cipher.Length);
        return body;
    }

    /// <summary>The Authorization header value: a short-lived token signed with the server's key, for one push service.</summary>
    public static string VapidAuthorization(string audience, string subject, string publicKey, ECDsa privateKey, DateTime utcNow)
    {
        var header = Base64Url("""{"typ":"JWT","alg":"ES256"}"""u8);
        var claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["aud"] = audience,
            ["exp"] = new DateTimeOffset(utcNow.AddHours(12)).ToUnixTimeSeconds(), // push services refuse more than 24 hours
            ["sub"] = subject,
        }));
        var signature = privateKey.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"vapid t={header}.{claims}.{Base64Url(signature)}, k={publicKey}";
    }
}

/// <summary>
/// Sends notifications straight to the browsers' own push services (Chrome/Android, Safari/iOS, Firefox, Edge) with the
/// open Web Push standard: no third-party account is needed, only this server's key pair.
/// </summary>
public sealed class WebPushSender : IPushSender, IDisposable
{
    public const string HttpClientName = "web-push";
    /// <summary>The push services browsers use. An address anywhere else is refused, so a made-up "subscription" can never make this server call another host.</summary>
    private static readonly string[] PushHosts = ["fcm.googleapis.com", ".push.apple.com", ".push.services.mozilla.com", ".notify.windows.com"];

    private readonly IHttpClientFactory _http;
    private readonly IClock _clock;
    private readonly ILogger<WebPushSender> _logger;
    private readonly ECDsa? _key;
    private readonly string? _subject;

    public WebPushSender(IOptions<WebPushOptions> options, IHttpClientFactory http, IClock clock, ILogger<WebPushSender> logger)
    {
        (_http, _clock, _logger) = (http, clock, logger);
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.PublicKey) && string.IsNullOrWhiteSpace(o.PrivateKey)) return;
        if (!WebPushCrypto.TryFromBase64Url(o.PublicKey, out var point) || !WebPushCrypto.TryFromBase64Url(o.PrivateKey, out var scalar)
            || point.Length != 65 || point[0] != 4 || scalar.Length != 32 || !IsSubject(o.Subject))
        {
            logger.LogError("Push notifications are off: Push:Vapid needs PublicKey, PrivateKey (make a pair with the API's push-keys command) and Subject (mailto: or https address).");
            return;
        }
        if (!IsPair(point, scalar))
        {
            logger.LogError("Push notifications are off: Push:Vapid PublicKey and PrivateKey are not a matching pair.");
            return;
        }
        _key = ECDsa.Create(WebPushCrypto.Parameters(point, scalar));
        PublicKey = WebPushCrypto.Base64Url(point);
        _subject = o.Subject!.Trim();
    }

    public bool IsConfigured => _key is not null;
    public string? PublicKey { get; }

    /// <summary>A signature made with the private key must verify with the public one; platforms do not all check this on import.</summary>
    private static bool IsPair(byte[] point, byte[] scalar)
    {
        try
        {
            using var signer = ECDsa.Create(WebPushCrypto.Parameters(point, scalar));
            using var verifier = ECDsa.Create(WebPushCrypto.Parameters(point, null));
            return verifier.VerifyData(point, signer.SignData(point, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256);
        }
        catch (CryptographicException) { return false; }
    }

    private static bool IsSubject(string? s) => s is not null && (s.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && s.Contains('@') || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    public bool IsAllowedEndpoint(string endpoint) => IsPushService(endpoint);

    public static bool IsPushService(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo)
        && PushHosts.Any(h => h[0] == '.' ? uri.Host.EndsWith(h, StringComparison.OrdinalIgnoreCase) : uri.Host.Equals(h, StringComparison.OrdinalIgnoreCase));

    public async Task<PushResult> SendAsync(PushTarget target, PushMessage message, CancellationToken ct)
    {
        if (_key is null) return new PushResult(false, false, "Push notifications are not configured.");
        if (!IsAllowedEndpoint(target.Endpoint)) return new PushResult(false, true, "Not a browser push service address.");
        if (!WebPushCrypto.TryFromBase64Url(target.P256dh, out var receiver) || !WebPushCrypto.IsPublicPoint(receiver)
            || !WebPushCrypto.TryFromBase64Url(target.Auth, out var auth) || auth.Length != 16)
            return new PushResult(false, true, "The subscription's keys are not valid.");

        var endpoint = new Uri(target.Endpoint);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(WebPushCrypto.Encrypt(Payload(message), receiver, auth)) };
        request.Content.Headers.ContentType = new("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.TryAddWithoutValidation("Authorization", WebPushCrypto.VapidAuthorization(endpoint.GetLeftPart(UriPartial.Authority), _subject!, PublicKey!, _key, _clock.UtcNow));
        // Kept by the push service for a day when the device is off or offline, then dropped: an old reminder is noise.
        request.Headers.TryAddWithoutValidation("TTL", "86400");
        request.Headers.TryAddWithoutValidation("Urgency", "high");
        try
        {
            using var client = _http.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return new PushResult(true, false, null);
            // 404/410: the person removed the app, cleared the browser or took the permission back.
            var gone = response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone;
            // Only the host and the answer are logged: the rest of the address is private to the device.
            if (gone) _logger.LogInformation("Push service {Host} answered {Status}: the device is no longer subscribed", endpoint.Host, (int)response.StatusCode);
            else _logger.LogWarning("Push service {Host} answered {Status}", endpoint.Host, (int)response.StatusCode);
            return new PushResult(false, gone, $"Push service answered {(int)response.StatusCode}.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning("Push service {Host} could not be reached: {Reason}", endpoint.Host, ex.HttpRequestError);
            return new PushResult(false, false, $"Push service unreachable: {ex.HttpRequestError}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("Push service {Host} timed out", endpoint.Host);
            return new PushResult(false, false, "Push service timed out.");
        }
    }

    /// <summary>What the service worker receives. Text is cut so the message always fits, whatever the script.</summary>
    public static byte[] Payload(PushMessage m)
    {
        var (title, body) = (Cut(m.Title, 120), Cut(m.Body, 400));
        byte[] json;
        // Scripts such as Malayalam and Arabic take several bytes a letter; shorten the body until it fits.
        while ((json = JsonSerializer.SerializeToUtf8Bytes(new { title, body, link = m.Link, tag = m.Tag, unread = m.Unread })).Length > WebPushCrypto.MaxPlaintext && body.Length > 0)
            body = Cut(body, body.Length / 2);
        return json;
    }

    private static string Cut(string s, int max)
    {
        if (s.Length <= max) return s;
        var end = max - 1;
        if (end > 0 && char.IsHighSurrogate(s[end - 1])) end--; // never split a pair (emoji)
        return s[..end] + "…";
    }

    public void Dispose() => _key?.Dispose();
}
