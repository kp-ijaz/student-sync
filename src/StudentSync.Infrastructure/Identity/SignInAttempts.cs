using System.Collections.Concurrent;
using StudentSync.Application.Common;

namespace StudentSync.Infrastructure.Identity;

/// <summary>
/// Wrong passwords, counted so that guessing is stopped without letting a stranger lock somebody else out.
/// <list type="bullet">
/// <item>Per email <b>and</b> visitor address: after <see cref="PerVisitor"/> wrong passwords, that address waits
/// <see cref="Wait"/> for that email. The owner of the account, on another device or network, still signs in.</item>
/// <item>Per email, all addresses together: after <see cref="PerAccount"/> wrong passwords inside the window the account
/// waits for everybody. One address can never get there (it is stopped at <see cref="PerVisitor"/>), so this only
/// answers guessing from many addresses at once.</item>
/// </list>
/// An email nobody has is counted the same way, so the answers do not show which emails exist. Counts live in memory:
/// they are short-lived by design and a restart only forgives them early.
/// </summary>
public sealed class SignInAttempts(IClock clock)
{
    public const int PerVisitor = 5;
    public const int PerAccount = 50;
    public static readonly TimeSpan Wait = TimeSpan.FromMinutes(15);
    private const int SweepAbove = 20_000;

    private sealed class Count { public int Failures; public DateTime WindowEndsUtc; public DateTime? BlockedUntilUtc; }

    private readonly ConcurrentDictionary<string, Count> counts = new();

    private static string Visitor(string email, string? address) => $"v|{email}|{address ?? "unknown"}";
    private static string Account(string email) => $"a|{email}";

    /// <summary>True while this visitor, or everybody, has to wait before trying this email again.</summary>
    public bool MustWait(string normalizedEmail, string? address) =>
        Blocked(Visitor(normalizedEmail, address)) || Blocked(Account(normalizedEmail));

    /// <summary>Counts one wrong password for this email from this address.</summary>
    public void Failed(string normalizedEmail, string? address)
    {
        Add(Visitor(normalizedEmail, address), PerVisitor);
        Add(Account(normalizedEmail), PerAccount);
        if (counts.Count > SweepAbove) Sweep();
    }

    /// <summary>A right password: this visitor starts from nothing again for this email.</summary>
    public void Succeeded(string normalizedEmail, string? address) => counts.TryRemove(Visitor(normalizedEmail, address), out _);

    /// <summary>An admin issued a new password: nobody waits for this email any more.</summary>
    public void Forgive(string normalizedEmail)
    {
        var visitors = $"v|{normalizedEmail}|";
        foreach (var key in counts.Keys.Where(k => k.StartsWith(visitors, StringComparison.Ordinal))) counts.TryRemove(key, out _);
        counts.TryRemove(Account(normalizedEmail), out _);
    }

    private bool Blocked(string key)
    {
        if (!counts.TryGetValue(key, out var c)) return false;
        lock (c) return c.BlockedUntilUtc is { } until && until > clock.UtcNow;
    }

    private void Add(string key, int limit)
    {
        var now = clock.UtcNow;
        var c = counts.GetOrAdd(key, _ => new Count { WindowEndsUtc = now + Wait });
        lock (c)
        {
            if (c.WindowEndsUtc <= now) { c.Failures = 0; c.WindowEndsUtc = now + Wait; c.BlockedUntilUtc = null; }
            if (++c.Failures >= limit) { c.BlockedUntilUtc = now + Wait; c.WindowEndsUtc = now + Wait; c.Failures = 0; }
        }
    }

    private void Sweep()
    {
        var now = clock.UtcNow;
        foreach (var (key, c) in counts)
        {
            bool over;
            lock (c) over = c.WindowEndsUtc <= now && (c.BlockedUntilUtc is null || c.BlockedUntilUtc <= now);
            if (over) counts.TryRemove(key, out _);
        }
    }
}
