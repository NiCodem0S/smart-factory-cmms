namespace SmartFactoryCMMS.Api.DTOs;

public sealed record ProductionLineStationDto(
    Guid Id,
    string Name,
    string? SerialNumber,
    string Category,
    string Status,
    int OrderInLine,
    double CycleTimeSeconds,
    bool IsBottleneck,
    int TotalProduced,
    double TotalOperatingHours,
    double? AvgPowerLoadKw,
    double EstimatedEnergyKwh,
    int ActiveIncidentsCount,
    int WindowIncidentsCount,
    string? Icon);

public sealed record ProductionLineDailyPointDto(
    string Label,
    DateTime DateUtc,
    long GoodParts,
    long DefectiveParts,
    double EstimatedEnergyKwh);

public sealed record ProductionLineIncidentDto(
    Guid Id,
    Guid MachineId,
    string MachineName,
    string Severity,
    string Status,
    string Message,
    DateTime TriggeredAtUtc);

public sealed record ProductionLineWorkOrderDto(
    Guid Id,
    string TicketNumber,
    Guid MachineId,
    string MachineName,
    string Title,
    string Type,
    string Status,
    DateTime CreatedAtUtc,
    DateTime? DueDateUtc);

public sealed record ProductionLineDetailsDto(
    Guid Id,
    string Name,
    string Status,
    int? OrderInHall,
    DateTime? LastStatusChangedAtUtc,
    Guid FactoryHallId,
    string FactoryHallName,
    string? ProductName,
    string? ProductSku,
    string? ProductDescription,
    string Range,
    int TheoreticalUnitsPerHour,
    Guid? BottleneckMachineId,
    string? BottleneckMachineName,
    double BottleneckCycleSeconds,
    long FinishedUnitsAllTime,
    long WindowGoodParts,
    long WindowDefectiveParts,
    double? WindowOeePercent,
    double EstimatedEnergyKwh,
    int ActiveIncidentsCount,
    int OpenWorkOrdersCount,
    IReadOnlyList<ProductionLineStationDto> Stations,
    IReadOnlyList<ProductionLineDailyPointDto> DailyTrend,
    IReadOnlyList<ProductionLineIncidentDto> RecentIncidents,
    IReadOnlyList<ProductionLineWorkOrderDto> OpenWorkOrders,
    DateTime GeneratedAtUtc);
