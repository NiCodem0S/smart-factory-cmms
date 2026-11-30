using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SmartFactoryCMMS.Api.Configuration;
using SmartFactoryCMMS.Api.Controllers;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Security;
using SmartFactoryCMMS.Api.Services.Abstract;
using Xunit;

namespace SmartFactoryCMMS.Api.Tests;

public sealed class SecurityHardeningTests
{
    private sealed class StubUserContext(Guid userId, UserRole role, Guid? hallId) : IUserContext
    {
        public Guid? UserId => userId;
        public string? Email => $"{role.ToString().ToLowerInvariant()}@smartfactory.local";
        public UserRole? Role => role;
        public Guid? FactoryHallId => hallId;
        public bool IsAuthenticated => true;
        public bool IsSuperAdmin => role == UserRole.SuperAdmin;
        public bool IsHallAdmin => role == UserRole.HallAdmin;
        public bool IsTechnician => role == UserRole.Technician;
        public bool HasAccessToHall(Guid targetHallId) => IsSuperAdmin || FactoryHallId == targetHallId;
    }

    private sealed class StubJwtTokenService : IJwtTokenService
    {
        public string GenerateToken(User user) => $"jwt-{user.Id}";
    }

    private sealed class FakeHubCallerContext(string connectionId) : HubCallerContext
    {
        public bool Aborted { get; private set; }
        public override string ConnectionId => connectionId;
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features { get; } = new Microsoft.AspNetCore.Http.Features.FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() => Aborted = true;
    }

    private static ApplicationDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    [Fact]
    public void JwtSecretValidatorRejectsWeakPlaceholderAndCompromisedKeys()
    {
        Assert.Throws<InvalidOperationException>(() => JwtSecretValidator.Validate("too-short", isDevelopment: true));
        Assert.Throws<InvalidOperationException>(() => JwtSecretValidator.Validate(new string('A', 64), isDevelopment: true));
        Assert.Throws<InvalidOperationException>(() => JwtSecretValidator.Validate("changeme-super-long-production-placeholder-key-12345", isDevelopment: false));

        // Strong random 64-byte secret passes in Production
        JwtSecretValidator.Validate("K8v!9pQ2#mZ7$xR4@nL1%wT6^yB3&cF0*hJ5(uD8)sG2+eV9=qN4-aM7_rX1~kP6", isDevelopment: false);
    }

    [Fact]
    public void PasswordPolicyRejectsCommonAndLowComplexityPasswords()
    {
        Assert.False(PasswordPolicy.Validate("12345678").IsValid);
        Assert.False(PasswordPolicy.Validate("password123").IsValid);
        Assert.False(PasswordPolicy.Validate("onlylowercaseletters").IsValid);
        Assert.False(PasswordPolicy.Validate("Short1!").IsValid);

        Assert.True(PasswordPolicy.Validate("TestPassword123!").IsValid);
        Assert.True(PasswordPolicy.Validate("StrongPass99").IsValid);
    }

    [Fact]
    public void LoginLockoutEnforcesProgressiveCooldownAndClearsOnSuccess()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var lockout = new LoginLockoutService(cache);

        for (int i = 0; i < 4; i++)
        {
            var r = lockout.RecordFailure("user@sf.local", "10.0.0.1");
            Assert.False(r.IsNowLockedOut);
        }

        var fifth = lockout.RecordFailure("user@sf.local", "10.0.0.1");
        Assert.True(fifth.IsNowLockedOut);
        Assert.True(fifth.RetryAfterSeconds >= 115);

        var check = lockout.CheckLockout("user@sf.local", "10.0.0.1");
        Assert.True(check.IsLockedOut);

