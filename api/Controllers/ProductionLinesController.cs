using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmartFactoryCMMS.Api.Configuration;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Repositories.Abstract;
using SmartFactoryCMMS.Api.Services.Abstract;

namespace SmartFactoryCMMS.Api.Controllers
{
    [Authorize]
    [Route("api/[controller]")]
    [ApiController]
    public class ProductionLinesController : ControllerBase
    {
        private const double PlannedShiftSeconds = 28_800.0;

        private readonly IProductionLinesRepository _productionLinesRepo;
        private readonly IMachineRepository _machineRepository;
        private readonly ApplicationDbContext _db;
        private readonly IUserContext _user;
        private readonly int _sampleIntervalSeconds;

        public ProductionLinesController(
            IProductionLinesRepository productionLinesRepo,
            IMachineRepository machineRepository,
            ApplicationDbContext db,
            IUserContext user,
            IOptions<SimulationOptions>? simulationOptions = null)
        {
            _productionLinesRepo = productionLinesRepo;
            _machineRepository = machineRepository;
            _db = db;
            _user = user;
            _sampleIntervalSeconds = Math.Clamp(simulationOptions?.Value.HistorySampleIntervalSeconds ?? 5, 1, 300);
        }

        [HttpGet]
        public async Task<IActionResult> GetProductionLines([FromQuery] Guid? factoryHallId, CancellationToken ct = default)
        {
            var productionLines = await _productionLinesRepo.GetProductionLinesByHallsId(factoryHallId, ct);

            if (productionLines == null) return NotFound(new { message = $"Factory hall {factoryHallId} not found." });

            return Ok(productionLines);
        }

