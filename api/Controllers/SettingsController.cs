using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmartFactoryCMMS.Api.Configuration;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Security;
using SmartFactoryCMMS.Api.Services;
using SmartFactoryCMMS.Api.Services.Abstract;
using SmartFactoryCMMS.Api.Simulation;

namespace SmartFactoryCMMS.Api.Controllers;

[ApiController]
[Authorize(Roles = "SuperAdmin,HallAdmin,Technician")]
[Route("api/settings")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SettingsController(
    ApplicationDbContext db,
    IUserContext userContext,
    IPasswordHasher<User> passwordHasher,
    IJwtTokenService jwtTokenService,
    IOptions<SimulationOptions> simulationOptions,
    IServiceProvider serviceProvider,
    IDemoModeService? demoMode = null) : ControllerBase
{
    private const string RefreshTokenCookieName = "cmms_refresh_token";
    private IDemoModeService Demo => demoMode ?? DemoModeService.Disabled;

    private ObjectResult DemoLocked(string message) =>
        StatusCode(StatusCodes.Status403Forbidden, new { message });

    private static readonly HashSet<string> AllowedCurrencies = new(StringComparer.OrdinalIgnoreCase)
    {
        "PLN",
        "EUR",
        "USD",
        "GBP"
    };

    private static readonly HashSet<string> AllowedTimezones = new(StringComparer.Ordinal)
    {
        "UTC",
        "Europe/Warsaw",
        "Europe/Berlin",
        "Europe/London",
        "America/New_York",
        "America/Chicago",
        "Asia/Tokyo"
    };

    [HttpGet]
    public async Task<ActionResult<SettingsOverviewDto>> GetOverview(CancellationToken ct = default)
    {
        if (!userContext.IsAuthenticated || !userContext.UserId.HasValue)
        {
            return Unauthorized(new { message = "User not authenticated." });
        }

        var userId = userContext.UserId.Value;
        var currentUser = await db.Users.AsNoTracking()
            .Include(u => u.FactoryHall)
            .FirstOrDefaultAsync(u => u.Id == userId && u.IsActive, ct);

        if (currentUser is null)
        {
            return Unauthorized(new { message = "Account is inactive or not found." });
        }

        var nowUtc = DateTime.UtcNow;

        // 1. Active sessions for current user
        var sessions = await GetActiveSessionsInternalAsync(userId, nowUtc, ct);

        // 2. Plant system settings (ensure singleton row exists)
        var sys = await EnsureSystemSettingsAsync(ct);
        var opts = simulationOptions.Value;
        var orchestrator = serviceProvider.GetService<SimulationOrchestrator>();
        var effectiveAutomation = orchestrator?.AutomationEnabled
            ?? sys.SimulationAutomationEnabled
            ?? opts.AutomationEnabled;

        var plantDto = new PlantSystemSettingsDto(
            sys.SiteName,
            sys.Timezone,
            sys.Currency,
            sys.PeakPowerLimitMw,
            userContext.IsSuperAdmin && !Demo.IsRestricted(userContext) ? sys.SlackWebhookUrl : null,
            sys.RawTelemetryRetentionDays,
            sys.EnableEmailAlerts,
            effectiveAutomation);

        // 3. Factory halls directory (all halls for SuperAdmin; assigned hall for HallAdmin/Technician)
        var hallsQuery = db.FactoryHalls.AsNoTracking();
        if (!userContext.IsSuperAdmin)
        {
            if (currentUser.FactoryHallId.HasValue)
            {
                var hId = currentUser.FactoryHallId.Value;
                hallsQuery = hallsQuery.Where(h => h.Id == hId);
            }
            else
            {
                hallsQuery = hallsQuery.Where(_ => false);
            }
        }

        var halls = await hallsQuery
            .OrderBy(h => h.Name)
            .Select(h => new SettingsHallItemDto(
                h.Id,
                h.Name,
                h.ProductionLines.Count,
                h.Machines.Count(m => m.IsActive),
                h.AssignedUsers.Count(u => u.IsActive)))
            .ToListAsync(ct);

        // 4. Runtime health & retention window (SuperAdmin / HallAdmin)
        SettingsRuntimeHealthDto? runtimeDto = null;
        if (userContext.IsSuperAdmin || userContext.IsHallAdmin)
        {
            var redisStore = serviceProvider.GetService<ISimulationStateStore>();
            var redisConnected = false;
            if (redisStore is not null)
            {
                try
                {
                    redisConnected = await redisStore.IsAvailableAsync(ct);
                }
                catch
                {
                    redisConnected = false;
                }
            }

            var oldest = await db.TelemetryRead.AsNoTracking()
                .OrderBy(t => t.Timestamp)
                .Select(t => (DateTime?)t.Timestamp)
                .FirstOrDefaultAsync(ct);
            var newest = await db.TelemetryRead.AsNoTracking()
                .OrderByDescending(t => t.Timestamp)
                .Select(t => (DateTime?)t.Timestamp)
                .FirstOrDefaultAsync(ct);

            runtimeDto = new SettingsRuntimeHealthDto(
                redisConnected,
                opts.DefaultTickIntervalMs,
                opts.LivePublishIntervalSeconds,
                opts.HistorySampleIntervalSeconds,
                opts.AutomationIntervalSeconds,
                opts.TelemetryCleanupIntervalHours,
                opts.TelemetryCleanupBatchSize,
                opts.AutomaticRepairMinSeconds,
                opts.AutomaticRepairMaxSeconds,
                oldest.HasValue ? DateTime.SpecifyKind(oldest.Value, DateTimeKind.Utc) : null,
                newest.HasValue ? DateTime.SpecifyKind(newest.Value, DateTimeKind.Utc) : null);
        }

        var profileDto = new SettingsProfileDto(
            currentUser.Id,
            currentUser.FullName,
            currentUser.Email,
            currentUser.Role.ToString(),
            currentUser.FactoryHallId,
            currentUser.FactoryHall?.Name);

        return Ok(new SettingsOverviewDto(
            profileDto,
            sessions,
            plantDto,
            halls,
            runtimeDto,
            nowUtc,
            Demo.GetStatus(userContext)));
    }

    [HttpPut("profile")]
    public async Task<ActionResult<UpdateOwnProfileResponseDto>> UpdateProfile(
        [FromBody] UpdateOwnProfileDto dto,
        CancellationToken ct = default)
    {
        if (!userContext.IsAuthenticated || !userContext.UserId.HasValue)
        {
            return Unauthorized();
        }

        if (Demo.IsRestricted(userContext))
        {
            return DemoLocked("Profile details are locked in public demo mode.");
        }

        var fullName = (dto.FullName ?? string.Empty).Trim();
        var email = (dto.Email ?? string.Empty).Trim().ToLowerInvariant();

        if (fullName.Length is < 2 or > 120)
        {
            return BadRequest(new { message = "Full name must be between 2 and 120 characters." });
        }

        if (string.IsNullOrWhiteSpace(email) || email.Length > 180 || !new EmailAddressAttribute().IsValid(email))
        {
            return BadRequest(new { message = "Please enter a valid email address." });
        }

        var userId = userContext.UserId.Value;
        var entity = await db.Users
            .Include(u => u.FactoryHall)
            .FirstOrDefaultAsync(u => u.Id == userId && u.IsActive, ct);

        if (entity is null)
        {
            return NotFound(new { message = "User account not found." });
        }

        var emailTaken = await db.Users.AsNoTracking()
            .AnyAsync(u => u.Id != userId && u.Email.ToLower() == email, ct);
        if (emailTaken)
        {
            return Conflict(new { message = "Another account is already using this email address." });
        }

        entity.FullName = fullName;
        entity.Email = email;
        await db.SaveChangesAsync(ct);

        var freshToken = jwtTokenService.GenerateToken(entity);
        var userDto = new UserDto
        {
            Id = entity.Id,
            FullName = entity.FullName,
            Email = entity.Email,
            Role = entity.Role,
            FactoryHallId = entity.FactoryHallId,
            FactoryHallName = entity.FactoryHall?.Name,
            IsActive = entity.IsActive,
            DemoModeEnabled = Demo.IsEnabled,
            IsDemoOwner = Demo.IsOwner(userContext)
        };

        return Ok(new UpdateOwnProfileResponseDto(userDto, freshToken));
    }

    [HttpGet("sessions")]
    [HttpGet("/api/auth/sessions")]
    [EnableRateLimiting("auth-refresh")]
    public async Task<ActionResult<IReadOnlyList<ActiveSessionDto>>> GetActiveSessions(CancellationToken ct = default)
    {
        if (!userContext.IsAuthenticated || !userContext.UserId.HasValue)
        {
            return Unauthorized(new { message = "User not authenticated." });
        }

        var sessions = await GetActiveSessionsInternalAsync(userContext.UserId.Value, DateTime.UtcNow, ct);
        return Ok(sessions);
    }

    [HttpPost("change-password")]
    [HttpPost("/api/auth/change-password")]
    [EnableRateLimiting("sensitive-write")]
    [RequireCsrfHeader]
    public async Task<IActionResult> ChangePassword(
        [FromBody] ChangeOwnPasswordDto dto,
        CancellationToken ct = default)
    {
        if (!userContext.IsAuthenticated || !userContext.UserId.HasValue)
        {
            return Unauthorized();
        }

        if (Demo.IsRestricted(userContext))
        {
            return DemoLocked("Password changes are locked in public demo mode.");
        }

        if (string.IsNullOrWhiteSpace(dto.CurrentPassword) || string.IsNullOrWhiteSpace(dto.NewPassword))
        {
            return BadRequest(new { message = "Both current and new passwords are required." });
        }

        var (pwValid, pwError) = PasswordPolicy.Validate(dto.NewPassword);
        if (!pwValid)
        {
            return BadRequest(new { message = pwError });
        }

        if (dto.CurrentPassword == dto.NewPassword)
        {
            return BadRequest(new { message = "New password must differ from your current password." });
        }

        var userId = userContext.UserId.Value;
        var entity = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.IsActive, ct);
        if (entity is null)
        {
            return NotFound(new { message = "User account not found." });
        }

        var verify = passwordHasher.VerifyHashedPassword(entity, entity.PasswordHash, dto.CurrentPassword);
        if (verify == PasswordVerificationResult.Failed)
        {
            return BadRequest(new { message = "Current password is incorrect." });
        }

        entity.PasswordHash = passwordHasher.HashPassword(entity, dto.NewPassword);

        // Revoke all other active sessions while preserving the current browser session
        var currentHash = GetCurrentCookieTokenHash();
        var nowUtc = DateTime.UtcNow;
        var otherSessions = await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null && (currentHash == null || t.TokenHash != currentHash))
            .ToListAsync(ct);
        foreach (var session in otherSessions)
        {
            session.RevokedAt = nowUtc;
        }

        await db.SaveChangesAsync(ct);
        serviceProvider.GetService<SecurityAuditLogger>()?.Record(
            "settings.change_password", "success", entity.Email, entity.Id.ToString(),
            HttpContext?.Connection?.RemoteIpAddress?.ToString(), $"revokedOtherSessions={otherSessions.Count}");
        return Ok(new { message = "Password updated successfully.", revokedOtherSessions = otherSessions.Count });
    }

    [HttpDelete("sessions/{sessionId:guid}")]
    [HttpDelete("/api/auth/sessions/{sessionId:guid}")]
    [EnableRateLimiting("auth-refresh")]
    [RequireCsrfHeader]
    public async Task<IActionResult> RevokeSession(Guid sessionId, CancellationToken ct = default)
    {
        if (!userContext.IsAuthenticated || !userContext.UserId.HasValue)
        {
            return Unauthorized();
        }

        if (Demo.IsRestricted(userContext))
        {
            return DemoLocked("Revoking other sessions on shared demo accounts is disabled in public demo mode.");
        }

        var userId = userContext.UserId.Value;
        var token = await db.RefreshTokens
            .FirstOrDefaultAsync(t => t.Id == sessionId && t.UserId == userId, ct);

        if (token is null)
        {
            return NotFound(new { message = "Session not found." });
        }

        var currentHash = GetCurrentCookieTokenHash();
        if (currentHash is not null && string.Equals(token.TokenHash, currentHash, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "Use Sign Out to end your current session." });
        }

        if (token.RevokedAt is null)
        {
            token.RevokedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        return NoContent();
    }

    [HttpPost("sessions/revoke-others")]
    [HttpPost("/api/auth/sessions/revoke-others")]
    [EnableRateLimiting("auth-refresh")]
    [RequireCsrfHeader]
    public async Task<IActionResult> RevokeOtherSessions(CancellationToken ct = default)
    {
        if (!userContext.IsAuthenticated || !userContext.UserId.HasValue)
        {
            return Unauthorized();
        }

        if (Demo.IsRestricted(userContext))
        {
            return DemoLocked("Revoking other sessions on shared demo accounts is disabled in public demo mode.");
        }

        var userId = userContext.UserId.Value;
        var currentHash = GetCurrentCookieTokenHash();
        var nowUtc = DateTime.UtcNow;

        var others = await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt > nowUtc &&
                        (currentHash == null || t.TokenHash != currentHash))
            .ToListAsync(ct);

        foreach (var token in others)
        {
            token.RevokedAt = nowUtc;
        }

        if (others.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return Ok(new { revokedCount = others.Count });
    }

    [Authorize(Roles = "SuperAdmin")]
    [EnableRateLimiting("sensitive-write")]
    [HttpPut("plant")]
    public async Task<ActionResult<PlantSystemSettingsDto>> UpdatePlantSettings(
        [FromBody] UpdatePlantSettingsDto dto,
        CancellationToken ct = default)
    {
        if (!userContext.IsSuperAdmin)
        {
            return Forbid();
        }

        if (Demo.IsRestricted(userContext))
        {
            return DemoLocked("Site configuration, alerts, and Slack webhook settings are locked in public demo mode.");
        }

        var siteName = (dto.SiteName ?? string.Empty).Trim();
        if (siteName.Length is < 2 or > 100)
        {
            return BadRequest(new { message = "Site name must be between 2 and 100 characters." });
        }

        var timezone = (dto.Timezone ?? string.Empty).Trim();
        if (!AllowedTimezones.Contains(timezone))
        {
            return BadRequest(new { message = "Unsupported timezone selection." });
        }

        var currency = (dto.Currency ?? string.Empty).Trim().ToUpperInvariant();
        if (!AllowedCurrencies.Contains(currency))
        {
            return BadRequest(new { message = "Currency must be PLN, EUR, USD, or GBP." });
        }

        if (dto.PeakPowerLimitMw is < 0.1m or > 500m)
        {
            return BadRequest(new { message = "Peak power limit must be between 0.1 MW and 500 MW." });
        }

        if (dto.RawTelemetryRetentionDays is < 1 or > 3650)
        {
            return BadRequest(new { message = "Telemetry retention must be between 1 and 3650 days." });
        }

        string? webhook = string.IsNullOrWhiteSpace(dto.SlackWebhookUrl) ? null : dto.SlackWebhookUrl.Trim();
        if (webhook is not null)
        {
            // Strict SSRF allowlist: only official Slack incoming webhook endpoints on HTTPS port 443 are permitted
            if (webhook.Length > 300 ||
                !Uri.TryCreate(webhook, UriKind.Absolute, out var uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(uri.Host, "hooks.slack.com", StringComparison.OrdinalIgnoreCase) ||
                !uri.IsDefaultPort ||
                !string.IsNullOrEmpty(uri.UserInfo) ||
                !uri.AbsolutePath.StartsWith("/services/", StringComparison.Ordinal))
            {
                return BadRequest(new { message = "Webhook URL must be a valid https://hooks.slack.com/services/... endpoint." });
            }
        }

        var sys = await EnsureSystemSettingsAsync(ct);
        sys.SiteName = siteName;
        sys.Timezone = timezone;
        sys.Currency = currency;
        sys.PeakPowerLimitMw = Math.Round(dto.PeakPowerLimitMw, 2);
        sys.SlackWebhookUrl = webhook;
        sys.RawTelemetryRetentionDays = dto.RawTelemetryRetentionDays;
        sys.EnableEmailAlerts = dto.EnableEmailAlerts;
        sys.SimulationAutomationEnabled = dto.SimulationAutomationEnabled;

        await db.SaveChangesAsync(ct);

        // Keep live SimulationOrchestrator flag synchronized when running in web host
        var orchestrator = serviceProvider.GetService<SimulationOrchestrator>();
        if (orchestrator is not null && orchestrator.AutomationEnabled != dto.SimulationAutomationEnabled)
        {
            try
            {
                await orchestrator.SetAutomationAsync(SimulationActor.From(userContext), dto.SimulationAutomationEnabled, ct);
            }
            catch
            {
                // Persisted value in SystemSettings will still be picked up on next automation tick
            }
        }

        return Ok(new PlantSystemSettingsDto(
            sys.SiteName,
            sys.Timezone,
            sys.Currency,
            sys.PeakPowerLimitMw,
            sys.SlackWebhookUrl,
            sys.RawTelemetryRetentionDays,
            sys.EnableEmailAlerts,
            sys.SimulationAutomationEnabled ?? dto.SimulationAutomationEnabled));
    }

    [Authorize(Roles = "SuperAdmin")]
    [HttpPost("halls")]
    public async Task<ActionResult<SettingsHallItemDto>> CreateHall(
        [FromBody] UpsertFactoryHallDto dto,
        CancellationToken ct = default)
    {
        if (!userContext.IsSuperAdmin) return Forbid();
        if (Demo.IsRestricted(userContext)) return DemoLocked("Factory hall management is locked in public demo mode.");

        var name = (dto.Name ?? string.Empty).Trim();
        if (name.Length is < 2 or > 100)
        {
            return BadRequest(new { message = "Hall name must be between 2 and 100 characters." });
        }

        var exists = await db.FactoryHalls.AsNoTracking()
            .AnyAsync(h => h.Name.ToLower() == name.ToLower(), ct);
        if (exists)
        {
            return Conflict(new { message = $"A factory hall named '{name}' already exists." });
        }

        var hall = new FactoryHall
        {
            Id = Guid.NewGuid(),
            Name = name
        };
        db.FactoryHalls.Add(hall);
        await db.SaveChangesAsync(ct);

        return Ok(new SettingsHallItemDto(hall.Id, hall.Name, 0, 0, 0));
    }

    [Authorize(Roles = "SuperAdmin")]
    [HttpPut("halls/{hallId:guid}")]
    public async Task<ActionResult<SettingsHallItemDto>> RenameHall(
        Guid hallId,
        [FromBody] UpsertFactoryHallDto dto,
        CancellationToken ct = default)
    {
        if (!userContext.IsSuperAdmin) return Forbid();
        if (Demo.IsRestricted(userContext)) return DemoLocked("Factory hall management is locked in public demo mode.");

        var name = (dto.Name ?? string.Empty).Trim();
        if (name.Length is < 2 or > 100)
        {
            return BadRequest(new { message = "Hall name must be between 2 and 100 characters." });
        }

        var hall = await db.FactoryHalls.FirstOrDefaultAsync(h => h.Id == hallId, ct);
        if (hall is null)
        {
            return NotFound(new { message = "Factory hall not found." });
        }

        var duplicate = await db.FactoryHalls.AsNoTracking()
            .AnyAsync(h => h.Id != hallId && h.Name.ToLower() == name.ToLower(), ct);
        if (duplicate)
        {
            return Conflict(new { message = $"Another factory hall is already named '{name}'." });
        }

        hall.Name = name;
        await db.SaveChangesAsync(ct);

        var linesCount = await db.ProductionLines.AsNoTracking().CountAsync(l => l.FactoryHallId == hallId, ct);
        var machinesCount = await db.Machines.AsNoTracking().CountAsync(m => m.FactoryHallId == hallId && m.IsActive, ct);
        var usersCount = await db.Users.AsNoTracking().CountAsync(u => u.FactoryHallId == hallId && u.IsActive, ct);

        return Ok(new SettingsHallItemDto(hall.Id, hall.Name, linesCount, machinesCount, usersCount));
    }

    [Authorize(Roles = "SuperAdmin")]
    [HttpDelete("halls/{hallId:guid}")]
    public async Task<IActionResult> DeleteHall(Guid hallId, CancellationToken ct = default)
    {
        if (!userContext.IsSuperAdmin) return Forbid();
        if (Demo.IsRestricted(userContext)) return DemoLocked("Factory hall management is locked in public demo mode.");

        var hall = await db.FactoryHalls.FirstOrDefaultAsync(h => h.Id == hallId, ct);
        if (hall is null)
        {
            return NotFound(new { message = "Factory hall not found." });
        }

        var hasMachines = await db.Machines.AsNoTracking().AnyAsync(m => m.FactoryHallId == hallId, ct);
        var hasLines = await db.ProductionLines.AsNoTracking().AnyAsync(l => l.FactoryHallId == hallId, ct);
        if (hasMachines || hasLines)
        {
            return Conflict(new
            {
                message = "Cannot delete a factory hall that still has machines or production lines assigned to it."
            });
        }

        var totalHalls = await db.FactoryHalls.AsNoTracking().CountAsync(ct);
        if (totalHalls <= 1)
        {
            return BadRequest(new { message = "At least one factory hall must remain configured." });
        }

        db.FactoryHalls.Remove(hall);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [Authorize(Roles = "SuperAdmin")]
    [HttpPut("retention")]
    public async Task<ActionResult<PlantSystemSettingsDto>> UpdateRetentionPolicy(
        [FromBody] UpdateTelemetryRetentionDto dto,
        CancellationToken ct = default)
    {
        if (!userContext.IsSuperAdmin) return Forbid();
        if (Demo.IsRestricted(userContext)) return DemoLocked("Telemetry retention window is locked in public demo mode.");

        if (dto.RawTelemetryRetentionDays is < 1 or > 3650)
        {
            return BadRequest(new { message = "Telemetry retention must be between 1 and 3650 days." });
        }

        var sys = await EnsureSystemSettingsAsync(ct);
        sys.RawTelemetryRetentionDays = dto.RawTelemetryRetentionDays;
        await db.SaveChangesAsync(ct);

        var orchestrator = serviceProvider.GetService<SimulationOrchestrator>();
        var effectiveAutomation = orchestrator?.AutomationEnabled
            ?? sys.SimulationAutomationEnabled
            ?? simulationOptions.Value.AutomationEnabled;

        return Ok(new PlantSystemSettingsDto(
            sys.SiteName,
            sys.Timezone,
            sys.Currency,
            sys.PeakPowerLimitMw,
            sys.SlackWebhookUrl,
            sys.RawTelemetryRetentionDays,
            sys.EnableEmailAlerts,
            effectiveAutomation));
    }

    [Authorize(Roles = "SuperAdmin")]
    [EnableRateLimiting("sensitive-write")]
    [HttpPost("retention/purge")]
    public async Task<ActionResult<TelemetryPurgeResultDto>> RunRetentionPurge(CancellationToken ct = default)
    {
        if (!userContext.IsSuperAdmin) return Forbid();
        if (Demo.IsRestricted(userContext)) return DemoLocked("Manual telemetry purge is locked in public demo mode.");

        var sys = await EnsureSystemSettingsAsync(ct);
        var days = Math.Clamp(sys.RawTelemetryRetentionDays, 1, 36500);
        var cutoffUtc = DateTime.UtcNow.AddDays(-days);
        // Cap per-statement deletes at 500 rows to avoid SQL Server table lock escalation & deadlocks with live ingestion
        var chunkSize = Math.Clamp(simulationOptions.Value.TelemetryCleanupBatchSize, 100, 500);
        var totalRemoved = 0;

        if (db.Database.IsRelational())
        {
            // Bounded to 10 lock-safe batches (up to 5,000 rows per manual trigger) so HTTP response stays snappy
            for (int pass = 0; pass < 10; pass++)
            {
                var ids = await db.TelemetryRead.AsNoTracking()
                    .Where(t => t.Timestamp < cutoffUtc)
                    .OrderBy(t => t.Timestamp)
                    .ThenBy(t => t.Id)
                    .Select(t => t.Id)
                    .Take(chunkSize)
                    .ToListAsync(ct);

                if (ids.Count == 0) break;

                var removed = await db.TelemetryRead
                    .Where(t => ids.Contains(t.Id))
                    .ExecuteDeleteAsync(ct);
                totalRemoved += removed;
                if (ids.Count < chunkSize || removed == 0) break;
                await Task.Delay(100, ct);
            }
        }
        else
        {
            var expired = await db.TelemetryRead
                .Where(t => t.Timestamp < cutoffUtc)
                .Take(chunkSize)
                .ToListAsync(ct);
            if (expired.Count > 0)
            {
                db.TelemetryRead.RemoveRange(expired);
                await db.SaveChangesAsync(ct);
                totalRemoved = expired.Count;
            }
        }

        return Ok(new TelemetryPurgeResultDto(totalRemoved, days, cutoffUtc));
    }

    [Authorize(Roles = "SuperAdmin")]
    [EnableRateLimiting("sensitive-write")]
    [HttpPost("demo/auto-heal")]
    public async Task<ActionResult<DemoAutoHealResultDto>> RunDemoAutoHeal(CancellationToken ct = default)
    {
        if (!userContext.IsSuperAdmin) return Forbid();
        if (Demo.IsEnabled && !Demo.IsOwner(userContext))
        {
            return DemoLocked("Manual Auto-Heal is restricted to the plant owner account.");
        }

        var maintenance = serviceProvider.GetService<DemoMaintenanceService>();
        if (maintenance is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Demo maintenance service unavailable." });
        }

        var result = await maintenance.RunAutoHealAsync(force: true, ct);
        serviceProvider.GetService<SecurityAuditLogger>()?.Record(
            "demo.auto_heal", "success", userContext.Email, userContext.UserId?.ToString(),
            HttpContext?.Connection?.RemoteIpAddress?.ToString(),
            $"lines={result.HealedLinesCount};machines={result.HealedMachinesCount}");
        return Ok(result);
    }

    [Authorize(Roles = "SuperAdmin")]
    [EnableRateLimiting("sensitive-write")]
    [HttpPost("demo/reset")]
    public async Task<ActionResult<DemoResetResultDto>> RunDemoSoftReset(CancellationToken ct = default)
    {
        if (!userContext.IsSuperAdmin) return Forbid();
        if (Demo.IsEnabled && !Demo.IsOwner(userContext))
        {
            return DemoLocked("Demo soft reset is restricted to the plant owner account.");
        }

        var maintenance = serviceProvider.GetService<DemoMaintenanceService>();
        if (maintenance is null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Demo maintenance service unavailable." });
        }

        var result = await maintenance.RunSoftResetAsync(ct);
        serviceProvider.GetService<SecurityAuditLogger>()?.Record(
            "demo.soft_reset", "success", userContext.Email, userContext.UserId?.ToString(),
            HttpContext?.Connection?.RemoteIpAddress?.ToString(),
            $"users={result.RemovedExtraUsers};machines={result.RemovedExtraMachines};lines={result.RemovedExtraLines};wos={result.RemovedExtraWorkOrders}");
        return Ok(result);
    }

    private async Task<List<ActiveSessionDto>> GetActiveSessionsInternalAsync(
        Guid userId,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var currentTokenHash = GetCurrentCookieTokenHash();

        var activeTokens = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt > nowUtc)
            .OrderByDescending(t => t.CreatedAt)
            .Take(20)
            .ToListAsync(ct);

        return activeTokens
            .Select(t => new ActiveSessionDto(
                t.Id,
                SummarizeUserAgent(t.UserAgent),
                null,
                DateTime.SpecifyKind(t.CreatedAt, DateTimeKind.Utc),
                DateTime.SpecifyKind(t.ExpiresAt, DateTimeKind.Utc),
                currentTokenHash is not null && string.Equals(t.TokenHash, currentTokenHash, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(s => s.IsCurrentSession)
            .ThenByDescending(s => s.CreatedAtUtc)
            .ToList();
    }

    private async Task<SystemSettings> EnsureSystemSettingsAsync(CancellationToken ct)
    {
        var existing = await db.SystemSettings.OrderBy(s => s.Id).FirstOrDefaultAsync(ct);
        if (existing is not null) return existing;

        var created = new SystemSettings();
        db.SystemSettings.Add(created);
        await db.SaveChangesAsync(ct);
        return created;
    }

    private string? GetCurrentCookieTokenHash()
    {
        if (HttpContext?.Request?.Cookies is null) return null;
        if (!HttpContext.Request.Cookies.TryGetValue(RefreshTokenCookieName, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string SummarizeUserAgent(string? ua)
    {
        if (string.IsNullOrWhiteSpace(ua)) return "Web Browser Session";

        string browser =
            ua.Contains("Edg/", StringComparison.OrdinalIgnoreCase) ? "Edge" :
            ua.Contains("OPR/", StringComparison.OrdinalIgnoreCase) ? "Opera" :
            ua.Contains("Firefox/", StringComparison.OrdinalIgnoreCase) ? "Firefox" :
            ua.Contains("Chrome/", StringComparison.OrdinalIgnoreCase) ? "Chrome" :
            ua.Contains("Safari/", StringComparison.OrdinalIgnoreCase) ? "Safari" :
            "Browser";

        string os =
            ua.Contains("Windows", StringComparison.OrdinalIgnoreCase) ? "Windows" :
            ua.Contains("Mac OS X", StringComparison.OrdinalIgnoreCase) ? "macOS" :
            ua.Contains("Android", StringComparison.OrdinalIgnoreCase) ? "Android" :
            ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase) || ua.Contains("iPad", StringComparison.OrdinalIgnoreCase) ? "iOS" :
            ua.Contains("Linux", StringComparison.OrdinalIgnoreCase) ? "Linux" :
            "Desktop";

        return $"{browser} · {os}";
    }
}
