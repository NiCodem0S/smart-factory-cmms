namespace SmartFactoryCMMS.Api.ML;

/// Raw per-hour sensor aggregate matching the 10-feature Variant B ONNX input contract.
public readonly record struct HourlyBucketFeatureInput(
    double AvgTempC,
    double MaxTempC,
    double StdTempC,
    double AvgVibMms,
    double MaxVibMms,
    double StdVibMms,
    double AvgPowerKw,
    double WarningRatio,
    int IncidentsCount,
    double Wear);

public readonly record struct MachineNormalizationBaselines(
    double NormTemp,
    double WarnTemp,
    double CritTemp,
    double BaseVib,
    double WarnVib,
    double CritVib,
    double NormPower);

/// Direct numeric ONNX output tensors (used both internally and for golden parity unit tests).
public sealed record MlRawPrediction(
    double FailureProb24h,
    double FailureProb72h,
    double PredictedRulHours,
    IReadOnlyList<double> FaultProbs,
    string PredictedFaultClass,
    IReadOnlyList<double> ChannelWeights);

/// High-level business prediction attached to PredictiveMachineItemDto.
public sealed record MlFailurePrediction(
    double? FailureRisk24hPercent,
    double? FailureRisk72hPercent,
    int? PredictedRulHours,
    string? PredictedFaultClass,
    string? PrimaryDriver,
    string? ModelVersion,
    string Status, // "Active" | "WarmingUp" | "Unavailable"
    int ObservedHours);

public interface IFailurePredictionEngine
{
    bool IsAvailable { get; }
    MlModelMetadata? Metadata { get; }

    MlRawPrediction RunRawWindow(float[,] normalizedWindow);

    MlFailurePrediction PredictFromHourlyBuckets(
        IReadOnlyList<HourlyBucketFeatureInput> chronologicalBuckets,
        MachineNormalizationBaselines baselines,
        int observedHours);
}
