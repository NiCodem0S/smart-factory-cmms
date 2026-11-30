using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Security;
using SmartFactoryCMMS.Api.Services.Abstract;

namespace SmartFactoryCMMS.Api.Controllers;

[ApiController]
[Authorize(Roles = "SuperAdmin,HallAdmin,Technician")]
[Route("api/planning")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PlanningController(
    ApplicationDbContext db,
    IUserContext user,
    IDemoModeService? demoMode = null) : ControllerBase
{
    private IDemoModeService Demo => demoMode ?? DemoModeService.Disabled;
    private bool HasAccess() =>
        user.IsAuthenticated &&
        (user.IsSuperAdmin || (user.Role is UserRole.HallAdmin or UserRole.Technician && user.FactoryHallId is not null));

    [HttpGet]
    public async Task<ActionResult<PlanningOverviewDto>> GetOverview(
        [FromQuery] Guid? factoryHallId = null,
        CancellationToken ct = default)
    {
        if (!HasAccess()) return Forbid();
        if (!user.IsSuperAdmin && factoryHallId.HasValue && factoryHallId != user.FactoryHallId)
        {
            return NotFound(new { message = "Factory hall not found." });
        }

        if (db.Database.IsRelational())
        {
            db.Database.SetCommandTimeout(20);
        }

        var effectiveHallId = user.IsSuperAdmin ? factoryHallId : user.FactoryHallId;
        var nowUtc = DateTime.UtcNow;
        var from7d = nowUtc.Date.AddDays(-6);

        var linesQuery = db.ProductionLines.AsNoTracking();
        if (effectiveHallId.HasValue)
        {
            var hid = effectiveHallId.Value;
            linesQuery = linesQuery.Where(l => l.FactoryHallId == hid);
        }

        var linesRaw = await linesQuery
            .OrderBy(l => l.OrderInHall ?? int.MaxValue)
            .ThenBy(l => l.Name)
            .Select(l => new
            {
                l.Id,
                l.Name,
                l.Status,
                FactoryHallName = l.FactoryHall.Name,
                StationCount = l.Machines.Count(m => m.IsActive),
                BottleneckCycleSeconds = l.Machines
                    .Where(m => m.IsActive && m.CycleTimeSeconds > 0)
                    .Select(m => (double?)m.CycleTimeSeconds)
                    .Max() ?? 0.0,
                l.CurrentProductId,
                ProductName = l.CurrentProduct != null ? l.CurrentProduct.Name : null,
                ProductSku = l.CurrentProduct != null ? l.CurrentProduct.SKUNumber : null
            })
            .ToListAsync(ct);

        var lineMachineMap = await db.Machines.AsNoTracking()
            .Where(m => m.IsActive && m.ProductionLineId != null && (!effectiveHallId.HasValue || m.FactoryHallId == effectiveHallId.Value))
            .Select(m => new { m.Id, LineId = m.ProductionLineId!.Value })
            .ToDictionaryAsync(x => x.Id, x => x.LineId, ct);

        var productsRaw = await db.Products.AsNoTracking()
            .OrderBy(p => p.Name)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.SKUNumber,
                p.Description,
                LineNames = p.ProductionLines
                    .Where(l => !effectiveHallId.HasValue || l.FactoryHallId == effectiveHallId.Value)
                    .Select(l => l.Name)
                    .ToList()
            })
            .ToListAsync(ct);

        var shiftsRaw = await db.WorkShifts.AsNoTracking()
            .OrderBy(s => s.StartTime)
            .Select(s => new { s.Id, s.Name, s.StartTime, s.EndTime })
            .ToListAsync(ct);

        var prodLogQuery = db.ProductionLogs.AsNoTracking();
        if (effectiveHallId.HasValue)
        {
            var hid = effectiveHallId.Value;
            var hallMachineIds = await db.Machines.AsNoTracking()
                .Where(m => m.FactoryHallId == hid && m.IsActive)
                .Select(m => m.Id)
                .ToArrayAsync(ct);
            prodLogQuery = prodLogQuery.Where(p => hallMachineIds.Contains(p.MachineId));
        }

        var shiftUnits7d = await prodLogQuery
            .Where(p => p.Timestamp >= from7d && p.Timestamp <= nowUtc)
            .GroupBy(p => p.ShiftId)
            .Select(g => new { ShiftId = g.Key, Units = g.Sum(x => (long)x.GoodParts) })
            .ToDictionaryAsync(x => x.ShiftId, x => x.Units, ct);

        var shiftTotalLogs = await prodLogQuery
            .GroupBy(p => p.ShiftId)
            .Select(g => new { ShiftId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ShiftId, x => x.Count, ct);

        var nowTod = nowUtc.TimeOfDay;
        var shifts = shiftsRaw.Select(s =>
        {
            var duration = s.EndTime > s.StartTime
                ? (s.EndTime - s.StartTime).TotalHours
                : (TimeSpan.FromHours(24) - s.StartTime + s.EndTime).TotalHours;
            var isActive = s.StartTime <= s.EndTime
                ? nowTod >= s.StartTime && nowTod < s.EndTime
                : nowTod >= s.StartTime || nowTod < s.EndTime;

            return new PlanningShiftDto(
                s.Id,
                s.Name,
                s.StartTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                s.EndTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                Math.Round(duration, 1),
                isActive,
                shiftUnits7d.GetValueOrDefault(s.Id, 0),
                shiftTotalLogs.GetValueOrDefault(s.Id, 0));
        }).ToList();

        var products = productsRaw.Select(p => new PlanningProductDto(
            p.Id,
            p.Name,
            p.SKUNumber,
            p.Description,
            p.LineNames.Count,
            p.LineNames)).ToList();

        var prodLogs7dByMachine = await prodLogQuery
            .Where(p => p.Timestamp >= from7d && p.Timestamp <= nowUtc)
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
            .ToListAsync(ct);

        var lineStats7d = prodLogs7dByMachine
            .Where(x => lineMachineMap.ContainsKey(x.MachineId))
            .GroupBy(x => lineMachineMap[x.MachineId])
            .ToDictionary(
                g => g.Key,
                g =>
                {
                    var logCount = g.Sum(x => x.LogCount);
                    var good = g.Sum(x => x.GoodParts);
                    var def = g.Sum(x => x.DefectiveParts);
                    var activeSec = g.Sum(x => x.ActiveSeconds);
                    var ideal = (double)g.Sum(x => x.IdealCycleSum);
                    var actual = (double)g.Sum(x => x.ActualCycleSum);
                    double? oee = null;
                    if (logCount > 0)
                    {
                        var avail = Math.Clamp(activeSec / (logCount * 28_800.0), 0, 1);
                        var perf = ideal > 0 && actual > 0 ? Math.Clamp(ideal / actual, 0, 1) : 1.0;
                        var total = good + def;
                        var qual = total > 0 ? Math.Clamp((double)good / total, 0, 1) : 1.0;
                        oee = Math.Round(avail * perf * qual * 100.0, 1);
                    }
                    return (GoodParts: good, Oee: oee);
                });

        var activeShift = shifts.FirstOrDefault(s => s.IsActiveNow) ?? shifts.FirstOrDefault();
        var referenceShiftHours = activeShift?.DurationHours is > 0 ? activeShift.DurationHours : 8.0;

        var lines = linesRaw.Select(l =>
        {
            var hasStats = lineStats7d.TryGetValue(l.Id, out var stats);
            var targetPerShift = l.BottleneckCycleSeconds > 0
                ? (int)Math.Floor((referenceShiftHours * 3600.0) / l.BottleneckCycleSeconds)
                : 0;

            return new PlanningLineAssignmentDto(
                l.Id,
                l.Name,
                l.FactoryHallName,
                l.Status,
                l.StationCount,
                l.CurrentProductId,
                l.ProductName,
                l.ProductSku,
                Math.Round(l.BottleneckCycleSeconds, 1),
                targetPerShift,
                referenceShiftHours,
                hasStats ? stats.GoodParts : 0,
                hasStats ? stats.Oee : null);
        }).ToList();

        return Ok(new PlanningOverviewDto(
            products,
            lines,
            shifts,
            nowUtc.ToString("HH:mm", CultureInfo.InvariantCulture),
            nowUtc));
    }

    [Authorize(Roles = "SuperAdmin,HallAdmin")]
    [HttpPost("products")]
    public async Task<ActionResult<PlanningProductDto>> CreateProduct(
        [FromBody] UpsertProductRequestDto request,
        CancellationToken ct = default)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var name = request.Name.Trim();
        var sku = request.SkuNumber.Trim().ToUpperInvariant();
        var desc = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();

        var exists = await db.Products.AsNoTracking()
            .AnyAsync(p => p.SKUNumber.ToUpper() == sku, ct);
        if (exists)
        {
            return Conflict(new { message = $"A product with SKU '{sku}' already exists." });
        }

        var product = new Product
        {
            Id = Guid.NewGuid(),
            Name = name,
            SKUNumber = sku,
            Description = desc
        };
        db.Products.Add(product);
        await db.SaveChangesAsync(ct);

        return Ok(new PlanningProductDto(product.Id, product.Name, product.SKUNumber, product.Description, 0, Array.Empty<string>()));
    }

    [Authorize(Roles = "SuperAdmin,HallAdmin")]
    [HttpPut("products/{id:guid}")]
    public async Task<ActionResult<PlanningProductDto>> UpdateProduct(
        Guid id,
        [FromBody] UpsertProductRequestDto request,
        CancellationToken ct = default)
    {
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var product = await db.Products.Include(p => p.ProductionLines).SingleOrDefaultAsync(p => p.Id == id, ct);
        if (product is null) return NotFound(new { message = "Product not found." });

        if (Demo.IsRestricted(user) && DatabaseSeeder.BaselineProductSkus.Contains(product.SKUNumber))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "Core demo catalog products are read-only in public demo mode."
            });
        }

        // Prevent cross-hall tampering: HallAdmin cannot edit products actively assigned to another hall's line
        if (!user.IsSuperAdmin && product.ProductionLines.Any(l => l.FactoryHallId != user.FactoryHallId))
        {
            return Forbid();
        }

        var sku = request.SkuNumber.Trim().ToUpperInvariant();
        var duplicate = await db.Products.AsNoTracking()
            .AnyAsync(p => p.Id != id && p.SKUNumber.ToUpper() == sku, ct);
        if (duplicate)
        {
            return Conflict(new { message = $"Another product already uses SKU '{sku}'." });
        }

        product.Name = request.Name.Trim();
        product.SKUNumber = sku;
        product.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        await db.SaveChangesAsync(ct);

        var lineNames = product.ProductionLines
            .Where(l => user.IsSuperAdmin || l.FactoryHallId == user.FactoryHallId)
            .Select(l => l.Name)
            .ToList();
        return Ok(new PlanningProductDto(product.Id, product.Name, product.SKUNumber, product.Description, lineNames.Count, lineNames));
    }

    [Authorize(Roles = "SuperAdmin,HallAdmin")]
    [HttpDelete("products/{id:guid}")]
    public async Task<IActionResult> DeleteProduct(Guid id, CancellationToken ct = default)
    {
        var product = await db.Products.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (product is null) return NotFound(new { message = "Product not found." });

        if (Demo.IsRestricted(user) && DatabaseSeeder.BaselineProductSkus.Contains(product.SKUNumber))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "Core demo catalog products cannot be deleted in public demo mode."
            });
        }

        // Explicitly unassign lines in scope before deleting (matches SetNull FK cleanly even in InMemory tests)
        var assignedLines = await db.ProductionLines.Where(l => l.CurrentProductId == id).ToListAsync(ct);
        if (!user.IsSuperAdmin && assignedLines.Any(l => l.FactoryHallId != user.FactoryHallId))
        {
            return Forbid();
        }
        foreach (var line in assignedLines)
        {
            line.CurrentProductId = null;
        }

        db.Products.Remove(product);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [Authorize(Roles = "SuperAdmin,HallAdmin")]
    [HttpPut("lines/{lineId:guid}/product")]
    public async Task<IActionResult> AssignLineProduct(
        Guid lineId,
        [FromBody] AssignLineProductRequestDto request,
        CancellationToken ct = default)
    {
        var line = await db.ProductionLines.SingleOrDefaultAsync(l => l.Id == lineId, ct);
        if (line is null) return NotFound(new { message = "Production line not found." });
        if (!user.IsSuperAdmin && line.FactoryHallId != user.FactoryHallId)
        {
            return NotFound(new { message = "Production line not found." });
        }

        if (line.CurrentProductId.HasValue && line.CurrentProductId != request.ProductId)
        {
            return Conflict(new { message = "A production line is built for its dedicated product and cannot be reassigned." });
        }

        if (request.ProductId.HasValue)
        {
            var exists = await db.Products.AsNoTracking().AnyAsync(p => p.Id == request.ProductId.Value, ct);
            if (!exists) return NotFound(new { message = "Product not found." });
        }

        line.CurrentProductId = request.ProductId;
        await db.SaveChangesAsync(ct);
        return Ok(new { message = "Line product assignment updated." });
    }

    [Authorize(Roles = "SuperAdmin")]
    [HttpPost("shifts")]
    public async Task<ActionResult<PlanningShiftDto>> CreateShift(
        [FromBody] UpsertShiftRequestDto request,
        CancellationToken ct = default)
    {
        if (Demo.IsRestricted(user))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "Work shift schedules are locked in public demo mode."
            });
        }
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!TryParseTime(request.StartTime, out var start) || !TryParseTime(request.EndTime, out var end))
        {
            return BadRequest(new { message = "Start and end times must use 24-hour HH:mm format." });
        }
        if (start == end)
        {
            return BadRequest(new { message = "Shift start and end time cannot be identical." });
        }

        var shift = new WorkShift
        {
            Id = Guid.NewGuid(),
            Name = request.Name.Trim(),
            StartTime = start,
            EndTime = end
        };
        db.WorkShifts.Add(shift);
        await db.SaveChangesAsync(ct);

        var duration = end > start ? (end - start).TotalHours : (TimeSpan.FromHours(24) - start + end).TotalHours;
        return Ok(new PlanningShiftDto(
            shift.Id,
            shift.Name,
            start.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
            end.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
            Math.Round(duration, 1),
            false,
            0,
            0));
    }

    [Authorize(Roles = "SuperAdmin")]
    [HttpPut("shifts/{id:guid}")]
    public async Task<IActionResult> UpdateShift(
        Guid id,
        [FromBody] UpsertShiftRequestDto request,
        CancellationToken ct = default)
    {
        if (Demo.IsRestricted(user))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "Work shift schedules are locked in public demo mode."
            });
        }
        if (!ModelState.IsValid) return ValidationProblem(ModelState);
        if (!TryParseTime(request.StartTime, out var start) || !TryParseTime(request.EndTime, out var end))
        {
            return BadRequest(new { message = "Start and end times must use 24-hour HH:mm format." });
        }
        if (start == end)
        {
            return BadRequest(new { message = "Shift start and end time cannot be identical." });
        }

        var shift = await db.WorkShifts.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (shift is null) return NotFound(new { message = "Shift not found." });

        shift.Name = request.Name.Trim();
        shift.StartTime = start;
        shift.EndTime = end;
        await db.SaveChangesAsync(ct);
        return Ok(new { message = "Shift updated." });
    }

    [Authorize(Roles = "SuperAdmin")]
    [HttpDelete("shifts/{id:guid}")]
    public async Task<IActionResult> DeleteShift(Guid id, CancellationToken ct = default)
    {
        if (Demo.IsRestricted(user))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "Work shift schedules are locked in public demo mode."
            });
        }

        var shift = await db.WorkShifts.SingleOrDefaultAsync(s => s.Id == id, ct);
        if (shift is null) return NotFound(new { message = "Shift not found." });

        var totalShifts = await db.WorkShifts.AsNoTracking().CountAsync(ct);
        if (totalShifts <= 1)
        {
            return Conflict(new { message = "Cannot delete the last remaining shift." });
        }

        var hasLogs = await db.ProductionLogs.AsNoTracking().AnyAsync(p => p.ShiftId == id, ct);
        if (hasLogs)
        {
            return Conflict(new { message = "This shift has recorded production logs and cannot be deleted. Edit its hours instead." });
        }

        db.WorkShifts.Remove(shift);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static bool TryParseTime(string raw, out TimeSpan result)
    {
        if (TimeSpan.TryParseExact(raw.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out result) &&
            result >= TimeSpan.Zero && result < TimeSpan.FromHours(24))
        {
            return true;
        }
        result = default;
        return false;
    }
}
