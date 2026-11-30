using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmartFactoryCMMS.Api.Configuration;
using SmartFactoryCMMS.Api.Data;

namespace SmartFactoryCMMS.Api.Services;

/// Periodically purges expired raw telemetry samples, stale/revoked RefreshTokens (GDPR IP/UA retention),
/// and aged MachinePredictions snapshots to keep SQL storage bounded on VPS deployments.
public sealed class TelemetryRetentionService(
    IServiceScopeFactory scopes,
    IOptions<SimulationOptions> options,
    ILogger<TelemetryRetentionService> logger) : BackgroundService
{
    private const int RefreshTokenRetentionDays = 30;
    private const int PredictionSnapshotRetentionDays = 90;

    // Keep each SQL DELETE well below SQL Server's 5,000-lock table escalation threshold
    // (TelemetryRead has 3 B-tree indexes: 500 rows x 3 indexes <= 1,500 locks -> zero table locks).
    private const int MaxLockSafeDeleteChunk = 500;
    private const int InterChunkDelayMs = 150;
    private const int MaxDeadlockRetries = 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let host startup, seeding, and initial worker reconciliation settle before the first sweep
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                if (db.Database.IsRelational())
                {
                    db.Database.SetCommandTimeout(60);
                }

                var chunkSize = Math.Clamp(options.Value.TelemetryCleanupBatchSize, 100, MaxLockSafeDeleteChunk);

                // 1. Raw telemetry retention (two-phase: index-only ID fetch -> PK delete to prevent index/PK lock-order deadlocks)
                var days = await db.SystemSettings.AsNoTracking()
                    .OrderBy(s => s.Id)
                    .Select(s => (int?)s.RawTelemetryRetentionDays)
                    .FirstOrDefaultAsync(stoppingToken);

                if (days is > 0 and <= 36500)
                {
                    var cutoff = DateTime.UtcNow.AddDays(-days.Value);
                    var totalRemovedTelemetry = 0;
                    var batches = 0;

                    while (!stoppingToken.IsCancellationRequested)
                    {
                        var idsToDelete = await db.TelemetryRead.AsNoTracking()
                            .Where(t => t.Timestamp < cutoff)
                            .OrderBy(t => t.Timestamp)
                            .ThenBy(t => t.Id)
                            .Select(t => t.Id)
                            .Take(chunkSize)
                            .ToListAsync(stoppingToken);

                        if (idsToDelete.Count == 0)
                        {
                            break;
                        }

                        var removed = await ExecuteWithDeadlockRetryAsync(
                            () => db.TelemetryRead
                                .Where(t => idsToDelete.Contains(t.Id))
                                .ExecuteDeleteAsync(stoppingToken),
                            stoppingToken);

                        totalRemovedTelemetry += removed;
                        batches++;

                        if (idsToDelete.Count < chunkSize || removed == 0)
                        {
                            break;
                        }

                        // Yield briefly between small chunks so live TelemetryPersister inserts never contend on locks
                        await Task.Delay(InterChunkDelayMs, stoppingToken);
                    }

                    if (totalRemovedTelemetry > 0)
                    {
                        logger.LogInformation(
                            "Removed {Count} expired telemetry samples across {Batches} lock-safe batches",
                            totalRemovedTelemetry,
                            batches);
                    }
                }
                else
                {
                    logger.LogWarning("Telemetry cleanup skipped: configure positive RawTelemetryRetentionDays in SQL");
                }

                // 2. Purge expired or revoked RefreshTokens older than 30 days
                var tokenCutoff = DateTime.UtcNow.AddDays(-RefreshTokenRetentionDays);
                var totalRemovedTokens = 0;
                while (!stoppingToken.IsCancellationRequested)
                {
                    var tokenIds = await db.RefreshTokens.AsNoTracking()
                        .Where(rt =>
                            (rt.RevokedAt != null && rt.RevokedAt < tokenCutoff) ||
                            rt.ExpiresAt < tokenCutoff)
                        .OrderBy(rt => rt.ExpiresAt)
                        .Select(rt => rt.Id)
                        .Take(chunkSize)
                        .ToListAsync(stoppingToken);

                    if (tokenIds.Count == 0) break;

                    var removedTokens = await ExecuteWithDeadlockRetryAsync(
                        () => db.RefreshTokens
                            .Where(rt => tokenIds.Contains(rt.Id))
                            .ExecuteDeleteAsync(stoppingToken),
                        stoppingToken);
                    totalRemovedTokens += removedTokens;

                    if (tokenIds.Count < chunkSize || removedTokens == 0) break;
                    await Task.Delay(InterChunkDelayMs, stoppingToken);
                }

                if (totalRemovedTokens > 0)
                {
                    logger.LogInformation("Purged {Count} expired/revoked refresh tokens", totalRemovedTokens);
                }

                // 3. Purge historical MachinePredictions older than 90 days
                var predictionCutoff = DateTime.UtcNow.AddDays(-PredictionSnapshotRetentionDays);
                var totalRemovedPredictions = 0;
                while (!stoppingToken.IsCancellationRequested)
                {
                    var predictionIds = await db.MachinePredictions.AsNoTracking()
                        .Where(p => p.CalculatedAt < predictionCutoff)
                        .OrderBy(p => p.CalculatedAt)
                        .Select(p => p.Id)
                        .Take(chunkSize)
                        .ToListAsync(stoppingToken);

                    if (predictionIds.Count == 0) break;

                    var removedPredictions = await ExecuteWithDeadlockRetryAsync(
                        () => db.MachinePredictions
                            .Where(p => predictionIds.Contains(p.Id))
                            .ExecuteDeleteAsync(stoppingToken),
                        stoppingToken);
                    totalRemovedPredictions += removedPredictions;

                    if (predictionIds.Count < chunkSize || removedPredictions == 0) break;
                    await Task.Delay(InterChunkDelayMs, stoppingToken);
                }

                if (totalRemovedPredictions > 0)
                {
                    logger.LogInformation("Purged {Count} aged predictive health snapshots", totalRemovedPredictions);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Retention cleanup sweep failed");
            }

            try
            {
                await Task.Delay(TimeSpan.FromHours(options.Value.TelemetryCleanupIntervalHours), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<int> ExecuteWithDeadlockRetryAsync(Func<Task<int>> operation, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await operation();
            }
            catch (Exception ex) when (attempt <= MaxDeadlockRetries && IsDeadlockException(ex))
            {
                var delayMs = attempt * 250 + Random.Shared.Next(50, 200);
                logger.LogWarning(
                    "SQL deadlock (1205) during retention delete chunk (attempt {Attempt}/{Max}); retrying in {DelayMs}ms",
                    attempt,
                    MaxDeadlockRetries,
                    delayMs);
                await Task.Delay(delayMs, ct);
            }
        }
    }

    private static bool IsDeadlockException(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlEx && sqlEx.Number == 1205)
            {
                return true;
            }
        }
        return false;
    }
}
