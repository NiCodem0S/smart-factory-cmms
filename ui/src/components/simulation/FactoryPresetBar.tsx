import { useMemo, useState } from 'react'
import { Building2, Check, Flame, Gauge, Globe, Loader2, ShieldCheck, Sparkles } from 'lucide-react'
import { useAuth } from '../../context/AuthContext'
import { simulationError, simulationService } from '../../services/simulationService'
import type { FactorySimulationPreset, SimulationLineAutomation, SimulationMachine } from '../../types/simulation'

interface PresetCardConfig {
  id: FactorySimulationPreset
  label: string
  badge: string
  description: string
  icon: typeof Sparkles
  idleTone: string
  activeTone: string
  iconTone: string
}

const FACTORY_PRESETS: PresetCardConfig[] = [
  {
    id: 'DemoDefault',
    label: 'Demo Showcase',
    badge: 'Curated mix',
    description: 'MC-12 Chaos, HP-14 Wear & Tear, rest Stable · L2 auto-repair OFF.',
    icon: Sparkles,
    idleTone: 'border-violet-200/80 bg-violet-50/40 hover:border-violet-300 hover:bg-violet-50/80',
    activeTone: 'border-violet-400 bg-violet-50 ring-1 ring-violet-400/50',
    iconTone: 'bg-violet-100 text-violet-700',
  },
  {
    id: 'AllStable',
    label: 'All Stable',
    badge: 'Green plant',
    description: 'Smooth nominal operation on every machine · auto-repair ON for all lines.',
    icon: ShieldCheck,
    idleTone: 'border-emerald-200/80 bg-emerald-50/40 hover:border-emerald-300 hover:bg-emerald-50/80',
    activeTone: 'border-emerald-400 bg-emerald-50 ring-1 ring-emerald-400/50',
    iconTone: 'bg-emerald-100 text-emerald-700',
  },
  {
    id: 'AgingFleet',
    label: 'Aging Fleet',
    badge: 'Wear & Tear',
    description: 'Elevated thermal drift, bearing vibration & wear across the whole scope.',
    icon: Gauge,
    idleTone: 'border-amber-200/80 bg-amber-50/40 hover:border-amber-300 hover:bg-amber-50/80',
    activeTone: 'border-amber-400 bg-amber-50 ring-1 ring-amber-400/50',
    iconTone: 'bg-amber-100 text-amber-700',
  },
  {
    id: 'PlantChaos',
    label: 'Plant Chaos',
    badge: 'Stress test',
    description: 'Immediate overheating & vibration fault storm across all running lines.',
    icon: Flame,
    idleTone: 'border-rose-200/80 bg-rose-50/40 hover:border-rose-300 hover:bg-rose-50/80',
    activeTone: 'border-rose-400 bg-rose-50 ring-1 ring-rose-400/50',
    iconTone: 'bg-rose-100 text-rose-700',
  },
]

function detectActiveFactoryPreset(
  machines: SimulationMachine[],
  lines: SimulationLineAutomation[],
): FactorySimulationPreset | null {
  const profiled = machines.filter(m => m.profile)
  if (profiled.length === 0) return null

  if (profiled.every(m => m.profile!.preset === 'Stable') && lines.every(l => l.autoRepairEnabled)) {
    return 'AllStable'
  }
  if (profiled.every(m => m.profile!.preset === 'WearAndTear')) {
    return 'AgingFleet'
  }
  if (profiled.every(m => m.profile!.preset === 'Chaos')) {
    return 'PlantChaos'
  }

  const matchesDemoMix = profiled.every(m => {
    if (m.name.includes('MC-12')) return m.profile!.preset === 'Chaos'
    if (m.name.includes('HP-14')) return m.profile!.preset === 'WearAndTear'
    return m.profile!.preset === 'Stable'
  })
  const l2 = lines.find(l => l.name === 'Engine Block CNC Machining')
  if (matchesDemoMix && (!l2 || !l2.autoRepairEnabled)) {
    return 'DemoDefault'
  }

  return null
}

