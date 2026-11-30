import { useCallback, useContext, useEffect, useRef, useState } from 'react'
import ReactDOM from 'react-dom'
import { Link } from 'react-router-dom'
import {
    Activity,
    ArrowUpRight,
    Building2,
    Clock,
    Factory,
    Menu,
    Moon,
    Package,
    Pencil,
    Plus,
    Radio,
    RefreshCw,
    Sun,
    Trash2,
    TriangleAlert,
    X,
} from 'lucide-react'
import { useAuth } from '../../context/AuthContext'
import { useFactory } from '../../context/FactoryContext'
import { NavigationContext } from '../../context/NavigationContext'
import {
    createProduct,
    createShift,
    deleteProduct,
    deleteShift,
    fetchPlanningOverview,
    updateProduct,
    updateShift,
} from '../../services/planningService'
import { simulationError } from '../../services/simulationService'
import type { PlanningOverview, PlanningProduct, PlanningShift } from '../../types/planning'
import Select from '../common/Select'
import { shortHallName, shortHallPillName } from '../live_dashboard/operations/operationsHelpers'
import '../live_dashboard/operations/operations-dashboard.css'

const THEME_STORAGE_KEY = 'sf-operations-theme'
const SHIFT_COLORS = ['#3b82f6', '#f59e0b', '#8b5cf6', '#10b981', '#ec4899']

function timeToMinutes(hhmm: string): number {
    const [h, m] = hhmm.split(':').map(Number)
    return (Number.isFinite(h) ? h : 0) * 60 + (Number.isFinite(m) ? m : 0)
}

function getShiftSegments(shift: PlanningShift): { startPct: number; widthPct: number }[] {
    const s = timeToMinutes(shift.startTime)
    const e = timeToMinutes(shift.endTime)
    const day = 1440
    if (e > s) {
        return [{ startPct: (s / day) * 100, widthPct: ((e - s) / day) * 100 }]
    }
    // Overnight shift splits across midnight
    return [
        { startPct: (s / day) * 100, widthPct: ((day - s) / day) * 100 },
        { startPct: 0, widthPct: (e / day) * 100 },
    ]
}

