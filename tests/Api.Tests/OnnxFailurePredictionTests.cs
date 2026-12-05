using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.ML;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Services;
using Xunit;

namespace SmartFactoryCMMS.Api.Tests;

public sealed class OnnxFailurePredictionTests
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed class GoldenTestSuite
    {
        [JsonPropertyName("modelVersion")]
        public string ModelVersion { get; set; } = string.Empty;

        [JsonPropertyName("cases")]
        public List<GoldenTestCase> Cases { get; set; } = new();
    }

    private sealed class GoldenTestCase
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("scenario")]
        public string Scenario { get; set; } = string.Empty;

        [JsonPropertyName("window")]
        public double[][] Window { get; set; } = Array.Empty<double[]>();

        [JsonPropertyName("expectedFailureProb24h")]
        public double ExpectedFailureProb24h { get; set; }

        [JsonPropertyName("expectedFailureProb72h")]
        public double ExpectedFailureProb72h { get; set; }

        [JsonPropertyName("expectedRulHours")]
        public double ExpectedRulHours { get; set; }

        [JsonPropertyName("expectedFaultProbs")]
        public double[] ExpectedFaultProbs { get; set; } = Array.Empty<double>();

        [JsonPropertyName("expectedPredictedFault")]
        public string ExpectedPredictedFault { get; set; } = string.Empty;

        [JsonPropertyName("expectedChannelWeights")]
        public double[] ExpectedChannelWeights { get; set; } = Array.Empty<double>();
    }

    private static ApplicationDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options);

    private static OnnxFailurePredictionService CreateEngine() =>
        new(NullLogger<OnnxFailurePredictionService>.Instance);

    [Fact]
    public void OnnxModelMatchesPythonGoldenTestCases()
    {
        using var engine = CreateEngine();
        Assert.True(engine.IsAvailable, "Expected ONNX failure_predictor_v1.onnx to be copied to output directory and loaded.");
        Assert.NotNull(engine.Metadata);
        Assert.Equal("hourly-cnn-gru-v1.0", engine.Metadata!.ModelVersion);

        var goldenPath = Path.Combine(AppContext.BaseDirectory, "ML", "Models", "golden_test_cases.json");
        Assert.True(File.Exists(goldenPath), $"Golden test cases file not found at {goldenPath}");

        var suite = JsonSerializer.Deserialize<GoldenTestSuite>(File.ReadAllText(goldenPath), JsonOpts);
        Assert.NotNull(suite);
        Assert.Equal(engine.Metadata.ModelVersion, suite!.ModelVersion);
        Assert.NotEmpty(suite.Cases);

        foreach (var tc in suite.Cases)
        {
            var seqLen = tc.Window.Length;
            var numFeatures = tc.Window[0].Length;
            Assert.Equal(168, seqLen);
            Assert.Equal(10, numFeatures);

            var input = new float[seqLen, numFeatures];
            for (var t = 0; t < seqLen; t++)
            {
                for (var f = 0; f < numFeatures; f++)
                {
                    input[t, f] = (float)tc.Window[t][f];
                }
            }

            var actual = engine.RunRawWindow(input);

            Assert.True(
                Math.Abs(actual.FailureProb24h - tc.ExpectedFailureProb24h) < 1e-3,
                $"Case '{tc.Name}' FailureProb24h mismatch: expected {tc.ExpectedFailureProb24h:F6}, got {actual.FailureProb24h:F6}");
            Assert.True(
                Math.Abs(actual.FailureProb72h - tc.ExpectedFailureProb72h) < 1e-3,
                $"Case '{tc.Name}' FailureProb72h mismatch: expected {tc.ExpectedFailureProb72h:F6}, got {actual.FailureProb72h:F6}");
            Assert.True(
                Math.Abs(actual.PredictedRulHours - tc.ExpectedRulHours) < 0.25,
                $"Case '{tc.Name}' PredictedRulHours mismatch: expected {tc.ExpectedRulHours:F3}, got {actual.PredictedRulHours:F3}");
            Assert.Equal(tc.ExpectedPredictedFault, actual.PredictedFaultClass);

            Assert.Equal(tc.ExpectedFaultProbs.Length, actual.FaultProbs.Count);
            for (var i = 0; i < tc.ExpectedFaultProbs.Length; i++)
            {
                Assert.True(
                    Math.Abs(actual.FaultProbs[i] - tc.ExpectedFaultProbs[i]) < 1e-3,
                    $"Case '{tc.Name}' FaultProbs[{i}] mismatch: expected {tc.ExpectedFaultProbs[i]:F6}, got {actual.FaultProbs[i]:F6}");
            }

            Assert.Equal(tc.ExpectedChannelWeights.Length, actual.ChannelWeights.Count);
            for (var i = 0; i < tc.ExpectedChannelWeights.Length; i++)
            {
                Assert.True(
                    Math.Abs(actual.ChannelWeights[i] - tc.ExpectedChannelWeights[i]) < 1e-3,
                    $"Case '{tc.Name}' ChannelWeights[{i}] mismatch: expected {tc.ExpectedChannelWeights[i]:F6}, got {actual.ChannelWeights[i]:F6}");
            }
        }
    }

    [Fact]
    public void PredictFromHourlyBucketsSeparatesHealthyFromThermalAndBearingFaults()
    {
        using var engine = CreateEngine();
        Assert.True(engine.IsAvailable);

        var baselines = new MachineNormalizationBaselines(
            NormTemp: 55.0,
            WarnTemp: 75.0,
            CritTemp: 90.0,
            BaseVib: 1.0,
            WarnVib: 3.5,
            CritVib: 5.5,
            NormPower: 18.0);

        var healthyBuckets = new List<HourlyBucketFeatureInput>(168);
        var thermalBuckets = new List<HourlyBucketFeatureInput>(168);
        var bearingBuckets = new List<HourlyBucketFeatureInput>(168);

        for (var h = 0; h < 168; h++)
        {
            healthyBuckets.Add(new HourlyBucketFeatureInput(
                AvgTempC: 56.2,
                MaxTempC: 57.1,
                StdTempC: 0.45,
                AvgVibMms: 1.12,
                MaxVibMms: 1.25,
                StdVibMms: 0.08,
                AvgPowerKw: 18.4,
                WarningRatio: 0.0,
                IncidentsCount: 0,
                Wear: 0.18));

            var tDeg = h >= 110 ? Math.Pow((h - 110.0) / 58.0, 1.5) : 0.0;
            thermalBuckets.Add(new HourlyBucketFeatureInput(
                AvgTempC: 57.0 + 30.0 * tDeg,
                MaxTempC: 58.2 + 32.0 * tDeg,
                StdTempC: 0.5 + 1.8 * tDeg,
                AvgVibMms: 1.15 + 0.35 * tDeg,
                MaxVibMms: 1.28 + 0.50 * tDeg,
                StdVibMms: 0.08 + 0.08 * tDeg,
                AvgPowerKw: 18.5 + 1.4 * tDeg,
                WarningRatio: tDeg > 0.65 ? Math.Clamp((tDeg - 0.6) * 2.0, 0.0, 1.0) : 0.0,
                IncidentsCount: tDeg > 0.78 ? 1 : 0,
                Wear: 0.45 + 0.12 * tDeg));

            var vDeg = h >= 110 ? Math.Pow((h - 110.0) / 58.0, 1.5) : 0.0;
            bearingBuckets.Add(new HourlyBucketFeatureInput(
                AvgTempC: 57.0 + 6.5 * vDeg,
                MaxTempC: 58.0 + 7.5 * vDeg,
                StdTempC: 0.5 + 0.3 * vDeg,
                AvgVibMms: 1.15 + 3.9 * vDeg,
                MaxVibMms: 1.30 + 4.3 * vDeg,
                StdVibMms: 0.09 + 0.55 * vDeg,
                AvgPowerKw: 18.5 + 1.0 * vDeg,
                WarningRatio: vDeg > 0.65 ? Math.Clamp((vDeg - 0.6) * 2.0, 0.0, 1.0) : 0.0,
                IncidentsCount: vDeg > 0.78 ? 1 : 0,
                Wear: 0.45 + 0.12 * vDeg));
        }

        var healthyPred = engine.PredictFromHourlyBuckets(healthyBuckets, baselines, 168);
        var thermalPred = engine.PredictFromHourlyBuckets(thermalBuckets, baselines, 168);
        var bearingPred = engine.PredictFromHourlyBuckets(bearingBuckets, baselines, 168);

        Assert.Equal("Active", healthyPred.Status);
        Assert.Equal("Healthy", healthyPred.PredictedFaultClass);
        Assert.True(healthyPred.FailureRisk24hPercent < 15.0, $"Expected healthy 24h risk < 15%, got {healthyPred.FailureRisk24hPercent}%");
        Assert.True(healthyPred.FailureRisk72hPercent < 25.0, $"Expected healthy 72h risk < 25%, got {healthyPred.FailureRisk72hPercent}%");
        // Healthy machines must NOT emit a misleading short-term RUL countdown (which would contradict long-term overhaul RUL)
        Assert.Null(healthyPred.PredictedRulHours);

        Assert.Equal("Active", thermalPred.Status);
        Assert.Equal("ThermalDegradation", thermalPred.PredictedFaultClass);
        Assert.True(thermalPred.FailureRisk24hPercent > 50.0, $"Expected thermal 24h risk > 50%, got {thermalPred.FailureRisk24hPercent}%");
        Assert.NotNull(thermalPred.PredictedRulHours);
        Assert.InRange(thermalPred.PredictedRulHours!.Value, 1, 168);

        Assert.Equal("Active", bearingPred.Status);
        Assert.Equal("BearingVibration", bearingPred.PredictedFaultClass);
        Assert.True(bearingPred.FailureRisk24hPercent > 50.0, $"Expected bearing 24h risk > 50%, got {bearingPred.FailureRisk24hPercent}%");
        Assert.NotNull(bearingPred.PredictedRulHours);
        Assert.InRange(bearingPred.PredictedRulHours!.Value, 1, 168);
    }

    [Fact]
    public void PredictFromHourlyBucketsReturnsWarmingUpWhenHistoryTooShort()
    {
        using var engine = CreateEngine();
        Assert.True(engine.IsAvailable);

        var baselines = new MachineNormalizationBaselines(55, 75, 90, 1.0, 3.5, 5.5, 18.0);
        var shortHistory = Enumerable.Range(0, 3)
            .Select(_ => new HourlyBucketFeatureInput(55, 56, 0.4, 1.0, 1.1, 0.05, 18, 0, 0, 0.2))
            .ToList();

        var pred = engine.PredictFromHourlyBuckets(shortHistory, baselines, observedHours: 3);

        Assert.Equal("WarmingUp", pred.Status);
        Assert.Null(pred.FailureRisk24hPercent);
        Assert.Null(pred.FailureRisk72hPercent);
        Assert.Null(pred.PredictedRulHours);
        Assert.Equal(3, pred.ObservedHours);
    }

    [Fact]
    public async Task PredictiveHealthServiceIntegratesOnnxWithSevenDaySeederHistory()
    {
        await using var db = CreateDb();
        using var engine = CreateEngine();
        Assert.True(engine.IsAvailable);

        var hall = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var mc12 = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "CNC Machining Center MC-12",
            Category = "CNC",
            SerialNumber = "MC12-2022",
            FactoryHallId = hall.Id,
            Status = MachineStatus.Warning,
            TotalOperatingHours = 4_920,
            StaticProperties = "{\"NormTemp\": 60.0, \"BaseVib\": 1.2, \"NormPower\": 22.0}",
            IsActive = true
        };
        var hp14 = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "Hydraulic Press HP-14",
            Category = "Press",
            SerialNumber = "HP14-2024",
            FactoryHallId = hall.Id,
            Status = MachineStatus.Running,
            TotalOperatingHours = 3_400,
            StaticProperties = "{\"NormTemp\": 52.0, \"BaseVib\": 1.4, \"NormPower\": 32.0}",
            IsActive = true
        };
        var qc05 = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "Optical & Voltage Scanner QC-05",
            Category = "Inspection",
            SerialNumber = "QC05-2023",
            FactoryHallId = hall.Id,
            Status = MachineStatus.Running,
            TotalOperatingHours = 1_200,
            StaticProperties = "{\"NormTemp\": 28.0, \"BaseVib\": 0.3, \"NormPower\": 3.0}",
            IsActive = true
        };

        db.FactoryHalls.Add(hall);
        db.Machines.AddRange(mc12, hp14, qc05);
        db.AlertThresholds.AddRange(
            new AlertThreshold { Id = Guid.NewGuid(), MachineId = mc12.Id, MetricType = "Temperature", WarningValue = 80m, CriticalValue = 95m },
            new AlertThreshold { Id = Guid.NewGuid(), MachineId = mc12.Id, MetricType = "Vibration", WarningValue = 3.5m, CriticalValue = 5.5m },
            new AlertThreshold { Id = Guid.NewGuid(), MachineId = hp14.Id, MetricType = "Temperature", WarningValue = 72m, CriticalValue = 88m },
            new AlertThreshold { Id = Guid.NewGuid(), MachineId = hp14.Id, MetricType = "Vibration", WarningValue = 3.6m, CriticalValue = 5.8m },
            new AlertThreshold { Id = Guid.NewGuid(), MachineId = qc05.Id, MetricType = "Temperature", WarningValue = 43m, CriticalValue = 58m },
            new AlertThreshold { Id = Guid.NewGuid(), MachineId = qc05.Id, MetricType = "Vibration", WarningValue = 2.3m, CriticalValue = 4.3m });
        await db.SaveChangesAsync();

        // Populate realistic 7-day hourly telemetry via the idempotent seeder helper
        DatabaseSeeder.EnsureSevenDayTelemetryHistory(db);

        var service = new PredictiveHealthService(db, engine);
        var overview = await service.EvaluateAsync(hall.Id, persistSnapshot: false, machineIdFilter: null, CancellationToken.None);

        Assert.Equal("hourly-cnn-gru-v1.0", overview.Summary.MlModelVersion);
        Assert.NotNull(overview.Summary.MlModelPrAuc24h);
        Assert.True(overview.Summary.MlModelPrAuc24h > 0.90);

        var mc12Dto = Assert.Single(overview.Machines, m => m.MachineId == mc12.Id);
        var hp14Dto = Assert.Single(overview.Machines, m => m.MachineId == hp14.Id);
        var qc05Dto = Assert.Single(overview.Machines, m => m.MachineId == qc05.Id);

        Assert.Equal("Active", mc12Dto.MlStatus);
        Assert.Equal("Active", hp14Dto.MlStatus);
        Assert.Equal("Active", qc05Dto.MlStatus);

        Assert.True(mc12Dto.MlObservedHours >= 150, $"Expected >=150 observed hours for MC12, got {mc12Dto.MlObservedHours}");
        Assert.True(hp14Dto.MlObservedHours >= 150, $"Expected >=150 observed hours for HP14, got {hp14Dto.MlObservedHours}");
        Assert.True(qc05Dto.MlObservedHours >= 150, $"Expected >=150 observed hours for QC05, got {qc05Dto.MlObservedHours}");

        // Healthy scanner stays low risk, emits no short-term AI fault countdown, and keeps its long-term overhaul RUL
        Assert.Equal("Healthy", qc05Dto.MlPredictedFault);
        Assert.True(qc05Dto.MlFailureRisk24hPercent < 20.0, $"Expected QC05 24h risk < 20%, got {qc05Dto.MlFailureRisk24hPercent}%");
        Assert.Null(qc05Dto.MlPredictedRulHours);
        Assert.True(qc05Dto.RemainingUsefulLifeHours > 1000, $"Expected long-term overhaul RUL for healthy QC05, got {qc05Dto.RemainingUsefulLifeHours}h");

        // Degrading demo machine MC12 has unified RUL & Health Score aligned with the ONNX forecast
        Assert.Equal("ThermalDegradation", mc12Dto.MlPredictedFault);
        Assert.True(mc12Dto.MlFailureRisk72hPercent > 35.0, $"Expected MC12 72h risk > 35%, got {mc12Dto.MlFailureRisk72hPercent}%");
        Assert.NotNull(mc12Dto.MlPredictedRulHours);
        Assert.True(mc12Dto.RemainingUsefulLifeHours <= mc12Dto.MlPredictedRulHours,
            $"Expected unified RUL ({mc12Dto.RemainingUsefulLifeHours}h) <= AI RUL ({mc12Dto.MlPredictedRulHours}h)");

        Assert.Equal("BearingVibration", hp14Dto.MlPredictedFault);
        Assert.True(hp14Dto.MlFailureRisk72hPercent > qc05Dto.MlFailureRisk72hPercent,
            $"Expected HP14 72h risk ({hp14Dto.MlFailureRisk72hPercent}%) > QC05 ({qc05Dto.MlFailureRisk72hPercent}%)");
    }
}
