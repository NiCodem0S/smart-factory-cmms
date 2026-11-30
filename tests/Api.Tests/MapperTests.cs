using System.Text.Json;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Mappers;
using SmartFactoryCMMS.Api.Models;
using Xunit;

namespace SmartFactoryCMMS.Api.Tests;

public sealed class MapperTests
{
    [Fact]
    public void CreateMachineToEntitySerializesStaticPropertiesDefaultsIconAndIgnoresOperationalStatus()
    {
        var hallId = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        var dto = new CreateMachineDto
        {
            Name = "CNC Mill #1",
            Category = "Machining",
            SerialNumber = "SN-100",
            Status = MachineStatus.Running, // Must be ignored on creation
            CycleTimeSeconds = 12.5,
            OrderInLine = 2,
            Icon = "",
            FactoryHallId = hallId,
            ProductionLineId = lineId,
            NormTemp = 65,
            BaseVib = 1.4,
            NormPower = 18.5,
            TelemetrySource = TelemetrySource.RealDevice,
            ExternalDeviceId = "plc-01",
            ExpectedIntervalSeconds = 10,
            OfflineTimeoutSeconds = 45,
            SupportedMetrics = new List<string> { "Temperature", "Vibration" },
            AlertThresholds = new List<CreateAlertThresholdDto>
            {
                new() { MetricType = "Temperature", WarningValue = 80, CriticalValue = 95 }
            }
        };

        var machine = dto.ToEntity();

        Assert.Equal("CNC Mill #1", machine.Name);
        Assert.Equal("Machining", machine.Category);
        Assert.Equal("SN-100", machine.SerialNumber);
        Assert.Equal(MachineStatus.Offline, machine.Status);
        Assert.False(machine.SimulationEnabled);
        Assert.Equal("PrecisionManufacturing", machine.Icon);
        Assert.Equal(hallId, machine.FactoryHallId);
        Assert.Equal(lineId, machine.ProductionLineId);
        Assert.Equal(TelemetrySource.RealDevice, machine.TelemetrySource);
        Assert.Equal("plc-01", machine.ExternalDeviceId);
        Assert.Equal(10, machine.ExpectedIntervalSeconds);
        Assert.Equal(45, machine.OfflineTimeoutSeconds);
        Assert.Equal("[\"Temperature\",\"Vibration\"]", machine.SupportedMetrics);
        Assert.Null(machine.DeviceKeyHash);
        Assert.Null(machine.DeviceKeyPrefix);

        using var staticDoc = JsonDocument.Parse(machine.StaticProperties!);
        Assert.Equal(65, staticDoc.RootElement.GetProperty("NormTemp").GetDouble());
        Assert.Equal(1.4, staticDoc.RootElement.GetProperty("BaseVib").GetDouble());
        Assert.Equal(18.5, staticDoc.RootElement.GetProperty("NormPower").GetDouble());

        var threshold = Assert.Single(machine.AlertThresholds);
        Assert.Equal("Temperature", threshold.MetricType);
        Assert.Equal(80, threshold.WarningValue);
        Assert.Equal(95, threshold.CriticalValue);
    }

    [Fact]
    public void UpdateMachineApplyToPreservesIgnoredFieldsAndExistingIcon()
    {
        var repairAt = DateTimeOffset.UtcNow.AddMinutes(30);
        var machine = new Machine
        {
            Name = "Old Name",
            Category = "Old Cat",
            SerialNumber = "OLD",
            Status = MachineStatus.Running,
            SimulationEnabled = true,
            AutomaticRepairAtUtc = repairAt,
            TelemetrySource = TelemetrySource.RealDevice,
            DeviceKeyHash = "hash-keep",
            DeviceKeyPrefix = "sfk_keep",
            ExpectedIntervalSeconds = 15,
            OfflineTimeoutSeconds = 60,
            SupportedMetrics = "[\"Temperature\"]",
            StaticProperties = "{\"NormTemp\":60}",
            Icon = "Settings"
        };

        var newHall = Guid.NewGuid();
        var newLine = Guid.NewGuid();
        var dto = new UpdateMachineDto
        {
            Name = "New Name",
            Category = "New Cat",
            SerialNumber = "NEW",
            Status = MachineStatus.Error,
            CycleTimeSeconds = 8.0,
            OrderInLine = 3,
            Icon = "",
            FactoryHallId = newHall,
            ProductionLineId = newLine,
            ExternalDeviceId = "dev-2",
            ExpectedIntervalSeconds = 999,
            OfflineTimeoutSeconds = 999,
            SupportedMetrics = new List<string> { "Power" }
        };

        dto.ApplyTo(machine);

        Assert.Equal("New Name", machine.Name);
        Assert.Equal("New Cat", machine.Category);
        Assert.Equal("NEW", machine.SerialNumber);
        Assert.Equal(8.0, machine.CycleTimeSeconds);
        Assert.Equal(3, machine.OrderInLine);
        Assert.Equal("Settings", machine.Icon);
        Assert.Equal(newHall, machine.FactoryHallId);
        Assert.Equal(newLine, machine.ProductionLineId);
        Assert.Equal("dev-2", machine.ExternalDeviceId);

        // Ignored operational / security fields must remain untouched
        Assert.Equal(MachineStatus.Running, machine.Status);
        Assert.True(machine.SimulationEnabled);
        Assert.Equal(repairAt, machine.AutomaticRepairAtUtc);
        Assert.Equal("hash-keep", machine.DeviceKeyHash);
        Assert.Equal("sfk_keep", machine.DeviceKeyPrefix);
        Assert.Equal(15, machine.ExpectedIntervalSeconds);
        Assert.Equal(60, machine.OfflineTimeoutSeconds);
        Assert.Equal("[\"Temperature\"]", machine.SupportedMetrics);
        Assert.Equal("{\"NormTemp\":60}", machine.StaticProperties);
    }

