using System.Globalization;
using System.Text;

var runs = GetIntArg(args, "--runs", 1500);
var minDays = GetIntArg(args, "--min-days", 12);
var maxDays = GetIntArg(args, "--max-days", 28);
var seedBase = GetIntArg(args, "--seed", 77_000);
var outputPath = GetStringArg(args, "--out", Path.Combine("ml", "data", "factory_hourly_lifecycles.csv"));

var fullOutPath = Path.GetFullPath(outputPath);
Directory.CreateDirectory(Path.GetDirectoryName(fullOutPath)!);

var inv = CultureInfo.InvariantCulture;
var baseEpoch = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);

var totalRows = 0L;
var faultedRuns = 0;
var scenarioCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
var faultCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

Console.WriteLine($"Generating {runs} multi-week hourly machine lifecycles ({minDays}-{maxDays} days each)...");

await using var stream = new FileStream(fullOutPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 1 << 16);
await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

await writer.WriteLineAsync(
    "run_id,scenario,hour_idx,timestamp_utc,avg_temp_c,max_temp_c,std_temp_c,avg_vib_mms,max_vib_mms,std_vib_mms,avg_power_kw,warning_ratio,incidents_count,norm_temp,warn_temp,crit_temp,base_vib,warn_vib,crit_vib,norm_power,wear,operating_hours,is_faulted,fault_type");

