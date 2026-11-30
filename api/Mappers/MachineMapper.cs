using System.Linq.Expressions;
using System.Text.Json;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Models;

namespace SmartFactoryCMMS.Api.Mappers;

public static class MachineMapper
{
    public static readonly Expression<Func<Machine, MachineListDto>> ToListDtoExpression = m => new MachineListDto
    {
        Id = m.Id,
        Name = m.Name,
        Category = m.Category,
        SerialNumber = m.SerialNumber ?? string.Empty,
        Status = m.Status,
        ActiveWorkOrdersCount = m.WorkOrders.Count(wo => wo.Status != "Done")
    };

    public static readonly Expression<Func<Machine, MachineDetailDto>> ToDetailDtoExpression = m => new MachineDetailDto
    {
        Id = m.Id,
        Name = m.Name,
        Category = m.Category,
        SerialNumber = m.SerialNumber ?? string.Empty,
        Status = m.Status,
        InstallationDate = m.InstallationDate,
        StaticProperties = m.StaticProperties,
        IsActive = m.IsActive,
        SimulationEnabled = m.SimulationEnabled,
        TelemetrySource = m.TelemetrySource,
        ExternalDeviceId = m.ExternalDeviceId,
        DeviceKeyPrefix = m.DeviceKeyPrefix,
        ExpectedIntervalSeconds = m.ExpectedIntervalSeconds,
        OfflineTimeoutSeconds = m.OfflineTimeoutSeconds,
        SupportedMetrics = m.SupportedMetrics,
        SimulationProfile = m.SimulationProfile == null ? null : new SimulationProfileDto
        {
            MachineId = m.SimulationProfile.MachineId,
            Preset = m.SimulationProfile.Preset,
            Version = m.SimulationProfile.Version,
            CreatedAtUtc = m.SimulationProfile.CreatedAtUtc,
            UpdatedAtUtc = m.SimulationProfile.UpdatedAtUtc,
            TickIntervalMs = m.SimulationProfile.TickIntervalMs,
            AmbientTemperature = m.SimulationProfile.AmbientTemperature,
            NormalTemperature = m.SimulationProfile.NormalTemperature,
            TemperatureNoiseAmplitude = m.SimulationProfile.TemperatureNoiseAmplitude,
            TemperatureResponsePerSecond = m.SimulationProfile.TemperatureResponsePerSecond,
            OverheatingDegreesPerSecond = m.SimulationProfile.OverheatingDegreesPerSecond,
            CoolingDegreesPerSecond = m.SimulationProfile.CoolingDegreesPerSecond,
            BaseVibration = m.SimulationProfile.BaseVibration,
            VibrationNoiseAmplitude = m.SimulationProfile.VibrationNoiseAmplitude,
            ExcessVibrationAmplitude = m.SimulationProfile.ExcessVibrationAmplitude,
            NormalPowerKw = m.SimulationProfile.NormalPowerKw,
            PowerNoiseAmplitudeKw = m.SimulationProfile.PowerNoiseAmplitudeKw,
            IdlePowerKw = m.SimulationProfile.IdlePowerKw,
            OverheatingProbabilityPerHour = m.SimulationProfile.OverheatingProbabilityPerHour,
            ExcessVibrationProbabilityPerHour = m.SimulationProfile.ExcessVibrationProbabilityPerHour,
            FailureProbabilityPerHour = m.SimulationProfile.FailureProbabilityPerHour,
            WearPerHour = m.SimulationProfile.WearPerHour
        },
        TotalOperatingHours = m.TotalOperatingHours,
        LastStatusChangedAt = m.LastStatusChangedAt,
        FactoryHallId = m.FactoryHallId,
        ProductionLineId = m.ProductionLineId,
        Icon = m.Icon,
        TotalProduced = m.TotalProduced,
        CycleTimeSeconds = m.CycleTimeSeconds,
        OrderInLine = m.OrderInLine,
        TotalWorkOrders = m.WorkOrders.Count,
        OpenWorkOrders = m.WorkOrders.Count(wo => wo.Status != "Done"),
        LatestTelemetry = m.TelemetryReads
            .OrderByDescending(t => t.Timestamp)
            .Take(10)
            .Select(t => new TelemetryReadDto
            {
                Id = t.Id,
                MachineId = t.MachineId,
                Temperature = t.Temperature,
                Vibration = t.Vibration,
                PowerLoadKw = t.PowerLoadKw,
                NetworkLatencyMs = t.NetworkLatencyMs,
                Timestamp = t.Timestamp
            })
            .ToList(),
        RecentIncidents = m.Incidents
            .OrderByDescending(i => i.TriggeredAt)
            .Take(5)
            .Select(i => new IncidentDto
            {
                Id = i.Id,
                MachineId = i.MachineId,
                TriggeredAt = i.TriggeredAt,
                Message = i.Message,
                Severity = i.Severity,
                Status = i.Status
            })
            .ToList(),
        ActiveAlerts = m.Incidents
            .Where(i => i.Status == "Active")
            .Take(5)
            .Select(i => new AlertDto
            {
                Id = i.Id,
                MachineId = i.MachineId,
                Severity = i.Severity,
                Message = i.Message,
                TriggeredAt = i.TriggeredAt,
                Acknowledged = i.Status != "Active"
            })
            .ToList(),
        AlertThresholds = m.AlertThresholds
            .Select(a => new CreateAlertThresholdDto
            {
                MetricType = a.MetricType,
                WarningValue = a.WarningValue,
                CriticalValue = a.CriticalValue
            })
            .ToList()
    };

