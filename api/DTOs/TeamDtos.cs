using System.ComponentModel.DataAnnotations;
using SmartFactoryCMMS.Api.Helpers.Enums;

namespace SmartFactoryCMMS.Api.DTOs;

public sealed record TeamSummaryDto(
    int TotalUsers,
    int ActiveUsers,
    int SuperAdminsCount,
    int HallAdminsCount,
    int TechniciansCount,
    int TotalOpenWorkOrders,
    int UnassignedOpenWorkOrders);

public sealed record TeamAssignedTicketDto(
    Guid Id,
    string TicketNumber,
    Guid MachineId,
    string MachineName,
    string Title,
    string Type,
    string Status,
    DateTime? DueDateUtc);

public sealed record TeamMemberDto(
    Guid Id,
    string FullName,
    string Email,
    string Role,
    bool IsActive,
    Guid? FactoryHallId,
    string? FactoryHallName,
    int OpenWorkOrders,
    int CriticalOpenWorkOrders,
    int OverdueWorkOrders,
    int ResolvedLast30d,
    double? AvgResolutionHours,
    bool IsCurrentUser,
    IReadOnlyList<TeamAssignedTicketDto> AssignedTickets);

public sealed record TeamOverviewDto(
    TeamSummaryDto Summary,
    IReadOnlyList<TeamMemberDto> Members,
    DateTime GeneratedAtUtc);

public sealed record CreateTeamUserRequestDto(
    [property: Required, StringLength(120, MinimumLength = 2)] string FullName,
    [property: Required, EmailAddress, StringLength(180)] string Email,
    [property: Required, StringLength(128, MinimumLength = 8)] string Password,
    [property: Required] UserRole Role,
    Guid? FactoryHallId);

public sealed record UpdateTeamUserRequestDto(
    [property: Required, StringLength(120, MinimumLength = 2)] string FullName,
    [property: Required] UserRole Role,
    Guid? FactoryHallId,
    bool IsActive);

public sealed record ResetUserPasswordRequestDto(
    [property: Required, StringLength(128, MinimumLength = 8)] string NewPassword);
