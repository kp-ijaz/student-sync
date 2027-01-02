using StudentSync.Contracts;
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
    /// <summary>Above this many counts, finished ones are cleared (at most once a minute). Keys are short: see MaxKeyLength.</summary>
    private const int SweepAbove = 2_000;
    private DateTime nextSweepUtc;
    /// <summary>Longest email the counter will hold; sign-in refuses longer ones before they get here.</summary>
    public const int MaxEmailLength = 256;

    // Tries holds the wrong passwords of the window and the tries still being checked; a right one is taken out again.
    private sealed class Count { public int Tries; public DateTime WindowEndsUtc; }

    private readonly ConcurrentDictionary<string, Count> counts = new();

    private static string Visitor(string email, string? address) => $"v|{email}|{VisitorKey.Of(address)}";
    private static string Account(string email) => $"a|{email}";

    /// <summary>What <see cref="Begin"/> decided about one try.</summary>
    public enum Try { Allowed, VisitorWaits, AccountWaits }

    /// <summary>True while this visitor, or everybody, has to wait before trying this email again.</summary>
    public bool MustWait(string normalizedEmail, string? address) =>
        Blocked(Visitor(normalizedEmail, address), PerVisitor) || Blocked(Account(normalizedEmail), PerAccount);

    /// <summary>
    /// Counts one try <b>before</b> the password is checked, in one step with the question "may this try go ahead?",
    /// so tries sent all at once cannot slip past the limit together. A right password gives the try back
    /// (<see cref="Succeeded"/>). <see cref="Try.AccountWaits"/> means only the all-addresses limit is reached: the
    /// caller may still let through somebody known to be the owner.
    /// </summary>
    public Try Begin(string normalizedEmail, string? address)
    {
        if (counts.Count > SweepAbove && clock.UtcNow >= nextSweepUtc) Sweep();
        if (!Take(Visitor(normalizedEmail, address), PerVisitor)) return Try.VisitorWaits;
        return Take(Account(normalizedEmail), PerAccount) ? Try.Allowed : Try.AccountWaits;
    }

    /// <summary>A right password: this visitor starts from nothing again for this email, and the try is not held against the account.</summary>
    public void Succeeded(string normalizedEmail, string? address, Try taken = Try.Allowed)
    {
        counts.TryRemove(Visitor(normalizedEmail, address), out _);
        // Only a try that was counted against the account is given back to it.
        if (taken == Try.Allowed && counts.TryGetValue(Account(normalizedEmail), out var c)) lock (c) if (c.Tries > 0) c.Tries--;
    }

    /// <summary>
    /// The try ended without a verdict on the password (the database was slow, the visitor went away, the institution
    /// code was missing): it is given back, so nobody waits for a fault that was not a wrong password.
    /// </summary>
    public void NotJudged(string normalizedEmail, string? address, Try taken)
    {
        if (taken == Try.VisitorWaits) return;
        if (counts.TryGetValue(Visitor(normalizedEmail, address), out var v)) lock (v) if (v.Tries > 0) v.Tries--;
        if (taken == Try.Allowed && counts.TryGetValue(Account(normalizedEmail), out var c)) lock (c) if (c.Tries > 0) c.Tries--;
    }

    /// <summary>An admin issued a new password: nobody waits for this email any more.</summary>
    public void Forgive(string normalizedEmail)
    {
        var visitors = $"v|{normalizedEmail}|";
        foreach (var key in counts.Keys.Where(k => k.StartsWith(visitors, StringComparison.Ordinal))) counts.TryRemove(key, out _);
        counts.TryRemove(Account(normalizedEmail), out _);
    }

    private bool Blocked(string key, int limit)
    {
        if (!counts.TryGetValue(key, out var c)) return false;
        lock (c) return c.Tries >= limit && c.WindowEndsUtc > clock.UtcNow;
    }

    /// <summary>
    /// False when this key is waiting; otherwise counts one try. The try that reaches the limit still goes ahead, and
    /// the wait starts with it: the next one is refused unless a right password has given a try back meanwhile.
    /// </summary>
    private bool Take(string key, int limit)
    {
        var now = clock.UtcNow;
        var c = counts.GetOrAdd(key, _ => new Count { WindowEndsUtc = now + Wait });
        lock (c)
        {
            if (c.WindowEndsUtc <= now) { c.Tries = 0; c.WindowEndsUtc = now + Wait; }
            if (c.Tries >= limit) return false;
            if (++c.Tries >= limit) c.WindowEndsUtc = now + Wait;
            return true;
        }
    }

    private void Sweep()
    {
        var now = clock.UtcNow;
        nextSweepUtc = now.AddMinutes(1);
        foreach (var (key, c) in counts)
        {
            bool over;
            lock (c) over = c.WindowEndsUtc <= now;
            if (over) counts.TryRemove(key, out _);
        }
    }
}
