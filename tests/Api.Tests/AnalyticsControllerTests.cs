using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SmartFactoryCMMS.Api.Controllers;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Services;
using SmartFactoryCMMS.Api.Services.Abstract;
using Xunit;

namespace SmartFactoryCMMS.Api.Tests;

public sealed class AnalyticsControllerTests
{
    private sealed class StubUserContext(UserRole role, Guid? hallId, bool authenticated = true) : IUserContext
    {
        public Guid? UserId => Guid.NewGuid();
        public string? Email => "analytics@smartfactory.local";
        public UserRole? Role => role;
        public Guid? FactoryHallId => hallId;
        public bool IsAuthenticated => authenticated;
        public bool IsSuperAdmin => role == UserRole.SuperAdmin;
        public bool IsHallAdmin => role == UserRole.HallAdmin;
        public bool IsTechnician => role == UserRole.Technician;
        public bool HasAccessToHall(Guid targetHallId) => IsSuperAdmin || FactoryHallId == targetHallId;
    }

    private static ApplicationDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }

    private static async Task<(Guid HallA, Guid HallB, Guid MachineA)> SeedAsync(ApplicationDbContext db)
    {
        var hallA = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var hallB = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall B" };
        var productA = new Product { Id = Guid.NewGuid(), Name = "Battery Pack", SKUNumber = "BP-75" };
        var lineA = new ProductionLine
        {
            Id = Guid.NewGuid(),
            Name = "EV Assembly Line",
            Status = "Running",
            FactoryHallId = hallA.Id,
            CurrentProductId = productA.Id
        };
        var shiftA = new WorkShift { Id = Guid.NewGuid(), Name = "Shift A (Morning)", StartTime = new TimeSpan(6, 0, 0), EndTime = new TimeSpan(14, 0, 0) };
        var shiftC = new WorkShift { Id = Guid.NewGuid(), Name = "Shift C (Night)", StartTime = new TimeSpan(22, 0, 0), EndTime = new TimeSpan(6, 0, 0) };
        var machineA = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "=CMD|CNC Mill #1", // Tests CSV formula-injection neutralization!
            Category = "Milling",
            SerialNumber = "CNC-01",
            FactoryHallId = hallA.Id,
            ProductionLineId = lineA.Id,
            OrderInLine = 1,
            CycleTimeSeconds = 8.0,
            TotalProduced = 12_400,
            TotalOperatingHours = 4_000,
            Status = MachineStatus.Running,
            IsActive = true
        };
        var machineB = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "Press B1",
            Category = "Press",
            SerialNumber = "PR-01",
            FactoryHallId = hallB.Id,
            TotalProduced = 5_000,
            TotalOperatingHours = 2_000,
            Status = MachineStatus.Running,
            IsActive = true
        };

        var now = DateTime.UtcNow;
        db.FactoryHalls.AddRange(hallA, hallB);
        db.Products.Add(productA);
        db.ProductionLines.Add(lineA);
        db.WorkShifts.AddRange(shiftA, shiftC);
        db.Machines.AddRange(machineA, machineB);

        db.ProductionLogs.AddRange(
            new ProductionLog
            {
                Id = Guid.NewGuid(),
                MachineId = machineA.Id,
                ShiftId = shiftA.Id,
                Timestamp = now.AddDays(-1),
                GoodParts = 980,
                DefectiveParts = 20,
                ActiveOperatingSeconds = 25_920, // 90% of 28,800s
                IdealCycleTimeSeconds = 10,
                AverageCycleTimeSeconds = 10 // 100% performance
            },
            new ProductionLog
            {
                Id = Guid.NewGuid(),
                MachineId = machineB.Id,
                ShiftId = shiftA.Id,
                Timestamp = now.AddDays(-1),
                GoodParts = 500,
                DefectiveParts = 0,
                ActiveOperatingSeconds = 28_800,
                IdealCycleTimeSeconds = 10,
                AverageCycleTimeSeconds = 10
            });

        // 720 samples @ 5s = 1 hour of 36 kW -> 36.0 kWh; keep 2 samples of 360 kW => 720 * 5 / 3600 = 1.0 kWh
        db.TelemetryRead.AddRange(
            new TelemetryRead
            {
                Id = Guid.NewGuid(),
                MachineId = machineA.Id,
                Timestamp = now.AddHours(-3),
                PowerLoadKw = 360.0m
            },
            new TelemetryRead
            {
                Id = Guid.NewGuid(),
                MachineId = machineA.Id,
                Timestamp = now.AddHours(-2),
                PowerLoadKw = 360.0m
            },
            new TelemetryRead
            {
                Id = Guid.NewGuid(),
                MachineId = machineB.Id,
                Timestamp = now.AddHours(-2),
                PowerLoadKw = 720.0m
            });

        db.Incidents.AddRange(
            new Incident { Id = Guid.NewGuid(), MachineId = machineA.Id, Severity = "Critical", Status = "Resolved", Message = "Overheating", TriggeredAt = now.AddDays(-1) },
            new Incident { Id = Guid.NewGuid(), MachineId = machineA.Id, Severity = "Warning", Status = "Resolved", Message = "Vibration spike", TriggeredAt = now.AddDays(-2) },
            new Incident { Id = Guid.NewGuid(), MachineId = machineB.Id, Severity = "Critical", Status = "Active", Message = "E-Stop", TriggeredAt = now.AddHours(-1) });

        db.WorkOrders.AddRange(
            new WorkOrder { Id = Guid.NewGuid(), TicketNumber = "WO-1", MachineId = machineA.Id, Title = "PM Check", Type = "Routine", Status = "Resolved", CreatedAt = now.AddHours(-10), ResolvedAt = now.AddHours(-4) },
            new WorkOrder { Id = Guid.NewGuid(), TicketNumber = "WO-2", MachineId = machineA.Id, Title = "Emergency fix", Type = "Critical", Status = "Open", CreatedAt = now.AddHours(-2) });

        await db.SaveChangesAsync();
        return (hallA.Id, hallB.Id, machineA.Id);
    }

    [Fact]
    public async Task OverviewComputesKwhLineOutputWearOeeAndEnforcesHallScope()
    {
        await using var db = CreateDb();
        var (hallA, hallB, machineA) = await SeedAsync(db);
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var controller = new AnalyticsController(db, new StubUserContext(UserRole.HallAdmin, hallA), memoryCache);

        // Foreign hall denied
        Assert.IsType<NotFoundObjectResult>((await controller.GetOverview("7d", hallB)).Result);

        var ok = Assert.IsType<OkObjectResult>((await controller.GetOverview("7d", null)).Result);
        var dto = Assert.IsType<AnalyticsOverviewDto>(ok.Value);

        Assert.Equal("7d", dto.Range);
        Assert.Equal(7, dto.DailyTrends.Count);
        Assert.True(dto.Kpis.HasProductionLogs);
        Assert.Equal(1.0, dto.Kpis.EstimatedEnergyKwh); // (360 + 360) * 5 / 3600 = 1.0 kWh
        Assert.Equal(360.0, dto.Kpis.AvgMachinePowerKw);
        Assert.Equal(980, dto.Kpis.WindowGoodParts);
        Assert.Equal(12_400, dto.Kpis.AllTimeFinishedUnits);
        Assert.Equal(88.2, dto.Kpis.OeePercent);
        Assert.Equal(6.0, dto.Kpis.MttrHours);
        Assert.Equal(2, dto.Kpis.TotalIncidentsCount);
        Assert.Equal(1, dto.Kpis.CriticalIncidentsCount);
        Assert.NotEmpty(dto.FaultHeatmap);

        // Production Line Output
        var line = Assert.Single(dto.ProductionLines);
        Assert.Equal("EV Assembly Line", line.LineName);
        Assert.Equal("Battery Pack", line.ProductName);
        Assert.Equal(12_400, line.FinishedUnitsAllTime);
        Assert.Equal(980, line.WindowGoodParts);
        Assert.Equal(8.0, line.BottleneckCycleSeconds);

        // Wear vs Operating Hours
        var wear = Assert.Single(dto.WearProfiles);
        Assert.Equal(machineA, wear.MachineId);
        Assert.Equal(4_000, wear.OperatingHours);
        Assert.Equal("Lifecycle", wear.WearSource);
        Assert.True(wear.WearPercent >= 50.0); // 4000/8000 = 50% + critical stress

        // Category Energy
        var cat = Assert.Single(dto.Categories);
        Assert.Equal("Milling", cat.Category);
        Assert.Equal(1.0, cat.EstimatedEnergyKwh);

        // Tenant cache isolation: HallB admin must not receive HallA cached snapshot
        var controllerB = new AnalyticsController(db, new StubUserContext(UserRole.HallAdmin, hallB), memoryCache);
        var okB = Assert.IsType<OkObjectResult>((await controllerB.GetOverview("7d", null)).Result);
        var dtoB = Assert.IsType<AnalyticsOverviewDto>(okB.Value);
        Assert.Single(dtoB.WearProfiles);
        Assert.Equal("Press B1", dtoB.WearProfiles[0].MachineName);
        Assert.Equal(720.0, dtoB.Kpis.AvgMachinePowerKw);
    }

    [Fact]
    public async Task ProductionLogAccumulatorUpsertsSingleRowPerShiftAndHandlesOvernightShift()
    {
        await using var db = CreateDb();
        var (hallA, _, machineId) = await SeedAsync(db);
        var machine = await db.Machines.SingleAsync(m => m.Id == machineId);

        // Overnight timestamp 23:30 UTC falls into Shift C (22:00 - 06:00)
        var t1 = new DateTime(2026, 11, 26, 23, 30, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 11, 26, 23, 31, 0, DateTimeKind.Utc);

        await ProductionLogAccumulator.RecordAsync(db, machine, deltaProduced: 10, deltaActiveSeconds: 50, isDegraded: false, t1);
        await db.SaveChangesAsync();

        await ProductionLogAccumulator.RecordAsync(db, machine, deltaProduced: 20, deltaActiveSeconds: 100, isDegraded: true, t2);
        await db.SaveChangesAsync();

        var nightShift = await db.WorkShifts.SingleAsync(s => s.Name.Contains("Night"));
        var logs = await db.ProductionLogs
            .Where(p => p.MachineId == machineId && p.ShiftId == nightShift.Id && p.Timestamp >= t1.Date)
            .ToListAsync();

        var row = Assert.Single(logs);
        Assert.Equal(29, row.GoodParts);      // 10 + 19 good
        Assert.Equal(1, row.DefectiveParts);  // ~5% of 20 degraded = 1 defect
        Assert.Equal(150, row.ActiveOperatingSeconds);
    }

    [Fact]
    public async Task CsvExportNeutralizesSpreadsheetFormulaInjection()
    {
        await using var db = CreateDb();
        var (hallA, _, _) = await SeedAsync(db);
        var controller = new AnalyticsController(db, new StubUserContext(UserRole.HallAdmin, hallA))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var file = Assert.IsType<FileContentResult>(await controller.ExportCsv("30d", null));
        Assert.Equal("text/csv; charset=utf-8", file.ContentType);
        Assert.Equal("nosniff", controller.Response.Headers["X-Content-Type-Options"].ToString());

        var csvText = Encoding.UTF8.GetString(file.FileContents);
        Assert.Contains("\"'=CMD|CNC Mill #1\"", csvText);
        Assert.DoesNotContain("\"=CMD|CNC Mill #1\"", csvText);
    }

    [Fact]
    public async Task UnboundedRangeIsClampedToDefault30dWindow()
    {
        await using var db = CreateDb();
        var (hallA, _, _) = await SeedAsync(db);
        var controller = new AnalyticsController(db, new StubUserContext(UserRole.HallAdmin, hallA));

        var ok = Assert.IsType<OkObjectResult>((await controller.GetOverview("all", null)).Result);
        var dto = Assert.IsType<AnalyticsOverviewDto>(ok.Value);

        Assert.Equal("30d", dto.Range);
        Assert.Equal(30, dto.DailyTrends.Count);
    }

    [Fact]
    public void SqlServerQueriesTranslateWithoutClientEvaluation()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=localhost;Database=SmartFactoryTranslationCheck;Trusted_Connection=True;")
            .Options;

        using var db = new ApplicationDbContext(options);
        var fromUtc = DateTime.UtcNow.AddDays(-30);
        var nowUtc = DateTime.UtcNow;

        var dailyTelSql = db.TelemetryRead.AsNoTracking()
            .Where(t => t.Timestamp >= fromUtc && t.Timestamp <= nowUtc)
            .GroupBy(t => new { t.Timestamp.Year, t.Timestamp.Month, t.Timestamp.Day })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                SampleCount = g.LongCount(),
                PowerSum = g.Sum(x => x.PowerLoadKw ?? 0m)
            })
            .ToQueryString();

        Assert.Contains("GROUP BY", dailyTelSql, StringComparison.OrdinalIgnoreCase);

        var hourlyIncSql = db.Incidents.AsNoTracking()
            .Where(i => i.TriggeredAt >= fromUtc && i.TriggeredAt <= nowUtc)
            .GroupBy(i => new { i.TriggeredAt.Year, i.TriggeredAt.Month, i.TriggeredAt.Day, i.TriggeredAt.Hour, i.Severity })
            .Select(g => new { g.Key.Year, g.Key.Month, g.Key.Day, g.Key.Hour, g.Key.Severity, Count = g.Count() })
            .ToQueryString();

        Assert.Contains("GROUP BY", hourlyIncSql, StringComparison.OrdinalIgnoreCase);

        var mttrSql = db.WorkOrders.AsNoTracking()
            .Where(w => w.Status == "Resolved" && w.ResolvedAt != null && w.ResolvedAt >= w.CreatedAt)
            .Select(w => (double?)EF.Functions.DateDiffMinute(w.CreatedAt, w.ResolvedAt!.Value))
            .ToQueryString();

        Assert.Contains("DATEDIFF(minute", mttrSql, StringComparison.OrdinalIgnoreCase);
    }
}
