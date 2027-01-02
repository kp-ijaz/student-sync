namespace StudentSync.Web.Services;

/// <summary>The email of a sign-in attempt that failed, handed back to the sign-in page in a short-lived cookie (never in the address).</summary>
public static class TriedEmail
{
    public const string Cookie = "ss_tried";

    public static string? Read(HttpContext? http)
    {
        if (http is null || !http.Request.Cookies.TryGetValue(Cookie, out var raw) || string.IsNullOrEmpty(raw)) return null;
        var email = Uri.UnescapeDataString(raw);
        return email.Length <= 256 ? email : null;
    }
}
