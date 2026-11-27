using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Services.Abstract;

namespace SmartFactoryCMMS.Api.Controllers;

[ApiController]
[Authorize(Roles = "SuperAdmin,HallAdmin,Technician")]
[Route("api/predictive")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PredictiveHealthController(ApplicationDbContext db, IUserContext user) : ControllerBase
{
    private const double OverhaulCycleHours = 8_000.0;

    private bool HasAccess() =>
        user.IsAuthenticated &&
        (user.IsSuperAdmin || (user.Role is UserRole.HallAdmin or UserRole.Technician && user.FactoryHallId is not null));

    [HttpGet]
    public async Task<ActionResult<PredictiveHealthOverviewDto>> GetOverview(
        [FromQuery] Guid? factoryHallId = null,
        CancellationToken ct = default)
    {
        if (!HasAccess()) return Forbid();
        if (!user.IsSuperAdmin && factoryHallId.HasValue && factoryHallId != user.FactoryHallId)
        {
            return NotFound(new { message = "Factory hall not found." });
        }

        var effectiveHallId = user.IsSuperAdmin ? factoryHallId : user.FactoryHallId;
        var overview = await EvaluateAsync(effectiveHallId, persistSnapshot: false, machineIdFilter: null, ct);
        return Ok(overview);
    }

    [HttpPost("recalculate")]
    public async Task<ActionResult<PredictiveHealthOverviewDto>> RecalculateAndPersist(
        [FromQuery] Guid? factoryHallId = null,
        CancellationToken ct = default)
    {
        if (!HasAccess()) return Forbid();
        if (!user.IsSuperAdmin && factoryHallId.HasValue && factoryHallId != user.FactoryHallId)
        {
            return NotFound(new { message = "Factory hall not found." });
        }

        var effectiveHallId = user.IsSuperAdmin ? factoryHallId : user.FactoryHallId;
        var overview = await EvaluateAsync(effectiveHallId, persistSnapshot: true, machineIdFilter: null, ct);
        return Ok(overview);
    }

    [HttpGet("machines/{machineId:guid}")]
    public async Task<ActionResult<PredictiveMachineItemDto>> GetMachineHealth(
        Guid machineId,
        CancellationToken ct = default)
    {
        if (!HasAccess()) return Forbid();

        var machineHallId = await db.Machines.AsNoTracking()
            .Where(m => m.Id == machineId && m.IsActive)
            .Select(m => (Guid?)m.FactoryHallId)
            .SingleOrDefaultAsync(ct);

        if (!machineHallId.HasValue)
        {
            return NotFound(new { message = "Machine not found." });
        }
        if (!user.IsSuperAdmin && machineHallId.Value != user.FactoryHallId)
        {
            return NotFound(new { message = "Machine not found." });
        }

        var overview = await EvaluateAsync(machineHallId.Value, persistSnapshot: false, machineIdFilter: machineId, ct);
        var item = overview.Machines.FirstOrDefault();
        if (item is null) return NotFound(new { message = "Machine not found." });
        return Ok(item);
    }

    private async Task<PredictiveHealthOverviewDto> EvaluateAsync(
        Guid? effectiveHallId,
        bool persistSnapshot,
        Guid? machineIdFilter,
        CancellationToken ct)
    {
        if (db.Database.IsRelational())
        {
            db.Database.SetCommandTimeout(20);
        }

        var nowUtc = DateTime.UtcNow;
        var from24h = nowUtc.AddHours(-24);
        var from7d = nowUtc.AddDays(-7);

        var machinesQuery = db.Machines.AsNoTracking().Where(m => m.IsActive);
        if (machineIdFilter.HasValue)
        {
            var mid = machineIdFilter.Value;
            machinesQuery = machinesQuery.Where(m => m.Id == mid);
        }
        else if (effectiveHallId.HasValue)
        {
            var hallId = effectiveHallId.Value;
            machinesQuery = machinesQuery.Where(m => m.FactoryHallId == hallId);
        }

        var machines = await machinesQuery
            .Select(m => new
            {
                m.Id,
                m.Name,
                m.SerialNumber,
                m.Category,
                m.Status,
                m.TotalOperatingHours,
                FactoryHallName = m.FactoryHall.Name,
                ProductionLineName = m.ProductionLine != null ? m.ProductionLine.Name : null,
                SimWear = m.SimulationCheckpoint != null ? (double?)m.SimulationCheckpoint.Wear : null,
                IsOverheating = m.SimulationCheckpoint != null && m.SimulationCheckpoint.IsOverheating,
                IsOvervibrating = m.SimulationCheckpoint != null && m.SimulationCheckpoint.IsOvervibrating
            })
            .ToListAsync(ct);

        if (machines.Count == 0)
        {
            return new PredictiveHealthOverviewDto(
                new PredictiveSummaryDto(100, 0, 0, 0, null, null, null),
                Array.Empty<PredictiveComponentRiskDto>(),
                Array.Empty<PredictiveMachineItemDto>(),
                nowUtc);
        }

        var machineIds = machines.Select(m => m.Id).ToArray();

        // 1. Thresholds per machine
        var thresholds = await db.AlertThresholds.AsNoTracking()
            .Where(t => machineIds.Contains(t.MachineId))
            .Select(t => new { t.MachineId, t.MetricType, t.WarningValue, t.CriticalValue })
            .ToListAsync(ct);

        var thresholdLookup = thresholds
            .GroupBy(t => t.MachineId)
            .ToDictionary(
                g => g.Key,
                g => g.ToDictionary(x => x.MetricType, x => (Warn: (double)x.WarningValue, Crit: (double)x.CriticalValue), StringComparer.OrdinalIgnoreCase));

        // 2. Last 24h TelemetryRead aggregates (100% Index-Only via IX_TelemetryRead_Timestamp)
        var tel24h = await db.TelemetryRead.AsNoTracking()
            .Where(t => t.Timestamp >= from24h && t.Timestamp <= nowUtc && machineIds.Contains(t.MachineId))
            .GroupBy(t => t.MachineId)
            .Select(g => new
            {
                MachineId = g.Key,
                AvgTemp = g.Average(x => x.Temperature),
                MaxTemp = g.Max(x => x.Temperature),
                AvgVib = g.Average(x => x.Vibration),
                MaxVib = g.Max(x => x.Vibration),
                AvgLatency = g.Average(x => (double?)x.NetworkLatencyMs)
            })
            .ToDictionaryAsync(x => x.MachineId, ct);

        // 3. Last 7d Incident counts (100% Index-Only via IX_Incidents_TriggeredAt_Id)
        var inc7dRaw = await db.Incidents.AsNoTracking()
            .Where(i => i.TriggeredAt >= from7d && i.TriggeredAt <= nowUtc && machineIds.Contains(i.MachineId))
            .GroupBy(i => new { i.MachineId, i.Severity })
            .Select(g => new { g.Key.MachineId, g.Key.Severity, Count = g.Count() })
            .ToListAsync(ct);

        var inc7dMap = inc7dRaw
            .GroupBy(x => x.MachineId)
            .ToDictionary(
                g => g.Key,
                g => (Total: g.Sum(x => x.Count), Critical: g.Where(x => x.Severity == "Critical").Sum(x => x.Count)));

        // 4. Open work orders check (avoid scheduling duplicates)
        var openWoMachines = await db.WorkOrders.AsNoTracking()
            .Where(w => machineIds.Contains(w.MachineId) && w.Status != "Resolved" && (w.Type == "Predictive" || w.Type == "Critical"))
            .Select(w => w.MachineId)
            .Distinct()
            .ToListAsync(ct);
        var openWoSet = openWoMachines.ToHashSet();

        // 5. Latest stored MachinePredictions for trend delta
        var storedPredictions = await db.MachinePredictions.AsNoTracking()
            .Where(p => machineIds.Contains(p.MachineId))
            .OrderByDescending(p => p.CalculatedAt)
            .Select(p => new { p.MachineId, p.HealthScore, p.CalculatedAt })
            .ToListAsync(ct);

        var latestStoredMap = storedPredictions
            .GroupBy(p => p.MachineId)
            .ToDictionary(g => g.Key, g => g.First());

        var newSnapshots = persistSnapshot ? new List<MachinePrediction>(machines.Count) : null;
        var items = new List<PredictiveMachineItemDto>(machines.Count);

        foreach (var m in machines)
        {
            tel24h.TryGetValue(m.Id, out var tel);
            inc7dMap.TryGetValue(m.Id, out var inc);
            thresholdLookup.TryGetValue(m.Id, out var mThresh);
            latestStoredMap.TryGetValue(m.Id, out var prevPred);

            var critTemp = mThresh != null && mThresh.TryGetValue("Temperature", out var tt) && tt.Crit > 0 ? tt.Crit : 90.0;
            var critVib = mThresh != null && mThresh.TryGetValue("Vibration", out var tv) && tv.Crit > 0 ? tv.Crit : 6.0;

            double? tempUtil = tel?.MaxTemp is not null ? Math.Round((double)tel.MaxTemp.Value / critTemp * 100.0, 1) : null;
            double? vibUtil = tel?.MaxVib is not null ? Math.Round((double)tel.MaxVib.Value / critVib * 100.0, 1) : null;
            var avgLatency = tel?.AvgLatency ?? 0;

            var lifecycleWearPct = Math.Clamp(m.TotalOperatingHours / OverhaulCycleHours * 100.0, 0, 100);
            var effectiveWearPct = m.SimWear.HasValue && m.SimWear.Value > 0.001
                ? Math.Round(Math.Clamp(m.SimWear.Value * 100.0, 0, 100), 1)
                : Math.Round(lifecycleWearPct, 1);

            // Component-level stress penalties (0..40 each, deterministic & transparent)
            var thermalPenalty = 0.0;
            if (tempUtil.HasValue)
            {
                thermalPenalty = tempUtil.Value >= 100 ? 34 : Math.Max(0, (tempUtil.Value - 65) * 0.85);
            }
            if (m.IsOverheating) thermalPenalty = Math.Max(thermalPenalty, 36);

            var vibPenalty = 0.0;
            if (vibUtil.HasValue)
            {
                vibPenalty = vibUtil.Value >= 100 ? 34 : Math.Max(0, (vibUtil.Value - 60) * 0.80);
            }
            if (m.IsOvervibrating) vibPenalty = Math.Max(vibPenalty, 36);

            var wearPenalty = Math.Max(0, (effectiveWearPct - 35) * 0.42);
            var incidentPenalty = Math.Min(26, inc.Critical * 10.0 + Math.Log10(inc.Total + 1) * 3.5);
            var statusPenalty = m.Status switch
            {
                MachineStatus.Error => 24.0,
                MachineStatus.Warning => 10.0,
                MachineStatus.Maintenance => 6.0,
                _ => 0.0
            };
            var latencyPenalty = avgLatency > 80 ? Math.Min(12, (avgLatency - 80) * 0.1) : 0.0;

            var healthScore = (int)Math.Round(Math.Clamp(
                100.0 - thermalPenalty - vibPenalty - wearPenalty - incidentPenalty - statusPenalty - latencyPenalty,
                5.0,
                100.0));

            var riskLevel = healthScore < 50 ? "Critical" : healthScore < 75 ? "AtRisk" : "Healthy";

            // Predict primary failing component & human-readable driver
            var (component, driver) = ResolveComponentAndDriver(
                healthScore,
                thermalPenalty,
                vibPenalty,
                wearPenalty,
                incidentPenalty,
                latencyPenalty,
                tempUtil,
                vibUtil,
                effectiveWearPct,
                inc.Critical,
                m.TotalOperatingHours);

            // Estimate Remaining Useful Life (RUL in hours)
            var baseRul = Math.Max(24.0, OverhaulCycleHours - m.TotalOperatingHours);
            var healthFactor = Math.Pow(healthScore / 100.0, 2.2);
            var rulHours = m.Status == MachineStatus.Error
                ? Math.Max(4, (int)Math.Round(healthScore * 0.5))
                : Math.Clamp((int)Math.Round(baseRul * healthFactor), 12, 4_500);

            int? prevScore = prevPred?.HealthScore;
            int? delta = prevScore.HasValue ? healthScore - prevScore.Value : null;
            var calcAt = persistSnapshot ? nowUtc : (prevPred?.CalculatedAt ?? nowUtc);

            if (newSnapshots is not null)
            {
                newSnapshots.Add(new MachinePrediction
                {
                    Id = Guid.NewGuid(),
                    MachineId = m.Id,
                    CalculatedAt = nowUtc,
                    HealthScore = healthScore,
                    RemainingUsefulLifeHours = rulHours,
                    PredictedFailureComponent = component
                });
            }

            items.Add(new PredictiveMachineItemDto(
                m.Id,
                m.Name,
                m.SerialNumber,
                m.Category,
                m.FactoryHallName,
                m.ProductionLineName,
                m.Status.ToString(),
                healthScore,
                prevScore,
                delta,
                riskLevel,
                rulHours,
                component,
                driver,
                Math.Round(m.TotalOperatingHours, 1),
                effectiveWearPct,
                tempUtil,
                vibUtil,
                inc.Total,
                inc.Critical,
                openWoSet.Contains(m.Id),
                calcAt));
        }

        if (newSnapshots is { Count: > 0 })
        {
            db.MachinePredictions.AddRange(newSnapshots);
            await db.SaveChangesAsync(ct);
        }

        var ordered = items
            .OrderBy(i => i.HealthScore)
            .ThenBy(i => i.RemainingUsefulLifeHours)
            .ToList();

        var avgHealth = (int)Math.Round(ordered.Average(i => i.HealthScore));
        var criticalCount = ordered.Count(i => i.RiskLevel == "Critical");
        var atRiskCount = ordered.Count(i => i.RiskLevel == "AtRisk");
        var healthyCount = ordered.Count - criticalCount - atRiskCount;
        var lowestRul = ordered.OrderBy(i => i.RemainingUsefulLifeHours).FirstOrDefault();

        var componentRisks = ordered
            .Where(i => i.RiskLevel != "Healthy")
            .GroupBy(i => i.PredictedFailureComponent)
            .Select(g => new PredictiveComponentRiskDto(
                g.Key,
                g.Count(),
                (int)Math.Round(g.Average(x => x.HealthScore))))
            .OrderByDescending(c => c.AffectedMachines)
            .ThenBy(c => c.AvgHealthScore)
            .ToList();

        var lastCalculated = persistSnapshot
            ? nowUtc
            : storedPredictions.FirstOrDefault()?.CalculatedAt;

        return new PredictiveHealthOverviewDto(
            new PredictiveSummaryDto(
                avgHealth,
                criticalCount,
                atRiskCount,
                healthyCount,
                lowestRul?.RemainingUsefulLifeHours,
                lowestRul?.MachineName,
                lastCalculated),
            componentRisks,
            ordered,
            nowUtc);
    }

    private static (string Component, string Driver) ResolveComponentAndDriver(
        int healthScore,
        double thermalPenalty,
        double vibPenalty,
        double wearPenalty,
        double incidentPenalty,
        double latencyPenalty,
        double? tempUtil,
        double? vibUtil,
        double wearPct,
        int critIncidents,
        double operatingHours)
    {
        if (healthScore >= 82)
        {
            return ("Nominal — No Imminent Risk", $"Operating within safe envelope ({operatingHours:F0}h runtime)");
        }

        var candidates = new[]
        {
            (Score: thermalPenalty, Comp: "Thermal Loop & Cooling", Driver: $"Peak temperature reached {tempUtil?.ToString("F0") ?? ">85"}% of critical threshold"),
            (Score: vibPenalty, Comp: "Spindle Bearing & Drive", Driver: $"Peak vibration reached {vibUtil?.ToString("F0") ?? ">80"}% of critical threshold"),
            (Score: wearPenalty, Comp: "Scheduled Overhaul Kit", Driver: $"Mechanical wear at {wearPct:F0}% ({operatingHours:F0}h operating hours)"),
            (Score: incidentPenalty, Comp: "Control & Power Stage", Driver: critIncidents > 0 ? $"{critIncidents} critical faults in last 7 days" : "Elevated recurring alert frequency (7d)"),
            (Score: latencyPenalty, Comp: "PLC / Sensor Telemetry Bus", Driver: "Elevated telemetry network latency (>80 ms)")
        };

        var top = candidates.OrderByDescending(c => c.Score).First();
        return top.Score > 1
            ? (top.Comp, top.Driver)
            : ("Preventive Inspection", $"Routine wear check recommended ({operatingHours:F0}h)");
    }
}