    [Fact]
    public void UserAndSimulationProfileMappersPreserveAllProperties()
    {
        var hall = new FactoryHall { Id = Guid.NewGuid(), Name = "Assembly Hall A" };
        var user = new User
        {
            Id = Guid.NewGuid(),
            FullName = "David Martinez",
            Email = "admin@smartfactory.com",
            Role = UserRole.SuperAdmin,
            FactoryHallId = hall.Id,
            FactoryHall = hall,
            IsActive = true
        };

        var userDto = user.ToDto();
        Assert.Equal(user.Id, userDto.Id);
        Assert.Equal("David Martinez", userDto.FullName);
        Assert.Equal("admin@smartfactory.com", userDto.Email);
        Assert.Equal(UserRole.SuperAdmin, userDto.Role);
        Assert.Equal(hall.Id, userDto.FactoryHallId);
        Assert.Equal("Assembly Hall A", userDto.FactoryHallName);
        Assert.True(userDto.IsActive);

        var now = DateTimeOffset.UtcNow;
        var profile = new SimulationProfile
        {
            MachineId = Guid.NewGuid(),
            Preset = SimulationPreset.WearAndTear,
            Version = 7,
            CreatedAtUtc = now.AddHours(-2),
            UpdatedAtUtc = now,
            TickIntervalMs = 500,
            AmbientTemperature = 22.5,
            NormalTemperature = 71.2,
            TemperatureNoiseAmplitude = 1.1,
            TemperatureResponsePerSecond = 0.2,
            OverheatingDegreesPerSecond = 3.5,
            CoolingDegreesPerSecond = 0.8,
            BaseVibration = 2.1,
            VibrationNoiseAmplitude = 0.3,
            ExcessVibrationAmplitude = 4.5,
            NormalPowerKw = 24.0,
            PowerNoiseAmplitudeKw = 2.2,
            IdlePowerKw = 0.5,
            OverheatingProbabilityPerHour = 0.05,
            ExcessVibrationProbabilityPerHour = 0.04,
            FailureProbabilityPerHour = 0.01,
            WearPerHour = 0.02
        };

        var profileDto = profile.ToDto();
        Assert.NotNull(profileDto);
        Assert.Equal(profile.MachineId, profileDto.MachineId);
        Assert.Equal(SimulationPreset.WearAndTear, profileDto.Preset);
        Assert.Equal(7, profileDto.Version);
        Assert.Equal(profile.CreatedAtUtc, profileDto.CreatedAtUtc);
        Assert.Equal(profile.UpdatedAtUtc, profileDto.UpdatedAtUtc);
        Assert.Equal(500, profileDto.TickIntervalMs);
        Assert.Equal(22.5, profileDto.AmbientTemperature);
        Assert.Equal(71.2, profileDto.NormalTemperature);
        Assert.Equal(1.1, profileDto.TemperatureNoiseAmplitude);
        Assert.Equal(0.2, profileDto.TemperatureResponsePerSecond);
        Assert.Equal(3.5, profileDto.OverheatingDegreesPerSecond);
        Assert.Equal(0.8, profileDto.CoolingDegreesPerSecond);
        Assert.Equal(2.1, profileDto.BaseVibration);
        Assert.Equal(0.3, profileDto.VibrationNoiseAmplitude);
        Assert.Equal(4.5, profileDto.ExcessVibrationAmplitude);
        Assert.Equal(24.0, profileDto.NormalPowerKw);
        Assert.Equal(2.2, profileDto.PowerNoiseAmplitudeKw);
        Assert.Equal(0.5, profileDto.IdlePowerKw);
        Assert.Equal(0.05, profileDto.OverheatingProbabilityPerHour);
        Assert.Equal(0.04, profileDto.ExcessVibrationProbabilityPerHour);
        Assert.Equal(0.01, profileDto.FailureProbabilityPerHour);
        Assert.Equal(0.02, profileDto.WearPerHour);

        Assert.Null(((SimulationProfile?)null).ToDto());
    }
}
