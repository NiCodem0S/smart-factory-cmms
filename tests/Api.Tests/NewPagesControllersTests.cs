using Microsoft.AspNetCore.Identity;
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

public sealed class NewPagesControllersTests
{
    private sealed class StubUserContext(Guid userId, UserRole role, Guid? hallId) : IUserContext
    {
        public Guid? UserId => userId;
        public string? Email => "admin@smartfactory.local";
        public UserRole? Role => role;
        public Guid? FactoryHallId => hallId;
        public bool IsAuthenticated => true;
        public bool IsSuperAdmin => role == UserRole.SuperAdmin;
        public bool IsHallAdmin => role == UserRole.HallAdmin;
        public bool IsTechnician => role == UserRole.Technician;
        public bool HasAccessToHall(Guid targetHallId) => IsSuperAdmin || FactoryHallId == targetHallId;
    }

    private static ApplicationDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    [Fact]
    public async Task PredictiveHealthScoresPersistsSnapshotsAndEnforcesHallScope()
    {
        await using var db = CreateDb();
        var hallA = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var hallB = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall B" };
        var mHot = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "Hot Welder",
            Category = "Welding",
            SerialNumber = "HW-01",
            FactoryHallId = hallA.Id,
            Status = MachineStatus.Error,
            TotalOperatingHours = 6_800,
            IsActive = true
        };
        var mOtherHall = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "Hall B Unit",
            Category = "Press",
            FactoryHallId = hallB.Id,
            Status = MachineStatus.Running,
            TotalOperatingHours = 500,
            IsActive = true
        };

        db.FactoryHalls.AddRange(hallA, hallB);
        db.Machines.AddRange(mHot, mOtherHall);
        db.AlertThresholds.Add(new AlertThreshold { Id = Guid.NewGuid(), MachineId = mHot.Id, MetricType = "Temperature", WarningValue = 80, CriticalValue = 95 });
        db.TelemetryRead.Add(new TelemetryRead { Id = Guid.NewGuid(), MachineId = mHot.Id, Timestamp = DateTime.UtcNow.AddMinutes(-10), Temperature = 98m, Vibration = 2m });
        await db.SaveChangesAsync();

        var controller = new PredictiveHealthController(db, new StubUserContext(Guid.NewGuid(), UserRole.HallAdmin, hallA.Id));

        // Foreign hall denied
        Assert.IsType<NotFoundObjectResult>((await controller.GetOverview(hallB.Id)).Result);

        // Recalculate persists to MachinePredictions
        var ok = Assert.IsType<OkObjectResult>((await controller.RecalculateAndPersist(null)).Result);
        var dto = Assert.IsType<PredictiveHealthOverviewDto>(ok.Value);
        var item = Assert.Single(dto.Machines);
        Assert.Equal(mHot.Id, item.MachineId);
        Assert.Equal("Critical", item.RiskLevel);
        Assert.Equal("Thermal Loop & Cooling", item.PredictedFailureComponent);
        Assert.Equal(1, await db.MachinePredictions.CountAsync());

        // Single-machine endpoint returns own-hall machine and denies foreign-hall machine
        var singleOk = Assert.IsType<OkObjectResult>((await controller.GetMachineHealth(mHot.Id)).Result);
        var singleDto = Assert.IsType<PredictiveMachineItemDto>(singleOk.Value);
        Assert.Equal(mHot.Id, singleDto.MachineId);
        Assert.Equal("Critical", singleDto.RiskLevel);
        Assert.IsType<NotFoundObjectResult>((await controller.GetMachineHealth(mOtherHall.Id)).Result);
    }

    [Fact]
    public async Task PlanningEnforcesUniqueSkuLineHallScopeAndShiftHistoryProtection()
    {
        await using var db = CreateDb();
        var hallA = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var hallB = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall B" };
        var lineA = new ProductionLine { Id = Guid.NewGuid(), Name = "Line A", Status = "Running", FactoryHallId = hallA.Id };
        var lineB = new ProductionLine { Id = Guid.NewGuid(), Name = "Line B", Status = "Running", FactoryHallId = hallB.Id };
        var shift1 = new WorkShift { Id = Guid.NewGuid(), Name = "Shift A", StartTime = new TimeSpan(6, 0, 0), EndTime = new TimeSpan(14, 0, 0) };
        var shift2 = new WorkShift { Id = Guid.NewGuid(), Name = "Shift B", StartTime = new TimeSpan(14, 0, 0), EndTime = new TimeSpan(22, 0, 0) };
        var mA = new Machine { Id = Guid.NewGuid(), Name = "M1", Category = "CNC", FactoryHallId = hallA.Id, ProductionLineId = lineA.Id, CycleTimeSeconds = 8.0, IsActive = true };

        db.FactoryHalls.AddRange(hallA, hallB);
        db.ProductionLines.AddRange(lineA, lineB);
        db.WorkShifts.AddRange(shift1, shift2);
        db.Machines.Add(mA);
        db.ProductionLogs.Add(new ProductionLog
        {
            Id = Guid.NewGuid(),
            MachineId = mA.Id,
            ShiftId = shift1.Id,
            Timestamp = DateTime.UtcNow,
            GoodParts = 100,
            DefectiveParts = 0,
            ActiveOperatingSeconds = 25_920, // 90% of 8h
            IdealCycleTimeSeconds = 8.0m,
            AverageCycleTimeSeconds = 8.0m
        });
        await db.SaveChangesAsync();

        var hallAdminCtrl = new PlanningController(db, new StubUserContext(Guid.NewGuid(), UserRole.HallAdmin, hallA.Id));

        // Create product + reject duplicate SKU
        var createdOk = Assert.IsType<OkObjectResult>((await hallAdminCtrl.CreateProduct(new("EV Module", "sku-01", "Desc"))).Result);
        var prod = Assert.IsType<PlanningProductDto>(createdOk.Value);
        Assert.Equal("SKU-01", prod.SkuNumber);
        Assert.IsType<ConflictObjectResult>((await hallAdminCtrl.CreateProduct(new("Dup", "SKU-01", null))).Result);

        var createdSecondOk = Assert.IsType<OkObjectResult>((await hallAdminCtrl.CreateProduct(new("Battery Pack", "SKU-02", null))).Result);
        var prod2 = Assert.IsType<PlanningProductDto>(createdSecondOk.Value);

        // Initial assignment to an unassigned line succeeds; foreign line denied (404)
        Assert.IsType<OkObjectResult>(await hallAdminCtrl.AssignLineProduct(lineA.Id, new(prod.Id)));
        Assert.IsType<NotFoundObjectResult>(await hallAdminCtrl.AssignLineProduct(lineB.Id, new(prod.Id)));

        // Reassigning a line that already has a dedicated product is rejected (409 Conflict)
        Assert.IsType<ConflictObjectResult>(await hallAdminCtrl.AssignLineProduct(lineA.Id, new(prod2.Id)));
        Assert.IsType<ConflictObjectResult>(await hallAdminCtrl.AssignLineProduct(lineA.Id, new((Guid?)null)));

        // Overview returns per-line shift capacity, 7d output, and 7d OEE
        var overviewOk = Assert.IsType<OkObjectResult>((await hallAdminCtrl.GetOverview(null)).Result);
        var overview = Assert.IsType<PlanningOverviewDto>(overviewOk.Value);
        var lineAssignment = Assert.Single(overview.Lines);
        Assert.Equal(lineA.Id, lineAssignment.LineId);
        Assert.Equal(prod.Id, lineAssignment.CurrentProductId);
        Assert.Equal(8.0, lineAssignment.BottleneckCycleSeconds);
        Assert.Equal(3_600, lineAssignment.TargetUnitsPerShift); // 8h * 3600 / 8s = 3600
        Assert.Equal(8.0, lineAssignment.ReferenceShiftHours);
        Assert.Equal(100, lineAssignment.UnitsLogged7d);
        Assert.Equal(90.0, lineAssignment.Oee7dPercent);

        // SuperAdmin cannot delete shift with recorded logs (409 Conflict), can delete unused shift
        var superCtrl = new PlanningController(db, new StubUserContext(Guid.NewGuid(), UserRole.SuperAdmin, null));
        Assert.IsType<ConflictObjectResult>(await superCtrl.DeleteShift(shift1.Id));
        Assert.IsType<NoContentResult>(await superCtrl.DeleteShift(shift2.Id));
    }

    [Fact]
    public async Task TeamControllerPreventsPrivilegeEscalationSelfLockoutAndRevokesTokens()
    {
        await using var db = CreateDb();
        var hasher = new PasswordHasher<User>();
        var hallA = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var hallB = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall B" };
        var superId = Guid.NewGuid();
        var hallAdminId = Guid.NewGuid();
        var techA = new User { Id = Guid.NewGuid(), FullName = "Tech A", Email = "techa@sf.local", Role = UserRole.Technician, FactoryHallId = hallA.Id, IsActive = true };
        var superUser = new User { Id = superId, FullName = "Root Admin", Email = "root@sf.local", Role = UserRole.SuperAdmin, IsActive = true };
        var hallAdmin = new User { Id = hallAdminId, FullName = "Hall Admin A", Email = "ha@sf.local", Role = UserRole.HallAdmin, FactoryHallId = hallA.Id, IsActive = true };
        var machineA = new Machine { Id = Guid.NewGuid(), Name = "Press A1", Category = "Press", FactoryHallId = hallA.Id, IsActive = true };

        db.FactoryHalls.AddRange(hallA, hallB);
        db.Users.AddRange(superUser, hallAdmin, techA);
        db.Machines.Add(machineA);
        db.WorkOrders.Add(new WorkOrder
        {
            Id = Guid.NewGuid(),
            TicketNumber = "WO-2026-0001",
            MachineId = machineA.Id,
            AssignedUserId = techA.Id,
            Title = "Inspect hydraulic seals",
            Type = "Critical",
            Status = "Open",
            CreatedAt = DateTime.UtcNow.AddHours(-2),
            DueDate = DateTime.UtcNow.AddHours(6),
        });
        db.RefreshTokens.Add(new RefreshToken { Id = Guid.NewGuid(), UserId = techA.Id, TokenHash = "abc", ExpiresAt = DateTime.UtcNow.AddDays(1) });
        await db.SaveChangesAsync();

        var hallAdminCtrl = new TeamController(db, new StubUserContext(hallAdminId, UserRole.HallAdmin, hallA.Id), hasher);

        // Overview returns assigned open work orders inline for the identity inspector
        var overviewOk = Assert.IsType<OkObjectResult>((await hallAdminCtrl.GetOverview(null)).Result);
        var overview = Assert.IsType<TeamOverviewDto>(overviewOk.Value);
        var techDto = Assert.Single(overview.Members, m => m.Id == techA.Id);
        var assignedTicket = Assert.Single(techDto.AssignedTickets);
        Assert.Equal("WO-2026-0001", assignedTicket.TicketNumber);
        Assert.Equal("Press A1", assignedTicket.MachineName);

        // HallAdmin cannot escalate role when creating a user
        Assert.IsType<ForbidResult>((await hallAdminCtrl.CreateUser(new("Evil Admin", "evil@sf.local", "Password123!", UserRole.SuperAdmin, null))).Result);
        Assert.IsType<ForbidResult>((await hallAdminCtrl.CreateUser(new("Evil HA", "evil2@sf.local", "Password123!", UserRole.HallAdmin, hallA.Id))).Result);

        // HallAdmin cannot deactivate self
        Assert.IsType<BadRequestObjectResult>(await hallAdminCtrl.UpdateUser(hallAdminId, new("Hall Admin A", UserRole.HallAdmin, hallA.Id, false)));

        // HallAdmin deactivating technician in own hall revokes refresh tokens immediately
        Assert.IsType<OkObjectResult>(await hallAdminCtrl.UpdateUser(techA.Id, new("Tech A", UserRole.Technician, hallA.Id, false)));
        var token = await db.RefreshTokens.SingleAsync(t => t.UserId == techA.Id);
        Assert.NotNull(token.RevokedAt);

        // SuperAdmin cannot disable the last active SuperAdmin (anti-lockout)
        var superCtrl = new TeamController(db, new StubUserContext(superId, UserRole.SuperAdmin, null), hasher);
        Assert.IsType<BadRequestObjectResult>(await superCtrl.UpdateUser(superId, new("Root Admin", UserRole.SuperAdmin, null, false)));
    }
}