for (var runId = 1; runId <= runs; runId++)
{
    var rng = new Random(seedBase + runId * 7919);

    // Per-machine physical baselines (wide range so one ONNX model generalizes to any machine)
    var normTemp = Math.Round(NextDouble(rng, 45, 100), 1);
    var warnTemp = Math.Round(normTemp + NextDouble(rng, 12, 20), 1);
    var critTemp = Math.Round(warnTemp + NextDouble(rng, 12, 18), 1);
    var tempSpan = critTemp - normTemp;

    var baseVib = Math.Round(NextDouble(rng, 0.5, 1.9), 2);
    var warnVib = Math.Round(baseVib * NextDouble(rng, 2.2, 2.9), 2);
    var critVib = Math.Round(warnVib + NextDouble(rng, 1.4, 2.6), 2);
    var vibSpan = critVib - baseVib;

    var normPower = Math.Round(NextDouble(rng, 8, 55), 1);
    var idlePower = Math.Round(Math.Min(normPower * 0.08, NextDouble(rng, 0.1, 1.5)), 2);
    var ambientTemp = Math.Round(NextDouble(rng, 20, 27), 1);

    // Base hourly sensor noise
    var baseTempStd = NextDouble(rng, 0.45, 1.15);
    var baseVibStd = NextDouble(rng, 0.06, 0.18);
    var basePowerNoise = normPower * NextDouble(rng, 0.03, 0.08);

    // 5 realistic multi-day lifecycle archetypes:
    // 30% Healthy (shift cycles + occasional idle pauses, no critical breakdown)
    // 25% ThermalDegradation (1.5-5 day coolant/spindle fouling -> Overheating failure)
    // 25% BearingVibration (2-6 day bearing fatigue, widening vib std & warning bursts -> Vibration failure)
    // 12% MechanicalOverload (high cumulative wear + rising friction power draw + combined stress -> Overload failure)
    //  8% MaintenanceSaved (degrades 1-3 days, then preventive service resets wear & sensors -> stays Healthy!)
    var roll = rng.NextDouble();
    var scenario = roll switch
    {
        < 0.30 => "Healthy",
        < 0.55 => "ThermalDegradation",
        < 0.80 => "BearingVibration",
        < 0.92 => "MechanicalOverload",
        _ => "MaintenanceSaved"
    };
    scenarioCounts[scenario] = scenarioCounts.GetValueOrDefault(scenario) + 1;

    var totalHours = rng.Next(minDays * 24, maxDays * 24 + 1);
    var initialOperatingHours = scenario switch
    {
        "Healthy" => NextDouble(rng, 100, 3200),
        "MechanicalOverload" => NextDouble(rng, 3200, 6600),
        _ => NextDouble(rng, 600, 5200)
    };
    var wear = Math.Clamp(initialOperatingHours / 8000.0 + NextDouble(rng, -0.04, 0.06), 0.02, 0.88);
    var wearRatePerHour = scenario switch
    {
        "Healthy" => NextDouble(rng, 0.00010, 0.00025),
        "MechanicalOverload" => NextDouble(rng, 0.00050, 0.00120),
        _ => NextDouble(rng, 0.00020, 0.00055)
    };

    // Degradation onset & failure scheduling (always after at least 168h so full 7-day history exists before failure)
    var degradationDurationHours = scenario switch
    {
        "ThermalDegradation" => rng.Next(36, 120),  // 1.5 - 5 days
        "BearingVibration" => rng.Next(48, 144),    // 2 - 6 days
        "MechanicalOverload" => rng.Next(60, 156),  // 2.5 - 6.5 days
        "MaintenanceSaved" => rng.Next(30, 84),     // 1.25 - 3.5 days of degradation before service
        _ => 0
    };

    var failureHour = int.MaxValue;
    var onsetHour = int.MaxValue;
    var maintenanceHour = int.MaxValue;

    if (scenario is "ThermalDegradation" or "BearingVibration" or "MechanicalOverload")
    {
        var earliestFail = Math.Max(180, degradationDurationHours + 48);
        var latestFail = Math.Max(earliestFail + 12, totalHours - 4);
        failureHour = rng.Next(earliestFail, latestFail);
        onsetHour = Math.Max(12, failureHour - degradationDurationHours);
    }
    else if (scenario == "MaintenanceSaved")
    {
        onsetHour = rng.Next(120, Math.Max(144, totalHours - degradationDurationHours - 72));
        maintenanceHour = onsetHour + degradationDurationHours;
    }

    // Optional benign scheduled weekend/shift idle block (teaches model cooldown != fault)
    var idleStart = rng.NextDouble() < 0.45 ? rng.Next(48, Math.Max(72, totalHours - 48)) : int.MaxValue;
    var idleEnd = idleStart == int.MaxValue ? int.MaxValue : idleStart + rng.Next(4, 16);

    // Slight curve exponent so different machines degrade either linearly or quadratically
    var curvePower = NextDouble(rng, 1.35, 2.35);
    var runStartUtc = baseEpoch.AddHours((runId % 40) * 6);
    var opHours = initialOperatingHours;
    var faultTriggered = false;
    var postFaultHoursRemaining = -1;

    var faultLabel = scenario switch
    {
        "ThermalDegradation" => "ThermalDegradation",
        "BearingVibration" => "BearingVibration",
        "MechanicalOverload" => "MechanicalOverload",
        _ => "Healthy"
    };

    // Sub-samples per hour (12 samples = every 5 minutes inside each hour) to compute genuine avg/max/std/warning_ratio
    const int subSamples = 12;
    var tempBuf = new double[subSamples];
    var vibBuf = new double[subSamples];
    var powerBuf = new double[subSamples];

    for (var h = 0; h < totalHours; h++)
    {
        var hourUtc = runStartUtc.AddHours(h + 1);
        var isIdle = h >= idleStart && h < idleEnd && h < failureHour;
        var isMaintWindow = scenario == "MaintenanceSaved" && h >= maintenanceHour && h < maintenanceHour + 3;

        // Apply preventive maintenance reset on MaintenanceSaved scenario
        if (scenario == "MaintenanceSaved" && h == maintenanceHour)
        {
            wear = Math.Max(0.05, wear * 0.25);
        }

        // Diurnal shift load modulation (morning/afternoon heavier, night slightly cooler)
        var hourOfDay = hourUtc.Hour;
        var shiftFactor = hourOfDay is >= 6 and < 22 ? 1.0 : 0.93;

        // Degradation severity progress [0..1]
        var deg = 0.0;
        if (scenario is "ThermalDegradation" or "BearingVibration" or "MechanicalOverload")
        {
            if (h >= onsetHour)
            {
                var linear = Math.Clamp((double)(h - onsetHour + 1) / Math.Max(1, failureHour - onsetHour), 0.0, 1.15);
                deg = Math.Pow(linear, curvePower);
            }
        }
        else if (scenario == "MaintenanceSaved" && h >= onsetHour && h < maintenanceHour)
        {
            var linear = Math.Clamp((double)(h - onsetHour + 1) / Math.Max(1, maintenanceHour - onsetHour), 0.0, 0.72);
            deg = Math.Pow(linear, 1.5);
        }

        if (!isIdle && !isMaintWindow && !faultTriggered)
        {
            wear = Math.Clamp(wear + wearRatePerHour * (1.0 + 1.5 * deg), 0.0, 1.0);
            opHours += 1.0;
        }

        var warningHits = 0;
        var criticalHit = false;

        for (var s = 0; s < subSamples; s++)
        {
            if (isIdle || isMaintWindow || faultTriggered)
            {
                tempBuf[s] = Math.Max(ambientTemp, ambientTemp + NextDouble(rng, 1.0, 8.0));
                vibBuf[s] = 0.0;
                powerBuf[s] = Math.Max(0.05, idlePower + NextGaussian(rng) * 0.05);
                continue;
            }

            // Nominal wear-adjusted baselines (matches MachinePhysics: +10C wear, 2x vib wear, +10% power wear)
            var tMean = (normTemp + 10.0 * wear) * shiftFactor + (1.0 - shiftFactor) * ambientTemp;
            var vMean = baseVib * (1.0 + wear) * (0.95 + 0.05 * shiftFactor);
            var pMean = normPower * (1.0 + 0.10 * wear) * shiftFactor;

            var tStd = baseTempStd * (1.0 + 0.4 * wear);
            var vStd = baseVibStd * (1.0 + 0.5 * wear);
            var pStd = basePowerNoise;

            // Inject realistic degradation physics signatures before failure
            if (deg > 0)
            {
                if (scenario == "ThermalDegradation" || (scenario == "MaintenanceSaved" && runId % 2 == 0))
                {
                    // Coolant/spindle fouling: rising thermal offset + sporadic thermal spikes + mild power rise
                    tMean += tempSpan * (0.88 * deg);
                    tStd *= 1.0 + 2.2 * deg;
                    pMean *= 1.0 + 0.08 * deg;
                    if (rng.NextDouble() < 0.12 + 0.40 * deg)
                    {
                        tMean += tempSpan * NextDouble(rng, 0.04, 0.14) * deg;
                    }
                }
                else if (scenario == "BearingVibration" || (scenario == "MaintenanceSaved" && runId % 2 == 1))
                {
                    // Bearing spalling: rising vibration mean + sharply widening vibration variance/micro-bursts + mild heat
                    vMean += vibSpan * (0.85 * deg);
                    vStd *= 1.0 + 3.2 * deg;
                    tMean += tempSpan * (0.22 * deg);
                    pMean *= 1.0 + 0.06 * deg;
                    if (rng.NextDouble() < 0.15 + 0.45 * deg)
                    {
                        vMean += vibSpan * NextDouble(rng, 0.06, 0.18) * deg;
                    }
                }
                else if (scenario == "MechanicalOverload")
                {
                    // Combined high-wear mechanical friction: power draw climbs +12-26%, both temp & vib escalate
                    pMean *= 1.0 + 0.24 * deg;
                    pStd *= 1.0 + 1.8 * deg;
                    tMean += tempSpan * (0.72 * deg);
                    vMean += vibSpan * (0.70 * deg);
                    tStd *= 1.0 + 1.5 * deg;
                    vStd *= 1.0 + 1.8 * deg;
                }
            }

            // Force actual threshold breach on the scheduled failureHour
            if (h == failureHour && s >= subSamples - 2)
            {
                if (scenario == "ThermalDegradation")
                {
                    tMean = critTemp + NextDouble(rng, 1.5, 5.0);
                }
                else if (scenario == "BearingVibration")
                {
                    vMean = critVib + NextDouble(rng, 0.4, 1.4);
                }
                else if (scenario == "MechanicalOverload")
                {
                    tMean = critTemp + NextDouble(rng, 0.8, 3.5);
                    vMean = critVib + NextDouble(rng, 0.2, 0.9);
                    pMean = normPower * NextDouble(rng, 1.28, 1.45);
                }
            }

            var tVal = Math.Max(ambientTemp, tMean + NextGaussian(rng) * tStd);
            var vVal = Math.Max(0.0, vMean + NextGaussian(rng) * vStd);
            var pVal = Math.Max(idlePower, pMean + NextGaussian(rng) * pStd);

            // Prevent accidental premature critical breach before failureHour so labels remain razor-sharp
            if (h < failureHour)
            {
                tVal = Math.Min(tVal, critTemp - 0.8);
                vVal = Math.Min(vVal, critVib - 0.15);
            }

            tempBuf[s] = tVal;
            vibBuf[s] = vVal;
            powerBuf[s] = pVal;

            if (tVal >= warnTemp || vVal >= warnVib)
            {
                warningHits++;
            }
            if (tVal >= critTemp || vVal >= critVib)
            {
                criticalHit = true;
            }
        }

        var avgTemp = Mean(tempBuf);
        var maxTemp = Max(tempBuf);
        var stdTemp = StdDev(tempBuf, avgTemp);

        var avgVib = Mean(vibBuf);
        var maxVib = Max(vibBuf);
        var stdVib = StdDev(vibBuf, avgVib);

        var avgPower = Mean(powerBuf);
        var warningRatio = (double)warningHits / subSamples;

        // Incidents logged in this hour: warning bursts or critical breach
        var incidentsInHour = 0;
        if (criticalHit)
        {
            incidentsInHour = 1 + (warningHits >= 4 ? 1 : 0);
        }
        else if (warningHits >= 3)
        {
            incidentsInHour = Math.Min(4, 1 + warningHits / 4);
        }
        else if (warningHits > 0 && rng.NextDouble() < 0.35)
        {
            incidentsInHour = 1;
        }

        if (!faultTriggered && criticalHit)
        {
            faultTriggered = true;
            faultedRuns++;
            faultCounts[faultLabel] = faultCounts.GetValueOrDefault(faultLabel) + 1;
            postFaultHoursRemaining = 2; // Keep 2 post-fault rows then finish run
        }

        await writer.WriteLineAsync(string.Join(",",
            runId.ToString(inv),
            scenario,
            h.ToString(inv),
            hourUtc.UtcDateTime.ToString("O", inv),
            Math.Round(avgTemp, 3).ToString(inv),
            Math.Round(maxTemp, 3).ToString(inv),
            Math.Round(stdTemp, 3).ToString(inv),
            Math.Round(avgVib, 4).ToString(inv),
            Math.Round(maxVib, 4).ToString(inv),
            Math.Round(stdVib, 4).ToString(inv),
            Math.Round(avgPower, 3).ToString(inv),
            Math.Round(warningRatio, 4).ToString(inv),
            incidentsInHour.ToString(inv),
            normTemp.ToString(inv),
            warnTemp.ToString(inv),
            critTemp.ToString(inv),
            baseVib.ToString(inv),
            warnVib.ToString(inv),
            critVib.ToString(inv),
            normPower.ToString(inv),
            Math.Round(wear, 4).ToString(inv),
            Math.Round(opHours, 1).ToString(inv),
            criticalHit ? "1" : "0",
            criticalHit ? faultLabel : "Healthy"));

        totalRows++;

        if (postFaultHoursRemaining > 0)
        {
            postFaultHoursRemaining--;
        }
        else if (postFaultHoursRemaining == 0)
        {
            break;
        }
    }
}