export default function ProductsShiftsPage() {
    const { user } = useAuth()
    const { halls, selectedHallId, setSelectedHallId, isLoadingHalls } = useFactory()
    const navigation = useContext(NavigationContext)
    const isSuperAdmin = user?.role === 'SuperAdmin'
    const canManageProducts = isSuperAdmin || user?.role === 'HallAdmin'

    const [theme, setTheme] = useState<'light' | 'dark'>(() =>
        localStorage.getItem(THEME_STORAGE_KEY) === 'dark' ? 'dark' : 'light',
    )
    const [data, setData] = useState<PlanningOverview | null>(null)
    const [loading, setLoading] = useState(true)
    const [refreshing, setRefreshing] = useState(false)
    const [error, setError] = useState<string | null>(null)
    const [busyId, setBusyId] = useState<string | null>(null)

    // Product modal state
    const [productModalOpen, setProductModalOpen] = useState(false)
    const [editingProduct, setEditingProduct] = useState<PlanningProduct | null>(null)
    const [prodName, setProdName] = useState('')
    const [prodSku, setProdSku] = useState('')
    const [prodDesc, setProdDesc] = useState('')

    // Shift modal state (SuperAdmin only)
    const [shiftModalOpen, setShiftModalOpen] = useState(false)
    const [editingShift, setEditingShift] = useState<PlanningShift | null>(null)
    const [shiftName, setShiftName] = useState('')
    const [shiftStart, setShiftStart] = useState('06:00')
    const [shiftEnd, setShiftEnd] = useState('14:00')

    const [savingModal, setSavingModal] = useState(false)
    const [modalError, setModalError] = useState<string | null>(null)
    const [toast, setToast] = useState<string | null>(null)
    const toastTimerRef = useRef<number | null>(null)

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

    useEffect(() => () => { if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current) }, [])

    const loadOverview = useCallback(
        async (signal?: AbortSignal, silent = false) => {
            if (silent) setRefreshing(true)
            else setLoading(prev => prev || !data)
            try {
                const res = await fetchPlanningOverview(isSuperAdmin ? selectedHallId : null, signal)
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
                }
            }
        },
        [isSuperAdmin, selectedHallId],
    )

    useEffect(() => {
        const controller = new AbortController()
        void loadOverview(controller.signal, Boolean(data))
        return () => controller.abort()
    }, [loadOverview])

    const openCreateProduct = () => {
        setEditingProduct(null)
        setProdName('')
        setProdSku('')
        setProdDesc('')
        setModalError(null)
        setProductModalOpen(true)
    }

    const openEditProduct = (p: PlanningProduct) => {
        setEditingProduct(p)
        setProdName(p.name)
        setProdSku(p.skuNumber)
        setProdDesc(p.description ?? '')
        setModalError(null)
        setProductModalOpen(true)
    }

    const handleSaveProduct = async (e: React.FormEvent) => {
        e.preventDefault()
        setSavingModal(true)
        setModalError(null)
        try {
            const payload = {
                name: prodName.trim(),
                skuNumber: prodSku.trim(),
                description: prodDesc.trim() || null,
            }
            if (editingProduct) {
                await updateProduct(editingProduct.id, payload)
                showToast(`Updated product ${payload.skuNumber.toUpperCase()}`)
            } else {
                await createProduct(payload)
                showToast(`Created product ${payload.skuNumber.toUpperCase()}`)
            }
            setProductModalOpen(false)
            await loadOverview(undefined, true)
        } catch (err) {
            setModalError(simulationError(err))
        } finally {
            setSavingModal(false)
        }
    }

    const handleDeleteProduct = async (p: PlanningProduct) => {
        if (!window.confirm(`Delete product "${p.name}" (${p.skuNumber})? Any assigned lines will be unassigned.`)) return
        setBusyId(p.id)
        try {
            await deleteProduct(p.id)
            showToast(`Deleted ${p.skuNumber}`)
            await loadOverview(undefined, true)
        } catch (err) {
            showToast(simulationError(err))
        } finally {
            setBusyId(null)
        }
    }

    const openCreateShift = () => {
        setEditingShift(null)
        setShiftName('')
        setShiftStart('06:00')
        setShiftEnd('14:00')
        setModalError(null)
        setShiftModalOpen(true)
    }

    const openEditShift = (s: PlanningShift) => {
        setEditingShift(s)
        setShiftName(s.name)
        setShiftStart(s.startTime)
        setShiftEnd(s.endTime)
        setModalError(null)
        setShiftModalOpen(true)
    }

    const handleSaveShift = async (e: React.FormEvent) => {
        e.preventDefault()
        setSavingModal(true)
        setModalError(null)
        try {
            const payload = { name: shiftName.trim(), startTime: shiftStart, endTime: shiftEnd }
            if (editingShift) {
                await updateShift(editingShift.id, payload)
                showToast(`Updated ${payload.name}`)
            } else {
                await createShift(payload)
                showToast(`Created ${payload.name}`)
            }
            setShiftModalOpen(false)
            await loadOverview(undefined, true)
        } catch (err) {
            setModalError(simulationError(err))
        } finally {
            setSavingModal(false)
        }
    }

    const handleDeleteShift = async (s: PlanningShift) => {
        if (!window.confirm(`Delete shift "${s.name}"?`)) return
        setBusyId(s.id)
        try {
            await deleteShift(s.id)
            showToast(`Deleted ${s.name}`)
            await loadOverview(undefined, true)
        } catch (err) {
            showToast(simulationError(err))
        } finally {
            setBusyId(null)
        }
    }

    const hallOptions = isSuperAdmin
        ? [{ value: null, label: 'All Factory Halls' }, ...halls.map(h => ({ value: h.id, label: h.name }))]
        : halls.map(h => ({ value: h.id, label: h.name }))
    const assignedHall = halls.find(h => h.id === (selectedHallId ?? user?.factoryHallId))
    const showHallPills = isSuperAdmin && halls.length > 0 && halls.length <= 3
    const showingAllHalls = isSuperAdmin && !selectedHallId

    const products = data?.products ?? []
    const lines = data?.lines ?? []
    const shifts = data?.shifts ?? []
    const nowPct = data ? (timeToMinutes(data.currentUtcTime) / 1440) * 100 : 0

    return (
        <div className="sf-ops-root flex flex-col min-h-full relative" data-theme={theme}>
            <header
                className="sticky top-0 z-30 min-h-16 sm:h-16 border-b px-4 md:px-7 py-2 sm:py-0 flex flex-wrap items-center justify-between gap-3 backdrop-blur-md shrink-0"
                style={{
                    background: 'color-mix(in srgb, var(--sf-surface) 92%, transparent)',
                    borderColor: 'var(--sf-border)',
                }}
            >
                <div className="flex items-center gap-3 min-w-0">
                    {navigation && (
                        <button
                            type="button"
                            onClick={navigation.toggle}
                            className="md:hidden p-1.5 rounded-lg border cursor-pointer"
                            style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}
                            aria-label="Toggle navigation"
                        >
                            <Menu className="w-5 h-5" />
                        </button>
                    )}
                    <h1 className="text-base sm:text-lg font-extrabold tracking-tight leading-none truncate">
                        Products & Shifts
                    </h1>
                </div>

                <div className="flex items-center flex-wrap gap-2">
                    {showHallPills ? (
                        <div className="inline-flex items-center p-1 rounded-xl border gap-0.5" style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}>
                            <Building2 className="w-3.5 h-3.5 mx-1.5 hidden sm:block" style={{ color: 'var(--sf-muted)' }} />
                            {[
                                { id: null, label: 'All Halls' },
                                ...halls.map(h => ({ id: h.id, label: shortHallPillName(h.name) })),
                            ].map(opt => {
                                const active = selectedHallId === opt.id
                                return (
                                    <button
                                        key={opt.id ?? 'all'}
                                        type="button"
                                        onClick={() => setSelectedHallId(opt.id)}
                                        className="px-2.5 py-1 rounded-lg text-xs font-semibold transition-all cursor-pointer"
                                        style={
                                            active
                                                ? { background: 'var(--sf-surface)', color: 'var(--sf-accent)', boxShadow: '0 1px 2px rgba(15,23,42,0.08)' }
                                                : { color: 'var(--sf-muted)' }
                                        }
                                    >
                                        {opt.label}
                                    </button>
                                )
                            })}
                        </div>
                    ) : isSuperAdmin && halls.length > 3 ? (
                        <Select
                            value={selectedHallId}
                            onChange={val => setSelectedHallId(val)}
                            options={hallOptions}
                            icon={<Building2 className="w-4 h-4 text-slate-500" />}
                            disabled={isLoadingHalls}
                            headerTitle="Select Factory Hall"
                        />
                    ) : assignedHall ? (
                        <span
                            className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-xl border text-xs font-semibold"
                            style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)', color: 'var(--sf-text-2)' }}
                        >
                            <Building2 className="w-3.5 h-3.5" style={{ color: 'var(--sf-muted)' }} />
                            <span>{shortHallPillName(assignedHall.name)}</span>
                        </span>
                    ) : null}

                    {canManageProducts && (
                        <button
                            type="button"
                            onClick={openCreateProduct}
                            className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold shadow-xs cursor-pointer"
                        >
                            <Plus className="w-3.5 h-3.5" />
                            <span>New Product</span>
                        </button>
                    )}

                    <button
                        type="button"
                        disabled={refreshing}
                        onClick={() => void loadOverview(undefined, true)}
                        className="inline-flex items-center justify-center p-2 rounded-xl border cursor-pointer disabled:opacity-50"
                        style={{ background: 'var(--sf-surface)', borderColor: 'var(--sf-border)', color: 'var(--sf-text-2)' }}
                        aria-label="Refresh"
                    >
                        <RefreshCw className={`w-4 h-4 ${refreshing ? 'animate-spin' : ''}`} />
                    </button>

                    <button
                        type="button"
                        onClick={toggleTheme}
                        className="inline-flex items-center justify-center p-2 rounded-xl border cursor-pointer"
                        style={{
                            background: theme === 'dark' ? 'var(--sf-accent-soft)' : 'var(--sf-surface)',
                            borderColor: theme === 'dark' ? 'var(--sf-accent)' : 'var(--sf-border)',
                            color: theme === 'dark' ? 'var(--sf-accent)' : 'var(--sf-text-2)',
                        }}
                        aria-label="Toggle theme"
                    >
                        {theme === 'light' ? <Moon className="w-4 h-4" /> : <Sun className="w-4 h-4" />}
                    </button>
                </div>
            </header>

            <div className="p-2.5 sm:p-3.5 md:p-4 space-y-3.5 w-full flex-1">
                {error && (
                    <div role="alert" className="rounded-xl border px-4 py-3 flex items-center gap-2.5 text-xs" style={{ background: 'var(--sf-warning-bg)', borderColor: 'var(--sf-warning)' }}>
                        <TriangleAlert className="w-4 h-4 shrink-0" style={{ color: 'var(--sf-warning)' }} />
                        <span className="flex-1">{error}</span>
                        <button type="button" onClick={() => void loadOverview(undefined, true)} className="font-bold underline cursor-pointer">
                            Retry
                        </button>
                    </div>
                )}

                {!data && loading ? (
                    <div className="sf-ops-card p-10 flex items-center justify-center gap-2.5 text-sm" style={{ color: 'var(--sf-muted)' }}>
                        <Activity className="w-5 h-5 animate-pulse" style={{ color: 'var(--sf-accent)' }} />
                        <span>Loading product catalog and shift schedule…</span>
                    </div>
                ) : data ? (
                    <>
                        {/* 24-Hour Shift Coverage Timeline */}
                        <section className="sf-ops-card p-4 sm:p-5 space-y-3">
                            <div className="flex items-center justify-between gap-2 flex-wrap">
                                <div>
                                    <h2 className="text-xs font-bold uppercase tracking-wider flex items-center gap-1.5">
                                        <Clock className="w-3.5 h-3.5" style={{ color: 'var(--sf-accent)' }} />
                                        24-Hour Shift Coverage (UTC)
                                    </h2>
                                    <p className="text-[11px] mt-0.5 sf-ops-num" style={{ color: 'var(--sf-muted)' }}>
                                        Current plant clock: {data.currentUtcTime} UTC · {shifts.reduce((s, x) => s + x.durationHours, 0).toFixed(0)}h scheduled coverage
                                    </p>
                                </div>
                                {isSuperAdmin && (
                                    <button
                                        type="button"
                                        onClick={openCreateShift}
                                        className="inline-flex items-center gap-1 px-2.5 py-1 rounded-lg border text-[11px] font-bold cursor-pointer"
                                        style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)', color: 'var(--sf-accent)' }}
                                    >
                                        <Plus className="w-3.5 h-3.5" /> Add Shift
                                    </button>
                                )}
                            </div>

                            {/* Visual 24h bar */}
                            <div className="space-y-1.5">
                                <div className="relative h-9 rounded-xl overflow-hidden border" style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}>
                                    {shifts.map((shift, idx) => {
                                        const color = SHIFT_COLORS[idx % SHIFT_COLORS.length]
                                        return getShiftSegments(shift).map((seg, sIdx) => (
                                            <div
                                                key={`${shift.id}-${sIdx}`}
                                                title={`${shift.name}: ${shift.startTime}–${shift.endTime} UTC (${shift.durationHours}h)`}
                                                className="absolute top-1 bottom-1 rounded-lg flex items-center justify-center px-2 text-[10.5px] font-bold text-white overflow-hidden"
                                                style={{
                                                    left: `calc(${seg.startPct}% + 2px)`,
                                                    width: `calc(${seg.widthPct}% - 4px)`,
                                                    background: color,
                                                    opacity: shift.isActiveNow ? 0.96 : 0.72,
                                                }}
                                            >
                                                <span className="truncate">{shift.name.split('(')[0].trim()}</span>
                                            </div>
                                        ))
                                    })}
                                    {/* Current UTC time marker */}
                                    <div
                                        className="absolute top-0 bottom-0 w-[2px] bg-red-500 z-10 pointer-events-none"
                                        style={{ left: `${nowPct}%` }}
                                        title={`Now: ${data.currentUtcTime} UTC`}
                                    />
                                </div>
                                <div className="flex justify-between text-[10px] sf-ops-num px-0.5" style={{ color: 'var(--sf-muted)' }}>
                                    <span>00:00</span>
                                    <span>06:00</span>
                                    <span>12:00</span>
                                    <span>18:00</span>
                                    <span>24:00</span>
                                </div>
                            </div>
                        </section>

                        {/* Main 2-Column Workspace: Line Changeover + Product Catalog | Shift Details */}
                        <div className="grid grid-cols-1 xl:grid-cols-[minmax(0,1.45fr)_minmax(0,1fr)] gap-3.5">
                            {/* Left: Line Product Changeover + Product Catalog */}
                            <div className="space-y-3.5">
                                {/* Dedicated Lines & Shift Capacity */}
                                <section className="sf-ops-card p-4 sm:p-5 space-y-3">
                                    <div className="flex items-center justify-between gap-2 flex-wrap">
                                        <h2 className="text-xs font-bold uppercase tracking-wider flex items-center gap-1.5">
                                            <Factory className="w-3.5 h-3.5" style={{ color: 'var(--sf-accent)' }} />
                                            Dedicated Lines & Shift Capacity
                                        </h2>
                                        <span className="sf-ops-num text-[11px] font-semibold" style={{ color: 'var(--sf-muted)' }}>
                                            {lines.length} {lines.length === 1 ? 'line' : 'lines'}
                                        </span>
                                    </div>

                                    {lines.length === 0 ? (
                                        <div className="py-8 text-center text-xs" style={{ color: 'var(--sf-muted)' }}>
                                            No production lines configured in this scope.
                                        </div>
                                    ) : (
                                        <div className="space-y-2">
                                            {lines.map(line => {
                                                const stLower = line.status.toLowerCase()
                                                const stColor =
                                                    stLower === 'running'
                                                        ? 'var(--sf-running)'
                                                        : stLower === 'warning'
                                                          ? 'var(--sf-warning)'
                                                          : stLower === 'halted' || stLower === 'error'
                                                            ? 'var(--sf-error)'
                                                            : 'var(--sf-muted)'
                                                const stBg =
                                                    stLower === 'running'
                                                        ? 'var(--sf-running-bg)'
                                                        : stLower === 'warning'
                                                          ? 'var(--sf-warning-bg)'
                                                          : stLower === 'halted' || stLower === 'error'
                                                            ? 'var(--sf-error-bg)'
                                                            : 'var(--sf-surface)'
                                                const oee = line.oee7dPercent ?? null
                                                const oeeColor =
                                                    oee === null
                                                        ? 'var(--sf-muted)'
                                                        : oee >= 85
                                                          ? 'var(--sf-running)'
                                                          : oee >= 72
                                                            ? 'var(--sf-warning)'
                                                            : 'var(--sf-error)'
                                                const shiftHours = line.referenceShiftHours ?? 8
                                                const targetShift = line.targetUnitsPerShift ?? 0
                                                const output7d = line.unitsLogged7d ?? 0
                                                const cycleSec = line.bottleneckCycleSeconds ?? 0

                                                return (
                                                    <div
                                                        key={line.lineId}
                                                        className="rounded-xl border px-3.5 py-3 flex flex-wrap sm:flex-nowrap items-center justify-between gap-3"
                                                        style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
                                                    >
                                                        <div className="min-w-0 space-y-1">
                                                            <div className="flex items-center gap-2 flex-wrap">
                                                                <Link
                                                                    to={`/production/${line.lineId}`}
                                                                    className="text-xs font-extrabold hover:underline inline-flex items-center gap-1 truncate"
                                                                >
                                                                    <span>{line.lineName}</span>
                                                                    <ArrowUpRight className="w-3 h-3 opacity-55 shrink-0" />
                                                                </Link>
                                                                <span
                                                                    className="text-[10px] font-extrabold uppercase tracking-wider px-1.5 py-0.5 rounded-md leading-none shrink-0"
                                                                    style={{ background: stBg, color: stColor }}
                                                                >
                                                                    {line.status}
                                                                </span>
                                                                {showingAllHalls && (
                                                                    <span
                                                                        className="text-[10.5px] font-semibold"
                                                                        style={{ color: 'var(--sf-muted)' }}
                                                                    >
                                                                        {shortHallName(line.factoryHallName)}
                                                                    </span>
                                                                )}
                                                            </div>

                                                            <div className="flex items-center gap-2 flex-wrap text-[11px]">
                                                                <span
                                                                    className="inline-flex items-center gap-1 font-semibold truncate"
                                                                    style={{ color: 'var(--sf-text-2)' }}
                                                                >
                                                                    <Package className="w-3 h-3 shrink-0" style={{ color: 'var(--sf-accent)' }} />
                                                                    <span className="truncate">
                                                                        {line.currentProductName ?? 'No Dedicated Product'}
                                                                    </span>
                                                                </span>
                                                                {line.currentProductSku && (
                                                                    <span
                                                                        className="sf-ops-num text-[10px] font-bold px-1.5 py-0.5 rounded border leading-none shrink-0"
                                                                        style={{
                                                                            background: 'var(--sf-surface)',
                                                                            borderColor: 'var(--sf-border)',
                                                                            color: 'var(--sf-accent)',
                                                                        }}
                                                                    >
                                                                        {line.currentProductSku}
                                                                    </span>
                                                                )}
                                                            </div>
                                                        </div>

                                                        <div className="flex items-center gap-4 sm:gap-5 shrink-0 ml-auto">
                                                            <div
                                                                className="text-right"
                                                                title={
                                                                    cycleSec > 0
                                                                        ? `Theoretical output per ${shiftHours}h shift at ${cycleSec.toFixed(1)}s bottleneck cycle`
                                                                        : 'Assign machines with cycle times to calculate shift capacity'
                                                                }
                                                            >
                                                                <div className="text-[9.5px] font-bold uppercase tracking-wider" style={{ color: 'var(--sf-muted)' }}>
                                                                    Target / {shiftHours}h
                                                                </div>
                                                                <div className="sf-ops-num text-xs font-extrabold">
                                                                    {targetShift > 0 ? `${targetShift.toLocaleString('en-GB')} pcs` : '—'}
                                                                </div>
                                                            </div>

                                                            <div className="text-right">
                                                                <div className="text-[9.5px] font-bold uppercase tracking-wider" style={{ color: 'var(--sf-muted)' }}>
                                                                    7d Output
                                                                </div>
                                                                <div className="sf-ops-num text-xs font-extrabold">
                                                                    {output7d > 0 ? `${output7d.toLocaleString('en-GB')} pcs` : '—'}
                                                                </div>
                                                            </div>

                                                            <div className="text-right min-w-[44px]">
                                                                <div className="text-[9.5px] font-bold uppercase tracking-wider" style={{ color: 'var(--sf-muted)' }}>
                                                                    7d OEE
                                                                </div>
                                                                <div className="sf-ops-num text-xs font-black" style={{ color: oeeColor }}>
                                                                    {oee !== null ? `${oee.toFixed(1)}%` : '—'}
                                                                </div>
                                                            </div>
                                                        </div>
                                                    </div>
                                                )
                                            })}
                                        </div>
                                    )}
                                </section>

                                {/* Product Catalog */}
                                <section className="sf-ops-card p-4 sm:p-5 space-y-3">
                                    <div className="flex items-center justify-between gap-2">
                                        <div>
                                            <h2 className="text-xs font-bold uppercase tracking-wider flex items-center gap-1.5">
                                                <Package className="w-3.5 h-3.5" style={{ color: 'var(--sf-running)' }} />
                                                Product Catalog ({products.length})
                                            </h2>
                                            <p className="text-[11px] mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                                Manufactured SKUs and active line assignments
                                            </p>
                                        </div>
                                    </div>

                                    {products.length === 0 ? (
                                        <div className="py-8 text-center text-xs" style={{ color: 'var(--sf-muted)' }}>
                                            No products in catalog yet.
                                        </div>
                                    ) : (
                                        <div className="grid grid-cols-1 md:grid-cols-2 gap-2.5">
                                            {products.map(p => (
                                                <div
                                                    key={p.id}
                                                    className="rounded-xl border p-3.5 flex flex-col justify-between gap-2.5"
                                                    style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
                                                >
                                                    <div className="flex items-start justify-between gap-2">
                                                        <div className="min-w-0">
                                                            <div className="text-xs font-bold truncate">{p.name}</div>
                                                            <div className="sf-ops-num text-[10.5px] font-bold mt-0.5" style={{ color: 'var(--sf-accent)' }}>
                                                                {p.skuNumber}
                                                            </div>
                                                        </div>
                                                        {canManageProducts && (
                                                            <div className="flex items-center gap-1 shrink-0">
                                                                <button
                                                                    type="button"
                                                                    onClick={() => openEditProduct(p)}
                                                                    className="p-1.5 rounded-lg hover:bg-slate-500/10 cursor-pointer"
                                                                    style={{ color: 'var(--sf-muted)' }}
                                                                    title="Edit product"
                                                                >
                                                                    <Pencil className="w-3.5 h-3.5" />
                                                                </button>
                                                                <button
                                                                    type="button"
                                                                    disabled={busyId === p.id}
                                                                    onClick={() => void handleDeleteProduct(p)}
                                                                    className="p-1.5 rounded-lg hover:bg-red-500/10 text-red-500 cursor-pointer disabled:opacity-50"
                                                                    title="Delete product"
                                                                >
                                                                    <Trash2 className="w-3.5 h-3.5" />
                                                                </button>
                                                            </div>
                                                        )}
                                                    </div>

                                                    {p.description && (
                                                        <p className="text-[11px] line-clamp-2" style={{ color: 'var(--sf-muted)' }}>
                                                            {p.description}
                                                        </p>
                                                    )}

                                                    <div className="flex items-center justify-between text-[10.5px] pt-1 border-t" style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}>
                                                        <span className="truncate">
                                                            {p.assignedLineCount > 0
                                                                ? p.assignedLineNames.join(', ')
                                                                : 'Not assigned to any line'}
                                                        </span>
                                                        <span className="sf-ops-num font-bold shrink-0 ml-2">
                                                            {p.assignedLineCount} {p.assignedLineCount === 1 ? 'line' : 'lines'}
                                                        </span>
                                                    </div>
                                                </div>
                                            ))}
                                        </div>
                                    )}
                                </section>
                            </div>

                            {/* Right: Work Shifts Roster */}
                            <section className="sf-ops-card p-4 sm:p-5 flex flex-col gap-3">
                                <div>
                                    <h2 className="text-xs font-bold uppercase tracking-wider">Shift Schedule</h2>
                                    <p className="text-[11px] mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                        {isSuperAdmin
                                            ? 'Global plant shifts used for OEE and production log accumulation'
                                            : 'Configured plant shifts (SuperAdmin manages shift windows)'}
                                    </p>
                                </div>

                                <div className="space-y-2.5 flex-1">
                                    {shifts.map((shift, idx) => {
                                        const color = SHIFT_COLORS[idx % SHIFT_COLORS.length]
                                        return (
                                            <div
                                                key={shift.id}
                                                className="rounded-xl border p-3.5 space-y-2"
                                                style={{
                                                    background: 'var(--sf-surface-2)',
                                                    borderColor: shift.isActiveNow ? color : 'var(--sf-border)',
                                                }}
                                            >
                                                <div className="flex items-start justify-between gap-2">
                                                    <div className="flex items-center gap-2 min-w-0">
                                                        <span className="w-2.5 h-2.5 rounded-full shrink-0" style={{ background: color }} />
                                                        <div className="min-w-0">
                                                            <div className="flex items-center gap-2">
                                                                <span className="text-xs font-bold truncate">{shift.name}</span>
                                                                {shift.isActiveNow && (
                                                                    <span
                                                                        className="text-[9.5px] font-extrabold uppercase px-1.5 py-0.5 rounded-md"
                                                                        style={{ background: 'var(--sf-running-bg)', color: 'var(--sf-running)' }}
                                                                    >
                                                                        Active Now
                                                                    </span>
                                                                )}
                                                            </div>
                                                            <div className="sf-ops-num text-[11px] mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                                                {shift.startTime} – {shift.endTime} UTC ({shift.durationHours}h)
                                                            </div>
                                                        </div>
                                                    </div>

                                                    {isSuperAdmin && (
                                                        <div className="flex items-center gap-1 shrink-0">
                                                            <button
                                                                type="button"
                                                                onClick={() => openEditShift(shift)}
                                                                className="p-1.5 rounded-lg hover:bg-slate-500/10 cursor-pointer"
                                                                style={{ color: 'var(--sf-muted)' }}
                                                                title="Edit shift hours"
                                                            >
                                                                <Pencil className="w-3.5 h-3.5" />
                                                            </button>
                                                            {shift.historicalLogsCount === 0 && shifts.length > 1 && (
                                                                <button
                                                                    type="button"
                                                                    disabled={busyId === shift.id}
                                                                    onClick={() => void handleDeleteShift(shift)}
                                                                    className="p-1.5 rounded-lg hover:bg-red-500/10 text-red-500 cursor-pointer"
                                                                    title="Delete unused shift"
                                                                >
                                                                    <Trash2 className="w-3.5 h-3.5" />
                                                                </button>
                                                            )}
                                                        </div>
                                                    )}
                                                </div>

                                                <div className="flex items-center justify-between text-[11px] sf-ops-num pt-1.5 border-t" style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}>
                                                    <span>7d logged output: <strong style={{ color: 'var(--sf-text)' }}>{shift.unitsLogged7d.toLocaleString('en-GB')} units</strong></span>
                                                    <span>{shift.historicalLogsCount} shift logs</span>
                                                </div>
                                            </div>
                                        )
                                    })}
                                </div>
                            </section>
                        </div>
                    </>
                ) : null}

                <footer className="flex items-center justify-between pt-0.5 pb-2 px-1 text-[11px]" style={{ color: 'var(--sf-muted)' }}>
                    <span className="flex items-center gap-1.5">
                        <Radio className="w-3.5 h-3.5" style={{ color: 'var(--sf-accent)' }} />
                        SmartFactory CMMS · Production Planning
                    </span>
                </footer>
            </div>

            {/* Product Create / Edit Modal */}
            {productModalOpen &&
                ReactDOM.createPortal(
                    <div className="fixed inset-0 z-50 bg-slate-950/50 backdrop-blur-xs flex items-center justify-center p-4" onClick={() => setProductModalOpen(false)}>
                        <form
                            onSubmit={e => void handleSaveProduct(e)}
                            onClick={e => e.stopPropagation()}
                            className="bg-white rounded-2xl shadow-2xl border border-slate-200 w-full max-w-md overflow-hidden"
                        >
                            <div className="px-5 py-4 border-b border-slate-100 flex items-center justify-between">
                                <h2 className="text-sm font-bold text-slate-800">
                                    {editingProduct ? 'Edit Product' : 'New Product'}
                                </h2>
                                <button type="button" onClick={() => setProductModalOpen(false)} className="p-1 text-slate-400 hover:text-slate-600 cursor-pointer">
                                    <X className="w-4 h-4" />
                                </button>
                            </div>
                            <div className="p-5 space-y-3.5 text-xs">
                                {modalError && <div className="p-2.5 rounded-lg bg-red-50 border border-red-200 text-red-700 font-medium">{modalError}</div>}
                                <div>
                                    <label className="block font-bold text-slate-700 mb-1">Product Name</label>
                                    <input
                                        required
                                        maxLength={100}
                                        value={prodName}
                                        onChange={e => setProdName(e.target.value)}
                                        placeholder="e.g. EV Battery Module 75kWh"
                                        className="w-full px-3 py-2 rounded-xl border border-slate-200 text-slate-800 outline-none focus:border-blue-500"
                                    />
                                </div>
                                <div>
                                    <label className="block font-bold text-slate-700 mb-1">SKU Number</label>
                                    <input
                                        required
                                        maxLength={50}
                                        value={prodSku}
                                        onChange={e => setProdSku(e.target.value)}
                                        placeholder="e.g. PROD-EV-BAT75"
                                        className="w-full px-3 py-2 rounded-xl border border-slate-200 text-slate-800 font-mono uppercase outline-none focus:border-blue-500"
                                    />
                                </div>
                                <div>
                                    <label className="block font-bold text-slate-700 mb-1">Description (optional)</label>
                                    <textarea
                                        rows={3}
                                        maxLength={500}
                                        value={prodDesc}
                                        onChange={e => setProdDesc(e.target.value)}
                                        placeholder="Assembly notes or product specification…"
                                        className="w-full px-3 py-2 rounded-xl border border-slate-200 text-slate-800 outline-none focus:border-blue-500 resize-none"
                                    />
                                </div>
                            </div>
                            <div className="px-5 py-3.5 bg-slate-50 border-t border-slate-100 flex justify-end gap-2">
                                <button type="button" onClick={() => setProductModalOpen(false)} className="px-3.5 py-2 rounded-xl text-xs font-semibold text-slate-600 bg-white border border-slate-200 cursor-pointer">
                                    Cancel
                                </button>
                                <button type="submit" disabled={savingModal} className="px-4 py-2 rounded-xl text-xs font-bold text-white bg-blue-600 hover:bg-blue-700 cursor-pointer disabled:opacity-50">
                                    {savingModal ? 'Saving…' : editingProduct ? 'Save Changes' : 'Create Product'}
                                </button>
                            </div>
                        </form>
                    </div>,
                    document.body,
                )}

            {/* Shift Create / Edit Modal */}
            {shiftModalOpen &&
                ReactDOM.createPortal(
                    <div className="fixed inset-0 z-50 bg-slate-950/50 backdrop-blur-xs flex items-center justify-center p-4" onClick={() => setShiftModalOpen(false)}>
                        <form
                            onSubmit={e => void handleSaveShift(e)}
                            onClick={e => e.stopPropagation()}
                            className="bg-white rounded-2xl shadow-2xl border border-slate-200 w-full max-w-sm overflow-hidden"
                        >
                            <div className="px-5 py-4 border-b border-slate-100 flex items-center justify-between">
                                <h2 className="text-sm font-bold text-slate-800">
                                    {editingShift ? 'Edit Work Shift' : 'Add Work Shift'}
                                </h2>
                                <button type="button" onClick={() => setShiftModalOpen(false)} className="p-1 text-slate-400 hover:text-slate-600 cursor-pointer">
                                    <X className="w-4 h-4" />
                                </button>
                            </div>
                            <div className="p-5 space-y-3.5 text-xs">
                                {modalError && <div className="p-2.5 rounded-lg bg-red-50 border border-red-200 text-red-700 font-medium">{modalError}</div>}
                                <div>
                                    <label className="block font-bold text-slate-700 mb-1">Shift Name</label>
                                    <input
                                        required
                                        maxLength={80}
                                        value={shiftName}
                                        onChange={e => setShiftName(e.target.value)}
                                        placeholder="e.g. Shift A (Morning)"
                                        className="w-full px-3 py-2 rounded-xl border border-slate-200 text-slate-800 outline-none focus:border-blue-500"
                                    />
                                </div>
                                <div className="grid grid-cols-2 gap-3">
                                    <div>
                                        <label className="block font-bold text-slate-700 mb-1">Start (UTC)</label>
                                        <input
                                            type="time"
                                            required
                                            value={shiftStart}
                                            onChange={e => setShiftStart(e.target.value)}
                                            className="w-full px-3 py-2 rounded-xl border border-slate-200 text-slate-800 outline-none focus:border-blue-500"
                                        />
                                    </div>
                                    <div>
                                        <label className="block font-bold text-slate-700 mb-1">End (UTC)</label>
                                        <input
                                            type="time"
                                            required
                                            value={shiftEnd}
                                            onChange={e => setShiftEnd(e.target.value)}
                                            className="w-full px-3 py-2 rounded-xl border border-slate-200 text-slate-800 outline-none focus:border-blue-500"
                                        />
                                    </div>
                                </div>
                            </div>
                            <div className="px-5 py-3.5 bg-slate-50 border-t border-slate-100 flex justify-end gap-2">
                                <button type="button" onClick={() => setShiftModalOpen(false)} className="px-3.5 py-2 rounded-xl text-xs font-semibold text-slate-600 bg-white border border-slate-200 cursor-pointer">
                                    Cancel
                                </button>
                                <button type="submit" disabled={savingModal} className="px-4 py-2 rounded-xl text-xs font-bold text-white bg-blue-600 hover:bg-blue-700 cursor-pointer disabled:opacity-50">
                                    {savingModal ? 'Saving…' : 'Save Shift'}
                                </button>
                            </div>
                        </form>
                    </div>,
                    document.body,
                )}

            {toast && (
                <div
                    role="status"
                    aria-live="polite"
                    className="sf-ops-toast fixed bottom-6 left-6 md:left-[280px] z-50 px-4 py-2.5 rounded-xl border text-xs font-semibold shadow-xl flex items-center gap-2 max-w-md"
                    style={{ background: 'var(--sf-surface)', borderColor: 'var(--sf-accent)', color: 'var(--sf-text)' }}
                >
                    <span className="w-2 h-2 rounded-full shrink-0" style={{ background: 'var(--sf-accent)' }} />
                    <span>{toast}</span>
                </div>
            )}
        </div>
    )
}
