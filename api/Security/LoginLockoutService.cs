using Microsoft.Extensions.Caching.Memory;

namespace SmartFactoryCMMS.Api.Security;

public sealed class LoginLockoutService(IMemoryCache cache)
{
    private sealed class AttemptRecord
    {
        public readonly object Sync = new();
        public int ConsecutiveFailures;
        public DateTimeOffset? LockedUntilUtc;
    }

    private const int Tier1Failures = 5;
    private const int Tier2Failures = 8;
    private const int Tier3Failures = 10;

    private static readonly TimeSpan Tier1Cooldown = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Tier2Cooldown = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Tier3Cooldown = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RecordTtl = TimeSpan.FromMinutes(30);

    public (bool IsLockedOut, int RetryAfterSeconds) CheckLockout(string normalizedEmail, string? ipAddress)
    {
        var now = DateTimeOffset.UtcNow;
        var emailLock = CheckKey(AccountKey(normalizedEmail), now);
        var pairLock = string.IsNullOrWhiteSpace(ipAddress)
            ? (IsLockedOut: false, RetryAfterSeconds: 0)
            : CheckKey(PairKey(normalizedEmail, ipAddress), now);

        var maxRetry = Math.Max(emailLock.RetryAfterSeconds, pairLock.RetryAfterSeconds);
        return (emailLock.IsLockedOut || pairLock.IsLockedOut, maxRetry);
    }

    public (bool IsNowLockedOut, int RetryAfterSeconds, int FailureCount) RecordFailure(
        string normalizedEmail,
        string? ipAddress)
    {
        var now = DateTimeOffset.UtcNow;
        var acct = IncrementKey(AccountKey(normalizedEmail), now);
        if (!string.IsNullOrWhiteSpace(ipAddress))
        {
            var pair = IncrementKey(PairKey(normalizedEmail, ipAddress), now);
            return (
                acct.IsLockedOut || pair.IsLockedOut,
                Math.Max(acct.RetryAfterSeconds, pair.RetryAfterSeconds),
                Math.Max(acct.Failures, pair.Failures));
        }

        return (acct.IsLockedOut, acct.RetryAfterSeconds, acct.Failures);
    }

    public void RecordSuccess(string normalizedEmail, string? ipAddress)
    {
        cache.Remove(AccountKey(normalizedEmail));
        if (!string.IsNullOrWhiteSpace(ipAddress))
        {
            cache.Remove(PairKey(normalizedEmail, ipAddress));
        }
    }

    private (bool IsLockedOut, int RetryAfterSeconds) CheckKey(string key, DateTimeOffset now)
    {
        if (!cache.TryGetValue<AttemptRecord>(key, out var rec) || rec is null)
        {
            return (false, 0);
        }

        lock (rec.Sync)
        {
            if (rec.LockedUntilUtc.HasValue && rec.LockedUntilUtc.Value > now)
            {
                var remaining = Math.Max(1, (int)Math.Ceiling((rec.LockedUntilUtc.Value - now).TotalSeconds));
                return (true, remaining);
            }

            return (false, 0);
        }
    }

    private (bool IsLockedOut, int RetryAfterSeconds, int Failures) IncrementKey(string key, DateTimeOffset now)
    {
        var rec = cache.GetOrCreate(key, entry =>
        {
            entry.SlidingExpiration = RecordTtl;
            return new AttemptRecord();
        })!;

        lock (rec.Sync)
        {
            rec.ConsecutiveFailures++;

            TimeSpan? cooldown = rec.ConsecutiveFailures switch
            {
                >= Tier3Failures => Tier3Cooldown,
                >= Tier2Failures => Tier2Cooldown,
                >= Tier1Failures => Tier1Cooldown,
                _ => null
            };

            if (cooldown.HasValue)
            {
                rec.LockedUntilUtc = now.Add(cooldown.Value);
                return (true, (int)Math.Ceiling(cooldown.Value.TotalSeconds), rec.ConsecutiveFailures);
            }

            return (false, 0, rec.ConsecutiveFailures);
        }
    }

    private static string AccountKey(string email) => $"sec:lockout:acct:{email.Trim().ToLowerInvariant()}";
    private static string PairKey(string email, string ip) => $"sec:lockout:pair:{email.Trim().ToLowerInvariant()}|{ip.Trim()}";
}
