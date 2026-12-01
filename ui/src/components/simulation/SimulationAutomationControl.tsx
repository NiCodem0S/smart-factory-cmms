import { useState } from 'react'
import { Pause, Play, RotateCcw, Wrench } from 'lucide-react'
import { useAuth } from '../../context/AuthContext'
import { simulationError, simulationService } from '../../services/simulationService'
import type { SimulationAutomation, SimulationLineAutomation } from '../../types/simulation'

export default function SimulationAutomationControl({ automation, onChange }: { automation: SimulationAutomation, onChange: () => void }) {
  const { user } = useAuth()
  const [busy, setBusy] = useState(false)
  const [busyLineId, setBusyLineId] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const canManageLines = user?.role === 'SuperAdmin' || user?.role === 'HallAdmin'
  const lines = automation.lines ?? []

  async function toggleGlobal() {
    setBusy(true); setError(null)
    try { await simulationService.automation(!automation.enabled); onChange() }
    catch (e) { setError(simulationError(e)) }
    finally { setBusy(false) }
  }

  async function toggleLine(line: SimulationLineAutomation) {
    setBusyLineId(line.lineId); setError(null)
    try { await simulationService.lineAutomation(line.lineId, !line.autoRepairEnabled); onChange() }
    catch (e) { setError(simulationError(e)) }
    finally { setBusyLineId(null) }
  }

  return <section className={`rounded-2xl border bg-white p-4 shadow-sm ${automation.enabled ? 'border-emerald-200' : 'border-slate-200'}`}>
    <div className="flex flex-wrap items-center justify-between gap-4">
      <div className="flex items-start gap-3">
        <span className={`rounded-xl p-2.5 ${automation.enabled ? 'bg-emerald-50 text-emerald-600' : 'bg-slate-100 text-slate-400'}`}>
          <RotateCcw className="h-4 w-4" />
        </span>
        <div>
          <h2 className="text-sm font-bold text-slate-800">
            Automatic line recovery{' '}
            <span className={`ml-2 rounded-md px-2 py-0.5 text-[10px] ${automation.enabled ? 'bg-emerald-50 text-emerald-600' : 'bg-slate-100 text-slate-500'}`}>
              {automation.enabled ? 'Active' : 'Paused'}
            </span>
          </h2>
          <p className="mt-1 text-xs text-slate-500">
            Configure automatic fault repair independently per production line. Lines with auto-repair disabled stay faulted for manual diagnostics.
          </p>
          <p className="mt-2 text-[10px] text-slate-400">
            Routine repair delay: {automation.repairMinSeconds}–{automation.repairMaxSeconds}s · Auto-recovery only acts on enabled lines.
          </p>
        </div>
      </div>
      <div className="flex flex-wrap items-center gap-4 text-xs">
        <span className="text-slate-400"><strong className="text-emerald-600">{automation.healthyLinesInView}</strong> green in this view</span>
        <span className="text-slate-400"><strong className="text-blue-600">{automation.pendingRepairsInView}</strong> queued repairs</span>
        {user?.role === 'SuperAdmin' && (
          <button
            type="button"
            onClick={() => void toggleGlobal()}
            disabled={busy}
            className="flex items-center gap-2 rounded-xl bg-slate-900 px-3 py-2.5 text-[11px] font-semibold text-white transition hover:bg-slate-700 disabled:opacity-50 cursor-pointer"
          >
            {automation.enabled ? <Pause className="h-3 w-3" /> : <Play className="h-3 w-3" />}
            {busy ? 'Saving…' : automation.enabled ? 'Pause all recovery' : 'Enable global recovery'}
          </button>
        )}
      </div>
    </div>

    {lines.length > 0 && (
      <div className="mt-4 grid grid-cols-1 gap-2.5 border-t border-slate-100 pt-3.5 md:grid-cols-2 xl:grid-cols-3">
        {lines.map(line => {
          const effectiveOn = automation.enabled && line.autoRepairEnabled
          const isLineBusy = busyLineId === line.lineId
          const statusTone = line.status === 'Running'
            ? 'bg-emerald-50 text-emerald-700'
            : line.status === 'Warning'
              ? 'bg-amber-50 text-amber-700'
              : 'bg-rose-50 text-rose-700'

          return (
            <div
              key={line.lineId}
              className={`flex items-center justify-between gap-3 rounded-xl border px-3.5 py-2.5 transition-colors ${
                effectiveOn ? 'border-emerald-100 bg-emerald-50/30' : 'border-slate-200 bg-slate-50/70'
              }`}
            >
              <div className="min-w-0">
                <div className="flex items-center gap-2">
                  <span className="truncate text-xs font-bold text-slate-800">{line.name}</span>
                  <span className={`shrink-0 rounded-md px-1.5 py-0.5 text-[10px] font-semibold ${statusTone}`}>
                    {line.status}
                  </span>
                </div>
                <div className="mt-1 flex flex-wrap items-center gap-2 text-[10px] text-slate-500">
                  <span>
                    {!automation.enabled
                      ? 'Paused globally'
                      : line.autoRepairEnabled
                        ? 'Auto-repair enabled'
                        : 'Manual repair only'}
                  </span>
                  {line.faultedMachines > 0 && (
                    <span className="inline-flex items-center gap-1 font-semibold text-rose-600">
                      <Wrench className="h-2.5 w-2.5" />
                      {line.faultedMachines} faulted
                    </span>
                  )}
                  {effectiveOn && line.pendingRepairs > 0 && (
                    <span className="font-semibold text-blue-600">
                      {line.pendingRepairs} queued
                    </span>
                  )}
                </div>
              </div>

              {canManageLines ? (
                <button
                  type="button"
                  role="switch"
                  aria-checked={line.autoRepairEnabled}
                  aria-label={`Toggle automatic repair for ${line.name}`}
                  disabled={isLineBusy || busy}
                  onClick={() => void toggleLine(line)}
                  className={`relative inline-flex h-6 w-11 shrink-0 items-center rounded-full transition-colors cursor-pointer disabled:opacity-50 ${
                    line.autoRepairEnabled
                      ? automation.enabled
                        ? 'bg-emerald-500'
                        : 'bg-slate-400'
                      : 'bg-slate-300'
                  }`}
                  title={line.autoRepairEnabled ? 'Disable automatic repair for this line' : 'Enable automatic repair for this line'}
                >
                  <span
                    className={`inline-block h-4 w-4 transform rounded-full bg-white shadow-xs transition-transform ${
                      line.autoRepairEnabled ? 'translate-x-6' : 'translate-x-1'
                    }`}
                  />
                </button>
              ) : (
                <span className={`shrink-0 rounded-md px-2 py-0.5 text-[10px] font-bold ${
                  effectiveOn ? 'bg-emerald-100 text-emerald-700' : 'bg-slate-200 text-slate-600'
                }`}>
                  {line.autoRepairEnabled ? 'ON' : 'OFF'}
                </span>
              )}
            </div>
          )
        })}
      </div>
    )}

    {(error || automation.warning) && <p role="alert" className="mt-3 rounded-lg bg-amber-50 p-3 text-xs text-amber-800">{error || automation.warning}</p>}
  </section>
}
