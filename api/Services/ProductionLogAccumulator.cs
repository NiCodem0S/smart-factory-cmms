using Microsoft.EntityFrameworkCore;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.Models;

namespace SmartFactoryCMMS.Api.Services;

/// Accumulates live production deltas from both the simulator and real IoT/PLC devices
/// into existing ProductionLogs (one row per Machine x WorkShift x UTC day, zero schema changes).
public static class ProductionLogAccumulator
{
    private const int MaxShiftSeconds = 28_800; // 8-hour shift cap

    public static async Task RecordAsync(
        ApplicationDbContext db,
        Machine machine,
        int deltaProduced,
        int deltaActiveSeconds,
        bool isDegraded,
        DateTime utcNow,
        CancellationToken ct = default)
    {
        if (!machine.ProductionLineId.HasValue || (deltaProduced <= 0 && deltaActiveSeconds <= 0))
        {
            return;
        }

        var clampedSeconds = Math.Clamp(deltaActiveSeconds, 0, 300);
        var clampedParts = Math.Max(0, deltaProduced);
        if (clampedParts == 0 && clampedSeconds == 0)
        {
            return;
        }

        var shiftId = await ResolveShiftIdAsync(db, utcNow.TimeOfDay, ct);
        if (!shiftId.HasValue)
        {
            // No WorkShifts configured (e.g., isolated unit test) — skip safely.
            return;
        }

        var dayStart = utcNow.Date;
        var dayEnd = dayStart.AddDays(1);

        var existing = await db.ProductionLogs
            .Where(p => p.MachineId == machine.Id &&
                        p.ShiftId == shiftId.Value &&
                        p.Timestamp >= dayStart &&
                        p.Timestamp < dayEnd)
            .OrderByDescending(p => p.Timestamp)
            .FirstOrDefaultAsync(ct);

        var defectDelta = 0;
        if (clampedParts > 0 && isDegraded)
        {
            // Deterministic ~5% scrap rate while machine is degraded (Warning/Overheat/High wear).
            var priorTotal = (existing?.GoodParts ?? 0) + (existing?.DefectiveParts ?? 0);
            defectDelta = (priorTotal + clampedParts) / 20 - priorTotal / 20;
        }

        var goodDelta = Math.Max(0, clampedParts - defectDelta);
        var idealCycle = machine.CycleTimeSeconds > 0
            ? (decimal)Math.Round(machine.CycleTimeSeconds, 2)
            : 5.0m;

        if (existing is null)
        {
            var initialTotal = goodDelta + defectDelta;
            var avgCycle = ComputeCycleTime(idealCycle, clampedSeconds, initialTotal, isDegraded);
            db.ProductionLogs.Add(new ProductionLog
            {
                Id = Guid.NewGuid(),
                MachineId = machine.Id,
                ShiftId = shiftId.Value,
                Timestamp = utcNow,
                GoodParts = goodDelta,
                DefectiveParts = defectDelta,
                ActiveOperatingSeconds = Math.Min(MaxShiftSeconds, clampedSeconds),
                IdealCycleTimeSeconds = idealCycle,
                AverageCycleTimeSeconds = avgCycle
            });
            return;
        }

        existing.GoodParts += goodDelta;
        existing.DefectiveParts += defectDelta;
        existing.ActiveOperatingSeconds = Math.Min(MaxShiftSeconds, existing.ActiveOperatingSeconds + clampedSeconds);
        existing.IdealCycleTimeSeconds = idealCycle;
        existing.AverageCycleTimeSeconds = ComputeCycleTime(
            idealCycle,
            existing.ActiveOperatingSeconds,
            existing.GoodParts + existing.DefectiveParts,
            isDegraded);
        existing.Timestamp = utcNow;
    }

    private static decimal ComputeCycleTime(decimal idealCycle, int activeSeconds, int totalParts, bool isDegraded)
    {
        if (totalParts > 0 && activeSeconds > 0)
        {
            var observed = (decimal)activeSeconds / totalParts;
            var minAllowed = idealCycle * 0.85m;
            var maxAllowed = idealCycle * 2.50m;
            return Math.Round(Math.Clamp(observed, minAllowed, maxAllowed), 2);
        }

        return isDegraded ? Math.Round(idealCycle * 1.12m, 2) : idealCycle;
    }

    private static async Task<Guid?> ResolveShiftIdAsync(ApplicationDbContext db, TimeSpan timeOfDay, CancellationToken ct)
    {
        var shifts = await db.WorkShifts.AsNoTracking()
            .OrderBy(s => s.StartTime)
            .Select(s => new { s.Id, s.StartTime, s.EndTime })
            .ToListAsync(ct);

        if (shifts.Count == 0) return null;

        foreach (var shift in shifts)
        {
            if (shift.StartTime <= shift.EndTime)
            {
                if (timeOfDay >= shift.StartTime && timeOfDay < shift.EndTime)
                    return shift.Id;
            }
            else
            {
                // Overnight shift crossing midnight (e.g., 22:00 - 06:00)
                if (timeOfDay >= shift.StartTime || timeOfDay < shift.EndTime)
                    return shift.Id;
            }
        }

        return shifts[0].Id;
    }
}
