using Microsoft.EntityFrameworkCore;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Simulation;

namespace SmartFactoryCMMS.Api.Services;

public sealed partial class SimulationOrchestrator
{
    private static readonly HashSet<string> AlwaysOnUtilitySerials = new(StringComparer.OrdinalIgnoreCase)
    {
        "AC01-2022",
        "CH01-2022",
        "HPU02-2023"
    };

    /// Automatically recovers baseline demo lines that have been Halted beyond the grace period
    /// (or immediately when force == true) and ensures always-on utility assets stay running.
    public async Task<(int HealedLines, int HealedMachines)> HealDemoPlantAsync(
        TimeSpan haltedGracePeriod,
        bool force,
        CancellationToken ct = default)
    {
        if (_shuttingDown) return (0, 0);

        await _gate.WaitAsync(ct);
        try
        {
            if (!_initialized || _shuttingDown) return (0, 0);

            var now = DateTimeOffset.UtcNow;
            var nowUtc = now.UtcDateTime;
            var healedLines = 0;
            var healedMachines = 0;

            using var scope = scopes.CreateScope();
            var services = scope.ServiceProvider;
            var db = services.GetRequiredService<ApplicationDbContext>();

            // Keep factory-wide autonomous recovery enabled in DemoMode
            var settings = await db.SystemSettings.OrderBy(s => s.Id).FirstOrDefaultAsync(ct);
            if (settings is not null && settings.SimulationAutomationEnabled != true)
            {
                settings.SimulationAutomationEnabled = true;
                await db.SaveChangesAsync(ct);
                _automationEnabled = true;
                _automationWarning = null;
            }

            RedisAvailable = await stateStore.IsAvailableAsync(ct);

            var baselineLines = (await db.ProductionLines
                .Include(l => l.Machines)
                .ToListAsync(ct))
                .Where(l => DatabaseSeeder.BaselineLineNames.Contains(l.Name))
                .ToList();

            foreach (var line in baselineLines)
            {
                if (!force && !line.AutoRepairEnabled) continue;

                var lineMachines = line.Machines.Where(m => m.IsActive && m.TelemetrySource == TelemetrySource.Simulated).ToList();
                if (lineMachines.Count == 0) continue;

                var haltedDuration = line.LastStatusChangedAt.HasValue
                    ? nowUtc - DateTime.SpecifyKind(line.LastStatusChangedAt.Value, DateTimeKind.Utc)
                    : haltedGracePeriod;

                var isStalled = line.Status == ProductionLinePolicy.Halted && (force || haltedDuration >= haltedGracePeriod);
                var hasLongOfflineMachine = lineMachines.Any(m =>
                    m.Status is MachineStatus.Offline or MachineStatus.Maintenance &&
                    (force || !m.LastStatusChangedAt.HasValue || (nowUtc - DateTime.SpecifyKind(m.LastStatusChangedAt.Value, DateTimeKind.Utc)) >= haltedGracePeriod));

                if (!isStalled && !hasLongOfflineMachine) continue;

                // Allow RecoverLineLocked to clear manual Maintenance created by visitors
                var touchedMaintenance = false;
                foreach (var machine in lineMachines.Where(m => m.Status == MachineStatus.Maintenance && !m.AutomaticRepairAtUtc.HasValue))
                {
                    machine.AutomaticRepairAtUtc = now;
                    touchedMaintenance = true;
                }
                if (touchedMaintenance)
                {
                    await db.SaveChangesAsync(ct);
                }

                if (RedisAvailable)
                {
                    if (await RecoverLineLocked(line.Id, emergency: true, now, ct))
                    {
                        healedLines++;
                    }
                }
                else
                {
                    // Graceful DB-only recovery if Redis is momentarily unavailable
                    foreach (var machine in lineMachines.Where(m => m.Status != MachineStatus.Running))
                    {
                        await ResolveSimulationIncidents(db, machine.Id, ct);
                        machine.Status = MachineStatus.Running;
                        machine.AutomaticRepairAtUtc = null;
                        healedMachines++;
                    }
                    _forcedHalts.Remove(line.Id);
                    if (line.TransitionStatus(ProductionLinePolicy.Running, nowUtc))
                    {
                        healedLines++;
                    }
                    _lineStatuses[line.Id] = line.Status;
                    await db.SaveChangesAsync(ct);
                }
            }

            // Ensure core standalone utility compressors/chillers stay running
            var utilities = (await Machines(db)
                .Where(m => m.IsActive && m.ProductionLineId == null && m.TelemetrySource == TelemetrySource.Simulated &&
                            m.SerialNumber != null)
                .ToListAsync(ct))
                .Where(m => AlwaysOnUtilitySerials.Contains(m.SerialNumber!))
                .ToList();

            foreach (var util in utilities)
            {
                var idleDuration = util.LastStatusChangedAt.HasValue
                    ? nowUtc - DateTime.SpecifyKind(util.LastStatusChangedAt.Value, DateTimeKind.Utc)
                    : haltedGracePeriod;
                var needsStart = (!IsRunning(util.Id) || util.Status != MachineStatus.Running) &&
                                 (force || idleDuration >= haltedGracePeriod);
                if (!needsStart) continue;

                if (util.Status is MachineStatus.Error or MachineStatus.Maintenance)
                {
                    await ResolveSimulationIncidents(db, util.Id, ct);
                    util.AutomaticRepairAtUtc = null;
                    await StopLocked(services, util, MachineStatus.Offline, ct, resetAfterRepair: true);
                }

                util.Status = MachineStatus.Running;
                util.SimulationEnabled = true;

                if (RedisAvailable)
                {
                    await StartLocked(services, util, reset: true, ct);
                }
                else
                {
                    await db.SaveChangesAsync(ct);
                }

                healedMachines++;
            }

            // Clear any orphaned Active Critical incidents on simulated machines already back in Running/Offline state
            var orphanedCritical = await db.Incidents
                .Where(i => i.Status == "Active" &&
                            i.Severity == "Critical" &&
                            i.Machine != null &&
                            i.Machine.IsActive &&
                            i.Machine.TelemetrySource == TelemetrySource.Simulated &&
                            (i.Machine.Status == MachineStatus.Running || i.Machine.Status == MachineStatus.Offline))
                .ToListAsync(ct);
            if (orphanedCritical.Count > 0)
            {
                foreach (var incident in orphanedCritical)
                {
                    incident.Status = "Resolved";
                }
                await db.SaveChangesAsync(ct);
            }

            return (healedLines, healedMachines);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Starts baseline lines that are only Halted from a cold process restart (zero Error/Maintenance machines)
    /// so lines with AutoRepairEnabled=false (e.g. L2 with MC-12 in Chaos) begin running and produce a live fault.
    public async Task BootIdleBaselineLinesAsync(CancellationToken ct = default)
    {
        if (_shuttingDown) return;

        await _gate.WaitAsync(ct);
        try
        {
            if (!_initialized || _shuttingDown) return;

            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            RedisAvailable = await stateStore.IsAvailableAsync(ct);
            if (!RedisAvailable) return;

            var baselineLines = (await db.ProductionLines
                .Include(l => l.Machines)
                .ToListAsync(ct))
                .Where(l => DatabaseSeeder.BaselineLineNames.Contains(l.Name))
                .ToList();

            var now = DateTimeOffset.UtcNow;
            foreach (var line in baselineLines)
            {
                if (line.Status != ProductionLinePolicy.Halted) continue;
                var lineMachines = line.Machines
                    .Where(m => m.IsActive && m.TelemetrySource == TelemetrySource.Simulated)
                    .ToList();
                if (lineMachines.Count == 0) continue;

                // If something is already broken or in maintenance on a manual-repair line, preserve it for visitors!
                if (!line.AutoRepairEnabled && lineMachines.Any(m => m.Status is MachineStatus.Error or MachineStatus.Maintenance))
                {
                    continue;
                }

                await RecoverLineLocked(line.Id, emergency: line.AutoRepairEnabled, now, ct);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Stops and clears in-memory workers and Redis state for machines about to be removed by Soft Reset.
    public async Task StopAndForgetMachinesAsync(IEnumerable<Guid> machineIds, CancellationToken ct = default)
    {
        var ids = machineIds.Distinct().ToArray();
        if (ids.Length == 0 || _shuttingDown) return;

        await _gate.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var services = scope.ServiceProvider;
            var db = services.GetRequiredService<ApplicationDbContext>();

            var machines = await Machines(db).Where(m => ids.Contains(m.Id)).ToListAsync(ct);
            foreach (var machine in machines)
            {
                if (_workers.ContainsKey(machine.Id) || machine.SimulationEnabled)
                {
                    await StopLocked(services, machine, MachineStatus.Offline, ct);
                }

                try
                {
                    await stateStore.DeleteAsync(machine.Id, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogDebug(ex, "Redis cleanup skipped during demo soft reset for {MachineId}", machine.Id);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Reloads active simulation profile snapshots from DB into all running workers after Soft Reset.
    public async Task RefreshAllActiveWorkersAsync(CancellationToken ct = default)
    {
        if (_shuttingDown) return;

        await _gate.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var activeIds = _workers.Keys.ToArray();
            if (activeIds.Length == 0) return;

            var machines = await Machines(db)
                .Where(m => activeIds.Contains(m.Id) && m.IsActive && m.SimulationProfile != null)
                .ToListAsync(ct);

            foreach (var machine in machines)
            {
                RefreshWorkerConfiguration(machine);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
