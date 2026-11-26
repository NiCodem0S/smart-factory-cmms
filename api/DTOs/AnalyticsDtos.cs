namespace SmartFactoryCMMS.Api.DTOs;

public sealed record AnalyticsKpiSummaryDto(
    double EstimatedEnergyKwh,
    double? AvgMachinePowerKw,
    long TelemetrySamplesCount,
    int SampleIntervalSeconds,
    long WindowGoodParts,
    long WindowDefectiveParts,
    double ScrapRatePercent,
    long AllTimeFinishedUnits,
    bool HasProductionLogs,
    double OeePercent,
    double AvailabilityPercent,
    double PerformancePercent,
    double QualityPercent,
    double? MttrHours,
    int ResolvedWorkOrdersCount,
    double ProactiveMaintenancePercent,
    int TotalWorkOrdersCount,
    int TotalIncidentsCount,
    int WarningIncidentsCount,
    int CriticalIncidentsCount);

public sealed record AnalyticsDailyTrendDto(
    string Label,
    DateTime DateUtc,
    long GoodParts,
    long DefectiveParts,
    double OeePercent,
    double AvailabilityPercent,
    double PerformancePercent,
    double QualityPercent,
    double EstimatedEnergyKwh,
    long TelemetrySamples,
    int WarningIncidents,
    int CriticalIncidents);

public sealed record AnalyticsHeatmapCellDto(
    int DayOfWeek, // 0 = Mon .. 6 = Sun
    int Hour,      // 0..23
    int Count);

public sealed record AnalyticsLineOutputDto(
    Guid ProductionLineId,
    string LineName,
    string FactoryHallName,
    string? ProductName,
    string? ProductSku,
    string LineStatus,
    int StationCount,
    long FinishedUnitsAllTime,
    long TotalStationOpsAllTime,
    long WindowGoodParts,
    double? WindowOeePercent,
    string? BottleneckMachineName,
    double BottleneckCycleSeconds,
    double EstimatedEnergyKwh);

public sealed record AnalyticsWearPointDto(
    Guid MachineId,
    string MachineName,
    string? SerialNumber,
    string Category,
    string FactoryHallName,
    string? ProductionLineName,
    string Status,
    double OperatingHours,
    double WearPercent,
    string WearSource, // "Simulation" | "Lifecycle"
    int TotalProduced,
    int IncidentCount,
    int CriticalIncidentCount,
    double EstimatedEnergyKwh);

public sealed record AnalyticsCategoryEnergyDto(
    string Category,
    int MachineCount,
    double EstimatedEnergyKwh,
    double AvgMachinePowerKw,
    int IncidentCount,
    int CriticalIncidentCount);

public sealed record AnalyticsShiftMetricDto(
    Guid ShiftId,
    string ShiftName,
    string WindowLabel,
    long GoodParts,
    long DefectiveParts,
    double ScrapRatePercent,
    double OeePercent);

public sealed record AnalyticsOverviewDto(
    string Range,
    DateTime FromUtc,
    DateTime ToUtc,
    AnalyticsKpiSummaryDto Kpis,
    IReadOnlyList<AnalyticsDailyTrendDto> DailyTrends,
    IReadOnlyList<AnalyticsHeatmapCellDto> FaultHeatmap,
    IReadOnlyList<AnalyticsLineOutputDto> ProductionLines,
    IReadOnlyList<AnalyticsWearPointDto> WearProfiles,
    IReadOnlyList<AnalyticsCategoryEnergyDto> Categories,
    IReadOnlyList<AnalyticsShiftMetricDto> Shifts,
    DateTime GeneratedAtUtc);
