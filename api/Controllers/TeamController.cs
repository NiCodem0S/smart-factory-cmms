using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Security;
using SmartFactoryCMMS.Api.Services.Abstract;

namespace SmartFactoryCMMS.Api.Controllers;

[ApiController]
[Authorize(Roles = "SuperAdmin,HallAdmin")]
[Route("api/team")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TeamController(
    ApplicationDbContext db,
    IUserContext currentUser,
    IPasswordHasher<User> passwordHasher,
    ISecurityStampService? securityStamp = null,
    HubConnectionTracker? hubConnections = null,
    SecurityAuditLogger? audit = null,
    IDemoModeService? demoMode = null) : ControllerBase
{
    private IDemoModeService Demo => demoMode ?? DemoModeService.Disabled;
    private bool HasAdminAccess() =>
        currentUser.IsAuthenticated &&
        (currentUser.IsSuperAdmin || (currentUser.IsHallAdmin && currentUser.FactoryHallId is not null));

    [HttpGet]
    public async Task<ActionResult<TeamOverviewDto>> GetOverview(
        [FromQuery] Guid? factoryHallId = null,
        CancellationToken ct = default)
    {
        if (!HasAdminAccess()) return Forbid();
        if (!currentUser.IsSuperAdmin && factoryHallId.HasValue && factoryHallId != currentUser.FactoryHallId)
        {
            return NotFound(new { message = "Factory hall not found." });
        }

        if (db.Database.IsRelational())
        {
            db.Database.SetCommandTimeout(20);
        }

        var effectiveHallId = currentUser.IsSuperAdmin ? factoryHallId : currentUser.FactoryHallId;
        var nowUtc = DateTime.UtcNow;
        var from30d = nowUtc.AddDays(-30);

        var usersQuery = db.Users.AsNoTracking();
        if (!currentUser.IsSuperAdmin)
        {
            // HallAdmin sees only users in their own hall and never SuperAdmins
            usersQuery = usersQuery.Where(u => u.FactoryHallId == effectiveHallId && u.Role != UserRole.SuperAdmin);
        }
        else if (effectiveHallId.HasValue)
        {
            var hid = effectiveHallId.Value;
            usersQuery = usersQuery.Where(u => u.FactoryHallId == hid);
        }

        var usersRaw = (await usersQuery
            .OrderByDescending(u => u.IsActive)
            .ThenBy(u => u.Role)
            .ThenBy(u => u.FullName)
            .Select(u => new
            {
                u.Id,
                u.FullName,
                u.Email,
                u.Role,
                u.IsActive,
                u.FactoryHallId,
                FactoryHallName = u.FactoryHall != null ? u.FactoryHall.Name : null
            })
            .ToListAsync(ct))
            .Where(u => !Demo.ShouldHideUser(u.Email, currentUser))
            .ToList();

        var userIds = usersRaw.Select(u => u.Id).ToArray();

        // WorkOrder workload scoped to hall & visible users
        var woScope = db.WorkOrders.AsNoTracking();
        if (effectiveHallId.HasValue)
        {
            var hid = effectiveHallId.Value;
            woScope = woScope.Where(w => w.Machine != null && w.Machine.FactoryHallId == hid);
        }

        var openWosRaw = await woScope
            .Where(w => w.Status != "Resolved")
            .OrderByDescending(w => w.Type == "Critical")
            .ThenBy(w => w.DueDate ?? DateTime.MaxValue)
            .Select(w => new
            {
                w.Id,
                w.TicketNumber,
                w.MachineId,
                MachineName = w.Machine != null ? w.Machine.Name : "Unknown",
                w.Title,
                w.AssignedUserId,
                w.Type,
                w.Status,
                w.DueDate
            })
            .ToListAsync(ct);

        var openByUser = openWosRaw
            .Where(w => w.AssignedUserId.HasValue)
            .GroupBy(w => w.AssignedUserId!.Value)
            .ToDictionary(
                g => g.Key,
                g => (
                    Open: g.Count(),
                    Critical: g.Count(x => x.Type == "Critical"),
                    Overdue: g.Count(x => x.DueDate.HasValue && x.DueDate.Value < nowUtc),
                    Tickets: (IReadOnlyList<TeamAssignedTicketDto>)g.Take(6).Select(x => new TeamAssignedTicketDto(
                        x.Id,
                        x.TicketNumber,
                        x.MachineId,
                        x.MachineName,
                        x.Title,
                        x.Type,
                        x.Status,
                        x.DueDate)).ToList()));

        var unassignedOpen = openWosRaw.Count(w => !w.AssignedUserId.HasValue);

        var resolved30dRaw = await woScope
            .Where(w => w.Status == "Resolved" && w.AssignedUserId != null && w.ResolvedAt != null && w.ResolvedAt >= from30d && w.ResolvedAt >= w.CreatedAt)
            .Select(w => new { UserId = w.AssignedUserId!.Value, w.CreatedAt, ResolvedAt = w.ResolvedAt!.Value })
            .ToListAsync(ct);

        var resolvedByUser = resolved30dRaw
            .GroupBy(x => x.UserId)
            .ToDictionary(
                g => g.Key,
                g => (
                    Count: g.Count(),
                    AvgHours: Math.Round(g.Average(x => (x.ResolvedAt - x.CreatedAt).TotalHours), 1)));

        var members = usersRaw.Select(u =>
        {
            var hasOpen = openByUser.TryGetValue(u.Id, out var open);
            var hasRes = resolvedByUser.TryGetValue(u.Id, out var res);
            return new TeamMemberDto(
                u.Id,
                u.FullName,
                u.Email,
                u.Role.ToString(),
                u.IsActive,
                u.FactoryHallId,
                u.FactoryHallName,
                hasOpen ? open.Open : 0,
                hasOpen ? open.Critical : 0,
                hasOpen ? open.Overdue : 0,
                hasRes ? res.Count : 0,
                hasRes ? res.AvgHours : null,
                u.Id == currentUser.UserId,
                hasOpen ? open.Tickets : Array.Empty<TeamAssignedTicketDto>());
        }).ToList();

        var summary = new TeamSummaryDto(
            TotalUsers: members.Count,
            ActiveUsers: members.Count(m => m.IsActive),
            SuperAdminsCount: members.Count(m => m.Role == nameof(UserRole.SuperAdmin) && m.IsActive),
            HallAdminsCount: members.Count(m => m.Role == nameof(UserRole.HallAdmin) && m.IsActive),
            TechniciansCount: members.Count(m => m.Role == nameof(UserRole.Technician) && m.IsActive),
            TotalOpenWorkOrders: openWosRaw.Count,
            UnassignedOpenWorkOrders: unassignedOpen);

        return Ok(new TeamOverviewDto(summary, members, nowUtc));
    }

    [HttpPost("users")]
    [EnableRateLimiting("sensitive-write")]
    public async Task<ActionResult<TeamMemberDto>> CreateUser(
        [FromBody] CreateTeamUserRequestDto request,
        CancellationToken ct = default)
    {
        if (!HasAdminAccess()) return Forbid();
        if (Demo.IsRestricted(currentUser))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "User provisioning is locked in public demo mode."
            });
        }
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var (pwValid, pwError) = PasswordPolicy.Validate(request.Password);
        if (!pwValid)
        {
            return BadRequest(new { message = pwError });
        }

        var targetRole = request.Role;
        Guid? targetHallId = request.FactoryHallId;

        if (!currentUser.IsSuperAdmin)
        {
            // Prevent privilege escalation: HallAdmin can only create Technicians inside their own hall
            if (targetRole != UserRole.Technician)
            {
                return Forbid();
            }
            targetHallId = currentUser.FactoryHallId;
        }
        else if (targetRole == UserRole.SuperAdmin)
        {
            targetHallId = null;
        }
        else if (!targetHallId.HasValue)
        {
            return BadRequest(new { message = "HallAdmin and Technician accounts must be assigned to a factory hall." });
        }

        string? hallName = null;
        if (targetHallId.HasValue)
        {
            hallName = await db.FactoryHalls.AsNoTracking()
                .Where(h => h.Id == targetHallId.Value)
                .Select(h => h.Name)
                .SingleOrDefaultAsync(ct);
            if (hallName is null)
            {
                return NotFound(new { message = "Factory hall not found." });
            }
        }

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var emailExists = await db.Users.AsNoTracking()
            .AnyAsync(u => u.Email.ToLower() == normalizedEmail, ct);
        if (emailExists)
        {
            return Conflict(new { message = $"An account with email '{normalizedEmail}' already exists." });
        }

        var entity = new User
        {
            Id = Guid.NewGuid(),
            FullName = request.FullName.Trim(),
            Email = normalizedEmail,
            Role = targetRole,
            FactoryHallId = targetHallId,
            IsActive = true
        };
        entity.PasswordHash = passwordHasher.HashPassword(entity, request.Password);

        db.Users.Add(entity);
        await db.SaveChangesAsync(ct);

        audit?.Record("team.create_user", "success", currentUser.Email, entity.Id.ToString(),
            HttpContext?.Connection?.RemoteIpAddress?.ToString(), $"role={entity.Role}");

        return Ok(new TeamMemberDto(
            entity.Id,
            entity.FullName,
            entity.Email,
            entity.Role.ToString(),
            entity.IsActive,
            entity.FactoryHallId,
            hallName,
            0,
            0,
            0,
            0,
            null,
            false,
            Array.Empty<TeamAssignedTicketDto>()));
    }

    [HttpPut("users/{id:guid}")]
    [EnableRateLimiting("sensitive-write")]
    public async Task<IActionResult> UpdateUser(
        Guid id,
        [FromBody] UpdateTeamUserRequestDto request,
        CancellationToken ct = default)
    {
        if (!HasAdminAccess()) return Forbid();
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var target = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (target is null || Demo.ShouldHideUser(target.Email, currentUser))
        {
            return NotFound(new { message = "User not found." });
        }

        if (Demo.IsRestricted(currentUser))
        {
            if (string.Equals(target.Email, DatabaseSeeder.PrimaryDemoAdminEmail, StringComparison.OrdinalIgnoreCase))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    message = "Modifying the primary demo SuperAdmin account (David Martinez) is locked in public demo mode."
                });
            }

            if (!string.Equals(request.FullName.Trim(), target.FullName, StringComparison.Ordinal) ||
                request.IsActive != target.IsActive)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    message = "Renaming or suspending accounts is locked in public demo mode; only role and hall scope changes are allowed."
                });
            }
        }

        // Anti-lockout: prevent self-deactivation or self-demotion
        if (target.Id == currentUser.UserId && (!request.IsActive || request.Role != target.Role))
        {
            return BadRequest(new { message = "You cannot deactivate or change the role of your own account." });
        }

        var targetRole = request.Role;
        Guid? targetHallId = request.FactoryHallId;

        if (!currentUser.IsSuperAdmin)
        {
            // HallAdmin can only manage Technician accounts inside their own hall
            if (target.FactoryHallId != currentUser.FactoryHallId || target.Role != UserRole.Technician)
            {
                return Forbid();
            }
            if (targetRole != UserRole.Technician)
            {
                return Forbid();
            }
            targetHallId = currentUser.FactoryHallId;
        }
        else
        {
            // Prevent removing/disabling the last active SuperAdmin
            if (target.Role == UserRole.SuperAdmin && (targetRole != UserRole.SuperAdmin || !request.IsActive))
            {
                var otherSuperAdmins = await db.Users.AsNoTracking()
                    .CountAsync(u => u.Id != target.Id && u.IsActive && u.Role == UserRole.SuperAdmin, ct);
                if (otherSuperAdmins == 0)
                {
                    return Conflict(new { message = "Cannot demote or deactivate the last active SuperAdmin." });
                }
            }

            if (targetRole == UserRole.SuperAdmin)
            {
                targetHallId = null;
            }
            else if (!targetHallId.HasValue)
            {
                return BadRequest(new { message = "HallAdmin and Technician accounts must be assigned to a factory hall." });
            }
            else
            {
                var hallExists = await db.FactoryHalls.AsNoTracking().AnyAsync(h => h.Id == targetHallId.Value, ct);
                if (!hallExists) return NotFound(new { message = "Factory hall not found." });
            }
        }

        var shouldRevokeSessions = !request.IsActive || target.Role != targetRole || target.FactoryHallId != targetHallId;

        target.FullName = request.FullName.Trim();
        target.Role = targetRole;
        target.FactoryHallId = targetHallId;
        target.IsActive = request.IsActive;

        if (shouldRevokeSessions)
        {
            await RevokeActiveTokensAsync(target.Id, ct);
        }

        await db.SaveChangesAsync(ct);

        if (shouldRevokeSessions)
        {
            if (securityStamp is not null)
            {
                await securityStamp.RevokeUserTokensAsync(target.Id, ct);
            }
            hubConnections?.DisconnectUser(target.Id);
        }

        audit?.Record("team.update_user", "success", currentUser.Email, target.Id.ToString(),
            HttpContext?.Connection?.RemoteIpAddress?.ToString(),
            $"role={target.Role};active={target.IsActive};revoked={shouldRevokeSessions}");

        return Ok(new { message = "User account updated." });
    }

    [HttpPost("users/{id:guid}/reset-password")]
    [EnableRateLimiting("sensitive-write")]
    public async Task<IActionResult> ResetPassword(
        Guid id,
        [FromBody] ResetUserPasswordRequestDto request,
        CancellationToken ct = default)
    {
        if (!HasAdminAccess()) return Forbid();
        if (Demo.IsRestricted(currentUser))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                message = "Password resets are locked in public demo mode."
            });
        }
        if (!ModelState.IsValid) return ValidationProblem(ModelState);

        var (pwValid, pwError) = PasswordPolicy.Validate(request.NewPassword);
        if (!pwValid)
        {
            return BadRequest(new { message = pwError });
        }

        var target = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (target is null || Demo.ShouldHideUser(target.Email, currentUser))
        {
            return NotFound(new { message = "User not found." });
        }

        if (!currentUser.IsSuperAdmin)
        {
            if (target.FactoryHallId != currentUser.FactoryHallId || target.Role != UserRole.Technician)
            {
                return Forbid();
            }
        }

        target.PasswordHash = passwordHasher.HashPassword(target, request.NewPassword);
        await RevokeActiveTokensAsync(target.Id, ct);
        await db.SaveChangesAsync(ct);

        if (securityStamp is not null)
        {
            await securityStamp.RevokeUserTokensAsync(target.Id, ct);
        }
        hubConnections?.DisconnectUser(target.Id);

        audit?.Record("team.reset_password", "success", currentUser.Email, target.Id.ToString(),
            HttpContext?.Connection?.RemoteIpAddress?.ToString());

        return Ok(new { message = "Password reset and active sessions revoked." });
    }

    private async Task RevokeActiveTokensAsync(Guid userId, CancellationToken ct)
    {
        var activeTokens = await db.RefreshTokens
            .Where(rt => rt.UserId == userId && rt.RevokedAt == null)
            .ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var token in activeTokens)
        {
            token.RevokedAt = now;
        }
    }
}
