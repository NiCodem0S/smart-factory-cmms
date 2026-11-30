using Microsoft.Extensions.Caching.Memory;
using SmartFactoryCMMS.Api.Services;

namespace SmartFactoryCMMS.Api.Security;

public interface ISecurityStampService
{
    Task RevokeUserTokensAsync(Guid userId, CancellationToken ct = default);
    Task RevokeTokenIdAsync(string jti, TimeSpan ttl, CancellationToken ct = default);
    Task<bool> IsTokenRevokedAsync(Guid userId, DateTimeOffset? issuedAtUtc, string? jti, CancellationToken ct = default);
}

/// Tracks immediate JWT revocations in IMemoryCache + Redis (best-effort) so deactivated users,
/// role/hall changes, password resets, and logouts take effect immediately rather than waiting
/// for the 10-minute Access Token expiry.
public sealed class SecurityStampService(
    IMemoryCache cache,
    RedisConnectionProvider? redis = null,
    ILogger<SecurityStampService>? logger = null) : ISecurityStampService
{
    private static readonly TimeSpan MaxTokenWindow = TimeSpan.FromMinutes(20);

    public async Task RevokeUserTokensAsync(Guid userId, CancellationToken ct = default)
    {
        var cutoff = DateTimeOffset.UtcNow;
        var key = UserKey(userId);
        cache.Set(key, cutoff.ToUnixTimeSeconds(), MaxTokenWindow);

        if (redis is not null)
        {
            try
            {
                var conn = await redis.GetConnectionAsync(ct);
                if (conn.IsConnected)
                {
                    await conn.GetDatabase().StringSetAsync(key, cutoff.ToUnixTimeSeconds(), MaxTokenWindow);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogDebug(ex, "Could not mirror security stamp revocation to Redis for user {UserId}", userId);
            }
        }
    }

    public async Task RevokeTokenIdAsync(string jti, TimeSpan ttl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(jti)) return;
        var effectiveTtl = ttl <= TimeSpan.Zero ? TimeSpan.FromMinutes(1) : (ttl > MaxTokenWindow ? MaxTokenWindow : ttl);
        var key = JtiKey(jti);
        cache.Set(key, true, effectiveTtl);

        if (redis is not null)
        {
            try
            {
                var conn = await redis.GetConnectionAsync(ct);
                if (conn.IsConnected)
                {
                    await conn.GetDatabase().StringSetAsync(key, "1", effectiveTtl);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogDebug(ex, "Could not mirror JTI revocation to Redis");
            }
        }
    }

    public async Task<bool> IsTokenRevokedAsync(
        Guid userId,
        DateTimeOffset? issuedAtUtc,
        string? jti,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(jti))
        {
            var jtiKey = JtiKey(jti);
            if (cache.TryGetValue(jtiKey, out bool revokedJti) && revokedJti)
            {
                return true;
            }

            if (redis is not null)
            {
                try
                {
                    var conn = await redis.GetConnectionAsync(ct);
                    if (conn.IsConnected && await conn.GetDatabase().KeyExistsAsync(jtiKey))
                    {
                        cache.Set(jtiKey, true, TimeSpan.FromMinutes(2));
                        return true;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger?.LogDebug(ex, "Redis JTI revocation check skipped");
                }
            }
        }

        var userKey = UserKey(userId);
        long? revokedCutoff = null;

        if (cache.TryGetValue<long>(userKey, out var cachedCutoff))
        {
            revokedCutoff = cachedCutoff;
        }
        else if (redis is not null)
        {
            try
            {
                var conn = await redis.GetConnectionAsync(ct);
                if (conn.IsConnected)
                {
                    var val = await conn.GetDatabase().StringGetAsync(userKey);
                    if (val.HasValue && long.TryParse(val.ToString(), out var parsed))
                    {
                        revokedCutoff = parsed;
                        cache.Set(userKey, parsed, TimeSpan.FromMinutes(2));
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogDebug(ex, "Redis security stamp check skipped");
            }
        }

        if (!revokedCutoff.HasValue)
        {
            return false;
        }

        if (!issuedAtUtc.HasValue)
        {
            return true;
        }

        return issuedAtUtc.Value.ToUnixTimeSeconds() <= revokedCutoff.Value;
    }

    private static string UserKey(Guid userId) => $"sec:revoked:user:{userId:N}";
    private static string JtiKey(string jti) => $"sec:revoked:jti:{jti}";
}
