using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SmartFactoryCMMS.Api.Controllers;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Services.Abstract;
using Xunit;

namespace SmartFactoryCMMS.Api.Tests;

public sealed class ProductionLineDetailsTests
{
    private sealed class StubUserContext(UserRole role, Guid? hallId) : IUserContext
    {
        public Guid? UserId => Guid.NewGuid();
        public string? Email => "line@smartfactory.local";
        public UserRole? Role => role;
        public Guid? FactoryHallId => hallId;
        public bool IsAuthenticated => true;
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

    [Fact]
    public async Task DetailsComputesBottleneckEnergyStationsAndEnforcesHallScope()
    {
        await using var db = CreateDb();
        var hallA = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var hallB = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall B" };
        var product = new Product { Id = Guid.NewGuid(), Name = "Battery Module", SKUNumber = "BAT-75" };
        var line = new ProductionLine
        {
            Id = Guid.NewGuid(),
            Name = "EV Assembly",
            Status = "Running",
            OrderInHall = 1,
            FactoryHallId = hallA.Id,
            CurrentProductId = product.Id
        };
        var s1 = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "Infeed Feeder",
            Category = "Conveyance",
            SerialNumber = "CF-01",
            FactoryHallId = hallA.Id,
            ProductionLineId = line.Id,
            OrderInLine = 1,
            CycleTimeSeconds = 4.0,
            TotalProduced = 5_000,
            TotalOperatingHours = 1_200,
            Status = MachineStatus.Running,
            IsActive = true
        };
        var s2 = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "Laser Welder",
            Category = "Welding",
            SerialNumber = "LW-02",
            FactoryHallId = hallA.Id,
            ProductionLineId = line.Id,
            OrderInLine = 2,
            CycleTimeSeconds = 8.0, // Bottleneck: 3600 / 8 = 450 units/h
            TotalProduced = 4_850,  // End-of-line finished units
            TotalOperatingHours = 2_400,
            Status = MachineStatus.Warning,
            IsActive = true
        };

        var now = DateTime.UtcNow;
        db.FactoryHalls.AddRange(hallA, hallB);
        db.Products.Add(product);
        db.ProductionLines.Add(line);
        db.Machines.AddRange(s1, s2);
        db.TelemetryRead.Add(new TelemetryRead
        {
            Id = Guid.NewGuid(),
            MachineId = s2.Id,
            Timestamp = now.AddHours(-1),
            PowerLoadKw = 720.0m // 720 * 5 / 3600 = 1.0 kWh
        });
        db.Incidents.Add(new Incident
        {
            Id = Guid.NewGuid(),
            MachineId = s2.Id,
            Severity = "Warning",
            Status = "Active",
            Message = "Temp spike",
            TriggeredAt = now.AddMinutes(-10)
        });
        db.WorkOrders.Add(new WorkOrder
        {
            Id = Guid.NewGuid(),
            TicketNumber = "WO-LINE-1",
            MachineId = s2.Id,
            Title = "Inspect optics",
            Type = "Predictive",
            Status = "Open",
            CreatedAt = now.AddHours(-2)
        });
        await db.SaveChangesAsync();

        // Foreign hall denied
        var foreignController = new ProductionLinesController(null!, null!, db, new StubUserContext(UserRole.HallAdmin, hallB.Id));
        Assert.IsType<NotFoundObjectResult>((await foreignController.GetProductionLineDetails(line.Id, "7d")).Result);

        // Authorized hall
        var controller = new ProductionLinesController(null!, null!, db, new StubUserContext(UserRole.HallAdmin, hallA.Id));
        var ok = Assert.IsType<OkObjectResult>((await controller.GetProductionLineDetails(line.Id, "invalid")).Result);
        var dto = Assert.IsType<ProductionLineDetailsDto>(ok.Value);

        Assert.Equal("7d", dto.Range);
        Assert.Equal("EV Assembly", dto.Name);
        Assert.Equal("Battery Module", dto.ProductName);
        Assert.Equal(450, dto.TheoreticalUnitsPerHour);
        Assert.Equal(s2.Id, dto.BottleneckMachineId);
        Assert.Equal(4_850, dto.FinishedUnitsAllTime);
        Assert.Equal(1.0, dto.EstimatedEnergyKwh);
        Assert.Equal(2, dto.Stations.Count);
        Assert.True(dto.Stations[1].IsBottleneck);
        Assert.Single(dto.RecentIncidents);
        Assert.Single(dto.OpenWorkOrders);
    }
}
