import { Link } from 'react-router-dom'
import {
  AlertTriangle,
  Brain,
  CheckCircle2,
  Clock,
  HeartPulse,
  Loader2,
  ShieldAlert,
  Sparkles,
  TrendingDown,
  TrendingUp,
  Wrench,
} from 'lucide-react'
import { useTheme } from '../../context/ThemeContext'
import {
  formatMlFaultLabel,
  type PredictiveMachineItem,
} from '../../types/predictive'
import type { SimulationMachine } from '../../types/simulation'

interface SimulationConditionProps {
  machine: SimulationMachine | null
  predictive: PredictiveMachineItem | null
  loadingPredictive?: boolean
  schedulingWo?: boolean
  onScheduleWo?: () => void
}

function formatServiceHorizon(hours: number): string {
  if (hours >= 48) {
    const days = Math.round(hours / 24)
    return `~${days} ${days === 1 ? 'day' : 'days'}`
  }
  return `~${hours} ${hours === 1 ? 'hour' : 'hours'}`
}

function scoreColor(score: number | null, fault: boolean): string {
  if (fault || (score !== null && score < 50)) return '#ef4444'
  if (score !== null && score < 75) return '#f59e0b'
  return '#10b981'
}

export default function SimulationCondition({
  machine,
  predictive,
  loadingPredictive = false,
  schedulingWo = false,
  onScheduleWo,
}: SimulationConditionProps) {
  const { theme } = useTheme()
  const gaugeTrack = theme === 'dark' ? '#1f2330' : '#f1f5f9'
  const simWear = machine?.state?.wear
  const fallbackRemaining = simWear === undefined ? null : Math.round((1 - simWear) * 100)
  const fault = machine?.machineStatus === 'Error' || predictive?.status === 'Error'

  const gaugeScore = predictive ? Math.max(0, Math.min(100, predictive.healthScore)) : fallbackRemaining
  const color = scoreColor(gaugeScore, fault)

  // Prefer backend predictive wearPercent (derived from lifetime operating hours) so it never conflicts with a fresh simulation session
  const wearPercent = predictive
    ? Math.round(predictive.wearPercent)
    : simWear !== undefined
      ? Math.round(simWear * 100)
      : null

  const riskBadge = predictive
    ? predictive.riskLevel === 'Critical'
      ? { label: 'Critical Risk', cls: 'bg-red-50 text-red-700 border-red-200', icon: ShieldAlert }
      : predictive.riskLevel === 'AtRisk'
        ? { label: 'Watchlist', cls: 'bg-amber-50 text-amber-700 border-amber-200', icon: AlertTriangle }
        : { label: 'Healthy', cls: 'bg-emerald-50 text-emerald-700 border-emerald-200', icon: CheckCircle2 }
    : null

  const RiskIcon = riskBadge?.icon

  return (
    <section className="rounded-xl border border-slate-200 bg-white p-6 shadow-sm">
      <div className="mb-5 flex flex-wrap items-center justify-between gap-2 border-b border-slate-100 pb-3">
        <div className="flex items-center gap-2 flex-wrap">
          <HeartPulse className="h-4 w-4 text-blue-600" />
          <h2 className="text-sm font-bold uppercase tracking-wide text-slate-800">
            Predictive Health
          </h2>
          {riskBadge && RiskIcon && (
            <span
              className={`inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-[11px] font-bold ${riskBadge.cls}`}
            >
              <RiskIcon className="h-3 w-3" />
              {riskBadge.label}
            </span>
          )}
          {predictive?.healthDelta !== null && predictive?.healthDelta !== undefined && predictive.healthDelta !== 0 && (
            <span
              className={`inline-flex items-center gap-0.5 rounded-full px-2 py-0.5 font-mono text-[11px] font-bold ${
                predictive.healthDelta > 0
                  ? 'bg-emerald-50 text-emerald-700'
                  : 'bg-red-50 text-red-700'
              }`}
              title="Change vs previous saved health snapshot"
            >
              {predictive.healthDelta > 0 ? (
                <TrendingUp className="h-3 w-3" />
              ) : (
                <TrendingDown className="h-3 w-3" />
              )}
              {predictive.healthDelta > 0 ? `+${predictive.healthDelta}` : predictive.healthDelta} pts
            </span>
          )}
        </div>

        <div className="flex items-center gap-2">
          {loadingPredictive && !predictive && (
            <span className="inline-flex items-center gap-1.5 text-xs text-slate-400">
              <Loader2 className="h-3.5 w-3.5 animate-spin" />
              Evaluating…
            </span>
          )}
          {predictive?.hasOpenPredictiveWorkOrder ? (
            <Link
              to={
                predictive.openPredictiveWorkOrderId
                  ? `/maintenance?workOrderId=${predictive.openPredictiveWorkOrderId}`
                  : `/maintenance?machineId=${predictive.machineId}`
              }
              title="Open scheduled work order in Maintenance"
              className="inline-flex items-center gap-1.5 rounded-lg border border-blue-200 bg-blue-50 px-3 py-1.5 text-xs font-bold text-blue-700 transition-colors hover:bg-blue-100"
            >
              <Wrench className="h-3.5 w-3.5" />
              <span>Scheduled</span>
            </Link>
          ) : predictive && onScheduleWo ? (
            <button
              type="button"
              disabled={schedulingWo}
              onClick={onScheduleWo}
              className={`inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-xs font-bold transition-colors cursor-pointer disabled:opacity-50 ${
                predictive.riskLevel === 'Critical'
                  ? 'bg-red-600 text-white hover:bg-red-700'
                  : predictive.riskLevel === 'AtRisk'
                    ? 'bg-blue-600 text-white hover:bg-blue-700'
                    : 'border border-slate-200 bg-slate-50 text-slate-700 hover:bg-slate-100'
              }`}
            >
              {schedulingWo ? (
                <Loader2 className="h-3.5 w-3.5 animate-spin" />
              ) : (
                <Wrench className="h-3.5 w-3.5" />
              )}
              <span>{schedulingWo ? 'Scheduling…' : 'Schedule Work Order'}</span>
            </button>
          ) : null}
        </div>
      </div>

      <div className="grid items-center gap-6 md:grid-cols-[190px_1fr]">
        {/* Semicircle Health Gauge */}
        <div className="flex flex-col items-center">
          <div className="relative h-[95px] w-[190px] overflow-hidden">
            <div
              className="absolute h-[190px] w-[190px] rounded-full transition-all duration-500"
              style={{
                background: `conic-gradient(from 270deg, ${color} 0deg, ${color} ${(gaugeScore ?? 0) * 1.8}deg, ${gaugeTrack} ${(gaugeScore ?? 0) * 1.8}deg, ${gaugeTrack} 180deg, transparent 180deg)`,
              }}
            />
            <div
              className="absolute left-[16px] top-[16px] h-[158px] w-[158px] rounded-full"
              style={{ background: 'var(--sf-surface)' }}
            />
            <div className="absolute bottom-0 w-full text-center leading-none">
              <span className="text-4xl font-black tracking-tight" style={{ color }}>
                {gaugeScore === null ? '—' : predictive ? gaugeScore : `${gaugeScore}%`}
              </span>
              {predictive && (
                <span className="ml-0.5 text-xs font-bold text-slate-400">/100</span>
              )}
            </div>
          </div>
          <p className="mt-2.5 text-center text-[10px] font-bold uppercase tracking-wider text-slate-500">
            {predictive ? 'Health Score' : 'Remaining Wear Budget'}
          </p>
        </div>

        {/* Clean 3-Metric Summary */}
        {predictive ? (
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
            <div
              className="rounded-lg border border-slate-100 bg-slate-50/70 px-4 py-3 cursor-help"
              title={
                predictive.mlStatus === 'Active' && predictive.mlPredictedRulHours != null
                  ? 'Unified service horizon: tightened by the ONNX neural failure forecast because active degradation was detected.'
                  : 'Estimated Remaining Useful Life (RUL): projected operating time until planned preventive overhaul based on health score and wear.'
              }
            >
              <div className="flex items-center gap-1.5 text-[10px] font-bold uppercase tracking-wider text-slate-400">
                <Clock className="h-3 w-3 text-amber-500" />
                <span>Est. Time to Service</span>
              </div>
              <div className="mt-1.5 font-mono text-xl font-extrabold text-slate-800">
                {formatServiceHorizon(predictive.remainingUsefulLifeHours)}
              </div>
            </div>

            <div className="rounded-lg border border-slate-100 bg-slate-50/70 px-4 py-3">
              <div className="text-[10px] font-bold uppercase tracking-wider text-slate-400">
                Mechanical Wear
              </div>
              <div className="mt-1.5 font-mono text-xl font-extrabold text-slate-800">
                {wearPercent !== null ? `${wearPercent}%` : '—'}
              </div>
              <div className="mt-2 h-1.5 w-full overflow-hidden rounded-full bg-slate-200/80">
                <div
                  className="h-full rounded-full transition-all duration-500"
                  style={{
                    width: `${Math.max(0, Math.min(100, wearPercent ?? 0))}%`,
                    background:
                      (wearPercent ?? 0) >= 70
                        ? '#ef4444'
                        : (wearPercent ?? 0) >= 45
                          ? '#f59e0b'
                          : '#10b981',
                  }}
                />
              </div>
            </div>

            <div className="rounded-lg border border-slate-100 bg-slate-50/70 px-4 py-3">
              <div className="text-[10px] font-bold uppercase tracking-wider text-slate-400">
                7-Day Incidents
              </div>
              <div className="mt-1.5 font-mono text-xl font-extrabold text-slate-800">
                {predictive.incidents7d}
              </div>
            </div>
          </div>
        ) : (
          <p className="text-xs leading-relaxed text-slate-500">
            Predictive health diagnostics will appear automatically once telemetry is available.
          </p>
        )}
      </div>

      {/* Layer 3: ONNX Deep Learning 7-Day Multi-Horizon Forecast */}
      {predictive && (predictive.mlStatus === 'Active' || predictive.mlStatus === 'WarmingUp') && (
        <div className="mt-5 rounded-xl border border-slate-200/80 bg-slate-50/70 p-4">
          <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
            <div className="flex items-center gap-2 flex-wrap">
              <Brain className="h-4 w-4 text-violet-600" />
              <span className="text-xs font-bold uppercase tracking-wide text-slate-700">
                AI Failure Forecast
              </span>
              {predictive.mlModelVersion && (
                <span
                  className="inline-flex items-center gap-1 rounded-full border border-violet-200 bg-violet-50 px-2 py-0.5 font-mono text-[10px] font-bold text-violet-700"
                  title="Multi-Task 1D-CNN + GRU ONNX model evaluated over a 168-hour (7-day) sliding telemetry window"
                >
                  <Sparkles className="h-2.5 w-2.5" />
                  ONNX · {predictive.mlModelVersion}
                </span>
              )}
              {predictive.mlStatus === 'Active' && predictive.mlPredictedFault && (
                <span
                  className={`inline-flex items-center rounded-full border px-2 py-0.5 text-[10.5px] font-bold ${
                    (predictive.mlFailureRisk24hPercent ?? 0) >= 45
                      ? 'border-red-200 bg-red-50 text-red-700'
                      : (predictive.mlFailureRisk72hPercent ?? 0) >= 35 ||
                          predictive.mlPredictedFault !== 'Healthy'
                        ? 'border-amber-200 bg-amber-50 text-amber-700'
                        : 'border-emerald-200 bg-emerald-50 text-emerald-700'
                  }`}
                >
                  {formatMlFaultLabel(predictive.mlPredictedFault)}
                </span>
              )}
            </div>
            {predictive.mlObservedHours !== null && predictive.mlObservedHours !== undefined && (
              <span className="font-mono text-[10.5px] font-semibold text-slate-400">
                Window: {Math.min(168, predictive.mlObservedHours)}h / 168h
              </span>
            )}
          </div>

          {predictive.mlStatus === 'Active' ? (
            <>
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
                {/* 24h Failure Risk */}
                <div className="rounded-lg border border-slate-200/70 bg-white px-3.5 py-2.5">
                  <div className="text-[10px] font-bold uppercase tracking-wider text-slate-400">
                    24h Failure Risk
                  </div>
                  <div
                    className="mt-1 font-mono text-lg font-extrabold"
                    style={{
                      color:
                        (predictive.mlFailureRisk24hPercent ?? 0) >= 45
                          ? '#ef4444'
                          : (predictive.mlFailureRisk24hPercent ?? 0) >= 20
                            ? '#f59e0b'
                            : '#10b981',
                    }}
                  >
                    {predictive.mlFailureRisk24hPercent !== null &&
                    predictive.mlFailureRisk24hPercent !== undefined
                      ? `${predictive.mlFailureRisk24hPercent.toFixed(1)}%`
                      : '—'}
                  </div>
                  <div className="mt-1.5 h-1.5 w-full overflow-hidden rounded-full bg-slate-200/80">
                    <div
                      className="h-full rounded-full transition-all duration-500"
                      style={{
                        width: `${Math.max(2, Math.min(100, predictive.mlFailureRisk24hPercent ?? 0))}%`,
                        background:
                          (predictive.mlFailureRisk24hPercent ?? 0) >= 45
                            ? '#ef4444'
                            : (predictive.mlFailureRisk24hPercent ?? 0) >= 20
                              ? '#f59e0b'
                              : '#10b981',
                      }}
                    />
                  </div>
                </div>

                {/* 72h Failure Risk */}
                <div className="rounded-lg border border-slate-200/70 bg-white px-3.5 py-2.5">
                  <div className="text-[10px] font-bold uppercase tracking-wider text-slate-400">
                    72h Failure Risk
                  </div>
                  <div
                    className="mt-1 font-mono text-lg font-extrabold"
                    style={{
                      color:
                        (predictive.mlFailureRisk72hPercent ?? 0) >= 60
                          ? '#ef4444'
                          : (predictive.mlFailureRisk72hPercent ?? 0) >= 35
                            ? '#f59e0b'
                            : '#10b981',
                    }}
                  >
                    {predictive.mlFailureRisk72hPercent !== null &&
                    predictive.mlFailureRisk72hPercent !== undefined
                      ? `${predictive.mlFailureRisk72hPercent.toFixed(1)}%`
                      : '—'}
                  </div>
                  <div className="mt-1.5 h-1.5 w-full overflow-hidden rounded-full bg-slate-200/80">
                    <div
                      className="h-full rounded-full transition-all duration-500"
                      style={{
                        width: `${Math.max(2, Math.min(100, predictive.mlFailureRisk72hPercent ?? 0))}%`,
                        background:
                          (predictive.mlFailureRisk72hPercent ?? 0) >= 60
                            ? '#ef4444'
                            : (predictive.mlFailureRisk72hPercent ?? 0) >= 35
                              ? '#f59e0b'
                              : '#10b981',
                      }}
                    />
                  </div>
                </div>

                {/* AI Estimated RUL / 14-Day Outlook */}
                <div
                  className="rounded-lg border border-slate-200/70 bg-white px-3.5 py-2.5 cursor-help"
                  title={
                    predictive.mlPredictedRulHours !== null &&
                    predictive.mlPredictedRulHours !== undefined
                      ? 'Short-term neural time-to-fault estimate (0–14d window), synchronized with Est. Time to Service above.'
                      : 'The 7-day ONNX model detects no imminent failure pattern within its 14-day forecasting horizon. Long-term overhaul timing is shown in Est. Time to Service above.'
                  }
                >
                  <div className="text-[10px] font-bold uppercase tracking-wider text-slate-400">
                    {predictive.mlPredictedRulHours !== null &&
                    predictive.mlPredictedRulHours !== undefined
                      ? 'AI Time to Fault'
                      : '14-Day Fault Outlook'}
                  </div>
                  {predictive.mlPredictedRulHours !== null &&
                  predictive.mlPredictedRulHours !== undefined ? (
                    <>
                      <div
                        className="mt-1 font-mono text-lg font-extrabold"
                        style={{
                          color:
                            predictive.mlPredictedRulHours <= 24 ? '#ef4444' : '#f59e0b',
                        }}
                      >
                        {formatServiceHorizon(predictive.mlPredictedRulHours)}
                      </div>
                      <div className="mt-1 text-[10px] text-slate-400">
                        Neural forecast (0–14d)
                      </div>
                    </>
                  ) : (
                    <>
                      <div className="mt-1 text-base font-extrabold text-emerald-600">
                        No fault imminent
                      </div>
                      <div className="mt-1 text-[10px] text-slate-400">
                        Within planned service cycle
                      </div>
                    </>
                  )}
                </div>
              </div>

              {predictive.mlDriver && (
                <p className="mt-2.5 text-[11.5px] leading-snug text-slate-500">
                  <span className="font-semibold text-slate-700">Signal driver: </span>
                  {predictive.mlDriver}
                </p>
              )}
            </>
          ) : (
            <p className="text-xs text-slate-500">
              {predictive.mlDriver ??
                `Collecting hourly telemetry baseline (${predictive.mlObservedHours ?? 0}/6h minimum) before activating neural forecasting.`}
            </p>
          )}
        </div>
      )}
    </section>
  )
}