        [Authorize(Roles = "SuperAdmin,HallAdmin,Technician")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        [HttpGet("{id:guid}/details")]
        public async Task<ActionResult<ProductionLineDetailsDto>> GetProductionLineDetails(
            Guid id,
            [FromQuery] string? range = "7d",
            CancellationToken ct = default)
        {
            if (!_user.IsAuthenticated ||
                (!_user.IsSuperAdmin && (!(_user.Role is UserRole.HallAdmin or UserRole.Technician) || _user.FactoryHallId is null)))
            {
                return Forbid();
            }

            if (_db.Database.IsRelational())
            {
                _db.Database.SetCommandTimeout(20);
            }

            var line = await _db.ProductionLines.AsNoTracking()
                .Where(l => l.Id == id)
                .Select(l => new
                {
                    l.Id,
                    l.Name,
                    l.Status,
                    l.OrderInHall,
                    l.LastStatusChangedAt,
                    l.FactoryHallId,
                    FactoryHallName = l.FactoryHall.Name,
                    ProductName = l.CurrentProduct != null ? l.CurrentProduct.Name : null,
                    ProductSku = l.CurrentProduct != null ? l.CurrentProduct.SKUNumber : null,
                    ProductDescription = l.CurrentProduct != null ? l.CurrentProduct.Description : null
                })
                .SingleOrDefaultAsync(ct);

            if (line is null)
            {
                return NotFound(new { message = "Production line not found." });
            }

            if (!_user.IsSuperAdmin && line.FactoryHallId != _user.FactoryHallId)
            {
                return NotFound(new { message = "Production line not found." });
            }

            var (normalizedRange, days) = (range ?? "7d").Trim().ToLowerInvariant() switch
            {
                "30d" => ("30d", 30),
                _ => ("7d", 7)
            };

            var nowUtc = DateTime.UtcNow;
            var fromUtc = nowUtc.Date.AddDays(-(days - 1));
            var hoursPerSample = _sampleIntervalSeconds / 3600.0;

            var stationsRaw = await _db.Machines.AsNoTracking()
                .Where(m => m.ProductionLineId == id && m.IsActive)
                .OrderBy(m => m.OrderInLine)
                .ThenBy(m => m.Name)
                .Select(m => new
                {
                    m.Id,
                    m.Name,
                    m.SerialNumber,
                    m.Category,
                    m.Status,
                    m.OrderInLine,
                    m.CycleTimeSeconds,
                    m.TotalProduced,
                    m.TotalOperatingHours,
                    m.Icon
                })
                .ToListAsync(ct);

            var stationIds = stationsRaw.Select(s => s.Id).ToArray();
            var stationNames = stationsRaw.ToDictionary(s => s.Id, s => s.Name);

            var lastStatusChangedUtc = line.LastStatusChangedAt.HasValue
                ? DateTime.SpecifyKind(line.LastStatusChangedAt.Value, DateTimeKind.Utc)
                : (DateTime?)null;

            if (stationIds.Length == 0)
            {
                return Ok(new ProductionLineDetailsDto(
                    line.Id,
                    line.Name,
                    line.Status,
                    line.OrderInHall,
                    lastStatusChangedUtc,
                    line.FactoryHallId,
                    line.FactoryHallName,
                    line.ProductName,
                    line.ProductSku,
                    line.ProductDescription,
                    normalizedRange,
                    0,
                    null,
                    null,
                    0,
                    0,
                    0,
                    0,
                    null,
                    0,
                    0,
                    0,
                    Array.Empty<ProductionLineStationDto>(),
                    Array.Empty<ProductionLineDailyPointDto>(),
                    Array.Empty<ProductionLineIncidentDto>(),
                    Array.Empty<ProductionLineWorkOrderDto>(),
                    nowUtc));
            }

            // 1. TelemetryRead energy aggregates scoped strictly to this line's 5-6 machines
            var telBase = _db.TelemetryRead.AsNoTracking()
                .Where(t => stationIds.Contains(t.MachineId) && t.Timestamp >= fromUtc && t.Timestamp <= nowUtc);

            var stationTelRaw = await telBase
                .GroupBy(t => t.MachineId)
                .Select(g => new
                {
                    MachineId = g.Key,
                    PowerSum = g.Sum(x => x.PowerLoadKw ?? 0m),
                    AvgPower = g.Average(x => x.PowerLoadKw)
                })
                .ToDictionaryAsync(x => x.MachineId, ct);

            var dailyTelRaw = await telBase
                .GroupBy(t => new { t.Timestamp.Year, t.Timestamp.Month, t.Timestamp.Day })
                .Select(g => new
                {
                    g.Key.Year,
                    g.Key.Month,
                    g.Key.Day,
                    PowerSum = g.Sum(x => x.PowerLoadKw ?? 0m)
                })
                .ToListAsync(ct);

            // 2. ProductionLogs for this line's machines
            var prodBase = _db.ProductionLogs.AsNoTracking()
                .Where(p => stationIds.Contains(p.MachineId) && p.Timestamp >= fromUtc && p.Timestamp <= nowUtc);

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

            // 3. Incidents scoped to this line (Index-Only counts + TOP 8 recent feed)
            var windowIncCounts = await _db.Incidents.AsNoTracking()
                .Where(i => stationIds.Contains(i.MachineId) && i.TriggeredAt >= fromUtc && i.TriggeredAt <= nowUtc)
                .GroupBy(i => i.MachineId)
                .Select(g => new { MachineId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.MachineId, x => x.Count, ct);

            var activeIncCounts = await _db.Incidents.AsNoTracking()
                .Where(i => stationIds.Contains(i.MachineId) && (i.Status == "Active" || i.Status == "Acknowledged"))
                .GroupBy(i => i.MachineId)
                .Select(g => new { MachineId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.MachineId, x => x.Count, ct);

            var recentIncidentsRaw = await _db.Incidents.AsNoTracking()
                .Where(i => stationIds.Contains(i.MachineId))
                .OrderByDescending(i => i.TriggeredAt)
                .ThenByDescending(i => i.Id)
                .Take(8)
                .Select(i => new
                {
                    i.Id,
                    i.MachineId,
                    i.Severity,
                    i.Status,
                    i.Message,
                    i.TriggeredAt
                })
                .ToListAsync(ct);

            // 4. Open Work Orders for this line (capped at 15)
            var openWorkOrdersRaw = await _db.WorkOrders.AsNoTracking()
                .Where(w => stationIds.Contains(w.MachineId) && w.Status != "Resolved")
                .OrderByDescending(w => w.Type == "Critical")
                .ThenByDescending(w => w.CreatedAt)
                .Take(15)
                .Select(w => new
                {
                    w.Id,
                    w.TicketNumber,
                    w.MachineId,
                    w.Title,
                    w.Type,
                    w.Status,
                    w.CreatedAt,
                    w.DueDate
                })
                .ToListAsync(ct);

            // Compose bottleneck & stations
            var bottleneck = stationsRaw.OrderByDescending(s => s.CycleTimeSeconds).First();
            var theoreticalUph = bottleneck.CycleTimeSeconds > 0
                ? (int)Math.Floor(3600.0 / bottleneck.CycleTimeSeconds)
                : 0;
            var finishedUnitsAllTime = (long)stationsRaw[^1].TotalProduced;

            var stations = stationsRaw.Select(s =>
            {
                stationTelRaw.TryGetValue(s.Id, out var tel);
                windowIncCounts.TryGetValue(s.Id, out var winInc);
                activeIncCounts.TryGetValue(s.Id, out var actInc);
                return new ProductionLineStationDto(
                    s.Id,
                    s.Name,
                    s.SerialNumber,
                    s.Category,
                    s.Status.ToString(),
                    s.OrderInLine,
                    s.CycleTimeSeconds,
                    s.Id == bottleneck.Id,
                    s.TotalProduced,
                    Math.Round(s.TotalOperatingHours, 1),
                    tel?.AvgPower is not null ? Math.Round((double)tel.AvgPower.Value, 1) : null,
                    tel is not null ? Math.Round((double)tel.PowerSum * hoursPerSample, 1) : 0,
                    actInc,
                    winInc,
                    s.Icon);
            }).ToList();

            var dailyTelMap = dailyTelRaw.ToDictionary(
                r => new DateTime(r.Year, r.Month, r.Day, 0, 0, 0, DateTimeKind.Utc));
            var dailyProdMap = dailyProdRaw.ToDictionary(
                r => new DateTime(r.Year, r.Month, r.Day, 0, 0, 0, DateTimeKind.Utc));

            var dailyTrend = new List<ProductionLineDailyPointDto>(days);
            for (int i = 0; i < days; i++)
            {
                var day = fromUtc.AddDays(i);
                dailyTelMap.TryGetValue(day, out var t);
                dailyProdMap.TryGetValue(day, out var p);
                dailyTrend.Add(new ProductionLineDailyPointDto(
                    day.ToString("dd MMM", CultureInfo.InvariantCulture),
                    day,
                    p?.GoodParts ?? 0,
                    p?.DefectiveParts ?? 0,
                    t is not null ? Math.Round((double)t.PowerSum * hoursPerSample, 1) : 0));
            }

            var totalLogs = dailyProdRaw.Sum(r => r.LogCount);
            var windowGood = dailyProdRaw.Sum(r => r.GoodParts);
            var windowDef = dailyProdRaw.Sum(r => r.DefectiveParts);
            double? windowOee = null;
            if (totalLogs > 0)
            {
                var planned = totalLogs * PlannedShiftSeconds;
                var avail = Math.Clamp(dailyProdRaw.Sum(r => r.ActiveSeconds) / planned, 0, 1);
                var ideal = (double)dailyProdRaw.Sum(r => r.IdealCycleSum);
                var actual = (double)dailyProdRaw.Sum(r => r.ActualCycleSum);
                var perf = ideal > 0 && actual > 0 ? Math.Clamp(ideal / actual, 0, 1) : 1.0;
                var parts = windowGood + windowDef;
                var qual = parts > 0 ? Math.Clamp((double)windowGood / parts, 0, 1) : 1.0;
                windowOee = Math.Round(avail * perf * qual * 100.0, 1);
            }

            var totalKwh = Math.Round(stationTelRaw.Values.Sum(x => (double)x.PowerSum * hoursPerSample), 1);

            var recentIncidents = recentIncidentsRaw.Select(i => new ProductionLineIncidentDto(
                i.Id,
                i.MachineId,
                stationNames.GetValueOrDefault(i.MachineId, "Unknown"),
                i.Severity,
                i.Status,
                i.Message,
                i.TriggeredAt)).ToList();

            var openWorkOrders = openWorkOrdersRaw.Select(w => new ProductionLineWorkOrderDto(
                w.Id,
                w.TicketNumber,
                w.MachineId,
                stationNames.GetValueOrDefault(w.MachineId, "Unknown"),
                w.Title,
                w.Type,
                w.Status,
                w.CreatedAt,
                w.DueDate)).ToList();

            return Ok(new ProductionLineDetailsDto(
                line.Id,
                line.Name,
                line.Status,
                line.OrderInHall,
                lastStatusChangedUtc,
                line.FactoryHallId,
                line.FactoryHallName,
                line.ProductName,
                line.ProductSku,
                line.ProductDescription,
                normalizedRange,
                theoreticalUph,
                bottleneck.Id,
                bottleneck.Name,
                bottleneck.CycleTimeSeconds,
                finishedUnitsAllTime,
                windowGood,
                windowDef,
                windowOee,
                totalKwh,
                activeIncCounts.Values.Sum(),
                openWorkOrders.Count,
                stations,
                dailyTrend,
                recentIncidents,
                openWorkOrders,
                nowUtc));
        }

        [Authorize(Roles = "SuperAdmin,HallAdmin")]
        [HttpPost]
        public async Task<ActionResult<ProductionLineDto>> CreateProductionLine([FromBody] CreateProductionLineDto dto, CancellationToken ct = default)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(ModelState);
            }

            var created = await _productionLinesRepo.CreateProductionLineAsync(dto, ct);
            return Ok(created);
        }

        [HttpGet("{id}/machines")]
        public async Task<ActionResult<List<MachineProductionLineDto>>> GetProductionLineMachines(Guid id, CancellationToken ct = default)
        {
            var machines = await _machineRepository.GetMachinesByProductionLineId(id, ct);
            return Ok(machines);
        }

        [Authorize(Roles = "SuperAdmin,HallAdmin")]
        [HttpPost("{id}/halt")]
        public async Task<IActionResult> StopProductionLine(Guid id, CancellationToken ct = default)
        {
            var stopped = await _productionLinesRepo.StopProductionLineAsync(id, ct);
            if (!stopped) return NotFound(new { message = $"Production line {id} not found." });

            return Ok(new { message = "Production line halted successfully." });
        }

        [Authorize(Roles = "SuperAdmin,HallAdmin")]
        [HttpPost("{id}/start")]
        public async Task<IActionResult> StartProductionLine(Guid id, CancellationToken ct = default)
        {
            var result = await _productionLinesRepo.StartProductionLineAsync(id, ct);

            if (!result.Success)
            {
                if (result.Message.Contains("not found", StringComparison.OrdinalIgnoreCase))
                {
                    return NotFound(new { message = result.Message });
                }

                return BadRequest(new { message = result.Message });
            }

            return Ok(new { message = result.Message, line = result.Line });
        }
    }
}