    public static readonly Expression<Func<Machine, MachineProductionLineDto>> ToProductionLineDtoExpression = m => new MachineProductionLineDto
    {
        Id = m.Id,
        Name = m.Name,
        Category = m.Category,
        SerialNumber = m.SerialNumber ?? string.Empty,
        Status = m.Status,
        InstallationDate = m.InstallationDate,
        StaticProperties = m.StaticProperties,
        IsActive = m.IsActive,
        TotalOperatingHours = m.TotalOperatingHours,
        LastStatusChangedAt = m.LastStatusChangedAt,
        Icon = m.Icon,
        TotalProduced = m.TotalProduced,
        CycleTimeSeconds = m.CycleTimeSeconds,
        OrderInLine = m.OrderInLine,
        ActiveAlerts = m.Incidents
            .Where(i => i.Status == "Active")
            .Select(i => new AlertDto
            {
                Id = i.Id,
                MachineId = i.MachineId,
                Severity = i.Severity,
                Message = i.Message,
                TriggeredAt = i.TriggeredAt,
                Acknowledged = i.Status != "Active"
            })
            .ToList()
    };

    public static readonly Expression<Func<TelemetryRead, TelemetryReadDto>> ToTelemetryReadDtoExpression = t => new TelemetryReadDto
    {
        Id = t.Id,
        MachineId = t.MachineId,
        Temperature = t.Temperature,
        Vibration = t.Vibration,
        PowerLoadKw = t.PowerLoadKw,
        NetworkLatencyMs = t.NetworkLatencyMs,
        Timestamp = t.Timestamp
    };

    public static SimulationProfileDto? ToDto(this SimulationProfile? profile)
    {
        if (profile is null)
        {
            return null;
        }

        return new SimulationProfileDto
        {
            MachineId = profile.MachineId,
            Preset = profile.Preset,
            Version = profile.Version,
            CreatedAtUtc = profile.CreatedAtUtc,
            UpdatedAtUtc = profile.UpdatedAtUtc,
            TickIntervalMs = profile.TickIntervalMs,
            AmbientTemperature = profile.AmbientTemperature,
            NormalTemperature = profile.NormalTemperature,
            TemperatureNoiseAmplitude = profile.TemperatureNoiseAmplitude,
            TemperatureResponsePerSecond = profile.TemperatureResponsePerSecond,
            OverheatingDegreesPerSecond = profile.OverheatingDegreesPerSecond,
            CoolingDegreesPerSecond = profile.CoolingDegreesPerSecond,
            BaseVibration = profile.BaseVibration,
            VibrationNoiseAmplitude = profile.VibrationNoiseAmplitude,
            ExcessVibrationAmplitude = profile.ExcessVibrationAmplitude,
            NormalPowerKw = profile.NormalPowerKw,
            PowerNoiseAmplitudeKw = profile.PowerNoiseAmplitudeKw,
            IdlePowerKw = profile.IdlePowerKw,
            OverheatingProbabilityPerHour = profile.OverheatingProbabilityPerHour,
            ExcessVibrationProbabilityPerHour = profile.ExcessVibrationProbabilityPerHour,
            FailureProbabilityPerHour = profile.FailureProbabilityPerHour,
            WearPerHour = profile.WearPerHour
        };
    }

    public static TelemetryReadDto ToDto(this TelemetryRead entity) => new()
    {
        Id = entity.Id,
        MachineId = entity.MachineId,
        Temperature = entity.Temperature,
        Vibration = entity.Vibration,
        PowerLoadKw = entity.PowerLoadKw,
        NetworkLatencyMs = entity.NetworkLatencyMs,
        Timestamp = entity.Timestamp
    };

    public static IncidentDto ToDto(this Incident entity) => new()
    {
        Id = entity.Id,
        MachineId = entity.MachineId,
        TriggeredAt = entity.TriggeredAt,
        Message = entity.Message,
        Severity = entity.Severity,
        Status = entity.Status
    };

    public static AlertDto ToAlertDto(this Incident entity) => new()
    {
        Id = entity.Id,
        MachineId = entity.MachineId,
        Severity = entity.Severity,
        Message = entity.Message,
        TriggeredAt = entity.TriggeredAt,
        Acknowledged = entity.Status != "Active"
    };

    public static CreateAlertThresholdDto ToDto(this AlertThreshold entity) => new()
    {
        MetricType = entity.MetricType,
        WarningValue = entity.WarningValue,
        CriticalValue = entity.CriticalValue
    };

    public static AlertThreshold ToEntity(this CreateAlertThresholdDto dto) => new()
    {
        MetricType = dto.MetricType,
        WarningValue = dto.WarningValue,
        CriticalValue = dto.CriticalValue
    };

