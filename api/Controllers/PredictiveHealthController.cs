using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Services;
using SmartFactoryCMMS.Api.Services.Abstract;

namespace SmartFactoryCMMS.Api.Controllers;

[ApiController]
[Authorize(Roles = "SuperAdmin,HallAdmin,Technician")]
[Route("api/predictive")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PredictiveHealthController(
    ApplicationDbContext db,
    IUserContext user,
    IMemoryCache? cache = null,
    PredictiveHealthService? healthService = null) : ControllerBase
{
    private static readonly TimeSpan RecalculateCooldown = TimeSpan.FromSeconds(60);
    private PredictiveHealthService Health => healthService ?? new PredictiveHealthService(db);

    private bool HasAccess() =>
        user.IsAuthenticated &&
        (user.IsSuperAdmin || (user.Role is UserRole.HallAdmin or UserRole.Technician && user.FactoryHallId is not null));

    [HttpGet]
    public async Task<ActionResult<PredictiveHealthOverviewDto>> GetOverview(
        [FromQuery] Guid? factoryHallId = null,
        CancellationToken ct = default)
    {
        if (!HasAccess()) return Forbid();
        if (!user.IsSuperAdmin && factoryHallId.HasValue && factoryHallId != user.FactoryHallId)
        {
            return NotFound(new { message = "Factory hall not found." });
        }

        var effectiveHallId = user.IsSuperAdmin ? factoryHallId : user.FactoryHallId;
        var overview = await Health.EvaluateAsync(effectiveHallId, persistSnapshot: false, machineIdFilter: null, ct);
        return Ok(overview);
    }

    [Authorize(Roles = "SuperAdmin,HallAdmin")]
    [EnableRateLimiting("heavy-reports")]
    [HttpPost("recalculate")]
    public async Task<ActionResult<PredictiveHealthOverviewDto>> RecalculateAndPersist(
        [FromQuery] Guid? factoryHallId = null,
        CancellationToken ct = default)
    {
        if (!HasAccess() || (!user.IsSuperAdmin && !user.IsHallAdmin)) return Forbid();
        if (!user.IsSuperAdmin && factoryHallId.HasValue && factoryHallId != user.FactoryHallId)
        {
            return NotFound(new { message = "Factory hall not found." });
        }

        var effectiveHallId = user.IsSuperAdmin ? factoryHallId : user.FactoryHallId;
        var cooldownKey = $"predictive:recalc-cooldown:{(effectiveHallId?.ToString("N") ?? "all")}";
        if (cache is not null && cache.TryGetValue<DateTimeOffset>(cooldownKey, out var blockedUntil) && blockedUntil > DateTimeOffset.UtcNow)
        {
            var retryAfterSeconds = Math.Max(1, (int)Math.Ceiling((blockedUntil - DateTimeOffset.UtcNow).TotalSeconds));
            Response.Headers["Retry-After"] = retryAfterSeconds.ToString();
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                message = $"A predictive health snapshot was recently saved. Please wait {retryAfterSeconds}s before saving another.",
                retryAfterSeconds
            });
        }

        var overview = await Health.EvaluateAsync(effectiveHallId, persistSnapshot: true, machineIdFilter: null, ct);
        cache?.Set(cooldownKey, DateTimeOffset.UtcNow.Add(RecalculateCooldown), RecalculateCooldown);
        return Ok(overview);
    }

    [HttpGet("machines/{machineId:guid}")]
    public async Task<ActionResult<PredictiveMachineItemDto>> GetMachineHealth(
        Guid machineId,
        CancellationToken ct = default)
    {
        if (!HasAccess()) return Forbid();

        var machineHallId = await db.Machines.AsNoTracking()
            .Where(m => m.Id == machineId && m.IsActive)
            .Select(m => (Guid?)m.FactoryHallId)
            .SingleOrDefaultAsync(ct);

        if (!machineHallId.HasValue)
        {
            return NotFound(new { message = "Machine not found." });
        }
        if (!user.IsSuperAdmin && machineHallId.Value != user.FactoryHallId)
        {
            return NotFound(new { message = "Machine not found." });
        }

        var overview = await Health.EvaluateAsync(machineHallId.Value, persistSnapshot: false, machineIdFilter: machineId, ct);
        var item = overview.Machines.FirstOrDefault();
        if (item is null) return NotFound(new { message = "Machine not found." });
        return Ok(item);
    }
}
