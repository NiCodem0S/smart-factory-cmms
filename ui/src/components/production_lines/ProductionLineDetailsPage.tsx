import { useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import {
    Activity,
    AlertTriangle,
    ArrowLeft,
    ArrowUpRight,
    ChevronRight,
    Factory,
    Gauge,
    Loader2,
    Menu,
    Moon,
    PackageCheck,
    Play,
    Radio,
    RefreshCw,
    Square,
    Sun,
    TriangleAlert,
    Wrench,
    Zap,
} from 'lucide-react'
import { useAuth } from '../../context/AuthContext'
import { NavigationContext } from '../../context/NavigationContext'
import { useProductionLineActions } from '../../hooks/useProductionLines'
import { fetchProductionLineDetails } from '../../services/productionLinesService'
import { simulationError } from '../../services/simulationService'
import type {
    ProductionLineDailyPoint,
    ProductionLineDetails,
    ProductionLineDetailsRange,
} from '../../types/production'
import { telemetryTimestamp } from '../../utils/telemetrySeries'
import {
    formatDurationSince,
    formatRelativeTime,
    shortHallPillName,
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
    const [chartMode, setChartMode] = useState<'energy' | 'output'>('energy')
    const [feedTab, setFeedTab] = useState<'incidents' | 'workorders'>('incidents')
    const [data, setData] = useState<ProductionLineDetails | null>(null)
    const [loading, setLoading] = useState(true)
    const [refreshing, setRefreshing] = useState(false)
    const [rangeRefreshing, setRangeRefreshing] = useState(false)
    const [error, setError] = useState<string | null>(null)
    const [hoveredDay, setHoveredDay] = useState<ProductionLineDailyPoint | null>(null)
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
        const t = window.setInterval(() => setNow(Date.now()), 30_000)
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
    const maxCycle = Math.max(1, ...stations.map(s => s.cycleTimeSeconds))

    const dailyTrend = data?.dailyTrend ?? []
    const activeTrendDays = useMemo(
        () =>
            chartMode === 'energy'
                ? dailyTrend.filter(d => d.estimatedEnergyKwh > 0)
                : dailyTrend.filter(d => d.goodParts > 0 || d.defectiveParts > 0),
        [dailyTrend, chartMode],
    )
    const maxTrendVal = Math.max(
        1,
        ...dailyTrend.map(d => (chartMode === 'energy' ? d.estimatedEnergyKwh : d.goodParts + d.defectiveParts)),
    )

    const lineTone = statusColors(data?.status ?? 'Offline')
    const isHalted = (data?.status ?? '').toLowerCase() === 'halted'

    return (
        <div className="sf-ops-root flex flex-col min-h-full relative" data-theme={theme}>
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

            {/* Main Content */}
            <div className={`p-3 sm:p-4 md:p-5 space-y-4 w-full flex-1 transition-opacity duration-150 ${rangeRefreshing ? 'opacity-65' : 'opacity-100'}`}>
                {(error || actionError) && (
                    <div
                        role="alert"
                        className="rounded-xl border px-4 py-3 flex items-center gap-2.5 text-xs"
                        style={{
                            background: 'var(--sf-warning-bg)',
                            borderColor: 'color-mix(in srgb, var(--sf-warning) 50%, var(--sf-border))',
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
                    <div className="sf-ops-card p-10 flex items-center justify-center gap-2.5 text-sm" style={{ color: 'var(--sf-muted)' }}>
                        <Activity className="w-5 h-5 animate-pulse" style={{ color: 'var(--sf-accent)' }} />
                        <span>Loading production line telemetry…</span>
                    </div>
                ) : data ? (
                    <>
                        {/* Compact 4-Column Line Summary Strip */}
                        <section className="sf-ops-card px-4 py-3 grid grid-cols-1 sm:grid-cols-2 xl:grid-cols-4 gap-3 divide-y sm:divide-y-0 xl:divide-x divide-slate-500/15">
                            <div className="flex flex-col gap-0.5 xl:pr-4">
                                <span className="text-[10.5px] font-bold uppercase tracking-wider flex items-center gap-1.5" style={{ color: 'var(--sf-muted)' }}>
                                    <Factory className="w-3.5 h-3.5 text-blue-500" /> Product & Hall
                                </span>
                                <div className="text-sm font-extrabold truncate leading-snug mt-0.5">
                                    {data.productName ?? 'No active product'}
                                </div>
                                <span className="text-[11px] sf-ops-num truncate" style={{ color: 'var(--sf-muted)' }}>
                                    {[data.productSku, shortHallPillName(data.factoryHallName)].filter(Boolean).join(' · ')}
                                </span>
                            </div>

                            <div className="flex flex-col gap-0.5 pt-2 sm:pt-0 xl:px-4">
                                <span className="text-[10.5px] font-bold uppercase tracking-wider flex items-center gap-1.5" style={{ color: 'var(--sf-muted)' }}>
                                    <Gauge className="w-3.5 h-3.5 text-amber-500" /> Max Throughput
                                </span>
                                <div className="sf-ops-num text-xl font-extrabold leading-tight">
                                    {isHalted ? '0' : data.theoreticalUnitsPerHour}{' '}
                                    <span className="text-xs font-semibold" style={{ color: 'var(--sf-muted)' }}>units/h</span>
                                </div>
                                <span className="text-[11px] sf-ops-num truncate" style={{ color: 'var(--sf-muted)' }}>
                                    {data.bottleneckMachineName
                                        ? `Bottleneck: ${data.bottleneckMachineName} (${data.bottleneckCycleSeconds.toFixed(1)}s)`
                                        : 'No stations assigned'}
                                </span>
                            </div>

                            <div className="flex flex-col gap-0.5 pt-2 sm:pt-0 xl:px-4">
                                <span className="text-[10.5px] font-bold uppercase tracking-wider flex items-center gap-1.5" style={{ color: 'var(--sf-muted)' }}>
                                    <PackageCheck className="w-3.5 h-3.5 text-emerald-500" /> Finished Output
                                </span>
                                <div className="sf-ops-num text-xl font-extrabold leading-tight">
                                    {data.finishedUnitsAllTime.toLocaleString('en-GB')}{' '}
                                    <span className="text-xs font-semibold" style={{ color: 'var(--sf-muted)' }}>units</span>
                                </div>
                                <span className="text-[11px] sf-ops-num" style={{ color: 'var(--sf-muted)' }}>
                                    {data.windowGoodParts > 0
                                        ? `+${formatCompact(data.windowGoodParts)} in ${range}${data.windowOeePercent !== null ? ` · OEE ${data.windowOeePercent.toFixed(1)}%` : ''}`
                                        : `End-of-line counter · ${stations.length} stations`}
                                </span>
                            </div>

                            <div className="flex flex-col gap-0.5 pt-2 sm:pt-0 xl:pl-4">
                                <span className="text-[10.5px] font-bold uppercase tracking-wider flex items-center gap-1.5" style={{ color: 'var(--sf-muted)' }}>
                                    <Zap className="w-3.5 h-3.5 text-blue-500" /> Energy & Health ({range})
                                </span>
                                <div className="sf-ops-num text-xl font-extrabold leading-tight">
                                    {data.estimatedEnergyKwh > 0 ? formatEnergy(data.estimatedEnergyKwh) : '—'}
                                </div>
                                <span className="text-[11px] sf-ops-num" style={{ color: 'var(--sf-muted)' }}>
                                    {runningStations}/{stations.length} running ·{' '}
                                    {data.lastStatusChangedAtUtc
                                        ? `${isHalted ? 'halted' : 'uptime'} ${formatDurationSince(data.lastStatusChangedAtUtc, now)}`
                                        : '—'}
                                </span>
                            </div>
                        </section>

                        {/* SECTION 1: Station Sequence & Cycle Time Balance */}
                        <section className="sf-ops-card p-5 space-y-4">
                            <div className="flex items-start justify-between gap-3 flex-wrap">
                                <div>
                                    <h2 className="text-xs font-bold uppercase tracking-wider">
                                        Station Sequence & Cycle Time Balance
                                    </h2>
                                    <p className="text-xs mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                        Ordered process flow (#1 → #{stations.length}) · click any station to inspect live telemetry & settings
                                    </p>
                                </div>
                                {data.bottleneckCycleSeconds > 0 && (
                                    <span
                                        className="sf-ops-num text-[11px] font-bold px-2.5 py-1 rounded-lg border"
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
                                <div className="py-10 text-center text-xs rounded-xl border border-dashed" style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}>
                                    No active machines assigned to this production line.
                                </div>
                            ) : (
                                <>
                                    {/* Cycle Balance Bar Chart */}
                                    <div
                                        className="rounded-xl border p-4 relative"
                                        style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
                                    >
                                        <div className="flex items-end gap-3 h-[116px] pt-4">
                                            {stations.map(st => {
                                                const heightPct = Math.max(12, Math.round((st.cycleTimeSeconds / maxCycle) * 100))
                                                const tone = statusColors(st.status)
                                                return (
                                                    <Link
                                                        key={st.id}
                                                        to={`/machines/${st.id}`}
                                                        className="flex-1 h-full flex flex-col justify-end items-center gap-1.5 group min-w-[60px]"
                                                        title={`${st.name} · Cycle ${st.cycleTimeSeconds.toFixed(1)}s · ${st.status}`}
                                                    >
                                                        <span
                                                            className="sf-ops-num text-[11px] font-bold"
                                                            style={{ color: st.isBottleneck ? 'var(--sf-warning)' : 'var(--sf-text-2)' }}
                                                        >
                                                            {st.cycleTimeSeconds.toFixed(1)}s
                                                        </span>
                                                        <div className="w-full flex-1 flex items-end justify-center">
                                                            <div
                                                                className="w-full max-w-[54px] rounded-t-lg transition-all duration-300 group-hover:opacity-100"
                                                                style={{
                                                                    height: `${heightPct}%`,
                                                                    background: st.isBottleneck ? 'var(--sf-warning)' : tone.fg,
                                                                    opacity: st.isBottleneck ? 0.92 : 0.72,
                                                                }}
                                                            />
                                                        </div>
                                                        <span className="text-[10.5px] font-semibold truncate max-w-full" style={{ color: 'var(--sf-muted)' }}>
                                                            #{st.orderInLine} {st.serialNumber ?? st.name.split(' ')[0]}
                                                        </span>
                                                    </Link>
                                                )
                                            })}
                                        </div>
                                    </div>

                                    {/* Ordered Station Flow Cards */}
                                    <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-6 gap-2.5">
                                        {stations.map((st, idx) => {
                                            const tone = statusColors(st.status)
                                            return (
                                                <Link
                                                    key={st.id}
                                                    to={`/machines/${st.id}`}
                                                    className="rounded-xl border p-3 flex flex-col justify-between gap-2.5 transition-all hover:border-blue-500/60 hover:-translate-y-[1px] group relative"
                                                    style={{
                                                        background: 'var(--sf-surface)',
                                                        borderColor: st.isBottleneck
                                                            ? 'color-mix(in srgb, var(--sf-warning) 55%, var(--sf-border))'
                                                            : 'var(--sf-border)',
                                                    }}
                                                >
                                                    <div className="flex items-center justify-between gap-1.5">
                                                        <span className="sf-ops-num text-[10.5px] font-bold" style={{ color: 'var(--sf-muted)' }}>
                                                            #{st.orderInLine}
                                                            {st.isBottleneck && (
                                                                <span className="ml-1.5 uppercase text-[9.5px]" style={{ color: 'var(--sf-warning)' }}>
                                                                    Bottleneck
                                                                </span>
                                                            )}
                                                        </span>
                                                        <span
                                                            className="text-[9.5px] font-bold px-1.5 py-0.5 rounded-md"
                                                            style={{ background: tone.bg, color: tone.fg }}
                                                        >
                                                            {st.status}
                                                        </span>
                                                    </div>

                                                    <div className="min-w-0">
                                                        <div className="text-xs font-bold leading-snug line-clamp-2 group-hover:text-blue-500 transition-colors">
                                                            {st.name}
                                                        </div>
                                                        <div className="text-[10.5px] mt-0.5 truncate" style={{ color: 'var(--sf-muted)' }}>
                                                            {st.category}
                                                            {st.serialNumber ? ` · ${st.serialNumber}` : ''}
                                                        </div>
                                                    </div>

                                                    <div className="pt-2 border-t space-y-1 text-[10.5px] sf-ops-num" style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}>
                                                        <div className="flex justify-between">
                                                            <span>Produced</span>
                                                            <strong style={{ color: 'var(--sf-text)' }}>
                                                                {formatCompact(st.totalProduced)} units
                                                            </strong>
                                                        </div>
                                                        <div className="flex justify-between">
                                                            <span>Energy ({range})</span>
                                                            <span>{formatEnergy(st.estimatedEnergyKwh)}</span>
                                                        </div>
                                                        {st.activeIncidentsCount > 0 && (
                                                            <div className="flex justify-between font-bold" style={{ color: 'var(--sf-error)' }}>
                                                                <span>Active alerts</span>
                                                                <span>{st.activeIncidentsCount}</span>
                                                            </div>
                                                        )}
                                                    </div>

                                                    {idx < stations.length - 1 && (
                                                        <ChevronRight
                                                            className="w-3.5 h-3.5 hidden xl:block absolute -right-2.5 top-1/2 -translate-y-1/2 opacity-40 pointer-events-none"
                                                        />
                                                    )}
                                                </Link>
                                            )
                                        })}
                                    </div>
                                </>
                            )}
                        </section>

                        {/* SECTION 2: Line Daily Trend + Line Activity Feed */}
                        <div className="grid grid-cols-1 xl:grid-cols-[minmax(0,1.25fr)_minmax(0,1fr)] gap-4">
                            {/* Left: Line Energy / Output Daily Trend */}
                            <section className="sf-ops-card p-5 flex flex-col justify-between gap-3">
                                <div className="flex items-start justify-between gap-2 flex-wrap">
                                    <div>
                                        <h2 className="text-xs font-bold uppercase tracking-wider">
                                            {chartMode === 'energy' ? 'Line Daily Energy (kWh)' : 'Line Daily Output (Units)'}
                                        </h2>
                                        <p className="text-xs sf-ops-num mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                            {hoveredDay
                                                ? chartMode === 'energy'
                                                    ? `${hoveredDay.label} · ${formatEnergy(hoveredDay.estimatedEnergyKwh)}`
                                                    : `${hoveredDay.label} · ${hoveredDay.goodParts.toLocaleString('en-GB')} good · ${hoveredDay.defectiveParts} scrap`
                                                : chartMode === 'energy'
                                                  ? `Total ${formatEnergy(data.estimatedEnergyKwh)} across stations in ${range}`
                                                  : `Total ${data.windowGoodParts.toLocaleString('en-GB')} good units logged in ${range}`}
                                        </p>
                                    </div>

                                    <div
                                        className="inline-flex items-center p-0.5 rounded-xl border gap-0.5"
                                        style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
                                    >
                                        {(
                                            [
                                                { value: 'energy', label: 'Energy (kWh)' },
                                                { value: 'output', label: 'Output' },
                                            ] as const
                                        ).map(tab => {
                                            const active = chartMode === tab.value
                                            return (
                                                <button
                                                    key={tab.value}
                                                    type="button"
                                                    onClick={() => {
                                                        setChartMode(tab.value)
                                                        setHoveredDay(null)
                                                    }}
                                                    className="px-2.5 py-1 rounded-lg text-[11px] font-bold cursor-pointer"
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
                                                    {tab.label}
                                                </button>
                                            )
                                        })}
                                    </div>
                                </div>

                                {activeTrendDays.length === 0 ? (
                                    <div className="h-[186px] flex items-center justify-center text-xs rounded-xl border border-dashed px-4 text-center" style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}>
                                        {chartMode === 'output'
                                            ? `No shift production logs recorded for this line in the last ${range} yet.`
                                            : `No energy readings recorded for this line in the last ${range}.`}
                                    </div>
                                ) : (
                                    <div className="flex items-end gap-1.5 h-[186px] pt-3" onMouseLeave={() => setHoveredDay(null)}>
                                        {dailyTrend.map((day, idx) => {
                                            const val =
                                                chartMode === 'energy'
                                                    ? day.estimatedEnergyKwh
                                                    : day.goodParts + day.defectiveParts
                                            const pct = val > 0 ? Math.max(8, (val / maxTrendVal) * 100) : 0
                                            const isHovered = hoveredDay?.dateUtc === day.dateUtc
                                            return (
                                                <div
                                                    key={day.dateUtc}
                                                    onMouseEnter={() => setHoveredDay(day)}
                                                    className="flex-1 h-full flex flex-col justify-end items-center gap-1.5 cursor-default"
                                                >
                                                    <div className="w-full flex-1 flex items-end justify-center max-w-[32px]">
                                                        {val === 0 ? (
                                                            <div
                                                                className="w-full h-[3px] rounded-full opacity-30"
                                                                style={{ background: 'var(--sf-border-strong)' }}
                                                            />
                                                        ) : (
                                                            <div
                                                                className="w-full rounded-t-[4px] transition-opacity"
                                                                style={{
                                                                    height: `${pct}%`,
                                                                    background: chartMode === 'energy' ? 'var(--sf-accent)' : 'var(--sf-running)',
                                                                    opacity: hoveredDay && !isHovered ? 0.42 : 0.9,
                                                                }}
                                                            />
                                                        )}
                                                    </div>
                                                    <span
                                                        className="text-[9.5px] sf-ops-num leading-none truncate max-w-full"
                                                        style={{
                                                            color: isHovered ? 'var(--sf-text)' : 'var(--sf-muted)',
                                                            fontWeight: isHovered ? 700 : 500,
                                                        }}
                                                    >
                                                        {dailyTrend.length <= 10 || idx % Math.ceil(dailyTrend.length / 7) === 0
                                                            ? day.label
                                                            : ''}
                                                    </span>
                                                </div>
                                            )
                                        })}
                                    </div>
                                )}
                            </section>

                            {/* Right: Recent Line Incidents & Open Work Orders */}
                            <section className="sf-ops-card p-5 flex flex-col gap-3">
                                <div className="flex items-center justify-between gap-2 flex-wrap">
                                    <div
                                        className="inline-flex items-center p-0.5 rounded-xl border gap-0.5"
                                        style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
                                    >
                                        <button
                                            type="button"
                                            onClick={() => setFeedTab('incidents')}
                                            className="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg text-[11px] font-bold cursor-pointer"
                                            style={
                                                feedTab === 'incidents'
                                                    ? {
                                                          background: 'var(--sf-surface)',
                                                          color: 'var(--sf-accent)',
                                                          boxShadow: '0 1px 2px rgba(15,23,42,0.08)',
                                                      }
                                                    : { color: 'var(--sf-muted)' }
                                            }
                                        >
                                            <AlertTriangle className="w-3 h-3" />
                                            <span>Recent Incidents</span>
                                        </button>
                                        <button
                                            type="button"
                                            onClick={() => setFeedTab('workorders')}
                                            className="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg text-[11px] font-bold cursor-pointer"
                                            style={
                                                feedTab === 'workorders'
                                                    ? {
                                                          background: 'var(--sf-surface)',
                                                          color: 'var(--sf-accent)',
                                                          boxShadow: '0 1px 2px rgba(15,23,42,0.08)',
                                                      }
                                                    : { color: 'var(--sf-muted)' }
                                            }
                                        >
                                            <Wrench className="w-3 h-3" />
                                            <span>Open Work Orders ({data.openWorkOrdersCount})</span>
                                        </button>
                                    </div>

                                    <Link
                                        to={feedTab === 'incidents' ? '/incidents' : '/maintenance'}
                                        className="inline-flex items-center gap-1 text-[11px] font-bold hover:underline"
                                        style={{ color: 'var(--sf-accent)' }}
                                    >
                                        <span>Open All</span>
                                        <ArrowUpRight className="w-3 h-3" />
                                    </Link>
                                </div>

                                {feedTab === 'incidents' ? (
                                    data.recentIncidents.length === 0 ? (
                                        <div className="py-10 text-center text-xs" style={{ color: 'var(--sf-muted)' }}>
                                            No incidents recorded for this line.
                                        </div>
                                    ) : (
                                        <div className="space-y-1.5 max-h-[210px] overflow-y-auto pr-1">
                                            {data.recentIncidents.map(inc => {
                                                const isCrit = inc.severity === 'Critical'
                                                return (
                                                    <Link
                                                        key={inc.id}
                                                        to={`/machines/${inc.machineId}`}
                                                        className="flex items-start justify-between gap-2.5 p-2.5 rounded-xl border transition-colors hover:border-blue-500/50"
                                                        style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
                                                    >
                                                        <div className="min-w-0 flex items-start gap-2">
                                                            <span
                                                                className="w-2 h-2 rounded-full mt-1.5 shrink-0"
                                                                style={{ background: isCrit ? 'var(--sf-error)' : 'var(--sf-warning)' }}
                                                            />
                                                            <div className="min-w-0">
                                                                <div className="text-xs font-semibold truncate">{inc.machineName}</div>
                                                                <div className="text-[11px] truncate mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                                                    {inc.message}
                                                                </div>
                                                            </div>
                                                        </div>
                                                        <div className="text-right shrink-0">
                                                            <div className="sf-ops-num text-[10.5px]" style={{ color: 'var(--sf-muted)' }}>
                                                                {Number.isFinite(telemetryTimestamp(inc.triggeredAtUtc))
                                                                    ? formatRelativeTime(inc.triggeredAtUtc, now)
                                                                    : '—'}
                                                            </div>
                                                            <span className="text-[10px] font-bold" style={{ color: inc.status === 'Resolved' ? 'var(--sf-running)' : 'var(--sf-warning)' }}>
                                                                {inc.status}
                                                            </span>
                                                        </div>
                                                    </Link>
                                                )
                                            })}
                                        </div>
                                    )
                                ) : data.openWorkOrders.length === 0 ? (
                                    <div className="py-10 text-center text-xs" style={{ color: 'var(--sf-muted)' }}>
                                        No open maintenance work orders for this line.
                                    </div>
                                ) : (
                                    <div className="space-y-1.5 max-h-[210px] overflow-y-auto pr-1">
                                        {data.openWorkOrders.map(wo => {
                                            const isCrit = wo.type === 'Critical'
                                            return (
                                                <Link
                                                    key={wo.id}
                                                    to={`/machines/${wo.machineId}`}
                                                    className="flex items-start justify-between gap-2.5 p-2.5 rounded-xl border transition-colors hover:border-blue-500/50"
                                                    style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
                                                >
                                                    <div className="min-w-0">
                                                        <div className="flex items-center gap-1.5">
                                                            <span className="sf-ops-num text-[10.5px] font-bold" style={{ color: 'var(--sf-accent)' }}>
                                                                {wo.ticketNumber}
                                                            </span>
                                                            <span
                                                                className="text-[9.5px] font-bold px-1.5 py-0.2 rounded"
                                                                style={{
                                                                    background: isCrit ? 'var(--sf-error-bg)' : 'var(--sf-accent-soft)',
                                                                    color: isCrit ? 'var(--sf-error)' : 'var(--sf-accent)',
                                                                }}
                                                            >
                                                                {wo.type}
                                                            </span>
                                                        </div>
                                                        <div className="text-xs font-semibold truncate mt-0.5">{wo.title}</div>
                                                        <div className="text-[10.5px] truncate" style={{ color: 'var(--sf-muted)' }}>
                                                            {wo.machineName}
                                                        </div>
                                                    </div>
                                                    <span className="text-[10px] font-bold shrink-0" style={{ color: 'var(--sf-text-2)' }}>
                                                        {wo.status}
                                                    </span>
                                                </Link>
                                            )
                                        })}
                                    </div>
                                )}
                            </section>
                        </div>
                    </>
                ) : null}

                {/* Footer */}
                <footer className="flex items-center justify-between pt-0.5 pb-2 px-1 text-[11px]" style={{ color: 'var(--sf-muted)' }}>
                    <span className="flex items-center gap-1.5">
                        <Radio className="w-3.5 h-3.5" style={{ color: 'var(--sf-accent)' }} />
                        SmartFactory CMMS · Production Line Monitor
                        {data && (
                            <>
                                {' '}· Updated{' '}
                                <time className="sf-ops-num" dateTime={data.generatedAtUtc}>
                                    {new Date(data.generatedAtUtc).toLocaleTimeString('en-GB')}
                                </time>
                            </>
                        )}
                    </span>
                </footer>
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