    public static MachineDetailDto ToDetailDto(this Machine entity) => new()
    {
        Id = entity.Id,
        Name = entity.Name,
        Category = entity.Category,
        SerialNumber = entity.SerialNumber ?? string.Empty,
        Status = entity.Status,
        InstallationDate = entity.InstallationDate,
        StaticProperties = entity.StaticProperties,
        IsActive = entity.IsActive,
        SimulationEnabled = entity.SimulationEnabled,
        TelemetrySource = entity.TelemetrySource,
        ExternalDeviceId = entity.ExternalDeviceId,
        DeviceKeyPrefix = entity.DeviceKeyPrefix,
        ExpectedIntervalSeconds = entity.ExpectedIntervalSeconds,
        OfflineTimeoutSeconds = entity.OfflineTimeoutSeconds,
        SupportedMetrics = entity.SupportedMetrics,
        SimulationProfile = entity.SimulationProfile.ToDto(),
        TotalOperatingHours = entity.TotalOperatingHours,
        LastStatusChangedAt = entity.LastStatusChangedAt,
        FactoryHallId = entity.FactoryHallId,
        ProductionLineId = entity.ProductionLineId,
        Icon = entity.Icon,
        TotalProduced = entity.TotalProduced,
        CycleTimeSeconds = entity.CycleTimeSeconds,
        OrderInLine = entity.OrderInLine,
        TotalWorkOrders = entity.WorkOrders.Count,
        OpenWorkOrders = entity.WorkOrders.Count(wo => wo.Status != "Done"),
        LatestTelemetry = entity.TelemetryReads
            .OrderByDescending(t => t.Timestamp)
            .Take(10)
            .Select(t => t.ToDto())
            .ToList(),
        RecentIncidents = entity.Incidents
            .OrderByDescending(i => i.TriggeredAt)
            .Take(5)
            .Select(i => i.ToDto())
            .ToList(),
        ActiveAlerts = entity.Incidents
            .Where(i => i.Status == "Active")
            .Take(5)
            .Select(i => i.ToAlertDto())
            .ToList(),
        AlertThresholds = entity.AlertThresholds
            .Select(a => a.ToDto())
            .ToList()
    };

    public static MachineProductionLineDto ToProductionLineDto(this Machine entity) => new()
    {
        Id = entity.Id,
        Name = entity.Name,
        Category = entity.Category,
        SerialNumber = entity.SerialNumber ?? string.Empty,
        Status = entity.Status,
        InstallationDate = entity.InstallationDate,
        StaticProperties = entity.StaticProperties,
        IsActive = entity.IsActive,
        TotalOperatingHours = entity.TotalOperatingHours,
        LastStatusChangedAt = entity.LastStatusChangedAt,
        Icon = entity.Icon,
        TotalProduced = entity.TotalProduced,
        CycleTimeSeconds = entity.CycleTimeSeconds,
        OrderInLine = entity.OrderInLine,
        ActiveAlerts = entity.Incidents
            .Where(i => i.Status == "Active")
            .Select(i => i.ToAlertDto())
            .ToList()
    };

    public static Machine ToEntity(this CreateMachineDto dto) => new()
    {
        Name = dto.Name,
        Category = dto.Category,
        SerialNumber = dto.SerialNumber,
        CycleTimeSeconds = dto.CycleTimeSeconds,
        OrderInLine = dto.OrderInLine,
        Icon = string.IsNullOrEmpty(dto.Icon) ? "PrecisionManufacturing" : dto.Icon,
        FactoryHallId = dto.FactoryHallId,
        ProductionLineId = dto.ProductionLineId,
        TelemetrySource = dto.TelemetrySource,
        ExternalDeviceId = dto.ExternalDeviceId,
        ExpectedIntervalSeconds = dto.ExpectedIntervalSeconds,
        OfflineTimeoutSeconds = dto.OfflineTimeoutSeconds,
        SupportedMetrics = dto.SupportedMetrics != null && dto.SupportedMetrics.Count > 0
            ? JsonSerializer.Serialize(dto.SupportedMetrics)
            : null,
        StaticProperties = JsonSerializer.Serialize(new { dto.NormTemp, dto.BaseVib, dto.NormPower }),
        AlertThresholds = dto.AlertThresholds.Select(a => a.ToEntity()).ToList()
    };

    public static void ApplyTo(this UpdateMachineDto dto, Machine machine)
    {
        machine.Name = dto.Name;
        machine.Category = dto.Category;
        machine.SerialNumber = dto.SerialNumber;
        machine.CycleTimeSeconds = dto.CycleTimeSeconds;
        machine.OrderInLine = dto.OrderInLine;
        machine.Icon = string.IsNullOrEmpty(dto.Icon)
            ? machine.Icon ?? "PrecisionManufacturing"
            : dto.Icon;
        machine.FactoryHallId = dto.FactoryHallId;
        machine.ProductionLineId = dto.ProductionLineId;
        machine.ExternalDeviceId = dto.ExternalDeviceId;
    }
}
