using Microsoft.EntityFrameworkCore;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Services;
using Xunit;

namespace SmartFactoryCMMS.Api.Tests;

public sealed class PredictiveHealthHybridTests
{
    private static ApplicationDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options);

    [Fact]
    public async Task BriefWarningBlipOnOpticalScannerDoesNotDropHealthByTenPoints()
    {
        await using var db = CreateDb();
        var hall = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var qc05 = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "Optical & Voltage Scanner QC-05",
            Category = "Inspection",
            SerialNumber = "QC05-2023",
            FactoryHallId = hall.Id,
            Status = MachineStatus.Running,
            TotalOperatingHours = 1_430,
            StaticProperties = "{\"NormTemp\": 28.0, \"BaseVib\": 0.3, \"NormPower\": 3.0}",
            IsActive = true
        };
        db.FactoryHalls.Add(hall);
        db.Machines.Add(qc05);
        db.AlertThresholds.AddRange(
            new AlertThreshold { Id = Guid.NewGuid(), MachineId = qc05.Id, MetricType = "Temperature", WarningValue = 43.0m, CriticalValue = 58.0m },
            new AlertThreshold { Id = Guid.NewGuid(), MachineId = qc05.Id, MetricType = "Vibration", WarningValue = 2.3m, CriticalValue = 4.3m });

        var now = DateTime.UtcNow;
        // 8 hours of steady nominal readings across 15-minute buckets
        for (var i = 1; i <= 32; i++)
        {
            db.TelemetryRead.Add(new TelemetryRead
            {
                Id = Guid.NewGuid(),
                MachineId = qc05.Id,
                Timestamp = now.AddMinutes(-i * 15),
                Temperature = 28.2m,
                Vibration = 0.32m,
                NetworkLatencyMs = 18
            });
        }
        await db.SaveChangesAsync();

        var service = new PredictiveHealthService(db);
        var baseline = await service.EvaluateAsync(hall.Id, persistSnapshot: false, machineIdFilter: qc05.Id, CancellationToken.None);
        var baselineScore = Assert.Single(baseline.Machines).HealthScore;

        // Now temperature nudges +0.9C above Warning (43.9C) for a single brief sample and status flips to Warning
        qc05.Status = MachineStatus.Warning;
        db.TelemetryRead.Add(new TelemetryRead
        {
            Id = Guid.NewGuid(),
            MachineId = qc05.Id,
            Timestamp = now.AddSeconds(-15),
            Temperature = 43.9m,
            Vibration = 0.35m,
            NetworkLatencyMs = 20
        });
        await db.SaveChangesAsync();

        var afterBlip = await service.EvaluateAsync(hall.Id, persistSnapshot: false, machineIdFilter: qc05.Id, CancellationToken.None);
        var blipScore = Assert.Single(afterBlip.Machines).HealthScore;

        // A single brief +0.9C warning blip must NOT cause a discontinuous -10 pt cliff drop
        Assert.InRange(baselineScore - blipScore, 0, 2);
        Assert.True(blipScore >= 90, $"Expected smooth healthy score after brief +0.9C blip, got {blipScore}");
    }

    [Fact]
    public async Task HighTemperatureOvenAtNominalBaselineIsNotFalselyPenalized()
    {
        await using var db = CreateDb();
        var hall = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall B" };
        var oven = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "Thermal Curing Oven TO-24",
            Category = "Thermal",
            SerialNumber = "TO24-2021",
            FactoryHallId = hall.Id,
            Status = MachineStatus.Running,
            TotalOperatingHours = 900,
            StaticProperties = "{\"NormTemp\": 175.0, \"BaseVib\": 1.1, \"NormPower\": 72.0}",
            IsActive = true
        };
        db.FactoryHalls.Add(hall);
        db.Machines.Add(oven);
        db.AlertThresholds.Add(new AlertThreshold
        {
            Id = Guid.NewGuid(),
            MachineId = oven.Id,
            MetricType = "Temperature",
            WarningValue = 190.0m,
            CriticalValue = 205.0m
        });

        var now = DateTime.UtcNow;
        for (var i = 1; i <= 16; i++)
        {
            db.TelemetryRead.Add(new TelemetryRead
            {
                Id = Guid.NewGuid(),
                MachineId = oven.Id,
                Timestamp = now.AddMinutes(-i * 15),
                Temperature = 175.5m,
                Vibration = 1.1m
            });
        }
        await db.SaveChangesAsync();

        var service = new PredictiveHealthService(db);
        var res = await service.EvaluateAsync(hall.Id, persistSnapshot: false, machineIdFilter: oven.Id, CancellationToken.None);
        var item = Assert.Single(res.Machines);

        // 175.5C is nominal for TO-24 even though 175/205 = 85.4% — normalized envelope yields high health
        Assert.True(item.HealthScore >= 94, $"Expected >= 94 for oven at nominal 175.5C, got {item.HealthScore}");
        Assert.Equal("Healthy", item.RiskLevel);
    }

    [Fact]
    public async Task SustainedExposureDegradesHealthAndEwmaSmoothsShortRefreshChanges()
    {
        await using var db = CreateDb();
        var hall = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var machine = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "CNC Mill MC-12",
            Category = "Milling",
            SerialNumber = "MC12-2022",
            FactoryHallId = hall.Id,
            Status = MachineStatus.Warning,
            TotalOperatingHours = 2_400,
            StaticProperties = "{\"NormTemp\": 60.0, \"BaseVib\": 2.0, \"NormPower\": 35.0}",
            IsActive = true
        };
        db.FactoryHalls.Add(hall);
        db.Machines.Add(machine);
        db.AlertThresholds.Add(new AlertThreshold
        {
            Id = Guid.NewGuid(),
            MachineId = machine.Id,
            MetricType = "Temperature",
            WarningValue = 75.0m,
            CriticalValue = 90.0m
        });

        var now = DateTime.UtcNow;
        // 12 sustained 15-minute buckets above warning (84C) + 12 consecutive recent minutes above warning
        for (var i = 1; i <= 12; i++)
        {
            db.TelemetryRead.Add(new TelemetryRead
            {
                Id = Guid.NewGuid(),
                MachineId = machine.Id,
                Timestamp = now.AddMinutes(-i * 15),
                Temperature = 84.0m,
                Vibration = 2.0m
            });
            db.TelemetryRead.Add(new TelemetryRead
            {
                Id = Guid.NewGuid(),
                MachineId = machine.Id,
                Timestamp = now.AddMinutes(-i),
                Temperature = 85.0m,
                Vibration = 2.0m
            });
        }
        await db.SaveChangesAsync();

        var service = new PredictiveHealthService(db);
        var unsmoothed = await service.EvaluateAsync(hall.Id, persistSnapshot: false, machineIdFilter: machine.Id, CancellationToken.None);
        var sustainedScore = Assert.Single(unsmoothed.Machines).HealthScore;
        Assert.True(sustainedScore < 75, $"Expected sustained 84-85C exposure to push machine into Watchlist/Critical (<75), got {sustainedScore}");

        // With a very recent stored snapshot at 90 (2 minutes ago), EWMA + short-refresh clamp damps abrupt jump to <= 3 pts
        db.MachinePredictions.Add(new MachinePrediction
        {
            Id = Guid.NewGuid(),
            MachineId = machine.Id,
            CalculatedAt = now.AddMinutes(-2),
            HealthScore = 90,
            RemainingUsefulLifeHours = 2000,
            PredictedFailureComponent = "Nominal"
        });
        await db.SaveChangesAsync();

        var smoothed = await service.EvaluateAsync(hall.Id, persistSnapshot: false, machineIdFilter: machine.Id, CancellationToken.None);
        var dampedItem = Assert.Single(smoothed.Machines);
        Assert.InRange(90 - dampedItem.HealthScore, 1, 3);
    }

    [Fact]
    public async Task PredictiveOverviewReturnsPrimaryOpenWorkOrderIdForScheduledDeepLink()
    {
        await using var db = CreateDb();
        var hall = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var machine = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "Welder LW-02",
            Category = "Welding",
            FactoryHallId = hall.Id,
            Status = MachineStatus.Warning,
            TotalOperatingHours = 2_000,
            IsActive = true
        };
        var predWo = new WorkOrder
        {
            Id = Guid.NewGuid(),
            TicketNumber = "WO-PRED-1",
            MachineId = machine.Id,
            Title = "Inspect thermal loop",
            Type = "Predictive",
            Status = "Open",
            CreatedAt = DateTime.UtcNow.AddHours(-2)
        };
        var critWo = new WorkOrder
        {
            Id = Guid.NewGuid(),
            TicketNumber = "WO-CRIT-1",
            MachineId = machine.Id,
            Title = "Urgent optics repair",
            Type = "Critical",
            Status = "InProgress",
            CreatedAt = DateTime.UtcNow.AddHours(-1)
        };
        db.FactoryHalls.Add(hall);
        db.Machines.Add(machine);
        db.WorkOrders.AddRange(predWo, critWo);
        await db.SaveChangesAsync();

        var service = new PredictiveHealthService(db);
        var res = await service.EvaluateAsync(hall.Id, persistSnapshot: false, machineIdFilter: machine.Id, CancellationToken.None);
        var item = Assert.Single(res.Machines);

        Assert.True(item.HasOpenPredictiveWorkOrder);
        Assert.Equal(critWo.Id, item.OpenPredictiveWorkOrderId);
    }
}
