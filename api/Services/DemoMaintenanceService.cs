using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmartFactoryCMMS.Api.Configuration;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Security;
using SmartFactoryCMMS.Api.Simulation;

namespace SmartFactoryCMMS.Api.Services;

/// Performs zero-downtime Demo Auto-Heal and periodic Soft Reset without wiping live telemetry history.
public sealed class DemoMaintenanceService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IDemoModeService _demoMode;
    private readonly IOptions<SimulationOptions> _simulationOptions;
    private readonly SimulationOrchestrator? _orchestrator;
    private readonly ISecurityStampService? _securityStamp;
    private readonly HubConnectionTracker? _hubConnections;
    private readonly ILogger<DemoMaintenanceService> _logger;
    private readonly SemaphoreSlim _maintenanceLock = new(1, 1);

    private static readonly Dictionary<string, string> BaselineLineProductSkuMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["EV Battery Pack Assembly"] = "PROD-EV-BAT75",
        ["Engine Block CNC Machining"] = "PROD-ENG-V6ALU",
        ["Chassis Frame Welding & Coating"] = "PROD-CHS-FR400"
    };

    public DemoMaintenanceService(
        IServiceScopeFactory scopes,
        IDemoModeService demoMode,
        IOptions<SimulationOptions> simulationOptions,
        ILogger<DemoMaintenanceService> logger,
        SimulationOrchestrator? orchestrator = null,
        ISecurityStampService? securityStamp = null,
        HubConnectionTracker? hubConnections = null)
    {
        _scopes = scopes;
        _demoMode = demoMode;
        _simulationOptions = simulationOptions;
        _logger = logger;
        _orchestrator = orchestrator;
        _securityStamp = securityStamp;
        _hubConnections = hubConnections;
    }

    public async Task BootStartupLinesAsync(CancellationToken ct = default)
    {
        if (_orchestrator is null) return;
        await _maintenanceLock.WaitAsync(ct);
        try
        {
            await _orchestrator.BootIdleBaselineLinesAsync(ct);
        }
        finally
        {
            _maintenanceLock.Release();
        }
    }

    public async Task<DemoAutoHealResultDto> RunAutoHealAsync(bool force = false, CancellationToken ct = default)
    {
        await _maintenanceLock.WaitAsync(ct);
        try
        {
            return await RunAutoHealCoreAsync(force, ct);
        }
        finally
        {
            _maintenanceLock.Release();
        }
    }

    public async Task<DemoResetResultDto> RunSoftResetAsync(CancellationToken ct = default)
    {
        await _maintenanceLock.WaitAsync(ct);
        try
        {
            var nowUtc = DateTime.UtcNow;
            var removedUsers = 0;
            var removedMachines = 0;
            var removedLines = 0;
            var removedProducts = 0;
            var removedHalls = 0;
            var removedWorkOrders = 0;
            var resetProfiles = 0;

            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            // 1. Restore default SystemSettings (keep Owner's Slack webhook if configured)
            var sys = await db.SystemSettings.OrderBy(s => s.Id).FirstOrDefaultAsync(ct);
            if (sys is null)
            {
                sys = new SystemSettings();
                db.SystemSettings.Add(sys);
            }
            sys.SiteName = DatabaseSeeder.DefaultSiteName;
            sys.Timezone = DatabaseSeeder.DefaultTimezone;
            sys.Currency = DatabaseSeeder.DefaultCurrency;
            sys.PeakPowerLimitMw = DatabaseSeeder.DefaultPeakPowerLimitMw;
            sys.RawTelemetryRetentionDays = DatabaseSeeder.DefaultRetentionDays;
            sys.EnableEmailAlerts = true;
            sys.SimulationAutomationEnabled = true;

            // 2. Ensure baseline halls and shifts exist
            var hall1 = await db.FactoryHalls.FirstOrDefaultAsync(h => h.Name.Contains("Hala Główna A"), ct);
            if (hall1 is null)
            {
                hall1 = new FactoryHall { Name = "Hala Główna A (Automotive & Battery Assembly)" };
                db.FactoryHalls.Add(hall1);
            }
            else
            {
                hall1.Name = "Hala Główna A (Automotive & Battery Assembly)";
            }

            var hall2 = await db.FactoryHalls.FirstOrDefaultAsync(h => h.Name.Contains("Hala B"), ct);
            if (hall2 is null)
            {
                hall2 = new FactoryHall { Name = "Hala B (Obróbka Skrawaniem & Spawalnia)" };
                db.FactoryHalls.Add(hall2);
            }
            else
            {
                hall2.Name = "Hala B (Obróbka Skrawaniem & Spawalnia)";
            }
            await db.SaveChangesAsync(ct);

            var shiftA = await db.WorkShifts.FirstOrDefaultAsync(s => s.Name == "Shift A (Morning)", ct);
            if (shiftA is null)
            {
                shiftA = new WorkShift { Name = "Shift A (Morning)", StartTime = new TimeSpan(6, 0, 0), EndTime = new TimeSpan(14, 0, 0) };
                db.WorkShifts.Add(shiftA);
            }
            else
            {
                shiftA.StartTime = new TimeSpan(6, 0, 0);
                shiftA.EndTime = new TimeSpan(14, 0, 0);
            }

            var shiftB = await db.WorkShifts.FirstOrDefaultAsync(s => s.Name == "Shift B (Afternoon)", ct);
            if (shiftB is null)
            {
                shiftB = new WorkShift { Name = "Shift B (Afternoon)", StartTime = new TimeSpan(14, 0, 0), EndTime = new TimeSpan(22, 0, 0) };
                db.WorkShifts.Add(shiftB);
            }
            else
            {
                shiftB.StartTime = new TimeSpan(14, 0, 0);
                shiftB.EndTime = new TimeSpan(22, 0, 0);
            }

            var shiftC = await db.WorkShifts.FirstOrDefaultAsync(s => s.Name == "Shift C (Night)", ct);
            if (shiftC is null)
            {
                shiftC = new WorkShift { Name = "Shift C (Night)", StartTime = new TimeSpan(22, 0, 0), EndTime = new TimeSpan(6, 0, 0) };
                db.WorkShifts.Add(shiftC);
            }
            else
            {
                shiftC.StartTime = new TimeSpan(22, 0, 0);
                shiftC.EndTime = new TimeSpan(6, 0, 0);
            }
            await db.SaveChangesAsync(ct);

            // 3. Re-ensure the 5 demo accounts (restoring baseline roles, halls, names, active state) and hidden Owner account, then purge extra visitor accounts
            var resetDemoUserIds = DatabaseSeeder.EnsureDemoAccounts(db, hall1, hall2);
            DatabaseSeeder.SeedOwnerAccount(db, _demoMode.Options);

            if (resetDemoUserIds.Count > 0)
            {
                var staleDemoTokens = await db.RefreshTokens
                    .Where(t => resetDemoUserIds.Contains(t.UserId) && t.RevokedAt == null)
                    .ToListAsync(ct);
                foreach (var token in staleDemoTokens)
                {
                    token.RevokedAt = nowUtc;
                }
                if (staleDemoTokens.Count > 0)
                {
                    await db.SaveChangesAsync(ct);
                }

                foreach (var uid in resetDemoUserIds)
                {
                    if (_securityStamp is not null)
                    {
                        await _securityStamp.RevokeUserTokensAsync(uid, ct);
                    }
                    _hubConnections?.DisconnectUser(uid);
                }
            }

            var allUsers = await db.Users.ToListAsync(ct);
            var extraUsers = allUsers
                .Where(u => !DatabaseSeeder.BaselineDemoEmails.Contains(u.Email) && !_demoMode.IsOwnerEmail(u.Email))
                .ToList();

            if (extraUsers.Count > 0)
            {
                var extraUserIds = extraUsers.Select(u => u.Id).ToArray();
                var assignedWos = await db.WorkOrders
                    .Where(w => w.AssignedUserId.HasValue && extraUserIds.Contains(w.AssignedUserId.Value))
                    .ToListAsync(ct);
                foreach (var wo in assignedWos)
                {
                    wo.AssignedUserId = null;
                }

                var extraTokens = await db.RefreshTokens
                    .Where(t => extraUserIds.Contains(t.UserId))
                    .ToListAsync(ct);
                db.RefreshTokens.RemoveRange(extraTokens);
                db.Users.RemoveRange(extraUsers);
                await db.SaveChangesAsync(ct);
                removedUsers = extraUsers.Count;

                foreach (var uid in extraUserIds)
                {
                    if (_securityStamp is not null)
                    {
                        await _securityStamp.RevokeUserTokensAsync(uid, ct);
                    }
                    _hubConnections?.DisconnectUser(uid);
                }
            }

            // 4. Remove extra visitor-added machines (preserving all baseline machines & their telemetry history)
            var allMachines = await db.Machines
                .Include(m => m.SimulationProfile)
                .ToListAsync(ct);

            var extraMachines = allMachines
                .Where(m => string.IsNullOrWhiteSpace(m.SerialNumber) || !DatabaseSeeder.BaselineMachineSerials.Contains(m.SerialNumber))
                .ToList();

            if (extraMachines.Count > 0)
            {
                var extraMachineIds = extraMachines.Select(m => m.Id).ToArray();
                if (_orchestrator is not null)
                {
                    await _orchestrator.StopAndForgetMachinesAsync(extraMachineIds, ct);
                }

                db.TelemetryRead.RemoveRange(await db.TelemetryRead.Where(t => extraMachineIds.Contains(t.MachineId)).ToListAsync(ct));
                db.ProductionLogs.RemoveRange(await db.ProductionLogs.Where(p => extraMachineIds.Contains(p.MachineId)).ToListAsync(ct));
                db.Incidents.RemoveRange(await db.Incidents.Where(i => extraMachineIds.Contains(i.MachineId)).ToListAsync(ct));
                db.WorkOrders.RemoveRange(await db.WorkOrders.Where(w => extraMachineIds.Contains(w.MachineId)).ToListAsync(ct));
                db.MachinePredictions.RemoveRange(await db.MachinePredictions.Where(p => extraMachineIds.Contains(p.MachineId)).ToListAsync(ct));
                db.AlertThresholds.RemoveRange(await db.AlertThresholds.Where(a => extraMachineIds.Contains(a.MachineId)).ToListAsync(ct));
                db.SimulationCheckpoints.RemoveRange(await db.SimulationCheckpoints.Where(c => extraMachineIds.Contains(c.MachineId)).ToListAsync(ct));
                db.SimulationProfiles.RemoveRange(await db.SimulationProfiles.Where(p => extraMachineIds.Contains(p.MachineId)).ToListAsync(ct));
                db.Machines.RemoveRange(extraMachines);
                await db.SaveChangesAsync(ct);
                removedMachines = extraMachines.Count;
            }

            // 5. Remove extra visitor-added production lines
            var allLines = await db.ProductionLines.ToListAsync(ct);
            var extraLines = allLines.Where(l => !DatabaseSeeder.BaselineLineNames.Contains(l.Name)).ToList();
            if (extraLines.Count > 0)
            {
                var extraLineIds = extraLines.Select(l => l.Id).ToArray();
                var affectedMachines = await db.Machines
                    .Where(m => m.ProductionLineId.HasValue && extraLineIds.Contains(m.ProductionLineId.Value))
                    .ToListAsync(ct);
                foreach (var m in affectedMachines)
                {
                    m.ProductionLineId = null;
                }
                db.ProductionLines.RemoveRange(extraLines);
                await db.SaveChangesAsync(ct);
                removedLines = extraLines.Count;
            }

            // 6. Remove extra visitor-added products & restore baseline product assignments on baseline lines
            var allProducts = await db.Products.ToListAsync(ct);
            var extraProducts = allProducts.Where(p => !DatabaseSeeder.BaselineProductSkus.Contains(p.SKUNumber)).ToList();
            if (extraProducts.Count > 0)
            {
                var extraProdIds = extraProducts.Select(p => p.Id).ToArray();
                var linesUsingExtraProd = await db.ProductionLines
                    .Where(l => l.CurrentProductId.HasValue && extraProdIds.Contains(l.CurrentProductId.Value))
                    .ToListAsync(ct);
                foreach (var l in linesUsingExtraProd)
                {
                    l.CurrentProductId = null;
                }
                db.Products.RemoveRange(extraProducts);
                await db.SaveChangesAsync(ct);
                removedProducts = extraProducts.Count;
            }

            var baselineProductsBySku = (await db.Products.ToListAsync(ct))
                .ToDictionary(p => p.SKUNumber, p => p.Id, StringComparer.OrdinalIgnoreCase);

            var baselineLines = (await db.ProductionLines.ToListAsync(ct))
                .Where(l => DatabaseSeeder.BaselineLineNames.Contains(l.Name))
                .ToList();
            foreach (var line in baselineLines)
            {
                if (BaselineLineProductSkuMap.TryGetValue(line.Name, out var sku) &&
                    baselineProductsBySku.TryGetValue(sku, out var prodId) &&
                    line.CurrentProductId != prodId)
                {
                    line.CurrentProductId = prodId;
                }

                line.AutoRepairEnabled = DatabaseSeeder.GetDefaultAutoRepairForLine(line.Name);
            }
            await db.SaveChangesAsync(ct);

            // 7. Remove extra visitor-added work shifts
            var extraShifts = (await db.WorkShifts.ToListAsync(ct))
                .Where(s => !DatabaseSeeder.BaselineShiftNames.Contains(s.Name))
                .ToList();
            if (extraShifts.Count > 0)
            {
                var extraShiftIds = extraShifts.Select(s => s.Id).ToArray();
                var orphanLogs = await db.ProductionLogs.Where(p => extraShiftIds.Contains(p.ShiftId)).ToListAsync(ct);
                foreach (var log in orphanLogs)
                {
                    log.ShiftId = shiftA.Id;
                }
                db.WorkShifts.RemoveRange(extraShifts);
                await db.SaveChangesAsync(ct);
            }

            // 8. Remove extra visitor-added factory halls (only empty ones without baseline assets)
            var extraHalls = (await db.FactoryHalls.ToListAsync(ct))
                .Where(h => h.Id != hall1.Id && h.Id != hall2.Id && !DatabaseSeeder.BaselineHallNames.Contains(h.Name))
                .ToList();
            foreach (var hall in extraHalls)
            {
                var hasAssets = await db.Machines.AnyAsync(m => m.FactoryHallId == hall.Id, ct) ||
                                await db.ProductionLines.AnyAsync(l => l.FactoryHallId == hall.Id, ct);
                if (!hasAssets)
                {
                    var usersInHall = await db.Users.Where(u => u.FactoryHallId == hall.Id).ToListAsync(ct);
                    foreach (var u in usersInHall) u.FactoryHallId = hall1.Id;
                    db.FactoryHalls.Remove(hall);
                    removedHalls++;
                }
            }
            if (removedHalls > 0)
            {
                await db.SaveChangesAsync(ct);
            }

            // 9. Restore baseline machines' IsActive flag and reset baseline SimulationProfiles to their baseline presets
            var baselineMachines = (await db.Machines
                .Include(m => m.SimulationProfile)
                .Where(m => m.SerialNumber != null)
                .ToListAsync(ct))
                .Where(m => DatabaseSeeder.BaselineMachineSerials.Contains(m.SerialNumber!))
                .ToList();

            var tickMs = _simulationOptions.Value.DefaultTickIntervalMs;
            foreach (var machine in baselineMachines)
            {
                machine.IsActive = true;
                if (machine.TelemetrySource != TelemetrySource.Simulated) continue;

                var preset = DatabaseSeeder.GetDefaultPresetForMachine(machine.SerialNumber);
                var defaults = SimulationProfileFactory.CreateForPreset(machine, tickMs, preset);
                if (machine.SimulationProfile is null)
                {
                    machine.SimulationProfile = defaults;
                }
                else
                {
                    SimulationProfileFactory.ApplyPresetDefaults(machine.SimulationProfile, defaults);
                }
                SimulationProfileFactory.SynchronizeNominalProperties(machine);
                resetProfiles++;
            }
            await db.SaveChangesAsync(ct);

            if (_orchestrator is not null)
            {
                await _orchestrator.RefreshAllActiveWorkersAsync(ct);
            }

            // 10. Remove visitor-created extra work orders (seeded tickets match "WO-{SerialNumber}-{N}")
            var allWorkOrders = await db.WorkOrders.ToListAsync(ct);
            var extraWorkOrders = allWorkOrders
                .Where(w => !IsBaselineWorkOrderTicket(w.TicketNumber))
                .ToList();
            if (extraWorkOrders.Count > 0)
            {
                db.WorkOrders.RemoveRange(extraWorkOrders);
                await db.SaveChangesAsync(ct);
                removedWorkOrders = extraWorkOrders.Count;
            }

            // 11. Heal stalled baseline lines & utility assets so the factory is immediately alive
            var healResult = await RunAutoHealCoreAsync(force: true, ct);

            var nextResetUtc = nowUtc.AddHours(Math.Max(1, _demoMode.Options.SoftResetIntervalHours));
            _demoMode.RecordSoftReset(nowUtc, nextResetUtc);

            _logger.LogInformation(
                "Demo Soft Reset completed: removed users={Users}, machines={Machines}, lines={Lines}, products={Products}, halls={Halls}, workOrders={WorkOrders}; resetProfiles={Profiles}; healedLines={HealedLines}",
                removedUsers, removedMachines, removedLines, removedProducts, removedHalls, removedWorkOrders, resetProfiles, healResult.HealedLinesCount);

            return new DemoResetResultDto(
                removedUsers,
                removedMachines,
                removedLines,
                removedProducts,
                removedHalls,
                removedWorkOrders,
                resetProfiles,
                healResult.HealedLinesCount,
                nowUtc);
        }
        finally
        {
            _maintenanceLock.Release();
        }
    }

    private async Task<DemoAutoHealResultDto> RunAutoHealCoreAsync(bool force, CancellationToken ct)
    {
        var nowUtc = DateTime.UtcNow;
        var grace = TimeSpan.FromMinutes(Math.Max(1, _demoMode.Options.HaltedLineHealMinutes));

        int healedLines;
        int healedMachines;

        if (_orchestrator is not null)
        {
            (healedLines, healedMachines) = await _orchestrator.HealDemoPlantAsync(grace, force, ct);
        }
        else
        {
            // Direct DB fallback for environments/tests without a running orchestrator
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            healedLines = 0;
            healedMachines = 0;

            var sys = await db.SystemSettings.OrderBy(s => s.Id).FirstOrDefaultAsync(ct);
            if (sys is not null && sys.SimulationAutomationEnabled != true)
            {
                sys.SimulationAutomationEnabled = true;
            }

            var lines = (await db.ProductionLines
                .Include(l => l.Machines)
                .ToListAsync(ct))
                .Where(l => DatabaseSeeder.BaselineLineNames.Contains(l.Name))
                .ToList();

            foreach (var line in lines)
            {
                var haltedFor = line.LastStatusChangedAt.HasValue
                    ? nowUtc - DateTime.SpecifyKind(line.LastStatusChangedAt.Value, DateTimeKind.Utc)
                    : grace;
                if (line.Status != ProductionLinePolicy.Halted || (!force && (!line.AutoRepairEnabled || haltedFor < grace))) continue;

                foreach (var machine in line.Machines.Where(m => m.IsActive && m.Status != MachineStatus.Running))
                {
                    machine.Status = MachineStatus.Running;
                    machine.AutomaticRepairAtUtc = null;
                    healedMachines++;
                }

                if (line.TransitionStatus(ProductionLinePolicy.Running, nowUtc))
                {
                    healedLines++;
                }
            }

            await db.SaveChangesAsync(ct);
        }

        _demoMode.RecordAutoHeal(nowUtc);

        if (healedLines > 0 || healedMachines > 0)
        {
            _logger.LogInformation(
                "Demo Auto-Heal restored {Lines} production lines and {Machines} machines (force={Force}).",
                healedLines, healedMachines, force);
        }

        return new DemoAutoHealResultDto(healedLines, healedMachines, nowUtc);
    }

    private static bool IsBaselineWorkOrderTicket(string? ticketNumber)
    {
        if (string.IsNullOrWhiteSpace(ticketNumber) || !ticketNumber.StartsWith("WO-", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Seeded format: WO-{SerialNumber}-{1..3}, e.g. WO-CF01-2024-1
        foreach (var serial in DatabaseSeeder.BaselineMachineSerials)
        {
            if (ticketNumber.StartsWith($"WO-{serial}-", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
