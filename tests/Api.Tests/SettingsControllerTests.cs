using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SmartFactoryCMMS.Api.Configuration;
using SmartFactoryCMMS.Api.Controllers;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Services.Abstract;
using Xunit;

namespace SmartFactoryCMMS.Api.Tests;

public sealed class SettingsControllerTests
{
    private sealed class StubUserContext(Guid userId, UserRole role, Guid? hallId) : IUserContext
    {
        public Guid? UserId => userId;
        public string? Email => "user@smartfactory.local";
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
        public string GenerateToken(User user) => $"stub-jwt-for-{user.Email}";
    }

    private static ApplicationDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static SettingsController CreateController(
        ApplicationDbContext db,
        IUserContext userContext,
        string? refreshCookieValue = null)
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var httpContext = new DefaultHttpContext();
        if (!string.IsNullOrEmpty(refreshCookieValue))
        {
            httpContext.Request.Headers.Cookie = $"cmms_refresh_token={refreshCookieValue}";
        }

        var ctrl = new SettingsController(
            db,
            userContext,
            new PasswordHasher<User>(),
            new StubJwtTokenService(),
            Options.Create(new SimulationOptions()),
            services)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = httpContext
            }
        };
        return ctrl;
    }

    private static string Sha256Hex(string raw) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();

    [Fact]
    public async Task ProfilePasswordAndSessionEndpointsEnforceOwnershipAndSecurity()
    {
        await using var db = CreateDb();
        var hasher = new PasswordHasher<User>();
        var hallA = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var tech = new User
        {
            Id = Guid.NewGuid(),
            FullName = "Anna Smith",
            Email = "anna@sf.local",
            Role = UserRole.Technician,
            FactoryHallId = hallA.Id,
            IsActive = true
        };
        tech.PasswordHash = hasher.HashPassword(tech, "OldPassword123!");
        var other = new User
        {
            Id = Guid.NewGuid(),
            FullName = "Other User",
            Email = "taken@sf.local",
            Role = UserRole.Technician,
            FactoryHallId = hallA.Id,
            IsActive = true,
            PasswordHash = "x"
        };

        var session1 = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = tech.Id,
            TokenHash = "hash-1",
            UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/131.0.0.0",
            CreatedByIp = "10.0.0.5",
            ExpiresAt = DateTime.UtcNow.AddDays(5)
        };
        var foreignSession = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = other.Id,
            TokenHash = "hash-foreign",
            ExpiresAt = DateTime.UtcNow.AddDays(5)
        };

        db.FactoryHalls.Add(hallA);
        db.Users.AddRange(tech, other);
        db.SystemSettings.Add(new SystemSettings { SiteName = "Plant Alpha", SlackWebhookUrl = "https://hooks.slack.com/services/secret" });
        db.RefreshTokens.AddRange(session1, foreignSession);
        await db.SaveChangesAsync();

        var ctrl = CreateController(db, new StubUserContext(tech.Id, UserRole.Technician, hallA.Id));

        // Technician overview hides SlackWebhookUrl and returns own active session
        var ovOk = Assert.IsType<OkObjectResult>((await ctrl.GetOverview()).Result);
        var overview = Assert.IsType<SettingsOverviewDto>(ovOk.Value);
        Assert.Null(overview.PlantSettings.SlackWebhookUrl);
        var sess = Assert.Single(overview.Sessions);
        Assert.Equal("Chrome · Windows", sess.DeviceSummary);
        Assert.Null(sess.IpAddress);

        // Email conflict rejected, valid profile update returns fresh JWT
        Assert.IsType<ConflictObjectResult>((await ctrl.UpdateProfile(new("Anna Updated", "taken@sf.local"))).Result);
        var profOk = Assert.IsType<OkObjectResult>((await ctrl.UpdateProfile(new("Anna Kowalska", "anna.k@sf.local"))).Result);
        var profDto = Assert.IsType<UpdateOwnProfileResponseDto>(profOk.Value);
        Assert.Equal("Anna Kowalska", profDto.User.FullName);
        Assert.Equal("stub-jwt-for-anna.k@sf.local", profDto.Token);

        // Cannot revoke another user's session (IDOR protection)
        Assert.IsType<NotFoundObjectResult>(await ctrl.RevokeSession(foreignSession.Id));

        // Wrong current password rejected; valid password change revokes active sessions
        Assert.IsType<BadRequestObjectResult>(await ctrl.ChangePassword(new("WrongPass!", "NewPassword456!")));
        Assert.IsType<OkObjectResult>(await ctrl.ChangePassword(new("OldPassword123!", "NewPassword456!")));
        Assert.NotNull((await db.RefreshTokens.SingleAsync(t => t.Id == session1.Id)).RevokedAt);
    }

    [Fact]
    public async Task SuperAdminManagesPlantSettingsFactoryHallsAndRetentionPurge()
    {
        await using var db = CreateDb();
        var hallA = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var super = new User
        {
            Id = Guid.NewGuid(),
            FullName = "Root Admin",
            Email = "root@sf.local",
            Role = UserRole.SuperAdmin,
            IsActive = true,
            PasswordHash = "x"
        };
        var machine = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "CNC-1",
            Category = "CNC",
            FactoryHallId = hallA.Id,
            IsActive = true
        };

        db.FactoryHalls.Add(hallA);
        db.Users.Add(super);
        db.Machines.Add(machine);
        db.TelemetryRead.AddRange(
            new TelemetryRead { Id = Guid.NewGuid(), MachineId = machine.Id, Timestamp = DateTime.UtcNow.AddDays(-45), Temperature = 50m },
            new TelemetryRead { Id = Guid.NewGuid(), MachineId = machine.Id, Timestamp = DateTime.UtcNow.AddDays(-2), Temperature = 52m }
        );
        await db.SaveChangesAsync();

        var ctrl = CreateController(db, new StubUserContext(super.Id, UserRole.SuperAdmin, null));

        // Rejects non-HTTPS webhook, accepts valid plant settings
        Assert.IsType<BadRequestObjectResult>((await ctrl.UpdatePlantSettings(new("Plant X", "UTC", "PLN", 2.5m, "http://insecure.local/hook", 14, true, true))).Result);
        var savedOk = Assert.IsType<OkObjectResult>((await ctrl.UpdatePlantSettings(new("SmartFactory Wroclaw", "Europe/Warsaw", "PLN", 4.5m, "https://hooks.slack.com/services/T00/B00/XX", 14, true, false))).Result);
        var savedPlant = Assert.IsType<PlantSystemSettingsDto>(savedOk.Value);
        Assert.Equal("SmartFactory Wroclaw", savedPlant.SiteName);
        Assert.Equal(14, savedPlant.RawTelemetryRetentionDays);

        // Create Hall B, cannot delete populated Hall A (409), can delete empty Hall B
        var hallBOk = Assert.IsType<OkObjectResult>((await ctrl.CreateHall(new("Hall B"))).Result);
        var hallBDto = Assert.IsType<SettingsHallItemDto>(hallBOk.Value);
        Assert.IsType<ConflictObjectResult>(await ctrl.DeleteHall(hallA.Id));
        Assert.IsType<NoContentResult>(await ctrl.DeleteHall(hallBDto.Id));

        // Retention policy dedicated endpoint updates only retention days
        var retOk = Assert.IsType<OkObjectResult>((await ctrl.UpdateRetentionPolicy(new(21))).Result);
        var retPlant = Assert.IsType<PlantSystemSettingsDto>(retOk.Value);
        Assert.Equal(21, retPlant.RawTelemetryRetentionDays);
        Assert.Equal("SmartFactory Wroclaw", retPlant.SiteName);

        // Retention purge deletes expired 45-day-old sample while keeping 2-day-old sample
        var purgeOk = Assert.IsType<OkObjectResult>((await ctrl.RunRetentionPurge()).Result);
        var purgeDto = Assert.IsType<TelemetryPurgeResultDto>(purgeOk.Value);
        Assert.Equal(1, purgeDto.RemovedSamples);
        Assert.Equal(1, await db.TelemetryRead.CountAsync());
    }

    [Fact]
    public async Task CurrentSessionCookieIsDetectedAndPreservedOnRevokeAndPasswordChange()
    {
        await using var db = CreateDb();
        var hasher = new PasswordHasher<User>();
        var user = new User
        {
            Id = Guid.NewGuid(),
            FullName = "Katarzyna Nowak",
            Email = "kate@sf.local",
            Role = UserRole.SuperAdmin,
            IsActive = true
        };
        user.PasswordHash = hasher.HashPassword(user, "InitialPass123!");

        const string currentRaw = "live-browser-cookie-token-xyz";
        var currentToken = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = Sha256Hex(currentRaw),
            UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Edg/131.0.0.0",
            CreatedByIp = "127.0.0.1",
            CreatedAt = DateTime.UtcNow.AddMinutes(-10),
            ExpiresAt = DateTime.UtcNow.AddDays(1)
        };
        var otherToken1 = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = Sha256Hex("other-device-token-1"),
            UserAgent = "Mozilla/5.0 (Linux; Android 14) Chrome/130.0",
            CreatedByIp = "10.0.0.44",
            CreatedAt = DateTime.UtcNow.AddHours(-2),
            ExpiresAt = DateTime.UtcNow.AddDays(1)
        };
        var otherToken2 = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = Sha256Hex("other-device-token-2"),
            UserAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X) Firefox/132.0",
            CreatedByIp = "10.0.0.99",
            CreatedAt = DateTime.UtcNow.AddHours(-5),
            ExpiresAt = DateTime.UtcNow.AddDays(1)
        };

        db.Users.Add(user);
        db.RefreshTokens.AddRange(currentToken, otherToken1, otherToken2);
        await db.SaveChangesAsync();

        var ctrl = CreateController(db, new StubUserContext(user.Id, UserRole.SuperAdmin, null), currentRaw);

        // Active sessions endpoint flags current session first
        var sessOk = Assert.IsType<OkObjectResult>((await ctrl.GetActiveSessions()).Result);
        var sessions = Assert.IsAssignableFrom<IReadOnlyList<ActiveSessionDto>>(sessOk.Value);
        Assert.Equal(3, sessions.Count);
        Assert.True(sessions[0].IsCurrentSession);
        Assert.Equal(currentToken.Id, sessions[0].Id);
        Assert.Equal("Edge · Windows", sessions[0].DeviceSummary);
        Assert.All(sessions.Skip(1), s => Assert.False(s.IsCurrentSession));

        // Cannot revoke own current session directly
        Assert.IsType<BadRequestObjectResult>(await ctrl.RevokeSession(currentToken.Id));

        // Revoking one other session succeeds and leaves current intact
        Assert.IsType<NoContentResult>(await ctrl.RevokeSession(otherToken1.Id));
        Assert.NotNull((await db.RefreshTokens.SingleAsync(t => t.Id == otherToken1.Id)).RevokedAt);
        Assert.Null((await db.RefreshTokens.SingleAsync(t => t.Id == currentToken.Id)).RevokedAt);

        // Changing password revokes remaining other session while preserving current browser session
        Assert.IsType<OkObjectResult>(await ctrl.ChangePassword(new("InitialPass123!", "RotatedPass999!")));
        Assert.NotNull((await db.RefreshTokens.SingleAsync(t => t.Id == otherToken2.Id)).RevokedAt);
        Assert.Null((await db.RefreshTokens.SingleAsync(t => t.Id == currentToken.Id)).RevokedAt);
    }
}
