using System.Text.Json.Serialization;

namespace SmartFactoryCMMS.Api.ML;

public sealed record MlThresholdsMetadata(
    [property: JsonPropertyName("atRisk72h")] double AtRisk72h,
    [property: JsonPropertyName("critical24h")] double Critical24h);

public sealed record MlMetricsMetadata(
    [property: JsonPropertyName("testPrAuc24h")] double TestPrAuc24h,
    [property: JsonPropertyName("testPrAuc72h")] double TestPrAuc72h,
    [property: JsonPropertyName("testRocAuc24h")] double TestRocAuc24h,
    [property: JsonPropertyName("testRocAuc72h")] double TestRocAuc72h,
    [property: JsonPropertyName("testPrecision24h")] double TestPrecision24h,
    [property: JsonPropertyName("testRecall24h")] double TestRecall24h,
    [property: JsonPropertyName("testF1_24h")] double TestF1_24h,
    [property: JsonPropertyName("rulMaeHoursNearFault")] double RulMaeHoursNearFault,
    [property: JsonPropertyName("faultClassAccuracyPercent")] double FaultClassAccuracyPercent,
    [property: JsonPropertyName("healthyFalseAlarm24hPercent")] double HealthyFalseAlarm24hPercent,
    [property: JsonPropertyName("averageLeadTimeHours")] double AverageLeadTimeHours);

public sealed record MlModelMetadata(
    [property: JsonPropertyName("modelVersion")] string ModelVersion,
    [property: JsonPropertyName("onnxFileName")] string OnnxFileName,
    [property: JsonPropertyName("sequenceLength")] int SequenceLength,
    [property: JsonPropertyName("bucketSeconds")] int BucketSeconds,
    [property: JsonPropertyName("horizon24hSeconds")] int Horizon24hSeconds,
    [property: JsonPropertyName("horizon72hSeconds")] int Horizon72hSeconds,
    [property: JsonPropertyName("rulCapHours")] double RulCapHours,
    [property: JsonPropertyName("featureOrder")] IReadOnlyList<string> FeatureOrder,
    [property: JsonPropertyName("faultClasses")] IReadOnlyList<string> FaultClasses,
    [property: JsonPropertyName("thresholds")] MlThresholdsMetadata Thresholds,
    [property: JsonPropertyName("metrics")] MlMetricsMetadata? Metrics);
