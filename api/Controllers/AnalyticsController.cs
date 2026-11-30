using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SmartFactoryCMMS.Api.Configuration;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Services.Abstract;

namespace SmartFactoryCMMS.Api.Controllers;

[ApiController]
[Authorize(Roles = "SuperAdmin,HallAdmin,Technician")]
[Route("api/analytics")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AnalyticsController(
    ApplicationDbContext db,
    IUserContext user,
    IMemoryCache? cache = null,
    IOptions<SimulationOptions>? simulationOptions = null) : ControllerBase
{
    private const double PlannedShiftSeconds = 28_800.0; // 8-hour shift baseline for Availability
    private const double OverhaulCycleHours = 8_000.0;   // Standard industrial overhaul interval for lifecycle wear estimate
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ManualRefreshCooldown = TimeSpan.FromSeconds(10);

    private int SampleIntervalSeconds =>
        Math.Clamp(simulationOptions?.Value.HistorySampleIntervalSeconds ?? 5, 1, 300);

    private bool HasAccess() =>
        user.IsAuthenticated &&
        (user.IsSuperAdmin || (user.Role is UserRole.HallAdmin or UserRole.Technician && user.FactoryHallId is not null));

    [HttpGet]
    [EnableRateLimiting("heavy-reports")]
    public async Task<ActionResult<AnalyticsOverviewDto>> GetOverview(
        [FromQuery] string? range = "30d",
        [FromQuery] Guid? factoryHallId = null,
        [FromQuery] bool refresh = false,
        CancellationToken ct = default)
    {
        if (!HasAccess()) return Forbid();
        if (!user.IsSuperAdmin && factoryHallId.HasValue && factoryHallId != user.FactoryHallId)
        {
            return NotFound(new { message = "Factory hall not found." });
        }

        var (normalizedRange, days) = ParseBoundedRange(range);
        var effectiveHallId = user.IsSuperAdmin ? factoryHallId : user.FactoryHallId;

        // Only admins may bypass cache, and manual refreshes are throttled per scope to prevent DB DoS
        var allowRefresh = refresh && (user.IsSuperAdmin || user.IsHallAdmin);
        var overview = await GetOrBuildCachedOverviewAsync(normalizedRange, days, effectiveHallId, allowRefresh, ct);

        return Ok(overview);
    }

    [HttpGet("export")]
    [EnableRateLimiting("heavy-reports")]
    public async Task<IActionResult> ExportCsv(
        [FromQuery] string? range = "30d",
        [FromQuery] Guid? factoryHallId = null,
        CancellationToken ct = default)
    {
        if (!HasAccess()) return Forbid();
        if (!user.IsSuperAdmin && factoryHallId.HasValue && factoryHallId != user.FactoryHallId)
        {
            return NotFound(new { message = "Factory hall not found." });
        }

        var (normalizedRange, days) = ParseBoundedRange(range);
        var effectiveHallId = user.IsSuperAdmin ? factoryHallId : user.FactoryHallId;
        var data = await GetOrBuildCachedOverviewAsync(normalizedRange, days, effectiveHallId, allowRefresh: false, ct);

        var sb = new StringBuilder(4096);
        sb.AppendLine("SmartFactory CMMS - Analytics & Production Report");
        sb.AppendLine($"Range,{Csv(data.Range)},From UTC,{Csv(data.FromUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))},To UTC,{Csv(data.ToUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))}");
        sb.AppendLine();

        sb.AppendLine("KPI,Value");
        sb.AppendLine($"Estimated Energy Used (kWh),{data.Kpis.EstimatedEnergyKwh.ToString("F1", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"Avg Power per Machine (kW),{(data.Kpis.AvgMachinePowerKw.HasValue ? data.Kpis.AvgMachinePowerKw.Value.ToString("F1", CultureInfo.InvariantCulture) : "N/A")}");
        sb.AppendLine($"Produced in Window (Good Parts),{data.Kpis.WindowGoodParts}");
        sb.AppendLine($"All-Time Finished Line Units,{data.Kpis.AllTimeFinishedUnits}");
        sb.AppendLine($"OEE (%),{(data.Kpis.HasProductionLogs ? data.Kpis.OeePercent.ToString("F1", CultureInfo.InvariantCulture) : "N/A")}");
        sb.AppendLine($"Availability (%),{(data.Kpis.HasProductionLogs ? data.Kpis.AvailabilityPercent.ToString("F1", CultureInfo.InvariantCulture) : "N/A")}");
        sb.AppendLine($"Performance (%),{(data.Kpis.HasProductionLogs ? data.Kpis.PerformancePercent.ToString("F1", CultureInfo.InvariantCulture) : "N/A")}");
        sb.AppendLine($"Quality (%),{(data.Kpis.HasProductionLogs ? data.Kpis.QualityPercent.ToString("F1", CultureInfo.InvariantCulture) : "N/A")}");
        sb.AppendLine($"Total Incidents,{data.Kpis.TotalIncidentsCount}");
        sb.AppendLine($"Critical Incidents,{data.Kpis.CriticalIncidentsCount}");
        sb.AppendLine($"MTTR (Hours),{(data.Kpis.MttrHours.HasValue ? data.Kpis.MttrHours.Value.ToString("F1", CultureInfo.InvariantCulture) : "N/A")}");
        sb.AppendLine($"Proactive Maintenance (%),{data.Kpis.ProactiveMaintenancePercent.ToString("F1", CultureInfo.InvariantCulture)}");
        sb.AppendLine();

        sb.AppendLine("Production Line,Hall,Product,SKU,Status,Stations,Finished Units (All-Time),Window Good Parts,Window OEE (%),Bottleneck Station,Bottleneck Cycle (s),Est. Energy (kWh)");
        foreach (var l in data.ProductionLines)
        {
            sb.AppendLine(string.Join(',',
                Csv(l.LineName),
                Csv(l.FactoryHallName),
                Csv(l.ProductName ?? ""),
                Csv(l.ProductSku ?? ""),
                Csv(l.LineStatus),
                l.StationCount.ToString(CultureInfo.InvariantCulture),
                l.FinishedUnitsAllTime.ToString(CultureInfo.InvariantCulture),
                l.WindowGoodParts.ToString(CultureInfo.InvariantCulture),
                l.WindowOeePercent.HasValue ? l.WindowOeePercent.Value.ToString("F1", CultureInfo.InvariantCulture) : "",
                Csv(l.BottleneckMachineName ?? ""),
                l.BottleneckCycleSeconds.ToString("F1", CultureInfo.InvariantCulture),
                l.EstimatedEnergyKwh.ToString("F1", CultureInfo.InvariantCulture)));
        }

        sb.AppendLine();
        sb.AppendLine("Machine,Serial,Category,Hall,Line,Operating Hours,Wear (%),Wear Source,Total Produced,Est. Energy (kWh),Incidents,Critical Incidents");
        foreach (var m in data.WearProfiles)
        {
            sb.AppendLine(string.Join(',',
                Csv(m.MachineName),
                Csv(m.SerialNumber ?? ""),
                Csv(m.Category),
                Csv(m.FactoryHallName),
                Csv(m.ProductionLineName ?? "Utility"),
                m.OperatingHours.ToString("F1", CultureInfo.InvariantCulture),
                m.WearPercent.ToString("F1", CultureInfo.InvariantCulture),
                Csv(m.WearSource),
                m.TotalProduced.ToString(CultureInfo.InvariantCulture),
                m.EstimatedEnergyKwh.ToString("F1", CultureInfo.InvariantCulture),
                m.IncidentCount.ToString(CultureInfo.InvariantCulture),
                m.CriticalIncidentCount.ToString(CultureInfo.InvariantCulture)));
        }

        Response.Headers["X-Content-Type-Options"] = "nosniff";
        var fileName = $"smartfactory-analytics-{normalizedRange}-{data.ToUtc:yyyyMMdd}.csv";
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }

    private async Task<AnalyticsOverviewDto> GetOrBuildCachedOverviewAsync(
        string normalizedRange,
        int days,
        Guid? effectiveHallId,
        bool allowRefresh,
        CancellationToken ct)
    {
        var scopeKey = $"{normalizedRange}:{(effectiveHallId?.ToString("N") ?? "all")}";
        var cacheKey = $"analytics:v3:{scopeKey}";
        var refreshCooldownKey = $"analytics:v3:refresh-cd:{scopeKey}";

        var bypassCache = allowRefresh && (cache is null || !cache.TryGetValue(refreshCooldownKey, out _));
        if (!bypassCache && cache is not null && cache.TryGetValue(cacheKey, out AnalyticsOverviewDto? cached) && cached is not null)
        {
            return cached;
        }

        var overview = await BuildOverviewAsync(normalizedRange, days, effectiveHallId, ct);

        if (cache is not null)
        {
            cache.Set(cacheKey, overview, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = CacheTtl
            });
            if (bypassCache)
            {
                cache.Set(refreshCooldownKey, true, ManualRefreshCooldown);
            }
        }

        return overview;
    }

    private async Task<AnalyticsOverviewDto> BuildOverviewAsync(
        string normalizedRange,
        int days,
        Guid? effectiveHallId,
        CancellationToken ct)
    {
        if (db.Database.IsRelational())
        {
            db.Database.SetCommandTimeout(30);
        }

        var nowUtc = DateTime.UtcNow;
        var fromUtc = nowUtc.Date.AddDays(-(days - 1));
        var sampleIntervalSec = SampleIntervalSeconds;
        var hoursPerSample = sampleIntervalSec / 3600.0;

        // 1. Preload active machines & lines in scope (~20 rows)
        var machinesQuery = db.Machines.AsNoTracking().Where(m => m.IsActive);
        if (effectiveHallId.HasValue)
        {
            var hallId = effectiveHallId.Value;
            machinesQuery = machinesQuery.Where(m => m.FactoryHallId == hallId);
        }

        var machineMeta = await machinesQuery
            .Select(m => new
            {
                m.Id,
                m.Name,
                m.SerialNumber,
                m.Category,
                m.Status,
                m.TotalOperatingHours,
                m.TotalProduced,
                m.CycleTimeSeconds,
                m.OrderInLine,
                m.ProductionLineId,
                FactoryHallName = m.FactoryHall.Name,
                ProductionLineName = m.ProductionLine != null ? m.ProductionLine.Name : null,
                SimWear = m.SimulationCheckpoint != null ? (double?)m.SimulationCheckpoint.Wear : null
            })
            .ToDictionaryAsync(m => m.Id, ct);

        if (machineMeta.Count == 0)
        {
            return new AnalyticsOverviewDto(
                normalizedRange,
                fromUtc,
                nowUtc,
                new AnalyticsKpiSummaryDto(0, null, 0, sampleIntervalSec, 0, 0, 0, 0, false, 0, 0, 0, 0, null, 0, 0, 0, 0, 0, 0),
                Array.Empty<AnalyticsDailyTrendDto>(),
                Array.Empty<AnalyticsHeatmapCellDto>(),
                Array.Empty<AnalyticsLineOutputDto>(),
                Array.Empty<AnalyticsWearPointDto>(),
                Array.Empty<AnalyticsCategoryEnergyDto>(),
                Array.Empty<AnalyticsShiftMetricDto>(),
                nowUtc);
        }

        var linesQuery = db.ProductionLines.AsNoTracking();
        if (effectiveHallId.HasValue)
        {
            var hallId = effectiveHallId.Value;
            linesQuery = linesQuery.Where(l => l.FactoryHallId == hallId);
        }

        var lineMeta = await linesQuery
            .OrderBy(l => l.OrderInHall)
            .ThenBy(l => l.Name)
            .Select(l => new
            {
                l.Id,
                l.Name,
                l.Status,
                FactoryHallName = l.FactoryHall.Name,
                ProductName = l.CurrentProduct != null ? l.CurrentProduct.Name : null,
                ProductSku = l.CurrentProduct != null ? l.CurrentProduct.SKUNumber : null
            })
            .ToListAsync(ct);

        var accessibleIds = machineMeta.Keys.ToArray();
        var needsMachineFilter = effectiveHallId.HasValue || await db.Machines.AsNoTracking().AnyAsync(m => !m.IsActive, ct);

        // 2. ProductionLogs SQL aggregations (Index-Only via IX_ProductionLogs_Timestamp)
        var prodBase = db.ProductionLogs.AsNoTracking()
            .Where(p => p.Timestamp >= fromUtc && p.Timestamp <= nowUtc);
        if (needsMachineFilter)
        {
            prodBase = prodBase.Where(p => accessibleIds.Contains(p.MachineId));
        }

        var dailyProdRaw = await prodBase
            .GroupBy(p => new { p.Timestamp.Year, p.Timestamp.Month, p.Timestamp.Day })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                LogCount = g.Count(),
                GoodParts = g.Sum(x => (long)x.GoodParts),
                DefectiveParts = g.Sum(x => (long)x.DefectiveParts),
                ActiveSeconds = g.Sum(x => (long)x.ActiveOperatingSeconds),
                IdealCycleSum = g.Sum(x => x.IdealCycleTimeSeconds > 0 && x.AverageCycleTimeSeconds > 0 ? x.IdealCycleTimeSeconds.Value : 0m),
                ActualCycleSum = g.Sum(x => x.IdealCycleTimeSeconds > 0 && x.AverageCycleTimeSeconds > 0 ? x.AverageCycleTimeSeconds.Value : 0m)
            })
            .ToListAsync(ct);

        var assetProdRaw = await prodBase
            .GroupBy(p => p.MachineId)
            .Select(g => new
            {
                MachineId = g.Key,
                LogCount = g.Count(),
                GoodParts = g.Sum(x => (long)x.GoodParts),
                DefectiveParts = g.Sum(x => (long)x.DefectiveParts),
                ActiveSeconds = g.Sum(x => (long)x.ActiveOperatingSeconds),
                IdealCycleSum = g.Sum(x => x.IdealCycleTimeSeconds > 0 && x.AverageCycleTimeSeconds > 0 ? x.IdealCycleTimeSeconds.Value : 0m),
                ActualCycleSum = g.Sum(x => x.IdealCycleTimeSeconds > 0 && x.AverageCycleTimeSeconds > 0 ? x.AverageCycleTimeSeconds.Value : 0m)
            })
            .ToDictionaryAsync(x => x.MachineId, ct);

        var shiftMeta = await db.WorkShifts.AsNoTracking()
            .OrderBy(s => s.StartTime)
            .Select(s => new { s.Id, s.Name, s.StartTime, s.EndTime })
            .ToListAsync(ct);

        var shiftProdRaw = await prodBase
            .GroupBy(p => p.ShiftId)
            .Select(g => new
            {
                ShiftId = g.Key,
                LogCount = g.Count(),
                GoodParts = g.Sum(x => (long)x.GoodParts),
                DefectiveParts = g.Sum(x => (long)x.DefectiveParts),
                ActiveSeconds = g.Sum(x => (long)x.ActiveOperatingSeconds),
                IdealCycleSum = g.Sum(x => x.IdealCycleTimeSeconds > 0 && x.AverageCycleTimeSeconds > 0 ? x.IdealCycleTimeSeconds.Value : 0m),
                ActualCycleSum = g.Sum(x => x.IdealCycleTimeSeconds > 0 && x.AverageCycleTimeSeconds > 0 ? x.AverageCycleTimeSeconds.Value : 0m)
            })
            .ToDictionaryAsync(x => x.ShiftId, ct);

        var shifts = shiftMeta.Select(s =>
        {
            var window = $"{s.StartTime:hh\\:mm}–{s.EndTime:hh\\:mm}";
            if (shiftProdRaw.TryGetValue(s.Id, out var r))
            {
                var (_, _, _, oee) = ComputeOee(r.LogCount, r.ActiveSeconds, (double)r.IdealCycleSum, (double)r.ActualCycleSum, r.GoodParts, r.DefectiveParts);
                var total = r.GoodParts + r.DefectiveParts;
                var scrap = total > 0 ? Math.Round((double)r.DefectiveParts / total * 100.0, 2) : 0;
                return new AnalyticsShiftMetricDto(s.Id, s.Name, window, r.GoodParts, r.DefectiveParts, scrap, oee);
            }
            return new AnalyticsShiftMetricDto(s.Id, s.Name, window, 0, 0, 0, 0);
        }).ToList();

        // 3. TelemetryRead SQL aggregations for Energy (kWh) — 100% Index-Only via covering IX_TelemetryRead_Timestamp
        var telBase = db.TelemetryRead.AsNoTracking()
            .Where(t => t.Timestamp >= fromUtc && t.Timestamp <= nowUtc);
        if (needsMachineFilter)
        {
            telBase = telBase.Where(t => accessibleIds.Contains(t.MachineId));
        }

        var dailyTelRaw = await telBase
            .GroupBy(t => new { t.Timestamp.Year, t.Timestamp.Month, t.Timestamp.Day })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                SampleCount = g.LongCount(),
                PowerSum = g.Sum(x => x.PowerLoadKw ?? 0m)
            })
            .ToListAsync(ct);

        var machineTelRaw = await telBase
            .GroupBy(t => t.MachineId)
            .Select(g => new
            {
                MachineId = g.Key,
                SampleCount = g.LongCount(),
                PowerSum = g.Sum(x => x.PowerLoadKw ?? 0m),
                AvgPower = g.Average(x => x.PowerLoadKw)
            })
            .ToDictionaryAsync(x => x.MachineId, ct);

        // 4. Incidents SQL aggregations (100% Index-Only via IX_Incidents_TriggeredAt_Id, zero Message lookups!)
        var incidentBase = db.Incidents.AsNoTracking()
            .Where(i => i.TriggeredAt >= fromUtc && i.TriggeredAt <= nowUtc);
        if (needsMachineFilter)
        {
            incidentBase = incidentBase.Where(i => accessibleIds.Contains(i.MachineId));
        }

        var incHourlyRaw = await incidentBase
            .GroupBy(i => new { i.TriggeredAt.Year, i.TriggeredAt.Month, i.TriggeredAt.Day, i.TriggeredAt.Hour, i.Severity })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                g.Key.Severity,
                Count = g.Count()
            })
            .ToListAsync(ct);

        var assetIncRaw = await incidentBase
            .GroupBy(i => new { i.MachineId, i.Severity })
            .Select(g => new { g.Key.MachineId, g.Key.Severity, Count = g.Count() })
            .ToListAsync(ct);

        var incidentCountsByMachine = assetIncRaw
            .GroupBy(x => x.MachineId)
            .ToDictionary(
                g => g.Key,
                g => (Total: g.Sum(x => x.Count), Critical: g.Where(x => x.Severity == "Critical").Sum(x => x.Count)));

        var totalIncidents = assetIncRaw.Sum(x => x.Count);
        var totalCriticalIncidents = assetIncRaw.Where(x => x.Severity == "Critical").Sum(x => x.Count);
        var totalWarningIncidents = totalIncidents - totalCriticalIncidents;

        // 5. WorkOrder reliability metrics (SQL-side via IX_WorkOrders_CreatedAt)
        var woBase = db.WorkOrders.AsNoTracking()
            .Where(w => (w.CreatedAt >= fromUtc && w.CreatedAt <= nowUtc) ||
                        (w.ResolvedAt != null && w.ResolvedAt >= fromUtc && w.ResolvedAt <= nowUtc));
        if (needsMachineFilter)
        {
            woBase = woBase.Where(w => accessibleIds.Contains(w.MachineId));
        }

        var woTypeCounts = await woBase
            .GroupBy(w => w.Type)
            .Select(g => new { Type = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var totalWos = woTypeCounts.Sum(x => x.Count);
        var proactiveWos = woTypeCounts.Where(x => x.Type is "Routine" or "Predictive").Sum(x => x.Count);
        var proactivePercent = totalWos > 0 ? Math.Round((double)proactiveWos / totalWos * 100.0, 1) : 0;

        var resolvedWoQuery = woBase
            .Where(w => w.Status == "Resolved" && w.ResolvedAt != null && w.ResolvedAt >= w.CreatedAt);

        int resolvedCount;
        double? mttrHours;
        if (db.Database.IsRelational())
        {
            resolvedCount = await resolvedWoQuery.CountAsync(ct);
            if (resolvedCount > 0)
            {
                var avgMinutes = await resolvedWoQuery
                    .AverageAsync(w => (double?)EF.Functions.DateDiffMinute(w.CreatedAt, w.ResolvedAt!.Value), ct);
                mttrHours = avgMinutes.HasValue ? Math.Round(avgMinutes.Value / 60.0, 1) : null;
            }
            else
            {
                mttrHours = null;
            }
        }
        else
        {
            var resolvedRows = await resolvedWoQuery
                .Select(w => new { w.CreatedAt, w.ResolvedAt })
                .ToListAsync(ct);

            resolvedCount = resolvedRows.Count;
            mttrHours = resolvedCount > 0
                ? Math.Round(resolvedRows.Average(w => (w.ResolvedAt!.Value - w.CreatedAt).TotalHours), 1)
                : null;
        }

        // 6. Compose unified daily series (Energy kWh + Production + Incidents)
        var dailyProdMap = dailyProdRaw.ToDictionary(
            r => new DateTime(r.Year, r.Month, r.Day, 0, 0, 0, DateTimeKind.Utc));
        var dailyTelMap = dailyTelRaw.ToDictionary(
            r => new DateTime(r.Year, r.Month, r.Day, 0, 0, 0, DateTimeKind.Utc));
        var dailyIncMap = incHourlyRaw
            .GroupBy(r => new DateTime(r.Year, r.Month, r.Day, 0, 0, 0, DateTimeKind.Utc))
            .ToDictionary(
                g => g.Key,
                g => (
                    Warning: g.Where(x => x.Severity != "Critical").Sum(x => x.Count),
                    Critical: g.Where(x => x.Severity == "Critical").Sum(x => x.Count)));

        var dailyTrends = new List<AnalyticsDailyTrendDto>(days);
        for (int i = 0; i < days; i++)
        {
            var day = fromUtc.AddDays(i);
            var hasProd = dailyProdMap.TryGetValue(day, out var p);
            var (avail, perf, qual, oee) = hasProd && p is not null
                ? ComputeOee(p.LogCount, p.ActiveSeconds, (double)p.IdealCycleSum, (double)p.ActualCycleSum, p.GoodParts, p.DefectiveParts)
                : (0d, 0d, 0d, 0d);

            dailyTelMap.TryGetValue(day, out var t);
            dailyIncMap.TryGetValue(day, out var incDay);
            var dayKwh = t is not null ? Math.Round((double)t.PowerSum * hoursPerSample, 1) : 0;

            dailyTrends.Add(new AnalyticsDailyTrendDto(
                day.ToString("dd MMM", CultureInfo.InvariantCulture),
                day,
                hasProd && p is not null ? p.GoodParts : 0,
                hasProd && p is not null ? p.DefectiveParts : 0,
                oee,
                avail,
                perf,
                qual,
                dayKwh,
                t?.SampleCount ?? 0,
                incDay.Warning,
                incDay.Critical));
        }

        // 7. Build 7x24 Fault Heatmap (ISO Monday=0 .. Sunday=6, Hour 0..23)
        var faultHeatmap = incHourlyRaw
            .GroupBy(r =>
            {
                var dow = ((int)new DateTime(r.Year, r.Month, r.Day, 0, 0, 0, DateTimeKind.Utc).DayOfWeek + 6) % 7;
                return (DayOfWeek: dow, r.Hour);
            })
            .Select(g => new AnalyticsHeatmapCellDto(g.Key.DayOfWeek, g.Key.Hour, g.Sum(x => x.Count)))
            .OrderBy(c => c.DayOfWeek)
            .ThenBy(c => c.Hour)
            .ToList();

        // 8. Output by Production Line & Product (end-of-line finished output + bottleneck + window OEE + energy kWh)
        var productionLines = lineMeta.Select(line =>
        {
            var stations = machineMeta.Values
                .Where(m => m.ProductionLineId == line.Id)
                .OrderBy(m => m.OrderInLine)
                .ThenBy(m => m.Name)
                .ToList();

            var endStation = stations.LastOrDefault();
            long finishedUnitsAllTime = endStation?.TotalProduced ?? 0;
            long totalStationOps = stations.Sum(s => (long)s.TotalProduced);

            var bottleneck = stations.OrderByDescending(s => s.CycleTimeSeconds).FirstOrDefault();

            var lineProdRows = stations
                .Select(s => assetProdRaw.TryGetValue(s.Id, out var r) ? r : null)
                .Where(r => r is not null)
                .ToList();

            long windowGood = lineProdRows.Sum(r => r!.GoodParts);
            double? windowOee = null;
            if (lineProdRows.Count > 0)
            {
                var logs = lineProdRows.Sum(r => r!.LogCount);
                var activeSec = lineProdRows.Sum(r => r!.ActiveSeconds);
                var ideal = (double)lineProdRows.Sum(r => r!.IdealCycleSum);
                var actual = (double)lineProdRows.Sum(r => r!.ActualCycleSum);
                var def = lineProdRows.Sum(r => r!.DefectiveParts);
                windowOee = ComputeOee(logs, activeSec, ideal, actual, windowGood, def).Oee;
            }

            var lineKwh = Math.Round(
                stations.Sum(s => machineTelRaw.TryGetValue(s.Id, out var tel) ? (double)tel.PowerSum * hoursPerSample : 0),
                1);

            return new AnalyticsLineOutputDto(
                line.Id,
                line.Name,
                line.FactoryHallName,
                line.ProductName,
                line.ProductSku,
                line.Status,
                stations.Count,
                finishedUnitsAllTime,
                totalStationOps,
                windowGood,
                windowOee,
                bottleneck?.Name,
                bottleneck?.CycleTimeSeconds ?? 0,
                lineKwh);
        })
        .OrderByDescending(l => l.FinishedUnitsAllTime)
        .ToList();

        // 9. Wear vs Operating Hours profiles (all active machines)
        var wearProfiles = machineMeta.Values
            .Select(m =>
            {
                incidentCountsByMachine.TryGetValue(m.Id, out var inc);
                machineTelRaw.TryGetValue(m.Id, out var tel);
                var machineKwh = tel is not null ? Math.Round((double)tel.PowerSum * hoursPerSample, 1) : 0;

                double wearPct;
                string wearSource;
                if (m.SimWear.HasValue && m.SimWear.Value > 0.001)
                {
                    wearPct = Math.Round(Math.Clamp(m.SimWear.Value * 100.0, 0, 100), 1);
                    wearSource = "Simulation";
                }
                else
                {
                    // Service-interval wear based on 8,000h overhaul cycle + critical fault stress
                    var hoursComponent = (m.TotalOperatingHours / OverhaulCycleHours) * 100.0;
                    var criticalStress = Math.Min(12.0, inc.Critical * 2.5);
                    wearPct = Math.Round(Math.Clamp(hoursComponent + criticalStress, 0, 100), 1);
                    wearSource = "Lifecycle";
                }

                return new AnalyticsWearPointDto(
                    m.Id,
                    m.Name,
                    m.SerialNumber,
                    m.Category,
                    m.FactoryHallName,
                    m.ProductionLineName,
                    m.Status.ToString(),
                    Math.Round(m.TotalOperatingHours, 1),
                    wearPct,
                    wearSource,
                    m.TotalProduced,
                    inc.Total,
                    inc.Critical,
                    machineKwh);
            })
            .OrderByDescending(w => w.WearPercent)
            .ThenByDescending(w => w.OperatingHours)
            .ToList();

        // 10. Energy (kWh) by Equipment Category
        var categories = machineMeta.Values
            .GroupBy(m => string.IsNullOrWhiteSpace(m.Category) ? "General" : m.Category)
            .Select(g =>
            {
                double catKwh = 0;
                double weightedPowerSum = 0;
                long totalSamples = 0;
                int catInc = 0;
                int catCrit = 0;

                foreach (var m in g)
                {
                    if (machineTelRaw.TryGetValue(m.Id, out var tel))
                    {
                        catKwh += (double)tel.PowerSum * hoursPerSample;
                        if (tel.AvgPower.HasValue && tel.SampleCount > 0)
                        {
                            weightedPowerSum += (double)tel.AvgPower.Value * tel.SampleCount;
                            totalSamples += tel.SampleCount;
                        }
                    }
                    if (incidentCountsByMachine.TryGetValue(m.Id, out var inc))
                    {
                        catInc += inc.Total;
                        catCrit += inc.Critical;
                    }
                }

                var avgKw = totalSamples > 0 ? Math.Round(weightedPowerSum / totalSamples, 1) : 0;
                return new AnalyticsCategoryEnergyDto(
                    g.Key,
                    g.Count(),
                    Math.Round(catKwh, 1),
                    avgKw,
                    catInc,
                    catCrit);
            })
            .OrderByDescending(c => c.EstimatedEnergyKwh)
            .ThenByDescending(c => c.AvgMachinePowerKw)
            .ToList();

        // 11. Global KPI Summary
        var totalLogs = dailyProdRaw.Sum(r => r.LogCount);
        var hasProductionLogs = totalLogs > 0;
        var totalGood = dailyProdRaw.Sum(r => r.GoodParts);
        var totalDefective = dailyProdRaw.Sum(r => r.DefectiveParts);
        var totalActiveSec = dailyProdRaw.Sum(r => r.ActiveSeconds);
        var totalIdealCycle = (double)dailyProdRaw.Sum(r => r.IdealCycleSum);
        var totalActualCycle = (double)dailyProdRaw.Sum(r => r.ActualCycleSum);
        var (gAvail, gPerf, gQual, gOee) = ComputeOee(totalLogs, totalActiveSec, totalIdealCycle, totalActualCycle, totalGood, totalDefective);
        var totalParts = totalGood + totalDefective;
        var globalScrap = totalParts > 0 ? Math.Round((double)totalDefective / totalParts * 100.0, 2) : 0;

        var totalTelSamples = machineTelRaw.Values.Sum(x => x.SampleCount);
        var totalEstKwh = Math.Round(machineTelRaw.Values.Sum(x => (double)x.PowerSum * hoursPerSample), 1);
        double? avgMachineKw = totalTelSamples > 0
            ? Math.Round(machineTelRaw.Values.Where(x => x.AvgPower.HasValue).Sum(x => (double)x.AvgPower!.Value * x.SampleCount) / totalTelSamples, 1)
            : null;
        var allTimeFinished = productionLines.Sum(l => l.FinishedUnitsAllTime);

        var kpis = new AnalyticsKpiSummaryDto(
            EstimatedEnergyKwh: totalEstKwh,
            AvgMachinePowerKw: avgMachineKw,
            TelemetrySamplesCount: totalTelSamples,
            SampleIntervalSeconds: sampleIntervalSec,
            WindowGoodParts: totalGood,
            WindowDefectiveParts: totalDefective,
            ScrapRatePercent: globalScrap,
            AllTimeFinishedUnits: allTimeFinished,
            HasProductionLogs: hasProductionLogs,
            OeePercent: gOee,
            AvailabilityPercent: gAvail,
            PerformancePercent: gPerf,
            QualityPercent: gQual,
            MttrHours: mttrHours,
            ResolvedWorkOrdersCount: resolvedCount,
            ProactiveMaintenancePercent: proactivePercent,
            TotalWorkOrdersCount: totalWos,
            TotalIncidentsCount: totalIncidents,
            WarningIncidentsCount: totalWarningIncidents,
            CriticalIncidentsCount: totalCriticalIncidents);

        return new AnalyticsOverviewDto(
            normalizedRange,
            fromUtc,
            nowUtc,
            kpis,
            dailyTrends,
            faultHeatmap,
            productionLines,
            wearProfiles,
            categories,
            shifts,
            nowUtc);
    }

    private static (string Normalized, int Days) ParseBoundedRange(string? raw) =>
        (raw ?? "30d").Trim().ToLowerInvariant() switch
        {
            "7d" => ("7d", 7),
            "90d" => ("90d", 90),
            _ => ("30d", 30)
        };

    private static (double Availability, double Performance, double Quality, double Oee) ComputeOee(
        int logCount,
        long activeSeconds,
        double idealCycleSum,
        double actualCycleSum,
        long goodParts,
        long defectiveParts)
    {
        if (logCount <= 0) return (0, 0, 0, 0);

        var planned = logCount * PlannedShiftSeconds;
        var avail = Math.Clamp(activeSeconds / planned * 100.0, 0, 100);
        var perf = actualCycleSum > 0 && idealCycleSum > 0
            ? Math.Clamp(idealCycleSum / actualCycleSum * 100.0, 0, 100)
            : 100.0;
        var total = goodParts + defectiveParts;
        var qual = total > 0 ? Math.Clamp((double)goodParts / total * 100.0, 0, 100) : 100.0;
        var oee = avail / 100.0 * (perf / 100.0) * (qual / 100.0) * 100.0;

        return (Math.Round(avail, 1), Math.Round(perf, 1), Math.Round(qual, 1), Math.Round(oee, 1));
    }

    /// RFC 4180 CSV escaping with spreadsheet formula-injection neutralization (=, +, -, @, tab, CR, including leading whitespace).
    private static string Csv(string value)
    {
        var safe = value ?? string.Empty;
        var trimmed = safe.TrimStart();
        if ((safe.Length > 0 && safe[0] is '\t' or '\r') ||
            (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@'))
        {
            safe = "'" + safe;
        }
        return $"\"{safe.Replace("\"", "\"\"")}\"";
    }
}
