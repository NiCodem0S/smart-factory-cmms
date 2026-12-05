import { useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import {
    Activity,
    ArrowUpRight,
    Brain,
    Building2,
    CheckCircle2,
    Clock,
    Cpu,
    Download,
    Factory,
    Gauge,
    HeartPulse,
    Menu,
    Moon,
    PackageCheck,
    Printer,
    Radio,
    RefreshCw,
    ShieldAlert,
    Sparkles,
    Sun,
    TriangleAlert,
    Wrench,
    Zap,
} from 'lucide-react'
import { useAuth } from '../../context/AuthContext'
import { useFactory } from '../../context/FactoryContext'
import { NavigationContext } from '../../context/NavigationContext'
import { useTheme } from '../../context/ThemeContext'
import { downloadAnalyticsCsv, fetchAnalyticsOverview } from '../../services/analyticsService'
import { dispatchDashboardWorkOrder } from '../../services/dashboardService'
import { fetchPredictiveHealth, recalculatePredictiveHealth } from '../../services/predictiveService'
import { simulationError } from '../../services/simulationService'
import type {
    AnalyticsDailyTrend,
    AnalyticsHeatmapCell,
    AnalyticsOverview,
    AnalyticsRange,
    AnalyticsWearPoint,
} from '../../types/analytics'
import {
    formatMlFaultLabel,
    type PredictiveHealthOverview,
    type PredictiveMachineItem,
    type PredictiveRiskLevel,
} from '../../types/predictive'
import Select from '../common/Select'
import { shortHallName, shortHallPillName } from '../live_dashboard/operations/operationsHelpers'
import '../live_dashboard/operations/operations-dashboard.css'

const RANGE_OPTIONS: { value: AnalyticsRange; label: string }[] = [
    { value: '7d', label: '7d' },
    { value: '30d', label: '30d' },
    { value: '90d', label: '90d' },
]

const DAY_LABELS = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun']

function formatCompact(n: number): string {
    if (n >= 1_000_000) return `${(n / 1_000_000).toFixed(2)}M`
    if (n >= 10_000) return `${(n / 1_000).toFixed(1)}K`
    if (n >= 1_000) return `${(n / 1_000).toFixed(1)}K`
    return n.toLocaleString('en-GB')
}

function formatEnergy(kwh: number): string {
    if (kwh >= 10_000) return `${(kwh / 1_000).toFixed(2)} MWh`
    if (kwh >= 1_000) return `${(kwh / 1_000).toFixed(2)} MWh`
    return `${kwh.toFixed(1)} kWh`
}

function oeeTone(oee: number): { fg: string; bg: string } {
    if (oee >= 85) return { fg: 'var(--sf-running)', bg: 'var(--sf-running-bg)' }
    if (oee >= 72) return { fg: 'var(--sf-warning)', bg: 'var(--sf-warning-bg)' }
    return { fg: 'var(--sf-error)', bg: 'var(--sf-error-bg)' }
}

function lineStatusStyle(status: string): { fg: string; bg: string } {
    const s = status.toLowerCase()
    if (s === 'running') return { fg: 'var(--sf-running)', bg: 'var(--sf-running-bg)' }
    if (s === 'warning') return { fg: 'var(--sf-warning)', bg: 'var(--sf-warning-bg)' }
    if (s === 'halted' || s === 'error') return { fg: 'var(--sf-error)', bg: 'var(--sf-error-bg)' }
    return { fg: 'var(--sf-muted)', bg: 'var(--sf-surface-2)' }
}

/** 1. Daily Energy (kWh/day) OR Daily Produced (units/day + OEE%) Chart */
function EnergyProductionChart({
    days,
    mode,
    fitActive,
    hovered,
    onHover,
    onSwitchTo90d,
    range,
}: {
    days: AnalyticsDailyTrend[]
    mode: 'energy' | 'produced'
    fitActive: boolean
    hovered: AnalyticsDailyTrend | null
    onHover: (pt: AnalyticsDailyTrend | null) => void
    onSwitchTo90d: () => void
    range: AnalyticsRange
}) {
    const activeDays = useMemo(
        () =>
            mode === 'energy'
                ? days.filter(d => d.estimatedEnergyKwh > 0)
                : days.filter(d => d.goodParts > 0 || d.defectiveParts > 0),
        [days, mode],
    )

    if (activeDays.length === 0) {
        return (
            <div
                className="h-[208px] flex flex-col items-center justify-center gap-2 text-xs rounded-xl border border-dashed px-4 text-center"
                style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}
            >
                <span>
                    {mode === 'produced'
                        ? `No daily production shift logs recorded in the last ${range} yet. New output accumulates automatically while machines run.`
                        : `No telemetry power readings recorded in the last ${range}.`}
                </span>
                {mode === 'produced' && range !== '90d' && (
                    <button
                        type="button"
                        onClick={onSwitchTo90d}
                        className="px-3 py-1 rounded-lg text-xs font-bold cursor-pointer border transition-colors"
                        style={{
                            borderColor: 'var(--sf-accent)',
                            color: 'var(--sf-accent)',
                            background: 'var(--sf-accent-soft)',
                        }}
                    >
                        View historical 90d logs →
                    </button>
                )}
            </div>
        )
    }

    const visible = fitActive && activeDays.length < days.length ? activeDays : days

    if (mode === 'energy') {
        const w = 620
        const h = 178
        const padL = 10
        const padR = 10
        const padT = 18
        const padB = 12
        const maxKwh = Math.max(1, ...visible.map(d => d.estimatedEnergyKwh))
        const avgKwh = activeDays.reduce((s, d) => s + d.estimatedEnergyKwh, 0) / activeDays.length
        const xFor = (i: number) =>
            visible.length > 1 ? padL + (i / (visible.length - 1)) * (w - padL - padR) : w / 2
        const yFor = (v: number) => h - padB - (v / (maxKwh * 1.12)) * (h - padT - padB)

        const linePath = visible
            .map((d, i) => `${i === 0 ? 'M' : 'L'}${xFor(i).toFixed(1)},${yFor(d.estimatedEnergyKwh).toFixed(1)}`)
            .join(' ')
        const areaPath =
            visible.length >= 2
                ? `${linePath} L${xFor(visible.length - 1).toFixed(1)},${(h - padB).toFixed(1)} L${xFor(0).toFixed(1)},${(h - padB).toFixed(1)} Z`
                : ''
        const avgY = yFor(avgKwh)

        return (
            <div className="space-y-2" onMouseLeave={() => onHover(null)}>
                <div className="h-[180px] w-full">
                    <svg viewBox={`0 0 ${w} ${h}`} preserveAspectRatio="xMidYMid meet" className="w-full h-full overflow-visible">
                        <defs>
                            <linearGradient id="sf-kwh-area" x1="0" y1="0" x2="0" y2="1">
                                <stop offset="0%" stopColor="#3b82f6" stopOpacity="0.30" />
                                <stop offset="100%" stopColor="#3b82f6" stopOpacity="0.02" />
                            </linearGradient>
                        </defs>

                        {[0.25, 0.5, 0.75, 1].map(frac => {
                            const y = padT + (1 - frac) * (h - padT - padB)
                            return (
                                <line
                                    key={frac}
                                    x1={padL}
                                    x2={w - padR}
                                    y1={y}
                                    y2={y}
                                    stroke="var(--sf-border)"
                                    strokeDasharray="3 3"
                                    strokeWidth="1"
                                />
                            )
                        })}

                        {/* Average daily kWh line */}
                        <line
                            x1={padL}
                            x2={w - padR}
                            y1={avgY}
                            y2={avgY}
                            stroke="#f59e0b"
                            strokeDasharray="5 4"
                            strokeWidth="1.4"
                            opacity="0.8"
                        />
                        <text x={w - padR - 2} y={avgY - 4} textAnchor="end" fontSize="9.5" fontWeight="700" fill="#f59e0b">
                            avg {avgKwh.toFixed(0)} kWh/day
                        </text>

                        {areaPath && <path d={areaPath} fill="url(#sf-kwh-area)" />}
                        {visible.length >= 2 && (
                            <path
                                d={linePath}
                                fill="none"
                                stroke="#3b82f6"
                                strokeWidth="2.4"
                                strokeLinecap="round"
                                strokeLinejoin="round"
                                vectorEffect="non-scaling-stroke"
                            />
                        )}

                        {visible.map((pt, idx) => {
                            const cx = xFor(idx)
                            const cy = yFor(pt.estimatedEnergyKwh)
                            const isHovered = hovered?.dateUtc === pt.dateUtc
                            const hitW = visible.length > 1 ? Math.max(12, (w - padL - padR) / visible.length) : 40
                            return (
                                <g key={pt.dateUtc} onMouseEnter={() => onHover(pt)} className="cursor-pointer">
                                    {isHovered && (
                                        <line
                                            x1={cx}
                                            x2={cx}
                                            y1={padT - 4}
                                            y2={h - padB}
                                            stroke="var(--sf-border-strong)"
                                            strokeDasharray="2 2"
                                            strokeWidth="1"
                                        />
                                    )}
                                    <rect x={cx - hitW / 2} y={0} width={hitW} height={h} fill="transparent" />
                                    {pt.estimatedEnergyKwh > 0 && (
                                        <circle
                                            cx={cx}
                                            cy={cy}
                                            r={isHovered ? 5 : 3.2}
                                            fill="#3b82f6"
                                            stroke="var(--sf-surface)"
                                            strokeWidth="2"
                                        />
                                    )}
                                </g>
                            )
                        })}
                    </svg>
                </div>

                <div className="flex items-center justify-between text-[10.5px] sf-ops-num px-1" style={{ color: 'var(--sf-muted)' }}>
                    <span>{visible[0]?.label}</span>
                    <span>
                        {visible.length > 2 ? visible[Math.floor(visible.length / 2)]?.label : ''}
                    </span>
                    <span>{visible[visible.length - 1]?.label}</span>
                </div>
            </div>
        )
    }

    // Produced units/day stacked bars (Good + Scrap) with average line
    const maxUnits = Math.max(1, ...visible.map(d => d.goodParts + d.defectiveParts))
    const avgUnits = Math.round(activeDays.reduce((s, d) => s + d.goodParts, 0) / activeDays.length)

    return (
        <div className="relative h-[208px] flex flex-col justify-end" onMouseLeave={() => onHover(null)}>
            {avgUnits > 0 && (
                <div
                    className="pointer-events-none absolute left-0 right-0 border-t border-dashed z-10 flex justify-end"
                    style={{
                        bottom: `${Math.min(90, Math.max(14, (avgUnits / maxUnits) * 82 + 12))}%`,
                        borderColor: 'var(--sf-muted)',
                        opacity: 0.55,
                    }}
                >
                    <span
                        className="sf-ops-num text-[9.5px] font-bold px-1.5 -mt-3.5 rounded"
                        style={{ background: 'var(--sf-surface)', color: 'var(--sf-muted)' }}
                    >
                        avg {formatCompact(avgUnits)}/day
                    </span>
                </div>
            )}

            <div className="flex items-end gap-1.5 h-[180px] pt-3">
                {visible.map((day, idx) => {
                    const total = day.goodParts + day.defectiveParts
                    const goodPct = (day.goodParts / maxUnits) * 100
                    const scrapPct = (day.defectiveParts / maxUnits) * 100
                    const isHovered = hovered?.dateUtc === day.dateUtc
                    return (
                        <div
                            key={day.dateUtc}
                            onMouseEnter={() => onHover(day)}
                            className="flex-1 h-full flex flex-col justify-end items-center gap-1.5 cursor-default"
                        >
                            <div className="w-full flex-1 flex flex-col justify-end max-w-[36px]">
                                {total === 0 ? (
                                    <div
                                        className="w-full h-[3px] rounded-full opacity-30"
                                        style={{ background: 'var(--sf-border-strong)' }}
                                    />
                                ) : (
                                    <>
                                        {day.defectiveParts > 0 && (
                                            <div
                                                className="w-full rounded-t-[4px] transition-opacity"
                                                style={{
                                                    height: `${Math.max(4, scrapPct)}%`,
                                                    background: 'var(--sf-error)',
                                                    opacity: hovered && !isHovered ? 0.42 : 0.92,
                                                }}
                                            />
                                        )}
                                        <div
                                            className={`w-full ${day.defectiveParts === 0 ? 'rounded-t-[4px]' : ''} rounded-b-[2px] transition-opacity`}
                                            style={{
                                                height: `${Math.max(8, goodPct)}%`,
                                                background: 'var(--sf-running)',
                                                opacity: hovered && !isHovered ? 0.42 : 0.88,
                                            }}
                                        />
                                    </>
                                )}
                            </div>
                            <span
                                className="text-[9.5px] sf-ops-num leading-none truncate max-w-full"
                                style={{
                                    color: isHovered ? 'var(--sf-text)' : 'var(--sf-muted)',
                                    fontWeight: isHovered ? 700 : 500,
                                }}
                            >
                                {visible.length <= 12 || idx % Math.ceil(visible.length / 8) === 0 ? day.label : ''}
                            </span>
                        </div>
                    )
                })}
            </div>
        </div>
    )
}

