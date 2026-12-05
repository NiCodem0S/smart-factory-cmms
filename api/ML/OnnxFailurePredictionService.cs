using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace SmartFactoryCMMS.Api.ML;

/// Thread-safe singleton ONNX Runtime inference engine for 7-day hourly machine failure prediction.
public sealed class OnnxFailurePredictionService : IFailurePredictionEngine, IDisposable
{
    private const int MinimumObservedHoursForInference = 6;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly InferenceSession? _session;
    private readonly ILogger<OnnxFailurePredictionService> _logger;

    public MlModelMetadata? Metadata { get; }
    public bool IsAvailable => _session is not null && Metadata is not null;

    public OnnxFailurePredictionService(
        ILogger<OnnxFailurePredictionService> logger,
        string? modelsDirectory = null)
    {
        _logger = logger;
        var baseDir = modelsDirectory ?? ResolveDefaultModelsDirectory();
        var metaPath = Path.Combine(baseDir, "model_metadata.json");

        if (!File.Exists(metaPath))
        {
            _logger.LogWarning("ML model metadata not found at {Path}; ONNX failure prediction disabled.", metaPath);
            return;
        }

        try
        {
            var metaJson = File.ReadAllText(metaPath);
            var metadata = JsonSerializer.Deserialize<MlModelMetadata>(metaJson, JsonOptions);
            if (metadata is null || string.IsNullOrWhiteSpace(metadata.OnnxFileName))
            {
                _logger.LogWarning("Invalid ML model metadata at {Path}; ONNX failure prediction disabled.", metaPath);
                return;
            }

            var onnxPath = Path.Combine(baseDir, metadata.OnnxFileName);
            if (!File.Exists(onnxPath))
            {
                _logger.LogWarning("ONNX model binary not found at {Path}; ONNX failure prediction disabled.", onnxPath);
                return;
            }

            var sessionOptions = new Microsoft.ML.OnnxRuntime.SessionOptions
            {
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                InterOpNumThreads = 1,
                IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4)
            };

            _session = new InferenceSession(onnxPath, sessionOptions);
            Metadata = metadata;

            _logger.LogInformation(
                "Loaded ONNX predictive model {Version} ({SeqLen}h × {Features} features, Test PR-AUC 24h={PrAuc24h:F4}) from {Path}.",
                metadata.ModelVersion,
                metadata.SequenceLength,
                metadata.FeatureOrder.Count,
                metadata.Metrics?.TestPrAuc24h ?? 0.0,
                onnxPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize ONNX predictive model from {Directory}; falling back to heuristic scoring.", baseDir);
            _session?.Dispose();
            _session = null;
            Metadata = null;
        }
    }

    public MlRawPrediction RunRawWindow(float[,] normalizedWindow)
    {
        if (_session is null || Metadata is null)
        {
            throw new InvalidOperationException("ONNX predictive model is not loaded.");
        }

        var seqLen = Metadata.SequenceLength;
        var numFeatures = Metadata.FeatureOrder.Count;
        if (normalizedWindow.GetLength(0) != seqLen || normalizedWindow.GetLength(1) != numFeatures)
        {
            throw new ArgumentException(
                $"Expected window shape [{seqLen}, {numFeatures}], got [{normalizedWindow.GetLength(0)}, {normalizedWindow.GetLength(1)}].",
                nameof(normalizedWindow));
        }

        var inputTensor = new DenseTensor<float>(new[] { 1, seqLen, numFeatures });
        for (var t = 0; t < seqLen; t++)
        {
            for (var f = 0; f < numFeatures; f++)
            {
                inputTensor[0, t, f] = normalizedWindow[t, f];
            }
        }

        var inputs = new[] { NamedOnnxValue.CreateFromTensor("telemetry_window", inputTensor) };
        using var outputs = _session.Run(inputs);

        var prob24h = ReadScalar(outputs, "failure_prob_24h");
        var prob72h = ReadScalar(outputs, "failure_prob_72h");
        var rulHours = ReadScalar(outputs, "predicted_rul_hours");
        var faultProbs = ReadVector(outputs, "fault_probs");
        var channelWeights = ReadVector(outputs, "channel_weights");

        var bestFaultIdx = 0;
        for (var i = 1; i < faultProbs.Length; i++)
        {
            if (faultProbs[i] > faultProbs[bestFaultIdx])
            {
                bestFaultIdx = i;
            }
        }

        var predictedFault = bestFaultIdx < Metadata.FaultClasses.Count
            ? Metadata.FaultClasses[bestFaultIdx]
            : "Healthy";

        return new MlRawPrediction(
            Math.Clamp(prob24h, 0.0, 1.0),
            Math.Clamp(prob72h, 0.0, 1.0),
            Math.Clamp(rulHours, 0.0, Metadata.RulCapHours),
            faultProbs,
            predictedFault,
            channelWeights);
    }

