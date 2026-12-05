using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.ML;
using SmartFactoryCMMS.Api.Models;

namespace SmartFactoryCMMS.Api.Services;

/// Hybrid Predictive Health scoring engine (Pomysl C):
/// 1. Normalizes thermal & vibration telemetry against each machine's operating envelope (Norm -> Warn -> Crit),
/// 2. Computes time-weighted exposure dose across 24h (15-min buckets) and sustained 15m (1-min buckets, >=2 min debounce),
/// 3. Combines convex mechanical wear, exponentially time-decayed 7d incidents, 7d production scrap-rate drift, and latency,
/// 4. Removes discontinuous Warning cliff penalties and applies asymmetric EWMA temporal smoothing with hysteresis.
public sealed class PredictiveHealthService(
    ApplicationDbContext db,
    IFailurePredictionEngine? mlEngine = null)
{
    private const double OverhaulCycleHours = 8_000.0;
    private const double EwmaMaxSnapshotAgeMinutes = 360.0;

    private sealed record Bucket24h(int Samples, double? AvgTemp, double? MaxTemp, double? AvgVib, double? MaxVib, double? AvgLatency);
    private sealed record Bucket15m(int Samples, double? AvgTemp, double? AvgVib);
    private sealed record BucketHourly7d(
        DateTime HourUtc,
        int Samples,
        double? AvgTemp,
        double? MaxTemp,
        double StdTemp,
        double? AvgVib,
        double? MaxVib,
        double StdVib,
        double? AvgPower);

    public async Task<PredictiveHealthOverviewDto> EvaluateAsync(
        Guid? effectiveHallId,
        bool persistSnapshot,
        Guid? machineIdFilter,
        CancellationToken ct)
    {
        if (db.Database.IsRelational())
        {
            db.Database.SetCommandTimeout(25);
        }

        var nowUtc = DateTime.UtcNow;
        var from15m = nowUtc.AddMinutes(-15);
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
                m.StaticProperties,
                FactoryHallName = m.FactoryHall.Name,
                ProductionLineName = m.ProductionLine != null ? m.ProductionLine.Name : null,
                SimNormTemp = m.SimulationProfile != null ? (double?)m.SimulationProfile.NormalTemperature : null,
                SimBaseVib = m.SimulationProfile != null ? (double?)m.SimulationProfile.BaseVibration : null,
                SimNormPower = m.SimulationProfile != null ? (double?)m.SimulationProfile.NormalPowerKw : null,
                SimWear = m.SimulationCheckpoint != null ? (double?)m.SimulationCheckpoint.Wear : null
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
                g => g.ToDictionary(
                    x => x.MetricType,
                    x => (Warn: (double)x.WarningValue, Crit: (double)x.CriticalValue),
                    StringComparer.OrdinalIgnoreCase));

        // 2A. 24h TelemetryRead aggregated into 15-minute buckets (max 96 rows/machine, index-only via IX_TelemetryRead_Timestamp)
        var tel24hRaw = await db.TelemetryRead.AsNoTracking()
            .Where(t => t.Timestamp >= from24h && t.Timestamp <= nowUtc && machineIds.Contains(t.MachineId))
            .GroupBy(t => new
            {
                t.MachineId,
                t.Timestamp.Year,
                t.Timestamp.Month,
                t.Timestamp.Day,
                t.Timestamp.Hour,
                Quarter = t.Timestamp.Minute / 15
            })
            .Select(g => new
            {
                g.Key.MachineId,
                Samples = g.Count(),
                AvgTemp = g.Average(x => x.Temperature),
                MaxTemp = g.Max(x => x.Temperature),
                AvgVib = g.Average(x => x.Vibration),
                MaxVib = g.Max(x => x.Vibration),
                AvgLatency = g.Average(x => (double?)x.NetworkLatencyMs)
            })
            .ToListAsync(ct);

        var buckets24hByMachine = tel24hRaw
            .GroupBy(x => x.MachineId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => new Bucket24h(
                    x.Samples,
                    x.AvgTemp.HasValue ? (double)x.AvgTemp.Value : null,
                    x.MaxTemp.HasValue ? (double)x.MaxTemp.Value : null,
                    x.AvgVib.HasValue ? (double)x.AvgVib.Value : null,
                    x.MaxVib.HasValue ? (double)x.MaxVib.Value : null,
                    x.AvgLatency)).ToList());

        // 2B. Recent 15m TelemetryRead aggregated into 1-minute buckets (max 15 rows/machine, detects sustained live stress)
        var tel15mRaw = await db.TelemetryRead.AsNoTracking()
            .Where(t => t.Timestamp >= from15m && t.Timestamp <= nowUtc && machineIds.Contains(t.MachineId))
            .GroupBy(t => new
            {
                t.MachineId,
                t.Timestamp.Year,
                t.Timestamp.Month,
                t.Timestamp.Day,
                t.Timestamp.Hour,
                t.Timestamp.Minute
            })
            .Select(g => new
            {
                g.Key.MachineId,
                Samples = g.Count(),
                AvgTemp = g.Average(x => x.Temperature),
                AvgVib = g.Average(x => x.Vibration)
            })
            .ToListAsync(ct);

        var buckets15mByMachine = tel15mRaw
            .GroupBy(x => x.MachineId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => new Bucket15m(
                    x.Samples,
                    x.AvgTemp.HasValue ? (double)x.AvgTemp.Value : null,
                    x.AvgVib.HasValue ? (double)x.AvgVib.Value : null)).ToList());

        // 2C. 7-day 1-hour TelemetryRead buckets for ONNX multi-day failure prediction (max 168 rows/machine)
        Dictionary<Guid, Dictionary<DateTime, BucketHourly7d>>? hourly7dByMachine = null;
        if (mlEngine?.IsAvailable == true)
        {
            var tel7dRaw = await db.TelemetryRead.AsNoTracking()
                .Where(t => t.Timestamp >= from7d && t.Timestamp <= nowUtc && machineIds.Contains(t.MachineId))
                .GroupBy(t => new
                {
                    t.MachineId,
                    t.Timestamp.Year,
                    t.Timestamp.Month,
                    t.Timestamp.Day,
                    t.Timestamp.Hour
                })
                .Select(g => new
                {
                    g.Key.MachineId,
                    g.Key.Year,
                    g.Key.Month,
                    g.Key.Day,
                    g.Key.Hour,
                    Samples = g.Count(),
                    AvgTemp = g.Average(x => (double?)x.Temperature),
                    MaxTemp = g.Max(x => (double?)x.Temperature),
                    AvgTempSq = g.Average(x => (double?)x.Temperature * (double?)x.Temperature),
                    AvgVib = g.Average(x => (double?)x.Vibration),
                    MaxVib = g.Max(x => (double?)x.Vibration),
                    AvgVibSq = g.Average(x => (double?)x.Vibration * (double?)x.Vibration),
                    AvgPower = g.Average(x => (double?)x.PowerLoadKw)
                })
                .ToListAsync(ct);

            hourly7dByMachine = tel7dRaw
                .GroupBy(x => x.MachineId)
                .ToDictionary(
                    g => g.Key,
                    g => g.ToDictionary(
                        x => new DateTime(x.Year, x.Month, x.Day, x.Hour, 0, 0, DateTimeKind.Utc),
                        x =>
                        {
                            var stdTemp = x.AvgTemp.HasValue && x.AvgTempSq.HasValue
                                ? Math.Sqrt(Math.Max(0.0, x.AvgTempSq.Value - x.AvgTemp.Value * x.AvgTemp.Value))
                                : 0.0;
                            var stdVib = x.AvgVib.HasValue && x.AvgVibSq.HasValue
                                ? Math.Sqrt(Math.Max(0.0, x.AvgVibSq.Value - x.AvgVib.Value * x.AvgVib.Value))
                                : 0.0;
                            return new BucketHourly7d(
                                new DateTime(x.Year, x.Month, x.Day, x.Hour, 0, 0, DateTimeKind.Utc),
                                x.Samples,
                                x.AvgTemp,
                                x.MaxTemp,
                                stdTemp,
                                x.AvgVib,
                                x.MaxVib,
                                stdVib,
                                x.AvgPower);
                        }));
        }

        // 3. Last 7d Incidents with timestamps for exponential recency decay (index-only via IX_Incidents_TriggeredAt_Id)
        var inc7dRaw = await db.Incidents.AsNoTracking()
            .Where(i => i.TriggeredAt >= from7d && i.TriggeredAt <= nowUtc && machineIds.Contains(i.MachineId))
            .Select(i => new { i.MachineId, i.Severity, i.TriggeredAt })
            .ToListAsync(ct);

        var inc7dMap = inc7dRaw
            .GroupBy(x => x.MachineId)
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var total = 0;
                    var critical = 0;
                    var weightedLoad = 0.0;
                    foreach (var row in g)
                    {
                        total++;
                        var isCrit = string.Equals(row.Severity, "Critical", StringComparison.OrdinalIgnoreCase);
                        if (isCrit) critical++;
                        var triggeredUtc = DateTime.SpecifyKind(row.TriggeredAt, DateTimeKind.Utc);
                        var ageDays = Math.Max(0.0, (nowUtc - triggeredUtc).TotalDays);
                        var decay = Math.Exp(-ageDays / 3.5);
                        weightedLoad += (isCrit ? 1.0 : 0.25) * decay;
                    }
                    return (Total: total, Critical: critical, WeightedLoad: weightedLoad);
                });

        var incHourlyByMachine = inc7dRaw
            .GroupBy(x => x.MachineId)
            .ToDictionary(
                g => g.Key,
                g => g.GroupBy(x =>
                    {
                        var utc = DateTime.SpecifyKind(x.TriggeredAt, DateTimeKind.Utc);
                        return new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc);
                    })
                    .ToDictionary(hg => hg.Key, hg => hg.Count()));

        // 4. Last 7d ProductionLogs scrap-rate signal (index-only via IX_ProductionLogs_Timestamp)
        var scrap7dMap = await db.ProductionLogs.AsNoTracking()
            .Where(p => p.Timestamp >= from7d && p.Timestamp <= nowUtc && machineIds.Contains(p.MachineId))
            .GroupBy(p => p.MachineId)
            .Select(g => new
            {
                MachineId = g.Key,
                Good = g.Sum(x => (long)x.GoodParts),
                Defective = g.Sum(x => (long)x.DefectiveParts)
            })
            .ToDictionaryAsync(x => x.MachineId, x => (x.Good, x.Defective), ct);

        // 5. Open work orders check (avoid scheduling duplicates & provide direct deep-link ID)
        var openWoRows = await db.WorkOrders.AsNoTracking()
            .Where(w => machineIds.Contains(w.MachineId) && w.Status != "Resolved" && (w.Type == "Predictive" || w.Type == "Critical"))
            .OrderByDescending(w => w.Type == "Critical")
            .ThenByDescending(w => w.CreatedAt)
            .Select(w => new { w.Id, w.MachineId })
            .ToListAsync(ct);
        var openWoByMachine = openWoRows
            .GroupBy(w => w.MachineId)
            .ToDictionary(g => g.Key, g => g.First().Id);

        // 6. Recently resolved work orders (lets EWMA jump quickly back up right after a completed repair)
        var recentResolvedRaw = await db.WorkOrders.AsNoTracking()
            .Where(w => machineIds.Contains(w.MachineId) && w.Status == "Resolved" && w.ResolvedAt != null && w.ResolvedAt >= from24h)
            .GroupBy(w => w.MachineId)
            .Select(g => new { MachineId = g.Key, LatestResolvedAt = g.Max(x => x.ResolvedAt!.Value) })
            .ToDictionaryAsync(x => x.MachineId, x => DateTime.SpecifyKind(x.LatestResolvedAt, DateTimeKind.Utc), ct);

        // 7. Latest stored MachinePredictions per machine for EWMA hysteresis & trend delta (strictly bounded)
        Dictionary<Guid, (int HealthScore, DateTime CalculatedAt)> latestStoredMap;
        if (db.Database.IsRelational())
        {
            var latestPerMachine = await db.MachinePredictions.AsNoTracking()
                .Where(p => machineIds.Contains(p.MachineId))
                .GroupBy(p => p.MachineId)
                .Select(g => g
                    .OrderByDescending(p => p.CalculatedAt)
                    .Select(p => new { p.MachineId, p.HealthScore, p.CalculatedAt })
                    .First())
                .ToListAsync(ct);

            latestStoredMap = latestPerMachine.ToDictionary(
                p => p.MachineId,
                p => (p.HealthScore, DateTime.SpecifyKind(p.CalculatedAt, DateTimeKind.Utc)));
        }
        else
        {
            var bounded = await db.MachinePredictions.AsNoTracking()
                .Where(p => machineIds.Contains(p.MachineId))
                .OrderByDescending(p => p.CalculatedAt)
                .Take(Math.Max(100, machineIds.Length * 5))
                .Select(p => new { p.MachineId, p.HealthScore, p.CalculatedAt })
                .ToListAsync(ct);

            latestStoredMap = bounded
                .GroupBy(p => p.MachineId)
                .ToDictionary(
                    g => g.Key,
                    g => (g.First().HealthScore, DateTime.SpecifyKind(g.First().CalculatedAt, DateTimeKind.Utc)));
        }

        var newSnapshots = persistSnapshot ? new List<MachinePrediction>(machines.Count) : null;
        var items = new List<PredictiveMachineItemDto>(machines.Count);

        foreach (var m in machines)
        {
            buckets24hByMachine.TryGetValue(m.Id, out var b24);
            buckets15mByMachine.TryGetValue(m.Id, out var b15);
            inc7dMap.TryGetValue(m.Id, out var inc);
            scrap7dMap.TryGetValue(m.Id, out var scrap);
            thresholdLookup.TryGetValue(m.Id, out var mThresh);
            var hasPrevPred = latestStoredMap.TryGetValue(m.Id, out var prevPred);

            var (normTemp, warnTemp, critTemp, baseVib, warnVib, critVib, normPower) =
                ResolveEnvelope(m.SimNormTemp, m.SimBaseVib, m.SimNormPower, m.StaticProperties, mThresh);

            // Pillar 1: Normalized Time-in-Zone Exposure (24h 15m-buckets + >=2min sustained 15m-window)
            var (thermalPenalty, tempUtil) = ComputeExposurePenalty(
                b24, b15, normTemp, warnTemp, critTemp,
                b => (b.Samples, b.AvgTemp, b.MaxTemp),
                b => (b.Samples, b.AvgTemp));

            var (vibPenalty, vibUtil) = ComputeExposurePenalty(
                b24, b15, baseVib, warnVib, critVib,
                b => (b.Samples, b.AvgVib, b.MaxVib),
                b => (b.Samples, b.AvgVib));

            // Pillar 2: Long-term mechanical wear (monotonic lifecycle hours + simulation wear, smooth convex curve)
            var lifecycleWearPct = Math.Clamp(m.TotalOperatingHours / OverhaulCycleHours * 100.0, 0.0, 100.0);
            var simWearPct = m.SimWear.HasValue && m.SimWear.Value > 0.001
                ? Math.Clamp(m.SimWear.Value * 100.0, 0.0, 100.0)
                : 0.0;
            var effectiveWearPct = Math.Round(Math.Max(lifecycleWearPct, simWearPct), 1);
            var wearPenalty = 24.0 * Math.Pow(effectiveWearPct / 100.0, 1.55);

            // Pillar 3: Time-decayed 7d incident reliability + 7d scrap-rate drift + telemetry latency
            var incidentPenalty = 18.0 * (1.0 - Math.Exp(-inc.WeightedLoad / 2.8));

            var qualityPenalty = 0.0;
            double? scrapRatePct = null;
            var totalParts7d = scrap.Good + scrap.Defective;
            if (totalParts7d >= 50)
            {
                var rate = (double)scrap.Defective / totalParts7d;
                scrapRatePct = Math.Round(rate * 100.0, 2);
                if (rate > 0.015)
                {
                    qualityPenalty = Math.Clamp((rate - 0.015) * 120.0, 0.0, 6.0);
                }
            }

            var avgLatency = ComputeWeightedAvgLatency(b24);
            var latencyPenalty = avgLatency > 80.0 ? Math.Min(6.0, (avgLatency - 80.0) * 0.05) : 0.0;

            // Pillar 4: Hard fault penalty ONLY for Error / Maintenance (NO discontinuous step penalty for Warning!)
            var statusPenalty = m.Status switch
            {
                MachineStatus.Error => 18.0,
                MachineStatus.Maintenance => 4.0,
                _ => 0.0
            };

            var rawTargetScore = Math.Clamp(
                100.0 - thermalPenalty - vibPenalty - wearPenalty - incidentPenalty - qualityPenalty - latencyPenalty - statusPenalty,
                5.0,
                100.0);

            // Layer 2: Asymmetric EWMA temporal smoothing & hysteresis against latest saved snapshot
            var effectiveScore = rawTargetScore;
            if (hasPrevPred)
            {
                var ageMinutes = (nowUtc - prevPred.CalculatedAt).TotalMinutes;
                var repairedSinceSnapshot = recentResolvedRaw.TryGetValue(m.Id, out var resolvedAt) &&
                                            resolvedAt > prevPred.CalculatedAt;

                if (ageMinutes >= 0.0 &&
                    ageMinutes <= EwmaMaxSnapshotAgeMinutes &&
                    m.Status != MachineStatus.Error &&
                    !repairedSinceSnapshot)
                {
                    var isDegrading = rawTargetScore < prevPred.HealthScore;
                    var alpha = isDegrading
                        ? Math.Clamp(ageMinutes / 20.0, 0.15, 0.70)
                        : Math.Clamp(ageMinutes / 35.0, 0.08, 0.50);

                    var blended = prevPred.HealthScore + alpha * (rawTargetScore - prevPred.HealthScore);

                    // Prevent sudden multi-point jitter across rapid polling refreshes (< 5 min since last snapshot)
                    if (ageMinutes < 5.0)
                    {
                        var maxStep = 3.0;
                        blended = Math.Clamp(blended, prevPred.HealthScore - maxStep, prevPred.HealthScore + maxStep);
                    }

                    effectiveScore = Math.Clamp(blended, 5.0, 100.0);
                }
            }

            var healthScore = (int)Math.Round(effectiveScore);
            var riskLevel = healthScore < 50 ? "Critical" : healthScore < 75 ? "AtRisk" : "Healthy";

            var (component, driver) = ResolveComponentAndDriver(
                healthScore,
                thermalPenalty,
                vibPenalty,
                wearPenalty,
                incidentPenalty + qualityPenalty,
                latencyPenalty,
                tempUtil,
                vibUtil,
                effectiveWearPct,
                inc.Critical,
                scrapRatePct,
                m.TotalOperatingHours);

            // Estimate Remaining Useful Life (RUL in hours) from long-term overhaul cycle & heuristic health
            var baseRul = Math.Max(24.0, OverhaulCycleHours - m.TotalOperatingHours);
            var healthFactor = Math.Pow(healthScore / 100.0, 2.2);
            var rulHours = m.Status == MachineStatus.Error
                ? Math.Max(4, (int)Math.Round(healthScore * 0.5))
                : Math.Clamp((int)Math.Round(baseRul * healthFactor), 12, 4_500);

            // Layer 3: ONNX Deep Learning 7-day multi-horizon forecast (runs in ~1ms on CPU)
            MlFailurePrediction? mlPred = null;
            if (mlEngine?.IsAvailable == true)
            {
                Dictionary<DateTime, BucketHourly7d>? hourlyMap = null;
                hourly7dByMachine?.TryGetValue(m.Id, out hourlyMap);
                incHourlyByMachine.TryGetValue(m.Id, out var incHourMap);
                mlPred = EvaluateOnnxForMachine(
                    mlEngine,
                    hourlyMap,
                    incHourMap,
                    nowUtc,
                    new MachineNormalizationBaselines(normTemp, warnTemp, critTemp, baseVib, warnVib, critVib, normPower),
                    effectiveWearPct / 100.0);

                // Fuse active ONNX degradation forecasts into unified HealthScore, RiskLevel, and RUL
                // so Est. Time to Service and Health Score never contradict an imminent neural failure alert.
                if (mlPred.Status == "Active" && mlPred.PredictedRulHours.HasValue)
                {
                    var crit24Pct = (mlEngine.Metadata?.Thresholds.Critical24h ?? 0.45) * 100.0;
                    var warn72Pct = (mlEngine.Metadata?.Thresholds.AtRisk72h ?? 0.35) * 100.0;
                    var r24 = mlPred.FailureRisk24hPercent ?? 0.0;
                    var r72 = mlPred.FailureRisk72hPercent ?? 0.0;

                    int? mlHealthCap = null;
                    if (r24 >= crit24Pct)
                    {
                        mlHealthCap = (int)Math.Round(Math.Clamp(60.0 - (r24 - crit24Pct) * 0.65, 18.0, 58.0));
                    }
                    else if (r72 >= warn72Pct)
                    {
                        mlHealthCap = (int)Math.Round(Math.Clamp(74.0 - (r72 - warn72Pct) * 0.35, 52.0, 74.0));
                    }

                    if (mlHealthCap.HasValue && mlHealthCap.Value < healthScore)
                    {
                        healthScore = mlHealthCap.Value;
                        riskLevel = healthScore < 50 ? "Critical" : healthScore < 75 ? "AtRisk" : "Healthy";

                        if (string.Equals(component, "All Subsystems Nominal", StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(mlPred.PredictedFaultClass) &&
                            !string.Equals(mlPred.PredictedFaultClass, "Healthy", StringComparison.OrdinalIgnoreCase))
                        {
                            component = mlPred.PredictedFaultClass switch
                            {
                                "ThermalDegradation" => "Cooling & Thermal System",
                                "BearingVibration" => "Spindle / Drive Bearings",
                                "MechanicalOverload" => "Drive Train & Mechanical Wear",
                                _ => component
                            };
                            if (!string.IsNullOrWhiteSpace(mlPred.PrimaryDriver))
                            {
                                driver = mlPred.PrimaryDriver;
                            }
                        }
                    }

                    rulHours = Math.Min(rulHours, mlPred.PredictedRulHours.Value);
                }
            }

            int? prevScore = hasPrevPred ? prevPred.HealthScore : null;
            int? delta = prevScore.HasValue ? healthScore - prevScore.Value : null;
            var calcAt = persistSnapshot ? nowUtc : (hasPrevPred ? prevPred.CalculatedAt : nowUtc);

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

            var hasOpenWo = openWoByMachine.TryGetValue(m.Id, out var openWoId);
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
                hasOpenWo,
                calcAt,
                hasOpenWo ? openWoId : null,
                mlPred?.FailureRisk24hPercent,
                mlPred?.FailureRisk72hPercent,
                mlPred?.PredictedRulHours,
                mlPred?.PredictedFaultClass,
                mlPred?.PrimaryDriver,
                mlPred?.ModelVersion,
                mlPred?.Status,
                mlPred?.ObservedHours));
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
            : latestStoredMap.Count > 0
                ? latestStoredMap.Values.Max(v => v.CalculatedAt)
                : (DateTime?)null;

        return new PredictiveHealthOverviewDto(
            new PredictiveSummaryDto(
                avgHealth,
                criticalCount,
                atRiskCount,
                healthyCount,
                lowestRul?.RemainingUsefulLifeHours,
                lowestRul?.MachineName,
                lastCalculated,
                mlEngine?.IsAvailable == true ? mlEngine.Metadata?.ModelVersion : null,
                mlEngine?.IsAvailable == true ? mlEngine.Metadata?.Metrics?.TestPrAuc24h : null),
            componentRisks,
            ordered,
            nowUtc);
    }

    private static MlFailurePrediction EvaluateOnnxForMachine(
        IFailurePredictionEngine mlEngine,
        Dictionary<DateTime, BucketHourly7d>? hourlyMap,
        Dictionary<DateTime, int>? incHourMap,
        DateTime nowUtc,
        MachineNormalizationBaselines baselines,
        double currentWear)
    {
        var seqLen = mlEngine.Metadata?.SequenceLength ?? 168;
        var currentHour = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, nowUtc.Hour, 0, 0, DateTimeKind.Utc);
        var startHour = currentHour.AddHours(-(seqLen - 1));
        var observedHours = hourlyMap?.Count ?? 0;

        if (observedHours == 0)
        {
            return mlEngine.PredictFromHourlyBuckets(Array.Empty<HourlyBucketFeatureInput>(), baselines, 0);
        }

        var timeline = new List<HourlyBucketFeatureInput>(seqLen);
        var wearStart = Math.Max(0.0, currentWear - 0.04);

        var lastAvgTemp = baselines.NormTemp + 10.0 * wearStart;
        var lastMaxTemp = lastAvgTemp + 0.8;
        var lastStdTemp = 0.5;
        var lastAvgVib = baselines.BaseVib * (1.0 + wearStart);
        var lastMaxVib = lastAvgVib + 0.1;
        var lastStdVib = 0.08;
        var lastAvgPower = baselines.NormPower * (1.0 + 0.10 * wearStart);

        for (var i = 0; i < seqLen; i++)
        {
            var hour = startHour.AddHours(i);
            var hourWear = Math.Clamp(wearStart + (currentWear - wearStart) * ((double)i / Math.Max(1, seqLen - 1)), 0.0, 1.0);
            var incCount = incHourMap != null && incHourMap.TryGetValue(hour, out var c) ? c : 0;

            if (hourlyMap != null && hourlyMap.TryGetValue(hour, out var b) && b.Samples > 0)
            {
                var avgT = b.AvgTemp ?? lastAvgTemp;
                var maxT = b.MaxTemp ?? avgT;
                var avgV = b.AvgVib ?? lastAvgVib;
                var maxV = b.MaxVib ?? avgV;
                var avgP = b.AvgPower ?? lastAvgPower;

                // Estimate fraction of readings exceeding Warning threshold in this hour
                var warnRatio = 0.0;
                if (avgT >= baselines.WarnTemp || avgV >= baselines.WarnVib)
                {
                    warnRatio = 1.0;
                }
                else if (maxT >= baselines.WarnTemp || maxV >= baselines.WarnVib)
                {
                    var tFrac = maxT > avgT ? Math.Clamp((maxT - baselines.WarnTemp) / Math.Max(0.5, maxT - avgT), 0.15, 0.85) : 0.35;
                    var vFrac = maxV > avgV ? Math.Clamp((maxV - baselines.WarnVib) / Math.Max(0.1, maxV - avgV), 0.15, 0.85) : 0.35;
                    warnRatio = Math.Max(maxT >= baselines.WarnTemp ? tFrac : 0.0, maxV >= baselines.WarnVib ? vFrac : 0.0);
                }

                timeline.Add(new HourlyBucketFeatureInput(
                    avgT, maxT, b.StdTemp, avgV, maxV, b.StdVib, avgP, warnRatio, incCount, hourWear));

                lastAvgTemp = avgT;
                lastMaxTemp = maxT;
                lastStdTemp = b.StdTemp;
                lastAvgVib = avgV;
                lastMaxVib = maxV;
                lastStdVib = b.StdVib;
                lastAvgPower = avgP;
            }
            else
            {
                // Carry forward nominal/last-known steady state for missing hours
                timeline.Add(new HourlyBucketFeatureInput(
                    lastAvgTemp, lastMaxTemp, lastStdTemp, lastAvgVib, lastMaxVib, lastStdVib, lastAvgPower, 0.0, incCount, hourWear));
            }
        }

        return mlEngine.PredictFromHourlyBuckets(timeline, baselines, observedHours);
    }

    private static (double NormTemp, double WarnTemp, double CritTemp, double BaseVib, double WarnVib, double CritVib, double NormPower) ResolveEnvelope(
        double? simNormTemp,
        double? simBaseVib,
        double? simNormPower,
        string? staticProperties,
        Dictionary<string, (double Warn, double Crit)>? thresholds)
    {
        double? jsonNormTemp = null;
        double? jsonBaseVib = null;
        double? jsonNormPower = null;

        if (!string.IsNullOrWhiteSpace(staticProperties))
        {
            try
            {
                using var doc = JsonDocument.Parse(staticProperties);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("NormTemp", out var tp) && tp.TryGetDouble(out var tv) && double.IsFinite(tv))
                        jsonNormTemp = tv;
                    if (doc.RootElement.TryGetProperty("BaseVib", out var vp) && vp.TryGetDouble(out var vv) && double.IsFinite(vv))
                        jsonBaseVib = vv;
                    if (doc.RootElement.TryGetProperty("NormPower", out var pp) && pp.TryGetDouble(out var pv) && double.IsFinite(pv))
                        jsonNormPower = pv;
                }
            }
            catch (JsonException)
            {
                // Ignore malformed legacy metadata
            }
        }

        (double Warn, double Crit) tt = default;
        var hasTempThresh = thresholds != null && thresholds.TryGetValue("Temperature", out tt) && tt.Crit > 0;
        var warnTemp = hasTempThresh ? tt.Warn : (simNormTemp ?? jsonNormTemp ?? 55.0) + 15.0;
        var critTemp = hasTempThresh ? tt.Crit : warnTemp + 15.0;
        var normTemp = simNormTemp ?? jsonNormTemp ?? Math.Max(20.0, warnTemp - 15.0);
        critTemp = Math.Max(critTemp, warnTemp + 1.0);
        normTemp = Math.Min(normTemp, warnTemp - 1.0);

        (double Warn, double Crit) tvt = default;
        var hasVibThresh = thresholds != null && thresholds.TryGetValue("Vibration", out tvt) && tvt.Crit > 0;
        var warnVib = hasVibThresh ? tvt.Warn : (simBaseVib ?? jsonBaseVib ?? 2.0) + 2.0;
        var critVib = hasVibThresh ? tvt.Crit : warnVib + 2.0;
        var baseVib = simBaseVib ?? jsonBaseVib ?? Math.Max(0.1, warnVib * 0.45);
        critVib = Math.Max(critVib, warnVib + 0.5);
        baseVib = Math.Min(baseVib, warnVib - 0.5);

        var normPower = simNormPower ?? jsonNormPower ?? 15.0;
        if (normPower <= 0) normPower = 15.0;

        return (normTemp, warnTemp, critTemp, baseVib, warnVib, critVib, normPower);
    }

    private static (double Penalty, double? SustainedUtilPct) ComputeExposurePenalty(
        List<Bucket24h>? buckets24h,
        List<Bucket15m>? buckets15m,
        double norm,
        double warn,
        double crit,
        Func<Bucket24h, (int Samples, double? Avg, double? Max)> select24h,
        Func<Bucket15m, (int Samples, double? Avg)> select15m)
    {
        if (buckets24h is null || buckets24h.Count == 0)
        {
            return (0.0, null);
        }

        var warnToCrit = Math.Max(0.5, crit - warn);
        var normToWarn = Math.Max(0.5, warn - norm);
        var totalSamples = 0L;
        var warnDoseWeighted = 0.0;
        var critDoseWeighted = 0.0;
        double? highestBucketAvg = null;

        foreach (var b in buckets24h)
        {
            var (samples, avg, max) = select24h(b);
            if (!avg.HasValue || samples <= 0) continue;

            totalSamples += samples;
            if (!highestBucketAvg.HasValue || avg.Value > highestBucketAvg.Value)
            {
                highestBucketAvg = avg.Value;
            }

            double wWeight;
            if (avg.Value >= crit)
            {
                wWeight = 1.0;
            }
            else if (avg.Value >= warn)
            {
                var frac = Math.Clamp((avg.Value - warn) / warnToCrit, 0.0, 1.0);
                wWeight = 0.45 + 0.55 * frac;
            }
            else if (avg.Value >= norm + 0.80 * normToWarn)
            {
                var approach = Math.Clamp((avg.Value - (norm + 0.80 * normToWarn)) / (0.20 * normToWarn), 0.0, 1.0);
                wWeight = 0.12 * approach;
            }
            else
            {
                wWeight = 0.0;
            }

            double cWeight;
            if (avg.Value >= crit)
            {
                cWeight = Math.Clamp(1.0 + 0.25 * ((avg.Value - crit) / warnToCrit), 1.0, 1.25);
            }
            else if (max.HasValue && max.Value >= crit && avg.Value >= warn)
            {
                cWeight = 0.20;
            }
            else
            {
                cWeight = 0.0;
            }

            warnDoseWeighted += samples * wWeight;
            critDoseWeighted += samples * cWeight;
        }

        if (totalSamples == 0)
        {
            return (0.0, null);
        }

        var warnDose24h = Math.Clamp(warnDoseWeighted / totalSamples, 0.0, 1.0);
        var critDose24h = Math.Clamp(critDoseWeighted / totalSamples, 0.0, 1.0);

        var longTermPenalty = Math.Min(
            30.0,
            22.0 * Math.Pow(warnDose24h, 0.72) + 16.0 * Math.Pow(critDose24h, 0.65));

        // Short-term sustained live exposure (last 15 minutes): requires >= 2 elevated minutes to eliminate transient jitter
        var shortTermPenalty = 0.0;
        if (buckets15m is { Count: > 0 })
        {
            var elevatedMinutes = 0;
            var criticalMinutes = 0;
            var excessSum = 0.0;

            foreach (var b in buckets15m)
            {
                var (samples, avg) = select15m(b);
                if (!avg.HasValue || samples <= 0) continue;

                if (avg.Value >= crit)
                {
                    criticalMinutes++;
                    elevatedMinutes++;
                    excessSum += 1.0 + Math.Clamp((avg.Value - crit) / warnToCrit, 0.0, 0.4);
                }
                else if (avg.Value >= warn)
                {
                    elevatedMinutes++;
                    excessSum += Math.Clamp((avg.Value - warn) / warnToCrit, 0.0, 1.0);
                }
            }

            if (elevatedMinutes >= 2 || criticalMinutes >= 1)
            {
                var avgExcess = elevatedMinutes > 0 ? excessSum / elevatedMinutes : 0.0;
                var sustainedFrac = elevatedMinutes >= 2 ? Math.Clamp((elevatedMinutes - 1) / 14.0, 0.0, 1.0) : 0.0;
                var critFrac = Math.Clamp(criticalMinutes / 8.0, 0.0, 1.0);
                shortTermPenalty = Math.Min(
                    18.0,
                    12.0 * sustainedFrac * Math.Clamp(0.4 + 0.6 * avgExcess, 0.4, 1.2) + 10.0 * critFrac);
            }
        }

        var totalPenalty = Math.Min(38.0, longTermPenalty + shortTermPenalty);
        double? utilPct = highestBucketAvg.HasValue && crit > 0
            ? Math.Round(highestBucketAvg.Value / crit * 100.0, 1)
            : null;

        return (totalPenalty, utilPct);
    }

    private static double ComputeWeightedAvgLatency(List<Bucket24h>? buckets)
    {
        if (buckets is null || buckets.Count == 0) return 0.0;
        var sum = 0.0;
        var weight = 0L;
        foreach (var b in buckets)
        {
            if (b.AvgLatency.HasValue && b.Samples > 0)
            {
                sum += b.AvgLatency.Value * b.Samples;
                weight += b.Samples;
            }
        }
        return weight > 0 ? sum / weight : 0.0;
    }

    private static (string Component, string Driver) ResolveComponentAndDriver(
        int healthScore,
        double thermalPenalty,
        double vibPenalty,
        double wearPenalty,
        double reliabilityPenalty,
        double latencyPenalty,
        double? tempUtil,
        double? vibUtil,
        double wearPct,
        int critIncidents,
        double? scrapRatePct,
        double operatingHours)
    {
        if (healthScore >= 82)
        {
            return ("Nominal — No Imminent Risk", $"Operating within safe envelope ({operatingHours:F0}h runtime)");
        }

        var reliabilityDriver = critIncidents > 0
            ? $"{critIncidents} critical faults in last 7 days"
            : scrapRatePct is > 1.5
                ? $"Elevated 7d scrap rate ({scrapRatePct:F1}%) indicating tooling drift"
                : "Elevated recurring alert frequency (7d)";

        var candidates = new[]
        {
            (Score: thermalPenalty, Comp: "Thermal Loop & Cooling", Driver: $"Sustained thermal exposure ({tempUtil?.ToString("F0") ?? ">80"}% of critical envelope)"),
            (Score: vibPenalty, Comp: "Spindle Bearing & Drive", Driver: $"Sustained vibration exposure ({vibUtil?.ToString("F0") ?? ">80"}% of critical envelope)"),
            (Score: wearPenalty, Comp: "Scheduled Overhaul Kit", Driver: $"Mechanical wear at {wearPct:F0}% ({operatingHours:F0}h operating hours)"),
            (Score: reliabilityPenalty, Comp: "Control & Power Stage", Driver: reliabilityDriver),
            (Score: latencyPenalty, Comp: "PLC / Sensor Telemetry Bus", Driver: "Elevated telemetry network latency (>80 ms)")
        };

        var top = candidates.OrderByDescending(c => c.Score).First();
        return top.Score > 1
            ? (top.Comp, top.Driver)
            : ("Preventive Inspection", $"Routine wear check recommended ({operatingHours:F0}h)");
    }
}