/** 2. Mechanical Wear vs Operating Hours 2D Scatter Plot */
function WearVsHoursScatter({
    points,
    hovered,
    onHover,
    onSelectMachine,
}: {
    points: AnalyticsWearPoint[]
    hovered: AnalyticsWearPoint | null
    onHover: (pt: AnalyticsWearPoint | null) => void
    onSelectMachine: (machineId: string) => void
}) {
    if (points.length === 0) {
        return (
            <div
                className="h-[224px] flex items-center justify-center text-xs rounded-xl border border-dashed"
                style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}
            >
                No active machines in selected hall.
            </div>
        )
    }

    const w = 560
    const h = 216
    const padL = 40
    const padR = 24
    const padT = 18
    const padB = 28

    const maxHours = Math.max(8_000, Math.ceil((Math.max(...points.map(p => p.operatingHours)) * 1.1) / 1000) * 1000)
    const maxProduced = Math.max(1, ...points.map(p => p.totalProduced))

    const xFor = (hrs: number) => padL + (Math.min(maxHours, hrs) / maxHours) * (w - padL - padR)
    const yFor = (wear: number) => h - padB - (Math.max(0, Math.min(100, wear)) / 100) * (h - padT - padB)
    const radiusFor = (p: AnalyticsWearPoint) =>
        p.totalProduced > 0 ? 6 + Math.sqrt(p.totalProduced / maxProduced) * 7.5 : 6

    const wearColor = (wear: number) => {
        if (wear >= 70) return '#ef4444'
        if (wear >= 45) return '#f59e0b'
        return '#10b981'
    }

    const serviceThresholdY = yFor(70)
    const overhaulX = xFor(Math.min(maxHours, 8_000))

    return (
        <div className="space-y-1.5" onMouseLeave={() => onHover(null)}>
            <div className="h-[216px] w-full">
                <svg viewBox={`0 0 ${w} ${h}`} preserveAspectRatio="xMidYMid meet" className="w-full h-full">
                    {/* Service Due zone shading (>70% wear) */}
                    <rect
                        x={padL}
                        y={padT}
                        width={w - padL - padR}
                        height={Math.max(0, serviceThresholdY - padT)}
                        fill="#ef4444"
                        opacity="0.06"
                    />

                    {/* Horizontal % grid lines */}
                    {[25, 50, 70, 100].map(pct => {
                        const y = yFor(pct)
                        const isThresh = pct === 70
                        return (
                            <g key={pct}>
                                <line
                                    x1={padL}
                                    x2={w - padR}
                                    y1={y}
                                    y2={y}
                                    stroke={isThresh ? 'var(--sf-error)' : 'var(--sf-border)'}
                                    strokeDasharray={isThresh ? '5 4' : '3 3'}
                                    strokeWidth={isThresh ? 1.2 : 1}
                                    opacity={isThresh ? 0.65 : 1}
                                />
                                <text
                                    x={padL - 6}
                                    y={y + 3}
                                    textAnchor="end"
                                    fontSize="9.5"
                                    fill={isThresh ? 'var(--sf-error)' : 'var(--sf-muted)'}
                                    fontWeight={isThresh ? '700' : '400'}
                                >
                                    {pct}%
                                </text>
                            </g>
                        )
                    })}

                    {/* Reference linear overhaul diagonal (0h -> 0%, 8000h -> 100%) */}
                    <line
                        x1={xFor(0)}
                        y1={yFor(0)}
                        x2={overhaulX}
                        y2={yFor(100)}
                        stroke="var(--sf-border-strong)"
                        strokeDasharray="4 4"
                        strokeWidth="1"
                        opacity="0.7"
                    />

                    {/* Zone annotations */}
                    <text x={w - padR - 4} y={padT + 11} textAnchor="end" fontSize="9" fontWeight="700" fill="var(--sf-error)" opacity="0.8">
                        SERVICE DUE (&gt;70% WEAR)
                    </text>
                    <text x={padL + 6} y={h - padB - 6} textAnchor="start" fontSize="9" fontWeight="600" fill="var(--sf-running)" opacity="0.8">
                        HEALTHY LIFECYCLE
                    </text>

                    {/* X axis hour ticks */}
                    {[0, 0.25, 0.5, 0.75, 1].map(f => {
                        const val = Math.round(maxHours * f)
                        return (
                            <text key={f} x={xFor(val)} y={h - 8} textAnchor="middle" fontSize="9.5" fill="var(--sf-muted)">
                                {val === 0 ? '0h' : `${(val / 1000).toFixed(val % 1000 === 0 ? 0 : 1)}k h`}
                            </text>
                        )
                    })}

                    {/* Y axis label */}
                    <text
                        x={11}
                        y={h / 2}
                        textAnchor="middle"
                        fontSize="9.5"
                        fontWeight="600"
                        fill="var(--sf-muted)"
                        transform={`rotate(-90 11 ${h / 2})`}
                    >
                        Wear (%)
                    </text>

                    {/* Machine points */}
                    {[...points]
                        .sort((a, b) => b.totalProduced - a.totalProduced)
                        .map(pt => {
                            const cx = xFor(pt.operatingHours)
                            const cy = yFor(pt.wearPercent)
                            const r = radiusFor(pt)
                            const color = wearColor(pt.wearPercent)
                            const isActive = hovered?.machineId === pt.machineId
                            const isDimmed = hovered !== null && !isActive
                            return (
                                <g
                                    key={pt.machineId}
                                    onMouseEnter={() => onHover(pt)}
                                    onClick={() => onSelectMachine(pt.machineId)}
                                    className="cursor-pointer"
                                >
                                    <circle
                                        cx={cx}
                                        cy={cy}
                                        r={isActive ? r + 2.5 : r}
                                        fill={color}
                                        fillOpacity={isDimmed ? 0.22 : isActive ? 0.92 : 0.66}
                                        stroke={color}
                                        strokeWidth={isActive ? 2.5 : 1.5}
                                        className="transition-all duration-150"
                                    />
                                    {isActive && (
                                        <text
                                            x={cx}
                                            y={cy - r - 6}
                                            textAnchor="middle"
                                            fontSize="10"
                                            fontWeight="700"
                                            fill="var(--sf-text)"
                                        >
                                            {pt.serialNumber ?? pt.machineName}
                                        </text>
                                    )}
                                </g>
                            )
                        })}
                </svg>
            </div>
            <div className="flex items-center justify-between flex-wrap gap-2 text-[10.5px] px-1" style={{ color: 'var(--sf-muted)' }}>
                <span>Bubble size = cumulative produced · click dot to inspect asset</span>
                <div className="flex items-center gap-3">
                    <span className="inline-flex items-center gap-1"><span className="w-2 h-2 rounded-full bg-emerald-500" />&lt;45%</span>
                    <span className="inline-flex items-center gap-1"><span className="w-2 h-2 rounded-full bg-amber-500" />45–70%</span>
                    <span className="inline-flex items-center gap-1"><span className="w-2 h-2 rounded-full bg-red-500" />&gt;70% Due</span>
                </div>
            </div>
        </div>
    )
}

/** 3. 7x24 Fault Intensity Heatmap */
function FaultHeatmapChart({
    cells,
    hovered,
    onHover,
}: {
    cells: AnalyticsHeatmapCell[]
    hovered: AnalyticsHeatmapCell | null
    onHover: (cell: AnalyticsHeatmapCell | null) => void
}) {
    const { grid, maxCount, peakCell } = useMemo(() => {
        const map = new Map<string, number>()
        let max = 0
        let peak: AnalyticsHeatmapCell | null = null
        for (const c of cells) {
            map.set(`${c.dayOfWeek}-${c.hour}`, c.count)
            if (c.count > max) {
                max = c.count
                peak = c
            }
        }
        return { grid: map, maxCount: max, peakCell: peak }
    }, [cells])

    const cellColor = (count: number) => {
        if (count <= 0 || maxCount <= 0) return 'var(--sf-surface-2)'
        const ratio = Math.pow(count / maxCount, 0.55)
        if (ratio < 0.25) return 'rgba(59, 130, 246, 0.28)'
        if (ratio < 0.5) return 'rgba(59, 130, 246, 0.62)'
        if (ratio < 0.78) return 'rgba(245, 158, 11, 0.80)'
        return 'rgba(239, 68, 68, 0.90)'
    }

    return (
        <div className="space-y-2" onMouseLeave={() => onHover(null)}>
            <div className="space-y-1">
                {DAY_LABELS.map((dayName, dayIdx) => (
                    <div key={dayName} className="grid grid-cols-[28px_repeat(24,minmax(0,1fr))] gap-[3px] items-center">
                        <span className="text-[10px] font-semibold sf-ops-num" style={{ color: 'var(--sf-muted)' }}>
                            {dayName}
                        </span>
                        {Array.from({ length: 24 }, (_, hour) => {
                            const count = grid.get(`${dayIdx}-${hour}`) ?? 0
                            const isActive = hovered?.dayOfWeek === dayIdx && hovered?.hour === hour
                            return (
                                <div
                                    key={hour}
                                    onMouseEnter={() => onHover({ dayOfWeek: dayIdx, hour, count })}
                                    className="h-[19px] rounded-[4px] transition-transform duration-100 cursor-default"
                                    style={{
                                        background: cellColor(count),
                                        outline: isActive ? '1.5px solid var(--sf-text)' : 'none',
                                        transform: isActive ? 'scale(1.14)' : 'none',
                                    }}
                                />
                            )
                        })}
                    </div>
                ))}
            </div>

            <div className="grid grid-cols-[28px_1fr] items-center pt-0.5">
                <span />
                <div className="flex items-center justify-between text-[9.5px] sf-ops-num" style={{ color: 'var(--sf-muted)' }}>
                    <span>00h</span>
                    <span>06h</span>
                    <span>12h</span>
                    <span>18h</span>
                    <span>23h</span>
                </div>
            </div>

            <div className="flex items-center justify-between gap-2 text-[10.5px] pt-1" style={{ color: 'var(--sf-muted)' }}>
                <span className="sf-ops-num truncate">
                    {peakCell && peakCell.count > 0
                        ? `Peak: ${DAY_LABELS[peakCell.dayOfWeek]} ${String(peakCell.hour).padStart(2, '0')}:00 (${formatCompact(peakCell.count)})`
                        : 'No hourly fault clusters'}
                </span>
                <div className="flex items-center gap-1 shrink-0">
                    <span>Low</span>
                    {[
                        'var(--sf-surface-2)',
                        'rgba(59, 130, 246, 0.28)',
                        'rgba(59, 130, 246, 0.62)',
                        'rgba(245, 158, 11, 0.80)',
                        'rgba(239, 68, 68, 0.90)',
                    ].map((bg, i) => (
                        <span key={i} className="w-3 h-2.5 rounded-[3px]" style={{ background: bg }} />
                    ))}
                    <span>High</span>
                </div>
            </div>
        </div>
    )
}