await writer.FlushAsync();
var fileMb = new FileInfo(fullOutPath).Length / (1024.0 * 1024.0);

Console.WriteLine();
Console.WriteLine($"Done! Saved {totalRows:N0} hourly rows ({fileMb:F2} MB) to:");
Console.WriteLine($"  {fullOutPath}");
Console.WriteLine($"Simulated span: ~{totalRows / 24.0 / 365.0:F1} machine-years across {runs} machines");
Console.WriteLine($"Runs summary: {runs} total | {faultedRuns} ended in Critical fault ({100.0 * faultedRuns / runs:F1}%) | {runs - faultedRuns} stayed healthy/saved");
Console.WriteLine("Scenarios:");
foreach (var kv in scenarioCounts.OrderBy(k => k.Key))
    Console.WriteLine($"  - {kv.Key,-22}: {kv.Value} runs");
Console.WriteLine("Critical fault types:");
foreach (var kv in faultCounts.OrderByDescending(k => k.Value))
    Console.WriteLine($"  - {kv.Key,-22}: {kv.Value} runs");

static int GetIntArg(string[] args, string flag, int fallback)
{
    var idx = Array.IndexOf(args, flag);
    return idx >= 0 && idx + 1 < args.Length && int.TryParse(args[idx + 1], out var val) ? val : fallback;
}

static string GetStringArg(string[] args, string flag, string fallback)
{
    var idx = Array.IndexOf(args, flag);
    return idx >= 0 && idx + 1 < args.Length ? args[idx + 1] : fallback;
}

static double NextDouble(Random rng, double min, double max) => min + rng.NextDouble() * (max - min);

static double NextGaussian(Random rng)
{
    var u1 = Math.Max(1e-12, 1.0 - rng.NextDouble());
    var u2 = 1.0 - rng.NextDouble();
    return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
}

static double Mean(double[] arr)
{
    var sum = 0.0;
    for (var i = 0; i < arr.Length; i++) sum += arr[i];
    return sum / arr.Length;
}

static double Max(double[] arr)
{
    var max = arr[0];
    for (var i = 1; i < arr.Length; i++) if (arr[i] > max) max = arr[i];
    return max;
}

static double StdDev(double[] arr, double mean)
{
    var sumSq = 0.0;
    for (var i = 0; i < arr.Length; i++)
    {
        var d = arr[i] - mean;
        sumSq += d * d;
    }
    return Math.Sqrt(sumSq / arr.Length);
}
