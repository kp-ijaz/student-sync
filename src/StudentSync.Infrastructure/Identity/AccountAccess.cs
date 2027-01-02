using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using StudentSync.Application.Common;
using StudentSync.Infrastructure.Persistence;

namespace StudentSync.Infrastructure.Identity;

/// <summary>
/// Whether a sign-in that was valid when it was issued may still be used. An access token lives for a quarter of an
/// hour; without this, somebody the admin switched off, deleted or gave a new password would keep working until it
/// ran out. Asked on every request:
/// <list type="bullet">
/// <item>the account must still exist and be switched on (read from the database, a "yes" is kept for
/// <see cref="Keep"/>; a "no" is never kept, so switching an account on again works at once);</item>
/// <item>tokens issued before the account's sessions were ended (<see cref="EndSessions"/>) are refused at once.
/// The moment is kept on the account too (<c>SessionsEndedAtUtc</c>), so it survives a restart; the list in memory
/// only makes it immediate.</item>
/// </list>
/// </summary>
public sealed class AccountAccess(IMemoryCache cache, IServiceScopeFactory scopes, IClock clock)
{
    private static readonly TimeSpan Keep = TimeSpan.FromSeconds(30);
    /// <summary>Longer than any access token lives, so an entry older than this refuses nothing that is still valid.</summary>
    private static readonly TimeSpan Remember = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<Guid, DateTime> endedBefore = new();

    /// <summary>Every sign-in of this account issued before now stops working (switched off, deleted, new password from the admin).</summary>
    /// <returns>The moment, for the caller to store on the account.</returns>
    public DateTime EndSessions(Guid userId)
    {
        var now = clock.UtcNow;
        // Tokens carry their time in whole seconds: a sign-in made in the same second as this call must still work.
        var ended = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        endedBefore[userId] = ended;
        cache.Remove($"account-on:{userId}");
        foreach (var (id, at) in endedBefore) if (now - at > Remember) endedBefore.TryRemove(id, out _);
        SessionsEnded?.Invoke(userId);
        return ended;
    }

    /// <summary>Raised when an account's sessions are ended, so open live connections of that person can be closed.</summary>
    public event Action<Guid>? SessionsEnded;

    /// <summary>True when a sign-in of this account issued at <paramref name="issuedAtUtc"/> may still be used.</summary>
    public async Task<bool> AllowsAsync(Guid userId, DateTime issuedAtUtc, CancellationToken ct)
    {
        if (endedBefore.TryGetValue(userId, out var ended) && issuedAtUtc < ended) return false;
        var key = $"account-on:{userId}";
        if (cache.TryGetValue(key, out DateTime? keptEnded)) return !(keptEnded is { } k && issuedAtUtc < k);
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var account = await db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).Select(u => new { u.IsActive, u.SessionsEndedAtUtc }).FirstOrDefaultAsync(ct);
        if (account is not { IsActive: true }) return false;
        cache.Set(key, account.SessionsEndedAtUtc, Keep);
        return !(account.SessionsEndedAtUtc is { } e && issuedAtUtc < e);
    }
}
