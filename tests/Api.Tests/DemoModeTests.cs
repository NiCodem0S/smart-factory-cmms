using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartFactoryCMMS.Api.Configuration;
using SmartFactoryCMMS.Api.Controllers;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Security;
using SmartFactoryCMMS.Api.Services;
using SmartFactoryCMMS.Api.Services.Abstract;
using SmartFactoryCMMS.Api.Simulation;
using Xunit;

namespace SmartFactoryCMMS.Api.Tests;

public sealed class DemoModeTests
{
    private const string OwnerEmail = "secret.owner@private.example";
    private const string OwnerPassword = "OwnerSecretPassword!2026";

    private sealed class StubUserContext(Guid userId, string email, UserRole role, Guid? hallId = null) : IUserContext
    {
        public Guid? UserId => userId;
        public string? Email => email;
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
        public string GenerateToken(User user) => $"jwt-{user.Email}";
    }

    private static DemoModeOptions CreateDemoOptions() => new()
    {
        Enabled = true,
        OwnerEmail = OwnerEmail,
        OwnerPassword = OwnerPassword,
        OwnerFullName = "Hidden Plant Owner",
        AutoHealIntervalMinutes = 5,
        HaltedLineHealMinutes = 10,
        SoftResetIntervalHours = 4
    };

    private static ServiceProvider BuildTestServices(string dbName, DemoModeOptions demoOptions)
    {
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(opt => opt.UseInMemoryDatabase(dbName));
        services.AddSingleton(Options.Create(new SimulationOptions()));
        services.AddSingleton(Options.Create(demoOptions));
        services.AddSingleton<IDemoModeService, DemoModeService>();
        services.AddSingleton<DemoMaintenanceService>();
        services.AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>));
        return services.BuildServiceProvider();
    }

    private static SettingsController CreateSettingsController(
        ApplicationDbContext db,
        IServiceProvider services,
        IUserContext userContext,
        IDemoModeService demoMode)
    {
        return new SettingsController(
            db,
            userContext,
            new PasswordHasher<User>(),
            new StubJwtTokenService(),
            Options.Create(new SimulationOptions()),
            services,
            demoMode)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    [Fact]
    public async Task SettingsControllerLocksAllProtectedActionsForDemoAdminAndUnlocksForSecretOwner()
    {
        var dbName = Guid.NewGuid().ToString("N");
        var demoOptions = CreateDemoOptions();
        await using var services = BuildTestServices(dbName, demoOptions);
        var demoMode = services.GetRequiredService<IDemoModeService>();

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DatabaseSeeder.Seed(db);
        DatabaseSeeder.SeedOwnerAccount(db, demoOptions);

        var sys = await db.SystemSettings.FirstAsync();
        sys.SlackWebhookUrl = "https://hooks.slack.com/services/T000/B000/OWNERSECRET";
        var demoAdmin = await db.Users.SingleAsync(u => u.Email == "admin@smartfactory.com");
        var owner = await db.Users.SingleAsync(u => u.Email == OwnerEmail);
        var hall = await db.FactoryHalls.FirstAsync();

        var demoSession = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = demoAdmin.Id,
            TokenHash = "demo-hash",
            UserAgent = "Mozilla/5.0 (Windows NT 10.0) Chrome/131.0",
            CreatedByIp = "203.0.113.42",
            ExpiresAt = DateTime.UtcNow.AddDays(1)
        };
        var ownerSession = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = owner.Id,
            TokenHash = "owner-hash",
            UserAgent = "Mozilla/5.0 (Windows NT 10.0) Firefox/132.0",
            CreatedByIp = "198.51.100.7",
            ExpiresAt = DateTime.UtcNow.AddDays(1)
        };
        db.RefreshTokens.AddRange(demoSession, ownerSession);
        await db.SaveChangesAsync();

        // 1. Public demo SuperAdmin sees read-only overview, zero Slack webhook, zero IP addresses
        var demoCtx = new StubUserContext(demoAdmin.Id, demoAdmin.Email, UserRole.SuperAdmin);
        var demoCtrl = CreateSettingsController(db, services, demoCtx, demoMode);

        var overviewOk = Assert.IsType<OkObjectResult>((await demoCtrl.GetOverview()).Result);
        var overview = Assert.IsType<SettingsOverviewDto>(overviewOk.Value);
        Assert.NotNull(overview.DemoMode);
        Assert.True(overview.DemoMode!.IsEnabled);
        Assert.False(overview.DemoMode.IsDemoOwner);
        Assert.Null(overview.PlantSettings.SlackWebhookUrl);
        Assert.All(overview.Sessions, s => Assert.Null(s.IpAddress));

        // Every protected mutation returns 403 Forbidden for public demo SuperAdmin
        Assert.Equal(403, Assert.IsType<ObjectResult>((await demoCtrl.UpdateProfile(new("Hacked", "hacked@evil.com"))).Result).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>(await demoCtrl.ChangePassword(new(DatabaseSeeder.DemoSeedPassword, "NewStrongPass!99"))).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>(await demoCtrl.RevokeSession(demoSession.Id)).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>(await demoCtrl.RevokeOtherSessions()).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>((await demoCtrl.UpdatePlantSettings(new("Defaced", "UTC", "USD", 5m, null, 7, false, false))).Result).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>((await demoCtrl.UpdateRetentionPolicy(new(1))).Result).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>((await demoCtrl.RunRetentionPurge()).Result).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>((await demoCtrl.CreateHall(new("Hall Z"))).Result).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>((await demoCtrl.RenameHall(hall.Id, new("Defaced Hall"))).Result).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>(await demoCtrl.DeleteHall(hall.Id)).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>((await demoCtrl.RunDemoAutoHeal()).Result).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>((await demoCtrl.RunDemoSoftReset()).Result).StatusCode);

        // 2. Secret Owner account has full access while sessions STILL never leak IP addresses
        var ownerCtx = new StubUserContext(owner.Id, owner.Email, UserRole.SuperAdmin);
        var ownerCtrl = CreateSettingsController(db, services, ownerCtx, demoMode);

        var ownerOvOk = Assert.IsType<OkObjectResult>((await ownerCtrl.GetOverview()).Result);
        var ownerOv = Assert.IsType<SettingsOverviewDto>(ownerOvOk.Value);
        Assert.True(ownerOv.DemoMode!.IsDemoOwner);
        Assert.Equal("https://hooks.slack.com/services/T000/B000/OWNERSECRET", ownerOv.PlantSettings.SlackWebhookUrl);
        Assert.All(ownerOv.Sessions, s => Assert.Null(s.IpAddress));

        Assert.IsType<OkObjectResult>((await ownerCtrl.UpdatePlantSettings(
            new("Owner Plant Name", "Europe/Warsaw", "PLN", 3.5m, "https://hooks.slack.com/services/T000/B000/NEW", 45, true, true))).Result);
        Assert.IsType<OkObjectResult>((await ownerCtrl.UpdateRetentionPolicy(new(60))).Result);
        Assert.IsType<OkObjectResult>((await ownerCtrl.RunDemoAutoHeal()).Result);
    }

    [Fact]
    public async Task TeamSimulationAndPlanningControllersHideSecretOwnerAndBlockProtectedEditsInDemoMode()
    {
        var dbName = Guid.NewGuid().ToString("N");
        var demoOptions = CreateDemoOptions();
        await using var services = BuildTestServices(dbName, demoOptions);
        var demoMode = services.GetRequiredService<IDemoModeService>();

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DatabaseSeeder.Seed(db);
        DatabaseSeeder.SeedOwnerAccount(db, demoOptions);

        var demoAdmin = await db.Users.SingleAsync(u => u.Email == "admin@smartfactory.com");
        var owner = await db.Users.SingleAsync(u => u.Email == OwnerEmail);
        var tech = await db.Users.SingleAsync(u => u.Email == "technician@smartfactory.com");
        var baseProduct = await db.Products.FirstAsync(p => p.SKUNumber == "PROD-EV-BAT75");
        var baseShift = await db.WorkShifts.FirstAsync();
        var machine = await db.Machines.FirstAsync();

        var demoCtx = new StubUserContext(demoAdmin.Id, demoAdmin.Email, UserRole.SuperAdmin);
        var ownerCtx = new StubUserContext(owner.Id, owner.Email, UserRole.SuperAdmin);

        // TeamController hides the secret Owner account from public demo SuperAdmin
        var demoTeamCtrl = new TeamController(db, demoCtx, new PasswordHasher<User>(), demoMode: demoMode);
        var demoTeamOk = Assert.IsType<OkObjectResult>((await demoTeamCtrl.GetOverview()).Result);
        var demoTeam = Assert.IsType<TeamOverviewDto>(demoTeamOk.Value);
        Assert.DoesNotContain(demoTeam.Members, m => string.Equals(m.Email, OwnerEmail, StringComparison.OrdinalIgnoreCase));

        // Secret Owner sees themselves in TeamController
        var ownerTeamCtrl = new TeamController(db, ownerCtx, new PasswordHasher<User>(), demoMode: demoMode);
        var ownerTeamOk = Assert.IsType<OkObjectResult>((await ownerTeamCtrl.GetOverview()).Result);
        var ownerTeam = Assert.IsType<TeamOverviewDto>(ownerTeamOk.Value);
        Assert.Contains(ownerTeam.Members, m => string.Equals(m.Email, OwnerEmail, StringComparison.OrdinalIgnoreCase));

        // Demo admin cannot create, edit, or reset passwords in TeamController
        Assert.Equal(403, Assert.IsType<ObjectResult>((await demoTeamCtrl.CreateUser(new("Spam User", "spam@evil.com", "StrongPass123!", UserRole.Technician, tech.FactoryHallId))).Result).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>(await demoTeamCtrl.UpdateUser(tech.Id, new("Hacked Tech", UserRole.Technician, tech.FactoryHallId, false))).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>(await demoTeamCtrl.ResetPassword(tech.Id, new("StrongPass123!"))).StatusCode);

        // PlanningController blocks shifts CRUD and deleting/editing core seeded products in DemoMode
        var planCtrl = new PlanningController(db, demoCtx, demoMode);
        Assert.Equal(403, Assert.IsType<ObjectResult>((await planCtrl.CreateShift(new("Extra", "01:00", "02:00"))).Result).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>(await planCtrl.UpdateShift(baseShift.Id, new("Hacked", "01:00", "02:00"))).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>(await planCtrl.DeleteShift(baseShift.Id)).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>((await planCtrl.UpdateProduct(baseProduct.Id, new("Tampered", "PROD-EV-BAT75", null))).Result).StatusCode);
        Assert.Equal(403, Assert.IsType<ObjectResult>(await planCtrl.DeleteProduct(baseProduct.Id)).StatusCode);
    }

    [Fact]
    public async Task AutoHealResumesStalledLinesAndSoftResetCleansExtrasWhilePreservingTelemetry()
    {
        var dbName = Guid.NewGuid().ToString("N");
        var demoOptions = CreateDemoOptions();
        await using var services = BuildTestServices(dbName, demoOptions);
        var maintenance = services.GetRequiredService<DemoMaintenanceService>();
        var demoMode = services.GetRequiredService<IDemoModeService>();

        int baselineTelemetryCount;
        Guid extraUserId;
        Guid extraMachineId;
        Guid extraLineId;
        Guid extraProductId;
        Guid extraHallId;
        Guid extraWoId;

        using (var seedScope = services.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            DatabaseSeeder.Seed(db);
            DatabaseSeeder.SeedOwnerAccount(db, demoOptions);
            SimulationProfileSeeder.Seed(db);

            baselineTelemetryCount = await db.TelemetryRead.CountAsync();
            Assert.True(baselineTelemetryCount > 0);

            // Simulate stalled line past 10m grace period + recently halted line within grace period
            var line1 = await db.ProductionLines.Include(l => l.Machines).SingleAsync(l => l.Name == "EV Battery Pack Assembly");
            line1.TransitionStatus(ProductionLinePolicy.Halted, DateTime.UtcNow.AddMinutes(-25));
            foreach (var m in line1.Machines) m.Status = MachineStatus.Offline;

            var line2 = await db.ProductionLines.Include(l => l.Machines).SingleAsync(l => l.Name == "Engine Block CNC Machining");
            line2.TransitionStatus(ProductionLinePolicy.Halted, DateTime.UtcNow.AddMinutes(-2));

            // Mutate system settings & a baseline simulation profile
            var sys = await db.SystemSettings.FirstAsync();
            sys.SiteName = "Tampered Name";
            sys.RawTelemetryRetentionDays = 3;
            sys.SimulationAutomationEnabled = false;

            var firstProfile = await db.SimulationProfiles.FirstAsync();
            firstProfile.Preset = SimulationPreset.Chaos;
            firstProfile.OverheatingProbabilityPerHour = 0.95;

            // Add visitor-created extras across every entity type
            var hall1 = await db.FactoryHalls.FirstAsync();
            var extraHall = new FactoryHall { Id = Guid.NewGuid(), Name = "Visitor Test Hall Z" };
            extraHallId = extraHall.Id;
            var extraProduct = new Product { Id = Guid.NewGuid(), Name = "Visitor Widget", SKUNumber = "VIS-999" };
            extraProductId = extraProduct.Id;
            var extraLine = new ProductionLine
            {
                Id = Guid.NewGuid(),
                Name = "Visitor Temporary Line",
                FactoryHallId = hall1.Id,
                CurrentProductId = extraProduct.Id,
                Status = ProductionLinePolicy.Halted
            };
            extraLineId = extraLine.Id;
            var extraMachine = new Machine
            {
                Id = Guid.NewGuid(),
                Name = "Visitor Press",
                Category = "Press",
                SerialNumber = "VIS-M-01",
                FactoryHallId = hall1.Id,
                ProductionLineId = extraLine.Id,
                IsActive = true,
                Status = MachineStatus.Offline
            };
            extraMachineId = extraMachine.Id;
            var extraUser = new User
            {
                Id = Guid.NewGuid(),
                FullName = "Visitor Temp",
                Email = "temp@visitor.example",
                Role = UserRole.Technician,
                FactoryHallId = hall1.Id,
                IsActive = true,
                PasswordHash = "x"
            };
            extraUserId = extraUser.Id;
            var baseMachine = await db.Machines.FirstAsync();
            var extraWo = new WorkOrder
            {
                Id = Guid.NewGuid(),
                TicketNumber = "WO-2026-9999",
                MachineId = baseMachine.Id,
                AssignedUserId = extraUser.Id,
                Title = "Visitor test ticket",
                Type = "Routine",
                Status = "Open",
                CreatedAt = DateTime.UtcNow
            };
            extraWoId = extraWo.Id;

            db.FactoryHalls.Add(extraHall);
            db.Products.Add(extraProduct);
            db.ProductionLines.Add(extraLine);
            db.Machines.Add(extraMachine);
            db.Users.Add(extraUser);
            db.WorkOrders.Add(extraWo);
            db.TelemetryRead.Add(new TelemetryRead
            {
                Id = Guid.NewGuid(),
                MachineId = extraMachine.Id,
                Timestamp = DateTime.UtcNow,
                Temperature = 42m
            });
            await db.SaveChangesAsync();
        }

        // 1. Auto-Heal (non-forced) heals line1 (>10m halted), leaves line2 (<10m halted) untouched
        var heal = await maintenance.RunAutoHealAsync(force: false);
        Assert.True(heal.HealedLinesCount >= 1);

        using (var checkHealScope = services.CreateScope())
        {
            var db = checkHealScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var line1 = await db.ProductionLines.SingleAsync(l => l.Name == "EV Battery Pack Assembly");
            var line2 = await db.ProductionLines.SingleAsync(l => l.Name == "Engine Block CNC Machining");
            Assert.Equal(ProductionLinePolicy.Running, line1.Status);
            Assert.Equal(ProductionLinePolicy.Halted, line2.Status);
        }

        // 2. Soft Reset cleans all visitor extras, restores baseline settings & profiles, preserves baseline telemetry, and heals all lines
        var reset = await maintenance.RunSoftResetAsync();
        Assert.Equal(1, reset.RemovedExtraUsers);
        Assert.Equal(1, reset.RemovedExtraMachines);
        Assert.Equal(1, reset.RemovedExtraLines);
        Assert.Equal(1, reset.RemovedExtraProducts);
        Assert.Equal(1, reset.RemovedExtraHalls);
        Assert.Equal(1, reset.RemovedExtraWorkOrders);
        Assert.True(reset.ResetProfilesCount >= 1);

        using (var verifyScope = services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.False(await db.Users.AnyAsync(u => u.Id == extraUserId));
            Assert.False(await db.Machines.AnyAsync(m => m.Id == extraMachineId));
            Assert.False(await db.ProductionLines.AnyAsync(l => l.Id == extraLineId));
            Assert.False(await db.Products.AnyAsync(p => p.Id == extraProductId));
            Assert.False(await db.FactoryHalls.AnyAsync(h => h.Id == extraHallId));
            Assert.False(await db.WorkOrders.AnyAsync(w => w.Id == extraWoId));

            // Baseline accounts & secret Owner survive intact
            Assert.True(await db.Users.AnyAsync(u => u.Email == "admin@smartfactory.com" && u.IsActive));
            Assert.True(await db.Users.AnyAsync(u => u.Email == OwnerEmail && u.IsActive));

            // Baseline settings & simulation profiles restored
            var sys = await db.SystemSettings.FirstAsync();
            Assert.Equal(DatabaseSeeder.DefaultSiteName, sys.SiteName);
            Assert.Equal(DatabaseSeeder.DefaultRetentionDays, sys.RawTelemetryRetentionDays);
            Assert.True(sys.SimulationAutomationEnabled);
            Assert.All(await db.SimulationProfiles.ToListAsync(), p => Assert.Equal(SimulationPreset.Stable, p.Preset));

            // Baseline telemetry history is 100% preserved
            Assert.Equal(baselineTelemetryCount, await db.TelemetryRead.CountAsync());

            // All baseline lines healed to Running
            var line2 = await db.ProductionLines.SingleAsync(l => l.Name == "Engine Block CNC Machining");
            Assert.Equal(ProductionLinePolicy.Running, line2.Status);
        }

        // Status tracks last auto-heal and soft-reset timestamps
        var status = demoMode.GetStatus(new StubUserContext(Guid.NewGuid(), OwnerEmail, UserRole.SuperAdmin));
        Assert.NotNull(status.LastAutoHealAtUtc);
        Assert.NotNull(status.LastSoftResetAtUtc);
        Assert.NotNull(status.NextSoftResetAtUtc);
    }
}
