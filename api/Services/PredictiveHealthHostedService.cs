using SmartFactoryCMMS.Api.Services;

namespace SmartFactoryCMMS.Api.Services;

/// Periodically persists smoothed Hybrid HealthScore snapshots into MachinePredictions
/// so EWMA hysteresis has a steady 10-minute cadence and health trend deltas reflect genuine degradation.
public sealed class PredictiveHealthHostedService(
    IServiceScopeFactory scopes,
    ILogger<PredictiveHealthHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan SnapshotInterval = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using var timer = new PeriodicTimer(SnapshotInterval);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<PredictiveHealthService>();
                var overview = await service.EvaluateAsync(
                    effectiveHallId: null,
                    persistSnapshot: true,
                    machineIdFilter: null,
                    stoppingToken);

                logger.LogInformation(
                    "Saved predictive health snapshots for {Count} machines (fleet avg {Avg}/100, critical={Crit}, atRisk={AtRisk})",
                    overview.Machines.Count,
                    overview.Summary.FleetHealthScore,
                    overview.Summary.CriticalRiskCount,
                    overview.Summary.AtRiskCount);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Periodic predictive health snapshot failed; will retry on next cycle.");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