        lockout.RecordSuccess("user@sf.local", "10.0.0.1");
        Assert.False(lockout.CheckLockout("user@sf.local", "10.0.0.1").IsLockedOut);
    }

    [Fact]
    public async Task SecurityStampServiceRevokesPriorUserTokensAndSingleJti()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var stamp = new SecurityStampService(cache);
        var userId = Guid.NewGuid();
        var oldIssued = DateTimeOffset.UtcNow.AddMinutes(-2);

        Assert.False(await stamp.IsTokenRevokedAsync(userId, oldIssued, "jti-1"));

        await stamp.RevokeTokenIdAsync("jti-1", TimeSpan.FromMinutes(5));
        Assert.True(await stamp.IsTokenRevokedAsync(userId, oldIssued, "jti-1"));
        Assert.False(await stamp.IsTokenRevokedAsync(userId, oldIssued, "jti-2"));

        await stamp.RevokeUserTokensAsync(userId);
        Assert.True(await stamp.IsTokenRevokedAsync(userId, oldIssued, "jti-2"));
        Assert.False(await stamp.IsTokenRevokedAsync(userId, DateTimeOffset.UtcNow.AddSeconds(5), "jti-3"));
    }

    [Fact]
    public void WsTicketServiceAllowsNegotiatePeekAndConsumesOnceOnUpgrade()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var svc = new WsTicketService(cache);

        var ticket = svc.IssueTicket("header.payload.signature");
        Assert.True(WsTicketService.IsTicket(ticket));
        Assert.StartsWith("wst_", ticket);

        // Negotiate peek preserves ticket
        Assert.Equal("header.payload.signature", svc.ResolveTicket(ticket, consume: false));
        // Upgrade consumes ticket
        Assert.Equal("header.payload.signature", svc.ResolveTicket(ticket, consume: true));
        // Replay fails
        Assert.Null(svc.ResolveTicket(ticket, consume: true));
    }

    [Fact]
    public void HubConnectionTrackerEnforcesPerUserCapAndDisconnectsAll()
    {
        var tracker = new HubConnectionTracker();
        var userId = Guid.NewGuid();
        var contexts = new List<FakeHubCallerContext>();

        for (int i = 0; i < HubConnectionTracker.MaxConnectionsPerUser; i++)
        {
            var ctx = new FakeHubCallerContext($"conn-{i}");
            contexts.Add(ctx);
            Assert.True(tracker.TryRegister(userId, ctx));
        }

        // Exceeding cap is rejected
        Assert.False(tracker.TryRegister(userId, new FakeHubCallerContext("conn-overflow")));
        Assert.Equal(HubConnectionTracker.MaxConnectionsPerUser, tracker.GetConnectionCount(userId));

        // Disconnect aborts every active socket immediately
        var aborted = tracker.DisconnectUser(userId);
        Assert.Equal(HubConnectionTracker.MaxConnectionsPerUser, aborted);
        Assert.All(contexts, c => Assert.True(c.Aborted));
        Assert.Equal(0, tracker.GetConnectionCount(userId));
    }

    [Fact]
    public async Task SettingsControllerRejectsSsrfWebhookHosts()
    {
        await using var db = CreateDb();
        var superId = Guid.NewGuid();
        db.Users.Add(new User { Id = superId, FullName = "Root", Email = "root@sf.local", Role = UserRole.SuperAdmin, IsActive = true, PasswordHash = "x" });
        await db.SaveChangesAsync();

        var ctrl = new SettingsController(
            db,
            new StubUserContext(superId, UserRole.SuperAdmin, null),
            new PasswordHasher<User>(),
            new StubJwtTokenService(),
            Options.Create(new SimulationOptions()),
            new ServiceCollection().BuildServiceProvider())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        // Cloud metadata & non-Slack HTTPS endpoints rejected
        Assert.IsType<BadRequestObjectResult>((await ctrl.UpdatePlantSettings(new("Plant", "UTC", "PLN", 2m, "https://169.254.169.254/latest/meta-data/", 30, true, true))).Result);
        Assert.IsType<BadRequestObjectResult>((await ctrl.UpdatePlantSettings(new("Plant", "UTC", "PLN", 2m, "https://evil.example.com/services/abc", 30, true, true))).Result);
        Assert.IsType<BadRequestObjectResult>((await ctrl.UpdatePlantSettings(new("Plant", "UTC", "PLN", 2m, "https://hooks.slack.com:8443/services/abc", 30, true, true))).Result);

        // Official Slack incoming webhook accepted
        Assert.IsType<OkObjectResult>((await ctrl.UpdatePlantSettings(new("Plant", "UTC", "PLN", 2m, "https://hooks.slack.com/services/T00/B00/XXX", 30, true, true))).Result);
    }

    [Fact]
    public async Task MaintenanceAndPlanningEnforceStrictCrossHallIsolation()
    {
        await using var db = CreateDb();
        var hallA = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var hallB = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall B" };
        var lineA = new ProductionLine { Id = Guid.NewGuid(), Name = "Line A", FactoryHallId = hallA.Id, Status = "Running" };
        var lineB = new ProductionLine { Id = Guid.NewGuid(), Name = "Line B", FactoryHallId = hallB.Id, Status = "Running" };
        var shift = new WorkShift { Id = Guid.NewGuid(), Name = "Shift A", StartTime = new TimeSpan(6, 0, 0), EndTime = new TimeSpan(14, 0, 0) };
        var sharedProduct = new Product { Id = Guid.NewGuid(), Name = "Shared SKU", SKUNumber = "SKU-SHARED" };
        lineA.CurrentProductId = sharedProduct.Id;
        lineB.CurrentProductId = sharedProduct.Id;

        var machineA = new Machine { Id = Guid.NewGuid(), Name = "M-A", Category = "CNC", FactoryHallId = hallA.Id, ProductionLineId = lineA.Id, IsActive = true };
        var machineB = new Machine { Id = Guid.NewGuid(), Name = "M-B", Category = "CNC", FactoryHallId = hallB.Id, ProductionLineId = lineB.Id, IsActive = true };

        var superUser = new User { Id = Guid.NewGuid(), FullName = "Super Root", Email = "root@sf.local", Role = UserRole.SuperAdmin, IsActive = true, PasswordHash = "x" };
        var techA = new User { Id = Guid.NewGuid(), FullName = "Tech A", Email = "ta@sf.local", Role = UserRole.Technician, FactoryHallId = hallA.Id, IsActive = true, PasswordHash = "x" };
        var techB = new User { Id = Guid.NewGuid(), FullName = "Tech B", Email = "tb@sf.local", Role = UserRole.Technician, FactoryHallId = hallB.Id, IsActive = true, PasswordHash = "x" };

        db.FactoryHalls.AddRange(hallA, hallB);
        db.WorkShifts.Add(shift);
        db.Products.Add(sharedProduct);
        db.ProductionLines.AddRange(lineA, lineB);
        db.Machines.AddRange(machineA, machineB);
        db.Users.AddRange(superUser, techA, techB);
        db.ProductionLogs.AddRange(
            new ProductionLog { Id = Guid.NewGuid(), MachineId = machineA.Id, ShiftId = shift.Id, Timestamp = DateTime.UtcNow, GoodParts = 10 },
            new ProductionLog { Id = Guid.NewGuid(), MachineId = machineB.Id, ShiftId = shift.Id, Timestamp = DateTime.UtcNow, GoodParts = 900 }
        );
        await db.SaveChangesAsync();

        // 1. Maintenance: Technician in Hall A does not see SuperAdmin in assignees and cannot assign Tech B
        var maintCtrl = new MaintenanceController(db, new StubUserContext(techA.Id, UserRole.Technician, hallA.Id));
        var maintOk = Assert.IsType<OkObjectResult>((await maintCtrl.GetOverview()).Result);
        var maintDto = Assert.IsType<MaintenanceOverviewDto>(maintOk.Value);
        Assert.DoesNotContain(maintDto.Assignees, a => a.UserId == superUser.Id);
        Assert.DoesNotContain(maintDto.Assignees, a => a.UserId == techB.Id);

        var crossAssign = await maintCtrl.CreateWorkOrder(new CreateMaintenanceWorkOrderDto
        {
            MachineId = machineA.Id,
            Title = "Check spindle",
            Type = "Routine",
            AssignedUserId = techB.Id
        });
        Assert.IsType<BadRequestObjectResult>(crossAssign.Result);

        // 2. Planning: HallAdmin A cannot edit product actively used on Hall B's line, and shiftTotalLogs is scoped to Hall A
        var planCtrl = new PlanningController(db, new StubUserContext(Guid.NewGuid(), UserRole.HallAdmin, hallA.Id));
        Assert.IsType<ForbidResult>((await planCtrl.UpdateProduct(sharedProduct.Id, new("Tampered", "SKU-SHARED", null))).Result);

        var planOk = Assert.IsType<OkObjectResult>((await planCtrl.GetOverview()).Result);
        var planDto = Assert.IsType<PlanningOverviewDto>(planOk.Value);
        var shiftDto = Assert.Single(planDto.Shifts);
        Assert.Equal(1, shiftDto.HistoricalLogsCount); // Only Hall A's 1 log, not Hall B's
    }

    [Fact]
    public async Task PredictiveRecalculateDeniesTechnicianAndEnforcesCooldown()
    {
        await using var db = CreateDb();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var hallA = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var m = new Machine { Id = Guid.NewGuid(), Name = "Press 1", Category = "Press", FactoryHallId = hallA.Id, IsActive = true };
        db.FactoryHalls.Add(hallA);
        db.Machines.Add(m);
        await db.SaveChangesAsync();

        // Technician forbidden
        var techCtrl = new PredictiveHealthController(db, new StubUserContext(Guid.NewGuid(), UserRole.Technician, hallA.Id), cache)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        Assert.IsType<ForbidResult>((await techCtrl.RecalculateAndPersist(null)).Result);

        // HallAdmin first call succeeds, immediate second call hits 429 cooldown
        var adminCtrl = new PredictiveHealthController(db, new StubUserContext(Guid.NewGuid(), UserRole.HallAdmin, hallA.Id), cache)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        Assert.IsType<OkObjectResult>((await adminCtrl.RecalculateAndPersist(null)).Result);
        var second = Assert.IsType<ObjectResult>((await adminCtrl.RecalculateAndPersist(null)).Result);
        Assert.Equal(StatusCodes.Status429TooManyRequests, second.StatusCode);
    }
}
