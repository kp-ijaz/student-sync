using StudentSync.Domain.Identity;

namespace StudentSync.Contracts;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => PageSize == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}

public record PageQuery
{
    public int? Page { get; init; }
    public int? PageSize { get; init; }
    public string? Search { get; init; }

    public int SafePage => Math.Max(1, Page ?? 1);
    public int SafePageSize => Math.Clamp(PageSize ?? 25, 1, 100);
}

public sealed record IdResponse(Guid Id);
public sealed record LookupItem(Guid Id, string Name, string? Detail = null);

// ---------- Authentication ----------

public sealed record LoginRequest(string Email, string Password, string? InstitutionCode, string? ClientName);
public sealed record RefreshRequest(string RefreshToken);
/// <summary>DeviceToken: this device's push subscription, so a signed-out device stops receiving the person's notifications.</summary>
public sealed record LogoutRequest(string RefreshToken, string? DeviceToken = null);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record AuthResponse(
    string AccessToken,
    DateTime AccessTokenExpiresAtUtc,
    string RefreshToken,
    DateTime RefreshTokenExpiresAtUtc,
    CurrentUserDto User);

public sealed record CurrentUserDto(
    Guid Id,
    string FullName,
    string Email,
    UserRole Role,
    Guid? TenantId,
    string? TenantName,
    string TimeZoneId,
    string PreferredLanguage,
    bool MustChangePassword,
    IReadOnlyCollection<string> Permissions,
    IReadOnlyCollection<string> EnabledFeatures,
    string? PhotoUrl = null);

public sealed record UpdateProfileRequest(string FullName, string TimeZoneId, string PreferredLanguage);
/// <summary>The time zone of the device the person is using now (IANA id from the browser).</summary>
public sealed record DeviceTimeZoneRequest(string TimeZoneId);

/// <summary>A time zone in the words people use for it ("India time"), for screens and for the text of notifications.</summary>
public static class ZoneNames
{
    public static string Of(string tz) => tz switch
    {
        "Asia/Dubai" => "UAE time",
        "Asia/Kolkata" or "Asia/Calcutta" => "India time",
        "Asia/Riyadh" => "Saudi time",
        "Asia/Qatar" => "Qatar time",
        "Asia/Muscat" => "Oman time",
        "Asia/Kuwait" => "Kuwait time",
        "Asia/Bahrain" => "Bahrain time",
        "Europe/London" => "UK time",
        "UTC" or "Etc/UTC" => "UTC",
        _ => $"{tz[(tz.LastIndexOf('/') + 1)..].Replace('_', ' ')} time",
    };
}