/** Prominent 80x80 circular OEE gauge filling its executive ribbon slot */
function MiniOeePie({ oee, hasLogs }: { oee: number; hasLogs: boolean }) {
    const clamped = Math.max(0, Math.min(100, oee))
    const r = 32.5
    const c = 2 * Math.PI * r
    const dash = hasLogs ? (clamped / 100) * c : 0
    const tone = oeeTone(clamped)

    return (
        <div className="relative w-20 h-20 -my-1 shrink-0 flex items-center justify-center">
            <svg viewBox="0 0 80 80" className="w-full h-full -rotate-90">
                <circle
                    cx="40"
                    cy="40"
                    r={r}
                    fill={hasLogs ? tone.bg : 'var(--sf-surface-2)'}
                    stroke="var(--sf-border)"
                    strokeWidth="7.5"
                    strokeDasharray={hasLogs ? undefined : '4 4'}
                />
                {hasLogs && (
                    <circle
                        cx="40"
                        cy="40"
                        r={r}
                        fill="none"
                        stroke={tone.fg}
                        strokeWidth="7.5"
                        strokeLinecap="round"
                        strokeDasharray={`${dash} ${c}`}
                        className="transition-all duration-500"
                    />
                )}
            </svg>
            <span
                className="absolute inset-0 flex items-center justify-center sf-ops-num text-[14px] font-extrabold leading-none"
                style={{ color: hasLogs ? 'var(--sf-text)' : 'var(--sf-muted)' }}
            >
                {hasLogs ? (clamped >= 99.5 ? '100%' : `${clamped.toFixed(1)}%`) : '—'}
            </span>
        </div>
    )
}

/** 4. Concentric Multi-Ring OEE Gauge (Availability / Performance / Quality) */
function OeeConcentricRings({
    oee,
    availability,
    performance,
    quality,
    hasLogs,
}: {
    oee: number
    availability: number
    performance: number
    quality: number
    hasLogs: boolean
}) {
    const rings = [
        { label: 'A', pct: availability, r: 50, color: '#3b82f6' },
        { label: 'P', pct: performance, r: 40, color: '#f59e0b' },
        { label: 'Q', pct: quality, r: 30, color: '#10b981' },
    ]
    return (
        <div className="relative w-[132px] h-[132px] shrink-0 flex items-center justify-center">
            <svg viewBox="0 0 120 120" className="w-full h-full -rotate-90">
                {rings.map(ring => {
                    const c = 2 * Math.PI * ring.r
                    const dash = hasLogs ? (Math.max(0, Math.min(100, ring.pct)) / 100) * c : 0
                    return (
                        <g key={ring.label}>
                            <circle cx="60" cy="60" r={ring.r} fill="none" stroke="var(--sf-border)" strokeWidth="6.5" opacity="0.65" />
                            {hasLogs && (
                                <circle
                                    cx="60"
                                    cy="60"
                                    r={ring.r}
                                    fill="none"
                                    stroke={ring.color}
                                    strokeWidth="6.5"
                                    strokeLinecap="round"
                                    strokeDasharray={`${dash} ${c}`}
                                    className="transition-all duration-500"
                                />
                            )}
                        </g>
                    )
                })}
            </svg>
            <div className="absolute inset-0 flex flex-col items-center justify-center pointer-events-none">
                <span className="sf-ops-num text-base font-extrabold leading-none">
                    {hasLogs ? `${oee.toFixed(0)}%` : '—'}
                </span>
                <span className="text-[9px] font-bold uppercase tracking-wider mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                    OEE
                </span>
            </div>
        </div>
    )
}

function predictiveScoreTone(score: number): { fg: string; bg: string } {
    if (score >= 75) return { fg: 'var(--sf-running)', bg: 'var(--sf-running-bg)' }
    if (score >= 50) return { fg: 'var(--sf-warning)', bg: 'var(--sf-warning-bg)' }
    return { fg: 'var(--sf-error)', bg: 'var(--sf-error-bg)' }
}

function formatRul(hours: number): string {
    if (hours >= 240) return `${Math.round(hours / 24)}d`
    return `${hours}h`
}

function MiniHealthRing({ score, size = 40 }: { score: number; size?: number }) {
    const clamped = Math.max(0, Math.min(100, score))
    const r = 18
    const c = 2 * Math.PI * r
    const dash = (clamped / 100) * c
    const tone = predictiveScoreTone(clamped)
    return (
        <div className="relative shrink-0 flex items-center justify-center" style={{ width: size, height: size }}>
            <svg viewBox="0 0 46 46" className="w-full h-full -rotate-90">
                <circle cx="23" cy="23" r={r} fill={tone.bg} stroke="var(--sf-border)" strokeWidth="5" />
                <circle
                    cx="23"
                    cy="23"
                    r={r}
                    fill="none"
                    stroke={tone.fg}
                    strokeWidth="5"
                    strokeLinecap="round"
                    strokeDasharray={`${dash} ${c}`}
                    className="transition-all duration-500"
                />
            </svg>
            <span className="absolute inset-0 flex items-center justify-center sf-ops-num text-[11px] font-extrabold">
                {clamped}
            </span>
        </div>
    )
}

