import { useCallback, useContext, useEffect, useRef, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import {
    Activity,
    AlertTriangle,
    ArrowLeft,
    ArrowUpRight,
    Building2,
    Loader2,
    Menu,
    Moon,
    Package,
    Play,
    RefreshCw,
    Square,
    Sun,
    Tag,
    TriangleAlert,
    Wrench,
} from 'lucide-react'
import { useAuth } from '../../context/AuthContext'
import { NavigationContext } from '../../context/NavigationContext'
import { useProductionLineActions } from '../../hooks/useProductionLines'
import { fetchProductionLineDetails } from '../../services/productionLinesService'
import { simulationError } from '../../services/simulationService'
import type {
    ProductionLineDetails,
    ProductionLineDetailsRange,
} from '../../types/production'
import {
    formatDurationSince,
    shortHallName,
} from '../live_dashboard/operations/operationsHelpers'
import '../live_dashboard/operations/operations-dashboard.css'

const THEME_STORAGE_KEY = 'sf-operations-theme'

function formatEnergy(kwh: number): string {
    if (kwh >= 1_000) return `${(kwh / 1_000).toFixed(2)} MWh`
    return `${kwh.toFixed(1)} kWh`
}

function formatCompact(n: number): string {
    if (n >= 1_000_000) return `${(n / 1_000_000).toFixed(2)}M`
    if (n >= 1_000) return `${(n / 1_000).toFixed(1)}K`
    return n.toLocaleString('en-GB')
}

function statusColors(status: string): { fg: string; bg: string } {
    const s = status.toLowerCase()
    if (s === 'running') return { fg: 'var(--sf-running)', bg: 'var(--sf-running-bg)' }
    if (s === 'warning') return { fg: 'var(--sf-warning)', bg: 'var(--sf-warning-bg)' }
    if (s === 'error' || s === 'halted') return { fg: 'var(--sf-error)', bg: 'var(--sf-error-bg)' }
    if (s === 'maintenance') return { fg: 'var(--sf-maint)', bg: 'var(--sf-maint-bg)' }
    return { fg: 'var(--sf-muted)', bg: 'var(--sf-surface-2)' }
}

function oeeColor(oee: number | null): string {
    if (oee === null) return 'var(--sf-muted)'
    if (oee >= 85) return 'var(--sf-running)'
    if (oee >= 72) return 'var(--sf-warning)'
    return 'var(--sf-error)'
}

function LineOeeDial({ oee, range }: { oee: number | null; range: ProductionLineDetailsRange }) {
    const r = 32
    const c = 2 * Math.PI * r
    const clamped = oee === null ? 0 : Math.max(0, Math.min(100, oee))
    const dash = oee === null ? 0 : (clamped / 100) * c
    const fg = oeeColor(oee)
    return (
        <div className="flex flex-col items-center gap-1.5 shrink-0" title={`Line OEE (${range})`}>
            <div className="relative w-[78px] h-[78px] flex items-center justify-center">
                <svg viewBox="0 0 76 76" className="w-full h-full -rotate-90">
                    <circle
                        cx="38"
                        cy="38"
                        r={r}
                        fill="none"
                        stroke="var(--sf-border)"
                        strokeWidth="6.5"
                        strokeDasharray={oee === null ? '4 4' : undefined}
                    />
                    {oee !== null && (
                        <circle
                            cx="38"
                            cy="38"
                            r={r}
                            fill="none"
                            stroke={fg}
                            strokeWidth="6.5"
                            strokeLinecap="round"
                            strokeDasharray={`${dash} ${c}`}
                            className="transition-all duration-500"
                        />
                    )}
                </svg>
                <span
                    className="absolute inset-0 flex items-center justify-center sf-ops-num text-sm font-black"
                    style={{ color: fg }}
                >
                    {oee !== null ? (clamped >= 99.5 ? '100%' : `${clamped.toFixed(1)}%`) : '—'}
                </span>
            </div>
            <span
                className="text-[10px] font-extrabold uppercase tracking-widest leading-none"
                style={{ color: 'var(--sf-muted)' }}
            >
                OEE ({range})
            </span>
        </div>
    )
}

export default function ProductionLineDetailsPage() {
    const { id } = useParams<{ id: string }>()
    const navigate = useNavigate()
    const { user } = useAuth()
    const navigation = useContext(NavigationContext)
    const canManage = user?.role === 'SuperAdmin' || user?.role === 'HallAdmin'
    const { haltLine, startLine, isActionLoading, actionError, clearStatus } = useProductionLineActions()

    const [theme, setTheme] = useState<'light' | 'dark'>(() => {
        const stored = localStorage.getItem(THEME_STORAGE_KEY)
        return stored === 'dark' ? 'dark' : 'light'
    })

    const [range, setRange] = useState<ProductionLineDetailsRange>('7d')
    const [data, setData] = useState<ProductionLineDetails | null>(null)
    const [loading, setLoading] = useState(true)
    const [refreshing, setRefreshing] = useState(false)
    const [rangeRefreshing, setRangeRefreshing] = useState(false)
    const [error, setError] = useState<string | null>(null)
    const [now, setNow] = useState(() => Date.now())
    const [toast, setToast] = useState<string | null>(null)

    const toastTimerRef = useRef<number | null>(null)
    const spinTimerRef = useRef<number | null>(null)
    const rangeChangeRef = useRef(false)

    const showToast = (msg: string) => {
        setToast(msg)
        if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current)
        toastTimerRef.current = window.setTimeout(() => setToast(null), 3500)
    }

    const toggleTheme = () => {
        setTheme(prev => {
            const next = prev === 'light' ? 'dark' : 'light'
            localStorage.setItem(THEME_STORAGE_KEY, next)
            return next
        })
    }

    useEffect(() => {
        const t = window.setInterval(() => setNow(Date.now()), 5_000)
        return () => {
            window.clearInterval(t)
            if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current)
            if (spinTimerRef.current) window.clearTimeout(spinTimerRef.current)
        }
    }, [])

    const handleRangeChange = (next: ProductionLineDetailsRange) => {
        if (next === range) return
        rangeChangeRef.current = true
        setRangeRefreshing(true)
        if (spinTimerRef.current) window.clearTimeout(spinTimerRef.current)
        setRange(next)
    }

    const loadDetails = useCallback(
        async (signal?: AbortSignal, silent = false) => {
            if (!id) return
            const startedAt = Date.now()
            if (silent) setRefreshing(true)
            else setLoading(prev => prev || !data)

            try {
                const res = await fetchProductionLineDetails(id, range, signal)
                if (signal?.aborted) return
                setData(res)
                setError(null)
            } catch (err) {
                if (signal?.aborted) return
                setError(simulationError(err))
            } finally {
                if (!signal?.aborted) {
                    setLoading(false)
                    setRefreshing(false)
                    if (rangeChangeRef.current) {
                        rangeChangeRef.current = false
                        const remaining = Math.max(0, 280 - (Date.now() - startedAt))
                        if (spinTimerRef.current) window.clearTimeout(spinTimerRef.current)
                        spinTimerRef.current = window.setTimeout(() => setRangeRefreshing(false), remaining)
                    }
                }
            }
        },
        [id, range],
    )

    useEffect(() => {
        const controller = new AbortController()
        void loadDetails(controller.signal, Boolean(data))
        return () => controller.abort()
    }, [loadDetails])

    const handleToggleLine = async () => {
        if (!data) return
        const isHalted = data.status.toLowerCase() === 'halted'
        const ok = isHalted ? await startLine(data.id) : await haltLine(data.id)
        if (ok) {
            showToast(isHalted ? `${data.name} started` : `${data.name} halted`)
            await loadDetails(undefined, true)
        }
    }

    const stations = data?.stations ?? []
    const runningStations = stations.filter(s => s.status === 'Running').length
    const bottleneckStation = stations.find(s => s.isBottleneck) ?? null
    const maxCycle = Math.max(1, ...stations.map(s => s.cycleTimeSeconds))

    const lineTone = statusColors(data?.status ?? 'Offline')
    const isHalted = (data?.status ?? '').toLowerCase() === 'halted'

    const lineQuery = data
        ? `?lineId=${encodeURIComponent(data.id)}&hallId=${encodeURIComponent(data.factoryHallId)}`
        : ''

    return (
        <div
            className="sf-ops-root flex flex-col min-h-full relative"
            data-theme={theme}
            style={{ background: 'var(--sf-surface)' }}
        >
            {/* Header */}
            <header
                className="sticky top-0 z-30 min-h-16 sm:h-16 border-b px-4 md:px-7 py-2 sm:py-0 flex flex-wrap items-center justify-between gap-3 backdrop-blur-md shrink-0"
                style={{
                    background: 'color-mix(in srgb, var(--sf-surface) 92%, transparent)',
                    borderColor: 'var(--sf-border)',
                }}
            >
                <div className="flex items-center gap-2.5 min-w-0">
                    {navigation && (
                        <button
                            type="button"
                            onClick={navigation.toggle}
                            className="md:hidden p-1.5 rounded-lg border cursor-pointer"
                            style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}
                            aria-label="Toggle navigation"
                            aria-controls="app-sidebar"
                            aria-expanded={navigation.isOpen}
                        >
                            <Menu className="w-5 h-5" />
                        </button>
                    )}

                    <button
                        type="button"
                        onClick={() => (window.history.length > 1 ? navigate(-1) : navigate('/production'))}
                        className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded-xl border text-xs font-semibold cursor-pointer transition-colors shrink-0"
                        style={{
                            background: 'var(--sf-surface)',
                            borderColor: 'var(--sf-border)',
                            color: 'var(--sf-text-2)',
                        }}
                    >
                        <ArrowLeft className="w-3.5 h-3.5" />
                        <span className="hidden sm:inline">Back</span>
                    </button>

                    <div className="flex items-center gap-2 min-w-0">
                        <h1 className="text-base sm:text-lg font-extrabold tracking-tight leading-none truncate">
                            {data ? data.name : 'Production Line Details'}
                        </h1>
                        {data && (
                            <span
                                className="inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded-full text-[10.5px] font-bold uppercase tracking-wider shrink-0"
                                style={{ background: lineTone.bg, color: lineTone.fg }}
                            >
                                <span className="w-1.5 h-1.5 rounded-full" style={{ background: lineTone.fg }} />
                                {data.status}
                            </span>
                        )}
                    </div>
                </div>

                <div className="flex items-center flex-wrap gap-2">
                    {/* Period toggle with spinner */}
                    <div className="inline-flex items-center gap-1.5">
                        {rangeRefreshing && (
                            <RefreshCw className="w-3.5 h-3.5 animate-spin shrink-0" style={{ color: 'var(--sf-accent)' }} />
                        )}
                        <div
                            className="inline-flex items-center p-1 rounded-xl border gap-0.5"
                            style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
                            role="group"
                            aria-label="Line metrics period"
                        >
                            {(['7d', '30d'] as const).map(opt => {
                                const active = range === opt
                                return (
                                    <button
                                        key={opt}
                                        type="button"
                                        onClick={() => handleRangeChange(opt)}
                                        className="px-2.5 py-1 rounded-lg text-xs font-bold transition-all cursor-pointer"
                                        style={
                                            active
                                                ? {
                                                      background: 'var(--sf-surface)',
                                                      color: 'var(--sf-accent)',
                                                      boxShadow: '0 1px 2px rgba(15,23,42,0.08)',
                                                  }
                                                : { color: 'var(--sf-muted)' }
                                        }
                                    >
                                        {opt}
                                    </button>
                                )
                            })}
                        </div>
                    </div>

                    {/* Start / Halt Line action for Admins */}
                    {canManage && data && (
                        <button
                            type="button"
                            disabled={isActionLoading}
                            onClick={() => void handleToggleLine()}
                            className={`inline-flex items-center gap-1.5 px-3 py-1.5 rounded-xl text-xs font-bold shadow-xs cursor-pointer transition-colors disabled:opacity-50 ${
                                isHalted
                                    ? 'bg-emerald-600 hover:bg-emerald-700 text-white'
                                    : 'bg-red-600 hover:bg-red-700 text-white'
                            }`}
                        >
                            {isActionLoading ? (
                                <Loader2 className="w-3.5 h-3.5 animate-spin" />
                            ) : isHalted ? (
                                <Play className="w-3.5 h-3.5 fill-current" />
                            ) : (
                                <Square className="w-3.5 h-3.5 fill-current" />
                            )}
                            <span>{isHalted ? 'Start Line' : 'Halt Line'}</span>
                        </button>
                    )}

                    <button
                        type="button"
                        disabled={refreshing}
                        onClick={() => void loadDetails(undefined, true)}
                        className="inline-flex items-center justify-center p-2 rounded-xl border cursor-pointer transition-all disabled:opacity-50"
                        style={{
                            background: 'var(--sf-surface)',
                            borderColor: 'var(--sf-border)',
                            color: 'var(--sf-text-2)',
                        }}
                        aria-label="Refresh line details"
                        title="Refresh"
                    >
                        <RefreshCw className={`w-4 h-4 ${refreshing ? 'animate-spin' : ''}`} />
                    </button>

                    <button
                        type="button"
                        onClick={toggleTheme}
                        className="inline-flex items-center justify-center p-2 rounded-xl border cursor-pointer transition-all"
                        style={{
                            background: theme === 'dark' ? 'var(--sf-accent-soft)' : 'var(--sf-surface)',
                            borderColor: theme === 'dark' ? 'var(--sf-accent)' : 'var(--sf-border)',
                            color: theme === 'dark' ? 'var(--sf-accent)' : 'var(--sf-text-2)',
                        }}
                        aria-label={theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme'}
                    >
                        {theme === 'light' ? <Moon className="w-4 h-4" /> : <Sun className="w-4 h-4" />}
                    </button>
                </div>
            </header>

            {/* Full-Bleed Architectural Line Dossier (no dashboard card grid) */}
            <div className={`w-full flex-1 flex flex-col transition-opacity duration-150 ${rangeRefreshing ? 'opacity-65' : 'opacity-100'}`}>
                {(error || actionError) && (
                    <div
                        role="alert"
                        className="border-b px-5 md:px-9 py-3 flex items-center gap-2.5 text-xs"
                        style={{
                            background: 'var(--sf-warning-bg)',
                            borderColor: 'color-mix(in srgb, var(--sf-warning) 45%, var(--sf-border))',
                            color: 'var(--sf-text)',
                        }}
                    >
                        <TriangleAlert className="w-4 h-4 shrink-0" style={{ color: 'var(--sf-warning)' }} />
                        <span className="flex-1">{actionError ?? error}</span>
                        {actionError ? (
                            <button type="button" onClick={clearStatus} className="font-bold underline cursor-pointer">
                                Dismiss
                            </button>
                        ) : (
                            <button type="button" onClick={() => void loadDetails(undefined, true)} className="font-bold underline cursor-pointer">
                                Retry
                            </button>
                        )}
                    </div>
                )}

                {!data && loading ? (
                    <div className="flex-1 py-20 flex items-center justify-center gap-2.5 text-sm" style={{ color: 'var(--sf-muted)' }}>
                        <Activity className="w-5 h-5 animate-pulse" style={{ color: 'var(--sf-accent)' }} />
                        <span>Loading production line specification…</span>
                    </div>
                ) : data ? (
                    <>
                        {/* 1. Full-Bleed Product & Line Identity Banner */}
                        <section
                            className="px-5 md:px-9 py-6 md:py-7 border-b"
                            style={{
                                borderColor: 'var(--sf-border)',
                                backgroundImage: isHalted
                                    ? 'linear-gradient(135deg, rgba(239, 68, 68, 0.08) 0%, transparent 65%)'
                                    : 'linear-gradient(135deg, rgba(59, 130, 246, 0.07) 0%, transparent 65%)',
                            }}
                        >
                            <div className="flex flex-wrap items-center justify-between gap-6">
                                <div className="space-y-3 min-w-0 flex-1">
                                    <div className="flex items-center flex-wrap gap-2 text-[11px]">
                                        <span
                                            className="inline-flex items-center gap-1.5 text-[10.5px] font-extrabold uppercase tracking-widest"
                                            style={{ color: 'var(--sf-muted)' }}
                                        >
                                            <Package className="w-3.5 h-3.5" style={{ color: 'var(--sf-accent)' }} />
                                            <span>Manufactured Product</span>
                                        </span>
                                        <span
                                            className="inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded-md border sf-ops-num font-bold"
                                            style={{
                                                background: 'var(--sf-surface)',
                                                borderColor: 'var(--sf-border)',
                                                color: 'var(--sf-text-2)',
                                            }}
                                        >
                                            <Tag className="w-3 h-3 text-indigo-500" />
                                            {data.productSku ?? 'No SKU'}
                                        </span>
                                        <span
                                            className="inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded-md border font-semibold"
                                            style={{
                                                background: 'var(--sf-surface)',
                                                borderColor: 'var(--sf-border)',
                                                color: 'var(--sf-text-2)',
                                            }}
                                            title={data.factoryHallName}
                                        >
                                            <Building2 className="w-3 h-3 text-blue-500" />
                                            {shortHallName(data.factoryHallName)}
                                        </span>
                                    </div>

                                    <h2 className="text-2xl sm:text-3xl font-black tracking-tight leading-tight">
                                        {data.productName ?? 'No Dedicated Product'}
                                    </h2>

                                    {data.productDescription && (
                                        <p className="text-xs max-w-2xl leading-relaxed" style={{ color: 'var(--sf-text-2)' }}>
                                            {data.productDescription}
                                        </p>
                                    )}

                                    {/* Direct filtered links replacing Recent Incidents & Open Work Orders cards */}
                                    <div className="flex items-center flex-wrap gap-2.5 pt-1">
                                        <Link
                                            to={`/incidents${lineQuery}`}
                                            className="inline-flex items-center gap-2 px-3.5 py-2 rounded-xl border text-xs font-bold transition-all hover:border-amber-500/70"
                                            style={{
                                                background: 'var(--sf-surface)',
                                                borderColor: 'var(--sf-border)',
                                                color: 'var(--sf-text)',
                                            }}
                                        >
                                            <AlertTriangle className="w-3.5 h-3.5 text-amber-500" />
                                            <span>Incident History</span>
                                            <ArrowUpRight className="w-3.5 h-3.5 opacity-60" />
                                        </Link>

                                        <Link
                                            to={`/maintenance${lineQuery}`}
                                            className="inline-flex items-center gap-2 px-3.5 py-2 rounded-xl border text-xs font-bold transition-all hover:border-blue-500/70"
                                            style={{
                                                background: 'var(--sf-surface)',
                                                borderColor: 'var(--sf-border)',
                                                color: 'var(--sf-text)',
                                            }}
                                        >
                                            <Wrench className="w-3.5 h-3.5 text-blue-500" />
                                            <span>Maintenance Work Orders</span>
                                            {data.openWorkOrdersCount > 0 && (
                                                <span
                                                    className="sf-ops-num text-[10.5px] font-extrabold px-1.5 py-0.2 rounded-md"
                                                    style={{
                                                        background: 'var(--sf-accent-soft)',
                                                        color: 'var(--sf-accent)',
                                                    }}
                                                >
                                                    {data.openWorkOrdersCount}
                                                </span>
                                            )}
                                            <ArrowUpRight className="w-3.5 h-3.5 opacity-60" />
                                        </Link>
                                    </div>
                                </div>

                                <LineOeeDial oee={data.windowOeePercent} range={range} />
                            </div>
                        </section>

                        {/* 2. Flush Hairline Engineering Specification Ledger (edge-to-edge, zero floating boxes) */}
                        <section
                            className="border-b grid grid-cols-2 sm:grid-cols-3 lg:grid-cols-6"
                            style={{ borderColor: 'var(--sf-border)', background: 'var(--sf-surface-2)' }}
                        >
                            {[
                                {
                                    key: 'output',
                                    label: 'Finished Output',
                                    node: (
                                        <span className="sf-ops-num text-base font-black">
                                            {data.finishedUnitsAllTime.toLocaleString('en-GB')}{' '}
                                            <span className="text-xs font-semibold" style={{ color: 'var(--sf-muted)' }}>
                                                units
                                            </span>
                                        </span>
                                    ),
                                },
                                {
                                    key: 'throughput',
                                    label: 'Max Throughput',
                                    node: (
                                        <span className="sf-ops-num text-base font-black">
                                            {isHalted ? '0' : data.theoreticalUnitsPerHour}{' '}
                                            <span className="text-xs font-semibold" style={{ color: 'var(--sf-muted)' }}>
                                                units/h
                                            </span>
                                        </span>
                                    ),
                                },
                                {
                                    key: 'energy',
                                    label: `Energy (${range})`,
                                    node: (
                                        <span className="sf-ops-num text-base font-black" style={{ color: 'var(--sf-accent)' }}>
                                            {data.estimatedEnergyKwh > 0 ? formatEnergy(data.estimatedEnergyKwh) : '—'}
                                        </span>
                                    ),
                                },
                                {
                                    key: 'stations',
                                    label: 'Active Stations',
                                    node: (
                                        <span className="sf-ops-num text-base font-black">
                                            <span style={{ color: runningStations === stations.length && stations.length > 0 ? 'var(--sf-running)' : 'var(--sf-text)' }}>
                                                {runningStations}
                                            </span>
                                            <span className="text-xs font-semibold ml-1" style={{ color: 'var(--sf-muted)' }}>
                                                / {stations.length}
                                            </span>
                                        </span>
                                    ),
                                },
                                {
                                    key: 'uptime',
                                    label: isHalted ? 'Halted For' : 'Line Uptime',
                                    node: (
                                        <span className="sf-ops-num text-base font-black">
                                            {data.lastStatusChangedAtUtc
                                                ? formatDurationSince(data.lastStatusChangedAtUtc, now)
                                                : '—'}
                                        </span>
                                    ),
                                },
                                {
                                    key: 'bottleneck',
                                    label: 'Bottleneck',
                                    node: bottleneckStation ? (
                                        <Link
                                            to={`/machines/${bottleneckStation.id}`}
                                            className="inline-flex items-center gap-1 text-sm font-extrabold hover:underline truncate max-w-full"
                                            style={{ color: 'var(--sf-warning)' }}
                                            title={`${data.bottleneckMachineName} (${data.bottleneckCycleSeconds.toFixed(1)}s)`}
                                        >
                                            <span className="truncate">{data.bottleneckMachineName}</span>
                                            <ArrowUpRight className="w-3.5 h-3.5 shrink-0" />
                                        </Link>
                                    ) : (
                                        <span className="text-sm font-bold" style={{ color: 'var(--sf-muted)' }}>
                                            —
                                        </span>
                                    ),
                                },
                            ].map((spec, idx) => (
                                <div
                                    key={spec.key}
                                    className={`px-5 py-3.5 flex flex-col justify-between gap-1 min-w-0 ${idx > 0 ? 'border-t sm:border-t-0 lg:border-l' : ''}`}
                                    style={{ borderColor: 'var(--sf-border)' }}
                                >
                                    <span
                                        className="text-[10px] font-extrabold uppercase tracking-widest truncate"
                                        style={{ color: 'var(--sf-muted)' }}
                                    >
                                        {spec.label}
                                    </span>
                                    <div className="min-w-0">{spec.node}</div>
                                </div>
                            ))}
                        </section>

                        {/* 3. Connected Process Line Schematic & Inline Cycle Time Balance */}
                        <section className="px-5 md:px-9 py-7 flex-1 space-y-5">
                            <div className="flex flex-wrap items-center justify-between gap-3">
                                <h2
                                    className="text-[11px] font-extrabold uppercase tracking-widest"
                                    style={{ color: 'var(--sf-muted)' }}
                                >
                                    Process Line Sequence & Cycle Balance
                                </h2>
                                {data.bottleneckCycleSeconds > 0 && (
                                    <span
                                        className="sf-ops-num text-[11px] font-extrabold px-2.5 py-1 rounded-lg border"
                                        style={{
                                            background: 'var(--sf-warning-bg)',
                                            borderColor: 'color-mix(in srgb, var(--sf-warning) 40%, var(--sf-border))',
                                            color: 'var(--sf-warning)',
                                        }}
                                    >
                                        Line Takt Limit: {data.bottleneckCycleSeconds.toFixed(1)}s / unit
                                    </span>
                                )}
                            </div>

                            {stations.length === 0 ? (
                                <div
                                    className="py-12 text-center text-xs rounded-xl border border-dashed"
                                    style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}
                                >
                                    No active machines assigned to this production line.
                                </div>
                            ) : (
                                <div className="relative">
                                    {/* Continuous vertical process rail connecting Station #1 → #N */}
                                    {stations.length > 1 && (
                                        <span
                                            aria-hidden="true"
                                            className="pointer-events-none absolute left-[27px] sm:left-[31px] top-9 bottom-9 w-[2px]"
                                            style={{ background: 'var(--sf-border)' }}
                                        />
                                    )}

                                    <div className="space-y-1">
                                        {stations.map((st, idx) => {
                                            const tone = statusColors(st.status)
                                            const cyclePct = Math.max(8, Math.round((st.cycleTimeSeconds / maxCycle) * 100))
                                            return (
                                                <Link
                                                    key={st.id}
                                                    to={`/machines/${st.id}`}
                                                    className={`group grid grid-cols-1 md:grid-cols-[minmax(0,1.2fr)_minmax(0,1.1fr)_auto] items-center gap-4 py-4 px-2 sm:px-3 rounded-xl transition-colors hover:bg-slate-500/[0.04] ${idx > 0 ? 'border-t' : ''}`}
                                                    style={{ borderColor: 'color-mix(in srgb, var(--sf-border) 70%, transparent)' }}
                                                >
                                                    {/* Column 1: Numbered station node on rail + machine identity */}
                                                    <div className="flex items-center gap-4 min-w-0">
                                                        <div
                                                            className="relative z-10 w-10 h-10 rounded-full border-2 flex items-center justify-center sf-ops-num text-xs font-black shrink-0 transition-transform group-hover:scale-105"
                                                            style={{
                                                                background: 'var(--sf-surface)',
                                                                borderColor: st.isBottleneck ? 'var(--sf-warning)' : tone.fg,
                                                                color: st.isBottleneck ? 'var(--sf-warning)' : tone.fg,
                                                            }}
                                                        >
                                                            {String(st.orderInLine).padStart(2, '0')}
                                                        </div>

                                                        <div className="min-w-0 flex-1">
                                                            <div className="flex items-center gap-2 flex-wrap">
                                                                <span className="text-sm font-extrabold truncate group-hover:text-blue-500 transition-colors">
                                                                    {st.name}
                                                                </span>
                                                                <span
                                                                    className="text-[10px] font-bold px-2 py-0.5 rounded-full shrink-0"
                                                                    style={{ background: tone.bg, color: tone.fg }}
                                                                >
                                                                    {st.status}
                                                                </span>
                                                                {st.isBottleneck && (
                                                                    <span
                                                                        className="text-[10px] font-extrabold uppercase tracking-wider px-2 py-0.5 rounded-full shrink-0"
                                                                        style={{ background: 'var(--sf-warning-bg)', color: 'var(--sf-warning)' }}
                                                                    >
                                                                        Bottleneck
                                                                    </span>
                                                                )}
                                                                {st.activeIncidentsCount > 0 && (
                                                                    <span
                                                                        className="sf-ops-num text-[10px] font-extrabold px-2 py-0.5 rounded-full shrink-0"
                                                                        style={{ background: 'var(--sf-error-bg)', color: 'var(--sf-error)' }}
                                                                    >
                                                                        {st.activeIncidentsCount} active {st.activeIncidentsCount === 1 ? 'alert' : 'alerts'}
                                                                    </span>
                                                                )}
                                                            </div>
                                                            <div className="text-xs mt-0.5 truncate" style={{ color: 'var(--sf-muted)' }}>
                                                                {st.category}
                                                                {st.serialNumber ? ` · ${st.serialNumber}` : ''}
                                                            </div>
                                                        </div>
                                                    </div>

                                                    {/* Column 2: Inline Cycle Time Balance Bar */}
                                                    <div className="flex items-center gap-3 pl-14 md:pl-0">
                                                        <div className="flex-1 space-y-1">
                                                            <div className="flex items-center justify-between text-[10.5px]">
                                                                <span className="uppercase font-bold tracking-wider" style={{ color: 'var(--sf-muted)' }}>
                                                                    Cycle Time
                                                                </span>
                                                                <span
                                                                    className="sf-ops-num font-extrabold"
                                                                    style={{ color: st.isBottleneck ? 'var(--sf-warning)' : 'var(--sf-text)' }}
                                                                >
                                                                    {st.cycleTimeSeconds.toFixed(1)}s
                                                                </span>
                                                            </div>
                                                            <div
                                                                className="h-2 w-full rounded-full overflow-hidden"
                                                                style={{ background: 'var(--sf-surface-2)' }}
                                                            >
                                                                <div
                                                                    className="h-full rounded-full transition-all duration-500"
                                                                    style={{
                                                                        width: `${cyclePct}%`,
                                                                        background: st.isBottleneck ? 'var(--sf-warning)' : tone.fg,
                                                                        opacity: st.isBottleneck ? 0.95 : 0.75,
                                                                    }}
                                                                />
                                                            </div>
                                                        </div>
                                                    </div>

                                                    {/* Column 3: Station Produced & Energy + Drill-down arrow */}
                                                    <div className="flex items-center justify-between md:justify-end gap-6 pl-14 md:pl-0 sf-ops-num shrink-0">
                                                        <div className="text-left md:text-right">
                                                            <div className="text-[10px] font-bold uppercase tracking-wider" style={{ color: 'var(--sf-muted)' }}>
                                                                Produced
                                                            </div>
                                                            <div className="text-xs font-extrabold">
                                                                {formatCompact(st.totalProduced)} units
                                                            </div>
                                                        </div>
                                                        <div className="text-left md:text-right">
                                                            <div className="text-[10px] font-bold uppercase tracking-wider" style={{ color: 'var(--sf-muted)' }}>
                                                                Energy ({range})
                                                            </div>
                                                            <div className="text-xs font-extrabold">
                                                                {formatEnergy(st.estimatedEnergyKwh)}
                                                            </div>
                                                        </div>
                                                        <ArrowUpRight className="w-4 h-4 opacity-35 group-hover:opacity-100 group-hover:text-blue-500 transition-all shrink-0" />
                                                    </div>
                                                </Link>
                                            )
                                        })}
                                    </div>
                                </div>
                            )}
                        </section>
                    </>
                ) : null}
            </div>

            {toast && (
                <div
                    role="status"
                    aria-live="polite"
                    className="sf-ops-toast fixed bottom-6 left-6 md:left-[280px] z-50 px-4 py-2.5 rounded-xl border text-xs font-semibold shadow-xl flex items-center gap-2 max-w-md"
                    style={{
                        background: 'var(--sf-surface)',
                        borderColor: 'var(--sf-accent)',
                        color: 'var(--sf-text)',
                    }}
                >
                    <span className="w-2 h-2 rounded-full shrink-0" style={{ background: 'var(--sf-accent)' }} />
                    <span>{toast}</span>
                </div>
            )}
        </div>
    )
}
