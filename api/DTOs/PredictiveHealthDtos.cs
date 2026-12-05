namespace SmartFactoryCMMS.Api.DTOs;

public sealed record PredictiveSummaryDto(
    int FleetHealthScore,
    int CriticalRiskCount,
    int AtRiskCount,
    int HealthyCount,
    int? LowestRulHours,
    string? LowestRulMachineName,
    DateTime? LastCalculatedAtUtc,
    string? MlModelVersion = null,
    double? MlModelPrAuc24h = null);

public sealed record PredictiveComponentRiskDto(
    string Component,
    int AffectedMachines,
    int AvgHealthScore);

public sealed record PredictiveMachineItemDto(
    Guid MachineId,
    string MachineName,
    string? SerialNumber,
    string Category,
    string FactoryHallName,
    string? ProductionLineName,
    string Status,
    int HealthScore,
    int? PreviousHealthScore,
    int? HealthDelta,
    string RiskLevel, // "Critical" | "AtRisk" | "Healthy"
    int RemainingUsefulLifeHours,
    string PredictedFailureComponent,
    string PrimaryDriver,
    double OperatingHours,
    double WearPercent,
    double? TempUtilizationPercent,
    double? VibUtilizationPercent,
    int Incidents7d,
    int CriticalIncidents7d,
    bool HasOpenPredictiveWorkOrder,
    DateTime CalculatedAtUtc,
    Guid? OpenPredictiveWorkOrderId = null,
    double? MlFailureRisk24hPercent = null,
    double? MlFailureRisk72hPercent = null,
    int? MlPredictedRulHours = null,
    string? MlPredictedFault = null,
    string? MlDriver = null,
    string? MlModelVersion = null,
    string? MlStatus = null,
    int? MlObservedHours = null);

public sealed record PredictiveHealthOverviewDto(
    PredictiveSummaryDto Summary,
    IReadOnlyList<PredictiveComponentRiskDto> ComponentRisks,
    IReadOnlyList<PredictiveMachineItemDto> Machines,
    DateTime GeneratedAtUtc);