export default function FactoryPresetBar({
  machines,
  lines,
  selectedHallId,
  scopeLabel,
  onChange,
}: {
  machines: SimulationMachine[]
  lines: SimulationLineAutomation[]
  selectedHallId: string | null
  scopeLabel: string
  onChange: () => void
}) {
  const { user } = useAuth()
  const [busyPreset, setBusyPreset] = useState<FactorySimulationPreset | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const canManage = user?.role === 'SuperAdmin' || user?.role === 'HallAdmin'
  const activePreset = useMemo(() => detectActiveFactoryPreset(machines, lines), [machines, lines])

  if (!canManage || machines.length === 0) return null

  async function apply(preset: PresetCardConfig) {
    setBusyPreset(preset.id)
    setError(null)
    setNotice(null)
    try {
      const effectiveHallId = user?.role === 'SuperAdmin' ? selectedHallId : user?.factoryHallId ?? null
      const res = await simulationService.factoryPreset(preset.id, effectiveHallId)
      const lineSuffix = res.updatedLines > 0 ? ` · ${res.updatedLines} line auto-repair updated` : ''
      setNotice(`Applied "${preset.label}" to ${res.updatedMachines} simulated machines${lineSuffix}.`)
      onChange()
    } catch (e) {
      setError(simulationError(e))
    } finally {
      setBusyPreset(null)
    }
  }

  return (
    <section className="rounded-2xl border border-slate-200 bg-white p-4 shadow-sm">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 className="text-sm font-bold text-slate-800">Factory simulation presets</h2>
          <p className="mt-0.5 text-xs text-slate-500">
            Apply a coordinated scenario across every simulated machine in the current view in one click.
          </p>
        </div>
        <span className="inline-flex items-center gap-1.5 rounded-lg border border-slate-200 bg-slate-50 px-2.5 py-1 text-[11px] font-semibold text-slate-600">
          {selectedHallId ? <Building2 className="h-3.5 w-3.5 text-slate-400" /> : <Globe className="h-3.5 w-3.5 text-violet-500" />}
          Scope: {scopeLabel} ({machines.length})
        </span>
      </div>

      <div className="mt-3.5 grid grid-cols-1 gap-2.5 sm:grid-cols-2 xl:grid-cols-4">
        {FACTORY_PRESETS.map(preset => {
          const Icon = preset.icon
          const isCurrent = activePreset === preset.id
          const isBusy = busyPreset === preset.id
          return (
            <button
              key={preset.id}
              type="button"
              disabled={busyPreset !== null}
              aria-pressed={isCurrent}
              onClick={() => void apply(preset)}
              className={`group flex flex-col justify-between rounded-xl border p-3.5 text-left transition cursor-pointer disabled:cursor-not-allowed disabled:opacity-60 ${
                isCurrent ? preset.activeTone : preset.idleTone
              }`}
            >
              <div>
                <div className="flex items-center justify-between gap-2">
                  <span className={`inline-flex rounded-lg p-1.5 ${preset.iconTone}`}>
                    {isBusy ? <Loader2 className="h-4 w-4 animate-spin" /> : <Icon className="h-4 w-4" />}
                  </span>
                  <span className="inline-flex items-center gap-1 rounded-md bg-white/80 px-2 py-0.5 text-[10px] font-bold text-slate-600 shadow-2xs">
                    {isCurrent && <Check className="h-3 w-3 text-emerald-600" />}
                    {isCurrent ? 'Active' : preset.badge}
                  </span>
                </div>
                <div className="mt-2.5 text-xs font-bold text-slate-900">{preset.label}</div>
                <p className="mt-1 text-[11px] leading-relaxed text-slate-600">{preset.description}</p>
              </div>
            </button>
          )
        })}
      </div>

      {notice && (
        <p role="status" className="mt-3 flex items-center gap-1.5 rounded-lg bg-emerald-50 px-3 py-2 text-xs font-medium text-emerald-700">
          <Check className="h-3.5 w-3.5 shrink-0" />
          {notice}
        </p>
      )}
      {error && (
        <p role="alert" className="mt-3 rounded-lg bg-rose-50 px-3 py-2 text-xs font-medium text-rose-700">
          {error}
        </p>
      )}
    </section>
  )
}
