namespace StudentSync.Web.Services;

/// <summary>The nonce of this response's Content-Security-Policy (set in Program.cs), for the page's one inline script block.</summary>
public static class CspNonce
{
    public const string Key = "csp-nonce";

    public static string? Of(HttpContext http) => http.Items[Key] as string;
}
