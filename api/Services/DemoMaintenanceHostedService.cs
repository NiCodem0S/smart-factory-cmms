using SmartFactoryCMMS.Api.Security;

namespace SmartFactoryCMMS.Api.Services;

/// Runs periodic Demo Auto-Heal and Soft Reset loops while DemoMode is enabled.
public sealed class DemoMaintenanceHostedService(
    IDemoModeService demoMode,
    DemoMaintenanceService maintenance,
    ILogger<DemoMaintenanceHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!demoMode.IsEnabled)
        {
            return;
        }

        var healInterval = TimeSpan.FromMinutes(Math.Clamp(demoMode.Options.AutoHealIntervalMinutes, 1, 60));
        var resetInterval = TimeSpan.FromHours(Math.Clamp(demoMode.Options.SoftResetIntervalHours, 1, 168));
        var nextSoftResetUtc = DateTime.UtcNow.Add(resetInterval);
        demoMode.SetNextSoftReset(nextSoftResetUtc);

        logger.LogInformation(
            "Demo maintenance active: Auto-Heal every {HealMinutes}m (grace {GraceMinutes}m), Soft Reset every {ResetHours}h.",
            healInterval.TotalMinutes, demoMode.Options.HaltedLineHealMinutes, resetInterval.TotalHours);

        // Give SimulationOrchestrator time to initialize workers, then boot idle baseline lines
        // (so L2 with MC-12 in Chaos runs and produces a live fault instead of staying idle-halted).
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(12), stoppingToken);
            await maintenance.BootStartupLinesAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo startup baseline line boot failed; continuing maintenance loop.");
        }

        using var timer = new PeriodicTimer(healInterval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                if (DateTime.UtcNow >= nextSoftResetUtc)
                {
                    await maintenance.RunSoftResetAsync(stoppingToken);
                    nextSoftResetUtc = DateTime.UtcNow.Add(resetInterval);
                }
                else
                {
                    await maintenance.RunAutoHealAsync(force: false, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Demo maintenance cycle failed; will retry on next tick.");
            }
        }
    }
}
