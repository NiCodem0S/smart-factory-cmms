namespace SmartFactoryCMMS.Api.DTOs;

public sealed record SettingsProfileDto(
    Guid Id,
    string FullName,
    string Email,
    string Role,
    Guid? FactoryHallId,
    string? FactoryHallName);

public sealed record ActiveSessionDto(
    Guid Id,
    string DeviceSummary,
    string? IpAddress,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    bool IsCurrentSession);

public sealed record PlantSystemSettingsDto(
    string SiteName,
    string Timezone,
    string Currency,
    decimal PeakPowerLimitMw,
    string? SlackWebhookUrl,
    int RawTelemetryRetentionDays,
    bool EnableEmailAlerts,
    bool SimulationAutomationEnabled);

public sealed record SettingsHallItemDto(
    Guid Id,
    string Name,
    int ProductionLinesCount,
    int ActiveMachinesCount,
    int AssignedUsersCount);

public sealed record SettingsRuntimeHealthDto(
    bool RedisConnected,
    int DefaultTickIntervalMs,
    int LivePublishIntervalSeconds,
    int HistorySampleIntervalSeconds,
    int AutomationIntervalSeconds,
    int TelemetryCleanupIntervalHours,
    int TelemetryCleanupBatchSize,
    int AutomaticRepairMinSeconds,
    int AutomaticRepairMaxSeconds,
    DateTime? OldestTelemetryUtc,
    DateTime? NewestTelemetryUtc);

public sealed record DemoModeStatusDto(
    bool IsEnabled,
    bool IsDemoOwner,
    int AutoHealIntervalMinutes,
    int HaltedLineHealMinutes,
    int SoftResetIntervalHours,
    DateTime? LastAutoHealAtUtc,
    DateTime? LastSoftResetAtUtc,
    DateTime? NextSoftResetAtUtc);

public sealed record DemoAutoHealResultDto(
    int HealedLinesCount,
    int HealedMachinesCount,
    DateTime ExecutedAtUtc);

public sealed record DemoResetResultDto(
    int RemovedExtraUsers,
    int RemovedExtraMachines,
    int RemovedExtraLines,
    int RemovedExtraProducts,
    int RemovedExtraHalls,
    int RemovedExtraWorkOrders,
    int ResetProfilesCount,
    int HealedLinesCount,
    DateTime ExecutedAtUtc);

public sealed record SettingsOverviewDto(
    SettingsProfileDto Profile,
    IReadOnlyList<ActiveSessionDto> Sessions,
    PlantSystemSettingsDto PlantSettings,
    IReadOnlyList<SettingsHallItemDto> Halls,
    SettingsRuntimeHealthDto? RuntimeHealth,
    DateTime GeneratedAtUtc,
    DemoModeStatusDto? DemoMode = null);

public sealed record UpdateOwnProfileDto(
    string FullName,
    string Email);

public sealed record UpdateOwnProfileResponseDto(
    UserDto User,
    string Token);

public sealed record ChangeOwnPasswordDto(
    string CurrentPassword,
    string NewPassword);

public sealed record UpdatePlantSettingsDto(
    string SiteName,
    string Timezone,
    string Currency,
    decimal PeakPowerLimitMw,
    string? SlackWebhookUrl,
    int RawTelemetryRetentionDays,
    bool EnableEmailAlerts,
    bool SimulationAutomationEnabled);

public sealed record UpsertFactoryHallDto(
    string Name);

public sealed record TelemetryPurgeResultDto(
    int RemovedSamples,
    int RetentionDays,
    DateTime CutoffUtc);

public sealed record UpdateTelemetryRetentionDto(
    int RawTelemetryRetentionDays);