export default function AnalyticsPage() {
    const navigate = useNavigate()
    const { user } = useAuth()
    const { halls, selectedHallId, setSelectedHallId, isLoadingHalls } = useFactory()
    const navigation = useContext(NavigationContext)
    const isSuperAdmin = user?.role === 'SuperAdmin'

    const { theme, toggleTheme } = useTheme()

    const [range, setRange] = useState<AnalyticsRange>('30d')
    const [primaryMode, setPrimaryMode] = useState<'energy' | 'produced'>('energy')
    const [fitActiveDays, setFitActiveDays] = useState(true)

    const [data, setData] = useState<AnalyticsOverview | null>(null)
    const [loading, setLoading] = useState(true)
    const [refreshing, setRefreshing] = useState(false)
    const [rangeRefreshing, setRangeRefreshing] = useState(false)
    const [exporting, setExporting] = useState(false)
    const [error, setError] = useState<string | null>(null)

    const [hoveredMainDay, setHoveredMainDay] = useState<AnalyticsDailyTrend | null>(null)
    const [hoveredFaultDay, setHoveredFaultDay] = useState<AnalyticsDailyTrend | null>(null)
    const [hoveredHeatCell, setHoveredHeatCell] = useState<AnalyticsHeatmapCell | null>(null)
    const [hoveredWear, setHoveredWear] = useState<AnalyticsWearPoint | null>(null)
    const [predictive, setPredictive] = useState<PredictiveHealthOverview | null>(null)
    const [loadingPredictive, setLoadingPredictive] = useState(true)
    const [recalculatingPredictive, setRecalculatingPredictive] = useState(false)
    const [schedulingWoId, setSchedulingWoId] = useState<string | null>(null)
    const [hoveredPredictive, setHoveredPredictive] = useState<PredictiveMachineItem | null>(null)
    const [predictiveFilter, setPredictiveFilter] = useState<PredictiveRiskLevel | 'All'>('All')
    const [toast, setToast] = useState<string | null>(null)

    const toastTimerRef = useRef<number | null>(null)
    const spinTimerRef = useRef<number | null>(null)
    const rangeChangeRef = useRef(false)

    const showToast = (message: string) => {
        setToast(message)
        if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current)
        toastTimerRef.current = window.setTimeout(() => setToast(null), 3500)
    }

    useEffect(() => {
        return () => {
            if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current)
            if (spinTimerRef.current) window.clearTimeout(spinTimerRef.current)
        }
    }, [])

    const handleRangeChange = (next: AnalyticsRange) => {
        if (next === range) return
        rangeChangeRef.current = true
        setRangeRefreshing(true)
        if (spinTimerRef.current) window.clearTimeout(spinTimerRef.current)
        setRange(next)
    }

    const loadAnalytics = useCallback(
        async (signal?: AbortSignal, silent = false, forceRefresh = false) => {
            const startedAt = Date.now()
            if (silent) setRefreshing(true)
            else setLoading(prev => prev || !data)

            try {
                const res = await fetchAnalyticsOverview(
                    range,
                    isSuperAdmin ? selectedHallId : null,
                    signal,
                    forceRefresh,
                )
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
                        const remaining = Math.max(0, 300 - (Date.now() - startedAt))
                        if (spinTimerRef.current) window.clearTimeout(spinTimerRef.current)
                        spinTimerRef.current = window.setTimeout(() => setRangeRefreshing(false), remaining)
                    }
                }
            }
        },
        [range, isSuperAdmin, selectedHallId],
    )

    useEffect(() => {
        const controller = new AbortController()
        void loadAnalytics(controller.signal, Boolean(data), false)
        return () => controller.abort()
    }, [loadAnalytics])

    const loadPredictive = useCallback(
        async (signal?: AbortSignal) => {
            setLoadingPredictive(prev => prev || !predictive)
            try {
                const res = await fetchPredictiveHealth(isSuperAdmin ? selectedHallId : null, signal)
                if (!signal?.aborted) setPredictive(res)
            } catch {
                // Keep main analytics responsive even if predictive call fails
            } finally {
                if (!signal?.aborted) setLoadingPredictive(false)
            }
        },
        [isSuperAdmin, selectedHallId],
    )

    useEffect(() => {
        const controller = new AbortController()
        void loadPredictive(controller.signal)
        return () => controller.abort()
    }, [loadPredictive])

    const handleSavePredictiveSnapshot = async () => {
        setRecalculatingPredictive(true)
        try {
            const res = await recalculatePredictiveHealth(isSuperAdmin ? selectedHallId : null)
            setPredictive(res)
            showToast(`Saved ${res.machines.length} predictive health snapshots`)
        } catch (err) {
            showToast(simulationError(err))
        } finally {
            setRecalculatingPredictive(false)
        }
    }

    const handleSchedulePredictiveWo = async (item: PredictiveMachineItem) => {
        setSchedulingWoId(item.machineId)
        try {
            const created = await dispatchDashboardWorkOrder(
                item.machineId,
                `Predictive Service: ${item.predictedFailureComponent} (Health ${item.healthScore}/100, RUL ~${formatRul(item.remainingUsefulLifeHours)})`,
                item.riskLevel === 'Critical' ? 'Critical' : 'Predictive',
            )
            showToast(`Scheduled ${created.ticketNumber} for ${item.machineName}`)
            await loadPredictive()
        } catch (err) {
            showToast(simulationError(err))
        } finally {
            setSchedulingWoId(null)
        }
    }

    const handleExportCsv = async () => {
        setExporting(true)
        try {
            const fileName = await downloadAnalyticsCsv(range, isSuperAdmin ? selectedHallId : null)
            showToast(`Exported ${fileName}`)
        } catch (err) {
            showToast(simulationError(err))
        } finally {
            setExporting(false)
        }
    }

    const hallOptions = isSuperAdmin
        ? [{ value: null, label: 'All Factory Halls' }, ...halls.map(h => ({ value: h.id, label: h.name }))]
        : halls.map(h => ({ value: h.id, label: h.name }))
    const assignedHall = halls.find(h => h.id === (selectedHallId ?? user?.factoryHallId))
    const showHallPills = isSuperAdmin && halls.length > 0 && halls.length <= 3
    const showingAllHalls = isSuperAdmin && !selectedHallId

    const allTrends = data?.dailyTrends ?? []
    const activeFaultDays = useMemo(
        () => allTrends.filter(d => d.warningIncidents > 0 || d.criticalIncidents > 0),
        [allTrends],
    )
    const visibleFaultDays =
        fitActiveDays && activeFaultDays.length > 0 && activeFaultDays.length < allTrends.length
            ? activeFaultDays
            : allTrends
    const maxDailyFaults = Math.max(1, ...visibleFaultDays.map(d => d.warningIncidents + d.criticalIncidents))
    const avgDailyFaults =
        activeFaultDays.length > 0
            ? Math.round(
                  activeFaultDays.reduce((s, d) => s + d.warningIncidents + d.criticalIncidents, 0) /
                      activeFaultDays.length,
              )
            : 0

    const lines = data?.productionLines ?? []
    const maxLineFinished = Math.max(1, ...lines.map(l => l.finishedUnitsAllTime))

    const categories = data?.categories ?? []
    const totalCategoryKwh = Math.max(0.1, categories.reduce((s, c) => s + c.estimatedEnergyKwh, 0))
    const maxCategoryKwh = Math.max(1, ...categories.map(c => c.estimatedEnergyKwh))

    const shifts = data?.shifts ?? []
    const maxShiftOutput = Math.max(1, ...shifts.map(s => s.goodParts))
    const kpis = data?.kpis

    const predictiveMachines = predictive?.machines ?? []
    const filteredPredictiveMachines = useMemo(
        () =>
            predictiveFilter === 'All'
                ? predictiveMachines
                : predictiveMachines.filter(m => m.riskLevel === predictiveFilter),
        [predictiveMachines, predictiveFilter],
    )
    const predictiveComponents = predictive?.componentRisks ?? []
    const maxPredictiveCompCount = Math.max(1, ...predictiveComponents.map(c => c.affectedMachines))
    const predictiveSummary = predictive?.summary

    return (
        <div className="sf-ops-root flex flex-col min-h-full relative" data-theme={theme}>
            <style>{`
                @media print {
                    #app-sidebar, .sf-no-print { display: none !important; }
                    .sf-ops-root { background: #ffffff !important; color: #0f172a !important; }
                    .sf-ops-card { break-inside: avoid; box-shadow: none !important; border-color: #cbd5e1 !important; }
                }
            `}</style>

            {/* Header */}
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
                            className="sf-no-print md:hidden p-1.5 rounded-lg border cursor-pointer"
                            style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}
                            aria-label="Toggle navigation"
                            aria-controls="app-sidebar"
                            aria-expanded={navigation.isOpen}
                        >
                            <Menu className="w-5 h-5" />
                        </button>
                    )}
                    <h1 className="text-base sm:text-lg font-extrabold tracking-tight leading-none truncate">
                        Analytics & Reports
                    </h1>
                </div>

                <div className="sf-no-print flex items-center flex-wrap gap-2">
                    {/* Bounded Range Selector with visible refresh spinner */}
                    <div className="inline-flex items-center gap-1.5">
                        {rangeRefreshing && (
                            <RefreshCw
                                className="w-3.5 h-3.5 animate-spin shrink-0"
                                style={{ color: 'var(--sf-accent)' }}
                                aria-label="Updating analytics period"
                            />
                        )}
                        <div
                            className="inline-flex items-center p-1 rounded-xl border gap-0.5"
                            style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
                            role="group"
                            aria-label="Analytics period"
                        >
                            {RANGE_OPTIONS.map(opt => {
                                const active = range === opt.value
                                return (
                                    <button
                                        key={opt.value}
                                        type="button"
                                        onClick={() => handleRangeChange(opt.value)}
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
                                        {opt.label}
                                    </button>
                                )
                            })}
                        </div>
                    </div>

                    {/* Hall Scope Switcher */}
                    {showHallPills ? (
                        <div
                            className="inline-flex items-center p-1 rounded-xl border gap-0.5"
                            style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
                            role="group"
                            aria-label="Select factory hall"
                        >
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
                                                ? {
                                                      background: 'var(--sf-surface)',
                                                      color: 'var(--sf-accent)',
                                                      boxShadow: '0 1px 2px rgba(15,23,42,0.08)',
                                                  }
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
                            style={{
                                background: 'var(--sf-surface-2)',
                                borderColor: 'var(--sf-border)',
                                color: 'var(--sf-text-2)',
                            }}
                        >
                            <Building2 className="w-3.5 h-3.5" style={{ color: 'var(--sf-muted)' }} />
                            <span className="truncate max-w-[200px]">{shortHallPillName(assignedHall.name)}</span>
                        </span>
                    ) : null}

                    {/* Export CSV + Print / PDF + Force Refresh + Theme */}
                    <button
                        type="button"
                        disabled={exporting || !data}
                        onClick={() => void handleExportCsv()}
                        className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold shadow-sm transition-colors cursor-pointer disabled:opacity-50"
                        title="Download CSV report for selected period and hall"
                    >
                        <Download className="w-3.5 h-3.5" />
                        <span>{exporting ? 'Exporting…' : 'Export CSV'}</span>
                    </button>

                    <button
                        type="button"
                        disabled={!data}
                        onClick={() => window.print()}
                        className="inline-flex items-center justify-center p-2 rounded-xl border cursor-pointer transition-all disabled:opacity-50"
                        style={{
                            background: 'var(--sf-surface)',
                            borderColor: 'var(--sf-border)',
                            color: 'var(--sf-text-2)',
                        }}
                        aria-label="Print or save PDF report"
                        title="Print / Save PDF"
                    >
                        <Printer className="w-4 h-4" />
                    </button>

                    <button
                        type="button"
                        disabled={refreshing}
                        onClick={() => {
                            void loadAnalytics(undefined, true, true)
                            void loadPredictive()
                        }}
                        className="inline-flex items-center justify-center p-2 rounded-xl border cursor-pointer transition-all disabled:opacity-50"
                        style={{
                            background: 'var(--sf-surface)',
                            borderColor: 'var(--sf-border)',
                            color: 'var(--sf-text-2)',
                        }}
                        aria-label="Refresh analytics"
                        title="Force live recalculation"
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
                        title={theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme'}
                    >
                        {theme === 'light' ? <Moon className="w-4 h-4" /> : <Sun className="w-4 h-4" />}
                    </button>
                </div>
            </header>

            {/* Main Visual Canvas */}
            <div
                className={`p-2 sm:p-2.5 md:p-3 space-y-3 w-full flex-1 transition-opacity duration-150 ${rangeRefreshing ? 'opacity-65' : 'opacity-100'}`}
            >
                {error && (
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
                        <span className="flex-1">{error}</span>
                        <button
                            type="button"
                            onClick={() => void loadAnalytics(undefined, true, true)}
                            className="font-bold underline cursor-pointer shrink-0"
                        >
                            Retry
                        </button>
                    </div>
                )}

                {!data && loading ? (
                    <div
                        className="sf-ops-card p-10 flex items-center justify-center gap-2.5 text-sm"
                        role="status"
                        style={{ color: 'var(--sf-muted)' }}
                    >
                        <Activity className="w-5 h-5 animate-pulse" style={{ color: 'var(--sf-accent)' }} />
                        <span>Aggregating energy, production output, wear, and reliability…</span>
                    </div>
                ) : kpis ? (
                    <>
                        {/* CLEAR EXECUTIVE METRIC RIBBON (Plant OEE pie first on the left, compact height preserved) */}
                        <section className="sf-ops-card px-4 py-2.5 grid grid-cols-1 sm:grid-cols-2 xl:grid-cols-4 gap-3 divide-y sm:divide-y-0 xl:divide-x divide-slate-500/15">
                            {/* 1. Plant OEE (A x P x Q) with compact circular chart + 3 pillar bars (zero duplicated OEE %) */}
                            <div
                                className="flex items-center gap-3 xl:pr-4 min-w-0"
                                title="OEE = Availability (active operating time vs 8h shift) × Performance (ideal vs actual cycle time) × Quality (good vs total units)"
                            >
                                <MiniOeePie oee={kpis.oeePercent} hasLogs={kpis.hasProductionLogs} />
                                <div className="flex-1 flex flex-col justify-center gap-1.5 min-w-0">
                                    <span className="text-[10px] font-bold uppercase tracking-wider leading-none flex items-center gap-1.5" style={{ color: 'var(--sf-muted)' }}>
                                        <Gauge className="w-3 h-3 text-amber-500 shrink-0" />
                                        <span className="truncate">Plant OEE ({range})</span>
                                    </span>
                                    {kpis.hasProductionLogs ? (
                                        <div className="space-y-1">
                                            {[
                                                {
                                                    key: 'Avail',
                                                    pct: kpis.availabilityPercent,
                                                    color: '#3b82f6',
                                                    tip: 'Availability: active operating time vs planned 8h shift',
                                                },
                                                {
                                                    key: 'Perf',
                                                    pct: kpis.performancePercent,
                                                    color: '#f59e0b',
                                                    tip: 'Performance: actual production pace vs ideal cycle time',
                                                },
                                                {
                                                    key: 'Qual',
                                                    pct: kpis.qualityPercent,
                                                    color: '#10b981',
                                                    tip: 'Quality: good units out of total units produced',
                                                },
                                            ].map(bar => (
                                                <div
                                                    key={bar.key}
                                                    title={`${bar.tip} (${bar.pct.toFixed(1)}%)`}
                                                    className="flex items-center gap-1.5 text-[10px] leading-none"
                                                >
                                                    <span className="w-7 font-semibold shrink-0" style={{ color: 'var(--sf-muted)' }}>
                                                        {bar.key}
                                                    </span>
                                                    <div
                                                        className="flex-1 h-1.5 rounded-full overflow-hidden"
                                                        style={{ background: 'var(--sf-border)' }}
                                                    >
                                                        <div
                                                            className="h-full rounded-full transition-all duration-500"
                                                            style={{
                                                                width: `${Math.max(0, Math.min(100, bar.pct))}%`,
                                                                background: bar.color,
                                                            }}
                                                        />
                                                    </div>
                                                    <span className="sf-ops-num font-bold w-8 text-right shrink-0">
                                                        {bar.pct.toFixed(0)}%
                                                    </span>
                                                </div>
                                            ))}
                                        </div>
                                    ) : (
                                        <>
                                            <div className="flex items-center gap-1.5">
                                                {range !== '90d' ? (
                                                    <button
                                                        type="button"
                                                        onClick={() => handleRangeChange('90d')}
                                                        className="text-xs font-bold cursor-pointer hover:underline"
                                                        style={{ color: 'var(--sf-accent)' }}
                                                    >
                                                        View 90d logs →
                                                    </button>
                                                ) : (
                                                    <span className="text-xs font-semibold" style={{ color: 'var(--sf-muted)' }}>
                                                        No shift logs yet
                                                    </span>
                                                )}
                                            </div>
                                            <span className="text-[10.5px] truncate" style={{ color: 'var(--sf-muted)' }}>
                                                Live shift logging active
                                            </span>
                                        </>
                                    )}
                                </div>
                            </div>

                            {/* 2. Estimated Energy Used (kWh) */}
                            <div
                                className="flex flex-col justify-center gap-0.5 pt-2 sm:pt-0 xl:px-4"
                                title={`Estimated from ${kpis.telemetrySamplesCount.toLocaleString('en-GB')} power readings at ${kpis.sampleIntervalSeconds}s intervals`}
                            >
                                <span className="text-[10.5px] font-bold uppercase tracking-wider flex items-center gap-1.5" style={{ color: 'var(--sf-muted)' }}>
                                    <Zap className="w-3.5 h-3.5 text-blue-500" /> Est. Energy Used ({range})
                                </span>
                                <div className="sf-ops-num text-xl font-extrabold leading-tight">
                                    {kpis.estimatedEnergyKwh > 0 ? formatEnergy(kpis.estimatedEnergyKwh) : '—'}
                                </div>
                                <span className="text-[11px] sf-ops-num" style={{ color: 'var(--sf-muted)' }}>
                                    {kpis.avgMachinePowerKw !== null
                                        ? `Avg ${kpis.avgMachinePowerKw.toFixed(1)} kW draw per active machine`
                                        : 'No power readings in window'}
                                </span>
                            </div>

                            {/* 3. Produced Units (Window + All-Time End-of-Line) */}
                            <div className="flex flex-col justify-center gap-0.5 pt-2 sm:pt-0 xl:px-4">
                                <span className="text-[10.5px] font-bold uppercase tracking-wider flex items-center gap-1.5" style={{ color: 'var(--sf-muted)' }}>
                                    <PackageCheck className="w-3.5 h-3.5 text-emerald-500" />
                                    {kpis.hasProductionLogs ? `Produced (${range})` : 'Finished Line Output'}
                                </span>
                                <div
                                    className="sf-ops-num text-xl font-extrabold leading-tight"
                                    title={
                                        kpis.hasProductionLogs
                                            ? `${kpis.windowGoodParts.toLocaleString('en-GB')} good units in ${range} · ${kpis.allTimeFinishedUnits.toLocaleString('en-GB')} all-time end-of-line units`
                                            : `${kpis.allTimeFinishedUnits.toLocaleString('en-GB')} cumulative finished units from line end stations`
                                    }
                                >
                                    {kpis.hasProductionLogs
                                        ? `${formatCompact(kpis.windowGoodParts)} units`
                                        : `${formatCompact(kpis.allTimeFinishedUnits)} units`}
                                </div>
                                <span className="text-[11px] sf-ops-num" style={{ color: 'var(--sf-muted)' }}>
                                    {kpis.hasProductionLogs
                                        ? `${kpis.scrapRatePercent.toFixed(2)}% scrap · ${formatCompact(kpis.allTimeFinishedUnits)} all-time`
                                        : 'All-time end-of-line · shift logging live'}
                                </span>
                            </div>

                            {/* 4. Incidents & Mean Repair Time */}
                            <div className="flex flex-col justify-center gap-0.5 pt-2 sm:pt-0 xl:pl-4">
                                <span className="text-[10.5px] font-bold uppercase tracking-wider" style={{ color: 'var(--sf-muted)' }}>
                                    Alerts & Avg. Repair ({range})
                                </span>
                                <div className="flex items-baseline gap-2">
                                    <span
                                        className="sf-ops-num text-xl font-extrabold leading-tight"
                                        title={`${kpis.totalIncidentsCount.toLocaleString('en-GB')} total incidents`}
                                    >
                                        {formatCompact(kpis.totalIncidentsCount)}
                                    </span>
                                    <span
                                        className="sf-ops-num text-xs font-bold"
                                        style={{ color: kpis.criticalIncidentsCount > 0 ? 'var(--sf-error)' : 'var(--sf-muted)' }}
                                    >
                                        ({kpis.criticalIncidentsCount} critical)
                                    </span>
                                </div>
                                <span className="text-[11px] sf-ops-num" style={{ color: 'var(--sf-muted)' }}>
                                    {kpis.mttrHours !== null
                                        ? `Avg repair (MTTR): ${kpis.mttrHours.toFixed(1)} h · ${kpis.proactiveMaintenancePercent.toFixed(0)}% PM`
                                        : 'No closed work orders in period'}
                                </span>
                            </div>
                        </section>

                        {/* CHART ROW 1: Daily Energy (kWh) / Daily Produced + Output by Production Line */}
                        <div className="grid grid-cols-1 xl:grid-cols-[minmax(0,1.35fr)_minmax(0,1fr)] gap-3">
                            <section className="sf-ops-card p-5 flex flex-col gap-3">
                                <div className="flex items-start justify-between gap-3 flex-wrap">
                                    <div>
                                        <h2 className="text-xs font-bold uppercase tracking-wider">
                                            {primaryMode === 'energy'
                                                ? 'Daily Energy Consumption (kWh)'
                                                : 'Daily Produced Output (Units)'}
                                        </h2>
                                        <p className="text-xs sf-ops-num mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                            {hoveredMainDay
                                                ? primaryMode === 'energy'
                                                    ? `${hoveredMainDay.label} · ${formatEnergy(hoveredMainDay.estimatedEnergyKwh)} · ${formatCompact(hoveredMainDay.telemetrySamples)} samples`
                                                    : `${hoveredMainDay.label} · ${hoveredMainDay.goodParts.toLocaleString('en-GB')} good · ${hoveredMainDay.defectiveParts} scrap · OEE ${hoveredMainDay.oeePercent.toFixed(1)}%`
                                                : primaryMode === 'energy'
                                                  ? `Total estimated ${formatEnergy(kpis.estimatedEnergyKwh)} across active days in ${range}`
                                                  : 'Good parts (green) vs rejected scrap (red) logged per day'}
                                        </p>
                                    </div>

                                    <div className="sf-no-print flex items-center gap-2">
                                        <button
                                            type="button"
                                            onClick={() => setFitActiveDays(f => !f)}
                                            className="px-2.5 py-1 rounded-lg border text-[11px] font-semibold cursor-pointer"
                                            style={{
                                                background: 'var(--sf-surface-2)',
                                                borderColor: 'var(--sf-border)',
                                                color: 'var(--sf-text-2)',
                                            }}
                                        >
                                            {fitActiveDays ? `Full ${range}` : 'Active days'}
                                        </button>

                                        <div
                                            className="inline-flex items-center p-0.5 rounded-xl border gap-0.5"
                                            style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
                                            role="tablist"
                                        >
                                            {(
                                                [
                                                    { value: 'energy', label: 'Energy (kWh)' },
                                                    { value: 'produced', label: 'Produced' },
                                                ] as const
                                            ).map(tab => {
                                                const active = primaryMode === tab.value
                                                return (
                                                    <button
                                                        key={tab.value}
                                                        type="button"
                                                        role="tab"
                                                        aria-selected={active}
                                                        onClick={() => {
                                                            setPrimaryMode(tab.value)
                                                            setHoveredMainDay(null)
                                                        }}
                                                        className="px-2.5 py-1 rounded-lg text-[11px] font-bold cursor-pointer transition-all"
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
                                </div>

                                <EnergyProductionChart
                                    days={allTrends}
                                    mode={primaryMode}
                                    fitActive={fitActiveDays}
                                    hovered={hoveredMainDay}
                                    onHover={setHoveredMainDay}
                                    onSwitchTo90d={() => handleRangeChange('90d')}
                                    range={range}
                                />
                            </section>

                            {/* Output by Production Line & Product */}
                            <section className="sf-ops-card p-5 flex flex-col justify-between gap-3.5">
                                <h2 className="text-xs font-bold uppercase tracking-wider flex items-center gap-1.5">
                                    <Factory className="w-3.5 h-3.5" style={{ color: 'var(--sf-accent)' }} />
                                    Output by Production Line
                                </h2>

                                {lines.length === 0 ? (
                                    <div className="py-10 text-center text-xs" style={{ color: 'var(--sf-muted)' }}>
                                        No production lines configured in this hall.
                                    </div>
                                ) : (
                                    <div className="space-y-3 flex-1 flex flex-col justify-center">
                                        {lines.map(line => {
                                            const pct = Math.max(
                                                6,
                                                Math.round((line.finishedUnitsAllTime / maxLineFinished) * 100),
                                            )
                                            const st = lineStatusStyle(line.lineStatus)
                                            const lineTooltip = [
                                                line.productName ?? 'Unassigned product',
                                                line.productSku,
                                                showingAllHalls ? shortHallName(line.factoryHallName) : null,
                                            ]
                                                .filter(Boolean)
                                                .join(' · ')
                                            return (
                                                <Link
                                                    key={line.productionLineId}
                                                    to={`/production/${line.productionLineId}`}
                                                    title={`${lineTooltip} — click to open line details`}
                                                    className="block rounded-xl border p-3 space-y-2 transition-all hover:border-blue-500/60 hover:-translate-y-[1px] group"
                                                    style={{
                                                        background: 'var(--sf-surface-2)',
                                                        borderColor: 'var(--sf-border)',
                                                    }}
                                                >
                                                    <div className="flex items-center justify-between gap-2">
                                                        <div className="min-w-0 flex items-center gap-2">
                                                            <span className="text-xs font-bold truncate group-hover:text-blue-500 transition-colors">
                                                                {line.lineName}
                                                            </span>
                                                            <span
                                                                className="text-[10px] font-bold px-1.5 py-0.5 rounded-md shrink-0"
                                                                style={{ background: st.bg, color: st.fg }}
                                                            >
                                                                {line.lineStatus}
                                                            </span>
                                                            <ArrowUpRight
                                                                className="w-3.5 h-3.5 shrink-0 opacity-45 group-hover:opacity-100 group-hover:text-blue-500 transition-all"
                                                            />
                                                        </div>
                                                        <div className="text-right shrink-0">
                                                            <div
                                                                className="sf-ops-num text-sm font-extrabold leading-none"
                                                                title={`${line.finishedUnitsAllTime.toLocaleString('en-GB')} finished end-of-line units (${line.totalStationOpsAllTime.toLocaleString('en-GB')} total station ops)`}
                                                            >
                                                                {line.finishedUnitsAllTime.toLocaleString('en-GB')}
                                                            </div>
                                                            <div className="text-[10px] mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                                                finished units
                                                            </div>
                                                        </div>
                                                    </div>

                                                    {/* Proportional output bar */}
                                                    <div className="h-2 w-full rounded-full overflow-hidden" style={{ background: 'var(--sf-border)' }}>
                                                        <div
                                                            className="h-full rounded-full transition-all duration-500"
                                                            style={{
                                                                width: `${pct}%`,
                                                                background: 'var(--sf-running)',
                                                            }}
                                                        />
                                                    </div>

                                                    {/* Bottleneck + Window OEE + Energy */}
                                                    <div className="flex items-center justify-between flex-wrap gap-x-3 gap-y-1 text-[10.5px] sf-ops-num" style={{ color: 'var(--sf-muted)' }}>
                                                        <span className="truncate max-w-[230px]" title={line.bottleneckMachineName ?? undefined}>
                                                            {line.bottleneckMachineName
                                                                ? `Bottleneck: ${line.bottleneckMachineName} (${line.bottleneckCycleSeconds.toFixed(1)}s)`
                                                                : `${line.stationCount} stations`}
                                                        </span>
                                                        <span className="flex items-center gap-2 shrink-0">
                                                            {line.windowGoodParts > 0 && (
                                                                <span className="font-semibold" style={{ color: 'var(--sf-text-2)' }}>
                                                                    +{formatCompact(line.windowGoodParts)} ({range})
                                                                </span>
                                                            )}
                                                            <span>{formatEnergy(line.estimatedEnergyKwh)}</span>
                                                        </span>
                                                    </div>
                                                </Link>
                                            )
                                        })}
                                    </div>
                                )}
                            </section>
                        </div>

                        {/* CHART ROW 2: Wear vs Operating Hours Scatter + 7x24 Fault Heatmap */}
                        <div className="grid grid-cols-1 xl:grid-cols-[minmax(0,1.25fr)_minmax(0,1fr)] gap-3">
                            <section className="sf-ops-card p-5 flex flex-col gap-3">
                                <div>
                                    <h2 className="text-xs font-bold uppercase tracking-wider">
                                        Mechanical Wear vs. Operating Hours
                                    </h2>
                                    <p className="text-xs sf-ops-num mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                        {hoveredWear
                                            ? `${hoveredWear.machineName} · ${hoveredWear.operatingHours.toLocaleString('en-GB')} h · ${hoveredWear.wearPercent.toFixed(1)}% wear (${hoveredWear.wearSource}) · ${hoveredWear.totalProduced.toLocaleString('en-GB')} produced`
                                            : 'Live simulation wear when active; otherwise service-interval wear (8,000h overhaul cycle + critical faults)'}
                                    </p>
                                </div>

                                <WearVsHoursScatter
                                    points={data.wearProfiles}
                                    hovered={hoveredWear}
                                    onHover={setHoveredWear}
                                    onSelectMachine={id => navigate(`/machines/${id}`)}
                                />
                            </section>

                            <section className="sf-ops-card p-5 flex flex-col justify-between gap-3">
                                <div>
                                    <h2 className="text-xs font-bold uppercase tracking-wider">
                                        7×24 Fault Intensity Heatmap
                                    </h2>
                                    <p className="text-xs sf-ops-num mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                        {hoveredHeatCell
                                            ? `${DAY_LABELS[hoveredHeatCell.dayOfWeek]} ${String(hoveredHeatCell.hour).padStart(2, '0')}:00–${String((hoveredHeatCell.hour + 1) % 24).padStart(2, '0')}:00 · ${hoveredHeatCell.count.toLocaleString('en-GB')} incidents`
                                            : 'Incident clustering by weekday and hour (UTC)'}
                                    </p>
                                </div>
                                <FaultHeatmapChart
                                    cells={data.faultHeatmap}
                                    hovered={hoveredHeatCell}
                                    onHover={setHoveredHeatCell}
                                />
                            </section>
                        </div>

                        {/* CHART ROW 3: Daily Fault Breakdown + Energy by Category Lollipop + OEE Rings & Shift Yield */}
                        <div className="grid grid-cols-1 lg:grid-cols-2 xl:grid-cols-3 gap-3">
                            {/* 5. Stacked Daily Fault Breakdown */}
                            <section className="sf-ops-card p-5 flex flex-col justify-between gap-3">
                                <div>
                                    <h2 className="text-xs font-bold uppercase tracking-wider">
                                        Daily Fault Breakdown
                                    </h2>
                                    <p className="text-[11px] sf-ops-num mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                        {hoveredFaultDay
                                            ? `${hoveredFaultDay.label} · ${hoveredFaultDay.warningIncidents.toLocaleString('en-GB')} warn · ${hoveredFaultDay.criticalIncidents.toLocaleString('en-GB')} crit`
                                            : `Avg ${formatCompact(avgDailyFaults)} alerts / active day · Warning vs Critical`}
                                    </p>
                                </div>

                                {activeFaultDays.length === 0 ? (
                                    <div
                                        className="h-[188px] flex items-center justify-center text-xs rounded-xl border border-dashed"
                                        style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}
                                    >
                                        No incidents recorded in this period.
                                    </div>
                                ) : (
                                    <div
                                        className="relative h-[188px] flex flex-col justify-end"
                                        onMouseLeave={() => setHoveredFaultDay(null)}
                                    >
                                        {avgDailyFaults > 0 && (
                                            <div
                                                className="pointer-events-none absolute left-0 right-0 border-t border-dashed z-10 flex justify-end"
                                                style={{
                                                    bottom: `${Math.min(88, Math.max(14, (avgDailyFaults / maxDailyFaults) * 80 + 12))}%`,
                                                    borderColor: 'var(--sf-muted)',
                                                    opacity: 0.55,
                                                }}
                                            >
                                                <span
                                                    className="sf-ops-num text-[9.5px] font-bold px-1.5 -mt-3.5 rounded"
                                                    style={{ background: 'var(--sf-surface)', color: 'var(--sf-muted)' }}
                                                >
                                                    avg {formatCompact(avgDailyFaults)}
                                                </span>
                                            </div>
                                        )}

                                        <div className="flex items-end gap-1.5 h-[162px] pt-3">
                                            {visibleFaultDays.map((day, idx) => {
                                                const total = day.warningIncidents + day.criticalIncidents
                                                const warnPct = (day.warningIncidents / maxDailyFaults) * 100
                                                const critPct = (day.criticalIncidents / maxDailyFaults) * 100
                                                const isHovered = hoveredFaultDay?.dateUtc === day.dateUtc
                                                return (
                                                    <div
                                                        key={day.dateUtc}
                                                        onMouseEnter={() => setHoveredFaultDay(day)}
                                                        className="flex-1 h-full flex flex-col justify-end items-center gap-1 cursor-default"
                                                    >
                                                        <div className="w-full flex-1 flex flex-col justify-end max-w-[28px]">
                                                            {total === 0 ? (
                                                                <div
                                                                    className="w-full h-[3px] rounded-full opacity-30"
                                                                    style={{ background: 'var(--sf-border-strong)' }}
                                                                />
                                                            ) : (
                                                                <>
                                                                    {day.criticalIncidents > 0 && (
                                                                        <div
                                                                            className="w-full rounded-t-[4px] transition-opacity"
                                                                            style={{
                                                                                height: `${Math.max(4, critPct)}%`,
                                                                                background: 'var(--sf-error)',
                                                                                opacity: hoveredFaultDay && !isHovered ? 0.42 : 0.95,
                                                                            }}
                                                                        />
                                                                    )}
                                                                    {day.warningIncidents > 0 && (
                                                                        <div
                                                                            className={`w-full ${day.criticalIncidents === 0 ? 'rounded-t-[4px]' : ''} rounded-b-[2px] transition-opacity`}
                                                                            style={{
                                                                                height: `${Math.max(6, warnPct)}%`,
                                                                                background: 'var(--sf-warning)',
                                                                                opacity: hoveredFaultDay && !isHovered ? 0.4 : 0.85,
                                                                            }}
                                                                        />
                                                                    )}
                                                                </>
                                                            )}
                                                        </div>
                                                        <span
                                                            className="text-[9px] sf-ops-num leading-none truncate max-w-full"
                                                            style={{
                                                                color: isHovered ? 'var(--sf-text)' : 'var(--sf-muted)',
                                                                fontWeight: isHovered ? 700 : 500,
                                                            }}
                                                        >
                                                            {visibleFaultDays.length <= 9 ||
                                                            idx % Math.ceil(visibleFaultDays.length / 5) === 0
                                                                ? day.label
                                                                : ''}
                                                        </span>
                                                    </div>
                                                )
                                            })}
                                        </div>
                                    </div>
                                )}
                            </section>

                            {/* 6. Energy Share (kWh) by Equipment Category (Lollipop Chart) */}
                            <section className="sf-ops-card p-5 flex flex-col gap-3.5">
                                <div>
                                    <h2 className="text-xs font-bold uppercase tracking-wider">
                                        Energy Share by Equipment Class
                                    </h2>
                                    <p className="text-[11px] mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                        Estimated kWh consumed in {range} (and avg kW per machine)
                                    </p>
                                </div>

                                {categories.length === 0 ? (
                                    <div className="py-10 text-center text-xs" style={{ color: 'var(--sf-muted)' }}>
                                        No active machine categories.
                                    </div>
                                ) : (
                                    <div className="space-y-2.5 flex-1 flex flex-col justify-center">
                                        {categories.slice(0, 6).map(cat => {
                                            const pct = Math.max(4, Math.min(100, (cat.estimatedEnergyKwh / maxCategoryKwh) * 100))
                                            const sharePct = (cat.estimatedEnergyKwh / totalCategoryKwh) * 100
                                            return (
                                                <div key={cat.category} className="space-y-1">
                                                    <div className="flex items-center justify-between text-xs gap-2">
                                                        <span className="font-semibold truncate">
                                                            {cat.category}
                                                            <span className="text-[10.5px] font-normal ml-1" style={{ color: 'var(--sf-muted)' }}>
                                                                ({cat.machineCount})
                                                            </span>
                                                        </span>
                                                        <span
                                                            className="sf-ops-num text-[11px] shrink-0 flex items-center gap-1.5"
                                                            title={`Avg ${cat.avgMachinePowerKw.toFixed(1)} kW per machine`}
                                                        >
                                                            <strong style={{ color: 'var(--sf-accent)' }}>
                                                                {formatEnergy(cat.estimatedEnergyKwh)}
                                                            </strong>
                                                            <span style={{ color: 'var(--sf-muted)' }}>
                                                                ({sharePct.toFixed(0)}%)
                                                            </span>
                                                        </span>
                                                    </div>
                                                    <div className="relative h-2.5 flex items-center">
                                                        <div className="w-full h-[3px] rounded-full" style={{ background: 'var(--sf-border)' }} />
                                                        <div
                                                            className="absolute left-0 h-[3px] rounded-full transition-all duration-500"
                                                            style={{ width: `${pct}%`, background: 'var(--sf-accent)' }}
                                                        />
                                                        <div
                                                            className="absolute w-2.5 h-2.5 rounded-full -ml-1.5 border-2 transition-all duration-500"
                                                            style={{
                                                                left: `${pct}%`,
                                                                background: 'var(--sf-accent)',
                                                                borderColor: 'var(--sf-surface)',
                                                            }}
                                                        />
                                                    </div>
                                                </div>
                                            )
                                        })}
                                    </div>
                                )}
                            </section>

                            {/* 7. OEE Rings & Shift Yield */}
                            <section className="sf-ops-card p-5 flex flex-col justify-between gap-3.5 lg:col-span-2 xl:col-span-1">
                                <div className="flex items-start justify-between gap-2">
                                    <div>
                                        <h2 className="text-xs font-bold uppercase tracking-wider">
                                            OEE Rings & Shift Yield
                                        </h2>
                                        <p className="text-[11px] mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                            {kpis.hasProductionLogs
                                                ? `${formatCompact(kpis.windowGoodParts)} good · ${kpis.scrapRatePercent.toFixed(2)}% scrap · ${kpis.proactiveMaintenancePercent.toFixed(0)}% PM`
                                                : `Auto-accumulates per shift as machines produce`}
                                        </p>
                                    </div>
                                    {!kpis.hasProductionLogs && range !== '90d' && (
                                        <button
                                            type="button"
                                            onClick={() => handleRangeChange('90d')}
                                            className="sf-no-print px-2 py-0.5 rounded-lg text-[11px] font-bold cursor-pointer border shrink-0"
                                            style={{
                                                borderColor: 'var(--sf-accent)',
                                                color: 'var(--sf-accent)',
                                                background: 'var(--sf-accent-soft)',
                                            }}
                                        >
                                            90d →
                                        </button>
                                    )}
                                </div>

                                <div className="flex flex-col sm:flex-row items-center gap-4 flex-1">
                                    <OeeConcentricRings
                                        oee={kpis.oeePercent}
                                        availability={kpis.availabilityPercent}
                                        performance={kpis.performancePercent}
                                        quality={kpis.qualityPercent}
                                        hasLogs={kpis.hasProductionLogs}
                                    />

                                    <div className="flex-1 w-full space-y-2.5">
                                        <div className="flex items-center justify-between text-[11px] sf-ops-num">
                                            <span
                                                className="inline-flex items-center gap-1 cursor-help"
                                                title="Availability: share of planned 8h shift time machines were actively operating"
                                            >
                                                <span className="w-2 h-2 rounded-full bg-blue-500" />
                                                A {kpis.hasProductionLogs ? `${kpis.availabilityPercent.toFixed(0)}%` : '—'}
                                            </span>
                                            <span
                                                className="inline-flex items-center gap-1 cursor-help"
                                                title="Performance: actual production pace vs ideal cycle time"
                                            >
                                                <span className="w-2 h-2 rounded-full bg-amber-500" />
                                                P {kpis.hasProductionLogs ? `${kpis.performancePercent.toFixed(0)}%` : '—'}
                                            </span>
                                            <span
                                                className="inline-flex items-center gap-1 cursor-help"
                                                title="Quality: share of good units out of total units produced"
                                            >
                                                <span className="w-2 h-2 rounded-full bg-emerald-500" />
                                                Q {kpis.hasProductionLogs ? `${kpis.qualityPercent.toFixed(0)}%` : '—'}
                                            </span>
                                        </div>

                                        <div className="space-y-2 pt-1 border-t" style={{ borderColor: 'var(--sf-border)' }}>
                                            {shifts.map(shift => {
                                                const tone = oeeTone(shift.oeePercent)
                                                const widthPct =
                                                    shift.goodParts > 0
                                                        ? Math.max(10, Math.round((shift.goodParts / maxShiftOutput) * 100))
                                                        : 0
                                                return (
                                                    <div key={shift.shiftId} className="space-y-1">
                                                        <div className="flex items-center justify-between text-[11px] gap-2">
                                                            <span className="font-semibold truncate">{shift.shiftName}</span>
                                                            <span
                                                                className="sf-ops-num font-bold shrink-0"
                                                                style={{ color: shift.goodParts > 0 ? tone.fg : 'var(--sf-muted)' }}
                                                                title={`${shift.goodParts.toLocaleString('en-GB')} good parts (${shift.scrapRatePercent.toFixed(2)}% scrap)`}
                                                            >
                                                                {shift.goodParts > 0
                                                                    ? `${formatCompact(shift.goodParts)} · ${shift.oeePercent.toFixed(0)}%`
                                                                    : '—'}
                                                            </span>
                                                        </div>
                                                        <div className="h-1.5 w-full rounded-full overflow-hidden" style={{ background: 'var(--sf-border)' }}>
                                                            <div
                                                                className="h-full rounded-full transition-all duration-500"
                                                                style={{ width: `${widthPct}%`, background: 'var(--sf-accent)' }}
                                                            />
                                                        </div>
                                                    </div>
                                                )
                                            })}
                                        </div>
                                    </div>
                                </div>
                            </section>
                        </div>

                        {/* ROW 4: PREDICTIVE FLEET HEALTH & RUL */}
                        <section className="space-y-3 pt-1">
                            {/* Compact Predictive Header Strip */}
                            <div
                                className="sf-ops-card px-4 py-3 flex flex-wrap items-center justify-between gap-3"
                            >
                                <div className="flex items-center flex-wrap gap-3 min-w-0">
                                    <div className="flex items-center gap-2">
                                        <HeartPulse className="w-4 h-4 shrink-0" style={{ color: 'var(--sf-accent)' }} />
                                        <h2 className="text-xs font-extrabold uppercase tracking-wider">
                                            Predictive Fleet Health & RUL
                                        </h2>
                                    </div>

                                    {predictiveSummary && (
                                        <div className="flex items-center flex-wrap gap-2 text-[11px] sf-ops-num">
                                            {predictiveSummary.mlModelVersion && (
                                                <span
                                                    className="inline-flex items-center gap-1 px-2.5 py-0.5 rounded-full border font-bold"
                                                    style={{
                                                        background: 'var(--sf-accent-soft)',
                                                        borderColor: 'var(--sf-accent)',
                                                        color: 'var(--sf-accent)',
                                                    }}
                                                    title="Active 7-day 1h-bucket Multi-Task CNN-GRU ONNX model running locally in .NET"
                                                >
                                                    <Brain className="w-3 h-3" />
                                                    ONNX · {predictiveSummary.mlModelVersion}
                                                    {predictiveSummary.mlModelPrAuc24h
                                                        ? ` · PR-AUC ${(predictiveSummary.mlModelPrAuc24h * 100).toFixed(1)}%`
                                                        : ''}
                                                </span>
                                            )}
                                            <span
                                                className="inline-flex items-center gap-1.5 px-2.5 py-0.5 rounded-full font-bold"
                                                style={{
                                                    background: predictiveScoreTone(predictiveSummary.fleetHealthScore).bg,
                                                    color: predictiveScoreTone(predictiveSummary.fleetHealthScore).fg,
                                                }}
                                            >
                                                Fleet Index {predictiveSummary.fleetHealthScore}/100
                                            </span>
                                            {predictiveSummary.criticalRiskCount > 0 && (
                                                <span
                                                    className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full font-bold"
                                                    style={{ background: 'var(--sf-error-bg)', color: 'var(--sf-error)' }}
                                                >
                                                    <ShieldAlert className="w-3 h-3" />
                                                    {predictiveSummary.criticalRiskCount} Critical
                                                </span>
                                            )}
                                            {predictiveSummary.atRiskCount > 0 && (
                                                <span
                                                    className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full font-bold"
                                                    style={{ background: 'var(--sf-warning-bg)', color: 'var(--sf-warning)' }}
                                                >
                                                    {predictiveSummary.atRiskCount} Watchlist
                                                </span>
                                            )}
                                            {predictiveSummary.lowestRulHours !== null && (
                                                <span
                                                    className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full border font-semibold"
                                                    style={{
                                                        background: 'var(--sf-surface-2)',
                                                        borderColor: 'var(--sf-border)',
                                                        color: 'var(--sf-text-2)',
                                                    }}
                                                >
                                                    <Clock className="w-3 h-3 text-amber-500" />
                                                    Shortest RUL ~{formatRul(predictiveSummary.lowestRulHours)}
                                                    {predictiveSummary.lowestRulMachineName
                                                        ? ` · ${predictiveSummary.lowestRulMachineName}`
                                                        : ''}
                                                </span>
                                            )}
                                        </div>
                                    )}
                                </div>

                                <div className="sf-no-print flex items-center gap-2 shrink-0">
                                    {predictiveSummary?.lastCalculatedAtUtc && (
                                        <span className="text-[10.5px] sf-ops-num hidden sm:inline" style={{ color: 'var(--sf-muted)' }}>
                                            Snapshot {new Date(predictiveSummary.lastCalculatedAtUtc).toLocaleTimeString('en-GB')}
                                        </span>
                                    )}
                                    {(user?.role === 'SuperAdmin' || user?.role === 'HallAdmin') && (
                                        <button
                                            type="button"
                                            disabled={recalculatingPredictive || loadingPredictive}
                                            onClick={() => void handleSavePredictiveSnapshot()}
                                            className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-[11px] font-bold shadow-xs transition-colors cursor-pointer disabled:opacity-50"
                                            title="Recalculate and persist current machine health scores into MachinePredictions"
                                        >
                                            <Sparkles className={`w-3.5 h-3.5 ${recalculatingPredictive ? 'animate-spin' : ''}`} />
                                            <span>{recalculatingPredictive ? 'Saving…' : 'Save Snapshot'}</span>
                                        </button>
                                    )}
                                </div>
                            </div>

                            {loadingPredictive && !predictive ? (
                                <div className="sf-ops-card p-8 flex items-center justify-center gap-2 text-xs" style={{ color: 'var(--sf-muted)' }}>
                                    <Activity className="w-4 h-4 animate-pulse" style={{ color: 'var(--sf-accent)' }} />
                                    <span>Computing fleet health scores and remaining useful life…</span>
                                </div>
                            ) : predictive && predictiveMachines.length > 0 ? (
                                <div className="grid grid-cols-1 xl:grid-cols-[minmax(0,1.05fr)_minmax(0,1.35fr)] gap-3">
                                    {/* Left: Fleet Health Spectrum + At-Risk Subsystems */}
                                    <div className="sf-ops-card p-5 flex flex-col justify-between gap-4">
                                        <div className="space-y-3">
                                            <div>
                                                <h3 className="text-xs font-bold uppercase tracking-wider">
                                                    Fleet Health Spectrum (Lowest → Highest)
                                                </h3>
                                                <p className="text-xs sf-ops-num mt-0.5 truncate" style={{ color: 'var(--sf-muted)' }}>
                                                    {hoveredPredictive
                                                        ? `${hoveredPredictive.machineName} · Score ${hoveredPredictive.healthScore}/100 · RUL ~${formatRul(hoveredPredictive.remainingUsefulLifeHours)}${
                                                              hoveredPredictive.mlStatus === 'Active' &&
                                                              hoveredPredictive.mlFailureRisk24hPercent !== null &&
                                                              hoveredPredictive.mlFailureRisk24hPercent !== undefined
                                                                  ? ` · AI 24h ${hoveredPredictive.mlFailureRisk24hPercent.toFixed(0)}% / 72h ${(hoveredPredictive.mlFailureRisk72hPercent ?? 0).toFixed(0)}%`
                                                                  : ''
                                                          } · ${hoveredPredictive.predictedFailureComponent}`
                                                        : 'Hover any bar to inspect health score and RUL · click to open machine'}
                                                </p>
                                            </div>

                                            <div
                                                className="relative h-[164px] flex flex-col justify-end"
                                                onMouseLeave={() => setHoveredPredictive(null)}
                                            >
                                                <div
                                                    className="pointer-events-none absolute left-0 right-0 border-t border-dashed"
                                                    style={{ bottom: '50%', borderColor: 'var(--sf-error)', opacity: 0.45 }}
                                                />
                                                <div
                                                    className="pointer-events-none absolute left-0 right-0 border-t border-dashed"
                                                    style={{ bottom: '75%', borderColor: 'var(--sf-warning)', opacity: 0.45 }}
                                                />
                                                <div className="flex items-end gap-1.5 h-[142px] pt-2">
                                                    {predictiveMachines.map(m => {
                                                        const tone = predictiveScoreTone(m.healthScore)
                                                        const isHovered = hoveredPredictive?.machineId === m.machineId
                                                        return (
                                                            <Link
                                                                key={m.machineId}
                                                                to={`/machines/${m.machineId}`}
                                                                onMouseEnter={() => setHoveredPredictive(m)}
                                                                className="flex-1 h-full flex flex-col justify-end items-center gap-1 min-w-[10px]"
                                                            >
                                                                <div className="w-full flex-1 flex items-end justify-center max-w-[26px]">
                                                                    <div
                                                                        className="w-full rounded-t-[4px] transition-all"
                                                                        style={{
                                                                            height: `${Math.max(8, m.healthScore)}%`,
                                                                            background: tone.fg,
                                                                            opacity: hoveredPredictive && !isHovered ? 0.32 : 0.92,
                                                                        }}
                                                                    />
                                                                </div>
                                                                <span
                                                                    className="text-[9px] sf-ops-num truncate max-w-full"
                                                                    style={{ color: isHovered ? 'var(--sf-text)' : 'var(--sf-muted)' }}
                                                                >
                                                                    {m.serialNumber?.split('-')[0] ?? m.machineName.slice(0, 4)}
                                                                </span>
                                                            </Link>
                                                        )
                                                    })}
                                                </div>
                                            </div>
                                        </div>

                                        {/* At-Risk Subsystems breakdown */}
                                        <div className="pt-3 border-t space-y-2.5" style={{ borderColor: 'var(--sf-border)' }}>
                                            <div className="flex items-center justify-between gap-2">
                                                <h3 className="text-[11px] font-bold uppercase tracking-wider flex items-center gap-1.5" style={{ color: 'var(--sf-text-2)' }}>
                                                    <Cpu className="w-3.5 h-3.5" style={{ color: 'var(--sf-accent)' }} />
                                                    At-Risk Subsystems
                                                </h3>
                                                <span className="text-[10.5px] sf-ops-num" style={{ color: 'var(--sf-muted)' }}>
                                                    {predictiveSummary?.healthyCount ?? 0}/{predictiveMachines.length} healthy (≥75)
                                                </span>
                                            </div>
                                            {predictiveComponents.length === 0 ? (
                                                <div className="flex items-center gap-2 py-2 text-xs font-semibold" style={{ color: 'var(--sf-running)' }}>
                                                    <CheckCircle2 className="w-4 h-4 shrink-0" />
                                                    <span>All equipment subsystems operating above 75 health score</span>
                                                </div>
                                            ) : (
                                                <div className="space-y-2">
                                                    {predictiveComponents.slice(0, 4).map(comp => {
                                                        const tone = predictiveScoreTone(comp.avgHealthScore)
                                                        const pct = Math.max(10, Math.round((comp.affectedMachines / maxPredictiveCompCount) * 100))
                                                        return (
                                                            <div key={comp.component} className="space-y-1">
                                                                <div className="flex items-center justify-between text-[11.5px] gap-2">
                                                                    <span className="font-semibold truncate">{comp.component}</span>
                                                                    <span className="sf-ops-num text-[11px] shrink-0 flex items-center gap-2">
                                                                        <strong>{comp.affectedMachines} {comp.affectedMachines === 1 ? 'unit' : 'units'}</strong>
                                                                        <span style={{ color: tone.fg }}>avg {comp.avgHealthScore}</span>
                                                                    </span>
                                                                </div>
                                                                <div className="h-1.5 w-full rounded-full overflow-hidden" style={{ background: 'var(--sf-border)' }}>
                                                                    <div
                                                                        className="h-full rounded-full transition-all duration-500"
                                                                        style={{ width: `${pct}%`, background: tone.fg }}
                                                                    />
                                                                </div>
                                                            </div>
                                                        )
                                                    })}
                                                </div>
                                            )}
                                        </div>
                                    </div>

                                    {/* Right: Priority Predictive Watchlist */}
                                    <div className="sf-ops-card overflow-hidden flex flex-col">
                                        <div
                                            className="px-4 py-3 border-b flex flex-wrap items-center justify-between gap-2"
                                            style={{ borderColor: 'var(--sf-border)' }}
                                        >
                                            <div>
                                                <h3 className="text-xs font-bold uppercase tracking-wider">
                                                    Priority Predictive Watchlist
                                                </h3>
                                                <p className="text-[11px] mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                                    Sorted lowest health first
                                                </p>
                                            </div>
                                            <div
                                                className="sf-no-print inline-flex items-center p-0.5 rounded-xl border gap-0.5"
                                                style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
                                            >
                                                {(['All', 'Critical', 'AtRisk', 'Healthy'] as const).map(f => {
                                                    const active = predictiveFilter === f
                                                    return (
                                                        <button
                                                            key={f}
                                                            type="button"
                                                            onClick={() => setPredictiveFilter(f)}
                                                            className="px-2 py-1 rounded-lg text-[10.5px] font-bold cursor-pointer"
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
                                                            {f === 'AtRisk' ? 'Watchlist' : f}
                                                        </button>
                                                    )
                                                })}
                                            </div>
                                        </div>

                                        <div className="max-h-[372px] overflow-y-auto flex-1">
                                            {filteredPredictiveMachines.length === 0 ? (
                                                <div className="py-10 text-center text-xs" style={{ color: 'var(--sf-muted)' }}>
                                                    No machines in this risk category.
                                                </div>
                                            ) : (
                                                filteredPredictiveMachines.map((item, itemIdx) => {
                                                    const tone = predictiveScoreTone(item.healthScore)
                                                    const isBusy = schedulingWoId === item.machineId
                                                    return (
                                                        <div
                                                            key={item.machineId}
                                                            className={`px-4 py-2.5 flex flex-wrap sm:flex-nowrap items-center justify-between gap-3 hover:bg-slate-500/[0.03] transition-colors ${itemIdx > 0 ? 'border-t' : ''}`}
                                                            style={{ borderColor: 'var(--sf-border)' }}
                                                        >
                                                            <div className="flex items-center gap-3 min-w-0 flex-1">
                                                                <MiniHealthRing score={item.healthScore} size={40} />
                                                                <div className="min-w-0 flex-1">
                                                                    <div className="flex items-center gap-1.5 flex-wrap">
                                                                        <Link
                                                                            to={`/machines/${item.machineId}`}
                                                                            className="text-xs font-bold hover:underline inline-flex items-center gap-1 truncate"
                                                                        >
                                                                            <span>{item.machineName}</span>
                                                                            <ArrowUpRight className="w-3 h-3 opacity-55 shrink-0" />
                                                                        </Link>
                                                                        {item.healthDelta !== null && item.healthDelta !== 0 && (
                                                                            <span
                                                                                className="sf-ops-num text-[10px] font-bold px-1.5 py-0.5 rounded"
                                                                                style={{
                                                                                    background:
                                                                                        item.healthDelta > 0
                                                                                            ? 'var(--sf-running-bg)'
                                                                                            : 'var(--sf-error-bg)',
                                                                                    color:
                                                                                        item.healthDelta > 0
                                                                                            ? 'var(--sf-running)'
                                                                                            : 'var(--sf-error)',
                                                                                }}
                                                                            >
                                                                                {item.healthDelta > 0
                                                                                    ? `+${item.healthDelta}`
                                                                                    : item.healthDelta}
                                                                            </span>
                                                                        )}
                                                                        <span className="text-[10.5px] truncate" style={{ color: 'var(--sf-muted)' }}>
                                                                            {item.productionLineName ?? 'Utility'}
                                                                            {showingAllHalls
                                                                                ? ` · ${shortHallName(item.factoryHallName)}`
                                                                                : ''}
                                                                        </span>
                                                                    </div>
                                                                    <div className="text-[11px] mt-0.5 flex items-center flex-wrap gap-1.5">
                                                                        <span className="font-semibold truncate" style={{ color: tone.fg }}>
                                                                            {item.predictedFailureComponent}
                                                                        </span>
                                                                        {item.mlStatus === 'Active' &&
                                                                            item.mlFailureRisk24hPercent !== null &&
                                                                            item.mlFailureRisk24hPercent !== undefined && (
                                                                                <span
                                                                                    className="sf-ops-num inline-flex items-center gap-1 px-1.5 py-0.5 rounded text-[10px] font-bold shrink-0"
                                                                                    style={{
                                                                                        background:
                                                                                            item.mlFailureRisk24hPercent >= 45
                                                                                                ? 'var(--sf-error-bg)'
                                                                                                : (item.mlFailureRisk72hPercent ?? 0) >= 35
                                                                                                  ? 'var(--sf-warning-bg)'
                                                                                                  : 'var(--sf-running-bg)',
                                                                                        color:
                                                                                            item.mlFailureRisk24hPercent >= 45
                                                                                                ? 'var(--sf-error)'
                                                                                                : (item.mlFailureRisk72hPercent ?? 0) >= 35
                                                                                                  ? 'var(--sf-warning)'
                                                                                                  : 'var(--sf-running)',
                                                                                    }}
                                                                                    title={
                                                                                        item.mlDriver
                                                                                            ? `ONNX (${item.mlModelVersion}): ${item.mlDriver}`
                                                                                            : 'ONNX 24h / 72h failure probability'
                                                                                    }
                                                                                >
                                                                                    <Brain className="w-2.5 h-2.5" />
                                                                                    24h {item.mlFailureRisk24hPercent.toFixed(0)}% · 72h{' '}
                                                                                    {(item.mlFailureRisk72hPercent ?? 0).toFixed(0)}%
                                                                                </span>
                                                                            )}
                                                                        {item.mlStatus === 'Active' &&
                                                                            item.mlPredictedFault &&
                                                                            item.mlPredictedFault !== 'Healthy' && (
                                                                                <span
                                                                                    className="text-[10px] font-semibold px-1.5 py-0.5 rounded border shrink-0"
                                                                                    style={{
                                                                                        background: 'var(--sf-surface-2)',
                                                                                        borderColor: 'var(--sf-border)',
                                                                                        color: 'var(--sf-text-2)',
                                                                                    }}
                                                                                    title={item.mlDriver ?? undefined}
                                                                                >
                                                                                    {formatMlFaultLabel(item.mlPredictedFault)}
                                                                                </span>
                                                                            )}
                                                                    </div>
                                                                </div>
                                                            </div>

                                                            <div className="flex items-center gap-3 shrink-0">
                                                                <div
                                                                    className="text-right sf-ops-num"
                                                                    title="Estimated Remaining Useful Life (RUL) before projected maintenance or overhaul"
                                                                >
                                                                    <div className="text-xs font-extrabold">
                                                                        ~{formatRul(item.remainingUsefulLifeHours)} left
                                                                    </div>
                                                                    <div className="text-[10px]" style={{ color: 'var(--sf-muted)' }}>
                                                                        {item.operatingHours.toLocaleString('en-GB')}h · {item.wearPercent.toFixed(0)}% wear
                                                                    </div>
                                                                </div>

                                                                {item.hasOpenPredictiveWorkOrder ? (
                                                                    <Link
                                                                        to={
                                                                            item.openPredictiveWorkOrderId
                                                                                ? `/maintenance?workOrderId=${item.openPredictiveWorkOrderId}`
                                                                                : `/maintenance?machineId=${item.machineId}`
                                                                        }
                                                                        title="Open scheduled work order in Maintenance"
                                                                        className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded-xl border text-[10.5px] font-bold"
                                                                        style={{
                                                                            background: 'var(--sf-accent-soft)',
                                                                            borderColor: 'var(--sf-accent)',
                                                                            color: 'var(--sf-accent)',
                                                                        }}
                                                                    >
                                                                        <Wrench className="w-3 h-3" />
                                                                        <span>Scheduled</span>
                                                                    </Link>
                                                                ) : item.riskLevel !== 'Healthy' ? (
                                                                    <button
                                                                        type="button"
                                                                        disabled={isBusy}
                                                                        onClick={() => void handleSchedulePredictiveWo(item)}
                                                                        title="Schedule Work Order"
                                                                        aria-label="Schedule Work Order"
                                                                        className="sf-no-print inline-flex items-center gap-1 px-2.5 py-1.5 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-[10.5px] font-bold cursor-pointer disabled:opacity-50"
                                                                    >
                                                                        <Wrench className="w-3 h-3" />
                                                                        <span>{isBusy ? 'Scheduling…' : 'Schedule WO'}</span>
                                                                    </button>
                                                                ) : (
                                                                    <span
                                                                        className="text-[10.5px] font-semibold px-2 py-1 rounded-lg"
                                                                        style={{
                                                                            background: 'var(--sf-running-bg)',
                                                                            color: 'var(--sf-running)',
                                                                        }}
                                                                    >
                                                                        Healthy
                                                                    </span>
                                                                )}
                                                            </div>
                                                        </div>
                                                    )
                                                })
                                            )}
                                        </div>
                                    </div>
                                </div>
                            ) : null}
                        </section>
                    </>
                ) : null}

                {/* Footer */}
                <footer
                    className="flex flex-wrap items-center justify-between gap-2 pt-0.5 pb-2 px-1 text-[11px]"
                    style={{ color: 'var(--sf-muted)' }}
                >
                    <span className="flex items-center gap-1.5">
                        <Radio className="w-3.5 h-3.5" style={{ color: 'var(--sf-accent)' }} />
                        SmartFactory CMMS · Analytics Studio ({range})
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
                    className="sf-no-print sf-ops-toast fixed bottom-6 left-6 md:left-[280px] z-50 px-4 py-2.5 rounded-xl border text-xs font-semibold shadow-xl flex items-center gap-2 max-w-md"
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
