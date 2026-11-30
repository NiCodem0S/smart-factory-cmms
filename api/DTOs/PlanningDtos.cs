using System.ComponentModel.DataAnnotations;

namespace SmartFactoryCMMS.Api.DTOs;

public sealed record PlanningProductDto(
    Guid Id,
    string Name,
    string SkuNumber,
    string? Description,
    int AssignedLineCount,
    IReadOnlyList<string> AssignedLineNames);

public sealed record PlanningLineAssignmentDto(
    Guid LineId,
    string LineName,
    string FactoryHallName,
    string Status,
    int StationCount,
    Guid? CurrentProductId,
    string? CurrentProductName,
    string? CurrentProductSku,
    double BottleneckCycleSeconds = 0,
    int TargetUnitsPerShift = 0,
    double ReferenceShiftHours = 8.0,
    long UnitsLogged7d = 0,
    double? Oee7dPercent = null);

public sealed record PlanningShiftDto(
    Guid Id,
    string Name,
    string StartTime,
    string EndTime,
    double DurationHours,
    bool IsActiveNow,
    long UnitsLogged7d,
    int HistoricalLogsCount);

public sealed record PlanningOverviewDto(
    IReadOnlyList<PlanningProductDto> Products,
    IReadOnlyList<PlanningLineAssignmentDto> Lines,
    IReadOnlyList<PlanningShiftDto> Shifts,
    string CurrentUtcTime,
    DateTime GeneratedAtUtc);

public sealed record UpsertProductRequestDto(
    [property: Required, StringLength(100, MinimumLength = 2)] string Name,
    [property: Required, StringLength(50, MinimumLength = 2)] string SkuNumber,
    [property: StringLength(500)] string? Description);

public sealed record AssignLineProductRequestDto(Guid? ProductId);

public sealed record UpsertShiftRequestDto(
    [property: Required, StringLength(80, MinimumLength = 2)] string Name,
    [property: Required] string StartTime, // "HH:mm"
    [property: Required] string EndTime);  // "HH:mm"
