using Microsoft.Extensions.Caching.Memory;
using StudentSync.Contracts;

namespace StudentSync.Web.Services;

/// <summary>
/// The public key browsers subscribe to notifications with. It is the same for everyone and changes only when the
/// server's key pair does, so it is read from the API now and then, not on every page.
/// </summary>
public sealed class PushKeyReader(IMemoryCache cache)
{
    private const string Key = "push-public-key";

    /// <summary>Null when the server has no push key pair, or the API could not be asked just now.</summary>
    public async ValueTask<string?> GetAsync(ApiClient api)
    {
        if (cache.TryGetValue(Key, out string? known)) return known;
        string? key = null;
        try { key = (await api.GetAsync<PushSetupDto>("notifications/push")).PublicKey; }
        catch (ApiException) { /* asked again in a minute */ }
        cache.Set(Key, key, key is null ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(10));
        return key;
    }
}