    public MlFailurePrediction PredictFromHourlyBuckets(
        IReadOnlyList<HourlyBucketFeatureInput> chronologicalBuckets,
        MachineNormalizationBaselines baselines,
        int observedHours)
    {
        if (!IsAvailable || Metadata is null)
        {
            return new MlFailurePrediction(null, null, null, null, null, null, "Unavailable", observedHours);
        }

        if (observedHours < MinimumObservedHoursForInference || chronologicalBuckets.Count == 0)
        {
            return new MlFailurePrediction(
                null,
                null,
                null,
                null,
                $"Collecting baseline history ({observedHours}/{MinimumObservedHoursForInference}h minimum)",
                Metadata.ModelVersion,
                "WarmingUp",
                observedHours);
        }

        var seqLen = Metadata.SequenceLength;
        var numFeatures = Metadata.FeatureOrder.Count;
        var window = new float[seqLen, numFeatures];

        var tempSpan = Math.Max(baselines.CritTemp - baselines.NormTemp, 1.0);
        var vibSpan = Math.Max(baselines.CritVib - baselines.BaseVib, 0.1);
        var powerBase = Math.Max(baselines.NormPower, 1.0);

        // Take the most recent up to seqLen buckets; left-pad any missing older hours with earliest known steady baseline
        var count = Math.Min(chronologicalBuckets.Count, seqLen);
        var srcOffset = chronologicalBuckets.Count - count;
        var padCount = seqLen - count;

        var padWear = Math.Clamp(chronologicalBuckets[srcOffset].Wear, 0.0, 1.0);
        var padBucket = new HourlyBucketFeatureInput(
            baselines.NormTemp + 10.0 * padWear,
            baselines.NormTemp + 10.0 * padWear + 0.8,
            0.5,
            baselines.BaseVib * (1.0 + padWear),
            baselines.BaseVib * (1.0 + padWear) + 0.1,
            0.08,
            baselines.NormPower * (1.0 + 0.10 * padWear),
            0.0,
            0,
            padWear);

        for (var t = 0; t < seqLen; t++)
        {
            var b = t < padCount ? padBucket : chronologicalBuckets[srcOffset + (t - padCount)];

            // Exact 1:1 feature normalization matching ml/train_failure_predictor.ipynb
            window[t, 0] = (float)Math.Clamp((b.AvgTempC - baselines.NormTemp) / tempSpan, -2.0, 2.5);
            window[t, 1] = (float)Math.Clamp((b.MaxTempC - baselines.NormTemp) / tempSpan, -2.0, 2.5);
            window[t, 2] = (float)Math.Clamp(b.StdTempC / tempSpan, 0.0, 2.0);
            window[t, 3] = (float)Math.Clamp((b.AvgVibMms - baselines.BaseVib) / vibSpan, -1.0, 2.5);
            window[t, 4] = (float)Math.Clamp((b.MaxVibMms - baselines.BaseVib) / vibSpan, -1.0, 2.5);
            window[t, 5] = (float)Math.Clamp(b.StdVibMms / vibSpan, 0.0, 2.0);
            window[t, 6] = (float)Math.Clamp((b.AvgPowerKw - baselines.NormPower) / powerBase, -1.5, 2.5);
            window[t, 7] = (float)Math.Clamp(b.WarningRatio, 0.0, 1.0);
            window[t, 8] = (float)Math.Clamp(b.IncidentsCount / 5.0, 0.0, 1.0);
            window[t, 9] = (float)Math.Clamp(b.Wear, 0.0, 1.0);
        }

        var raw = RunRawWindow(window);

        var risk24Pct = Math.Round(raw.FailureProb24h * 100.0, 1);
        var risk72Pct = Math.Round(Math.Max(raw.FailureProb72h, raw.FailureProb24h) * 100.0, 1);

        // Only emit a short-term neural RUL countdown when the model detects active failure risk
        // (P24 >= critical threshold or P72 >= watchlist threshold). On healthy machines, the raw RUL head
        // reverts toward the dataset prior mean (~150h) and would falsely contradict the long-term overhaul schedule.
        var hasActiveFailureRisk =
            raw.FailureProb24h >= Metadata.Thresholds.Critical24h ||
            raw.FailureProb72h >= Metadata.Thresholds.AtRisk72h;

        int? rulHours = hasActiveFailureRisk
            ? Math.Clamp((int)Math.Round(raw.PredictedRulHours), 1, (int)Math.Round(Metadata.RulCapHours))
            : null;

        var driver = ResolveHumanDriver(raw, window, seqLen, Metadata);

        return new MlFailurePrediction(
            risk24Pct,
            risk72Pct,
            rulHours,
            raw.PredictedFaultClass,
            driver,
            Metadata.ModelVersion,
            "Active",
            observedHours);
    }

    private static string ResolveHumanDriver(
        MlRawPrediction raw,
        float[,] window,
        int seqLen,
        MlModelMetadata metadata)
    {
        var elevated = raw.FailureProb24h >= metadata.Thresholds.Critical24h ||
                       raw.FailureProb72h >= metadata.Thresholds.AtRisk72h ||
                       !string.Equals(raw.PredictedFaultClass, "Healthy", StringComparison.OrdinalIgnoreCase);

        if (!elevated)
        {
            return "Nominal 7-day thermal, vibration, and load patterns";
        }

        // Combine learned channel attention with recent 24h sensor elevation to identify the most actionable cause
        var recentStart = Math.Max(0, seqLen - 24);
        var recentCount = Math.Max(1, seqLen - recentStart);

        double recentTemp = 0, recentVib = 0, recentPower = 0, recentWarn = 0, recentWear = 0;
        for (var t = recentStart; t < seqLen; t++)
        {
            recentTemp += Math.Max(0, window[t, 0]) + 0.5 * Math.Max(0, window[t, 1]) + window[t, 2];
            recentVib += Math.Max(0, window[t, 3]) + 0.5 * Math.Max(0, window[t, 4]) + window[t, 5];
            recentPower += Math.Max(0, window[t, 6]);
            recentWarn += window[t, 7] + window[t, 8];
            recentWear += window[t, 9];
        }

        recentTemp /= recentCount;
        recentVib /= recentCount;
        recentPower /= recentCount;
        recentWarn /= recentCount;
        recentWear /= recentCount;

        var attnTemp = GetWeight(raw.ChannelWeights, 0) + GetWeight(raw.ChannelWeights, 1) + GetWeight(raw.ChannelWeights, 2);
        var attnVib = GetWeight(raw.ChannelWeights, 3) + GetWeight(raw.ChannelWeights, 4) + GetWeight(raw.ChannelWeights, 5);
        var attnPower = GetWeight(raw.ChannelWeights, 6);

        return raw.PredictedFaultClass switch
        {
            "ThermalDegradation" => recentWarn > 0.15
                ? "Progressive thermal creep & recurring warning spikes (7d)"
                : "Sustained multi-day temperature elevation detected",
            "BearingVibration" => recentVib > 0.35 || attnVib >= attnTemp
                ? "Elevated bearing vibration amplitude & variance drift (7d)"
                : "Abnormal vibration harmonics detected over 7d window",
            "MechanicalOverload" => recentPower > 0.08 || attnPower > 0.12
                ? "Rising power draw & cumulative mechanical wear overload"
                : $"High cumulative wear ({recentWear * 100:F0}%) with combined thermal/vibration stress",
            _ => attnVib > attnTemp
                ? "Early bearing vibration drift detected"
                : "Early thermal & load drift detected"
        };
    }

    private static double GetWeight(IReadOnlyList<double> weights, int index) =>
        index >= 0 && index < weights.Count ? weights[index] : 0.0;

    private static double ReadScalar(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> outputs, string name)
    {
        var item = outputs.First(o => string.Equals(o.Name, name, StringComparison.Ordinal));
        return item.AsEnumerable<float>().First();
    }

    private static double[] ReadVector(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> outputs, string name)
    {
        var item = outputs.First(o => string.Equals(o.Name, name, StringComparison.Ordinal));
        return item.AsEnumerable<float>().Select(v => (double)v).ToArray();
    }

    private static string ResolveDefaultModelsDirectory()
    {
        var fromBase = Path.Combine(AppContext.BaseDirectory, "ML", "Models");
        if (Directory.Exists(fromBase))
        {
            return fromBase;
        }

        return Path.Combine(Directory.GetCurrentDirectory(), "ML", "Models");
    }

    public void Dispose() => _session?.Dispose();
}
