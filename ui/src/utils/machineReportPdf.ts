import type { MachineDetailDto } from '../types/machine'
import type { PredictiveMachineItem } from '../types/predictive'
import { telemetryTimestamp } from './telemetrySeries'

export interface MachinePdfReportInput {
    machine: MachineDetailDto
    displayStatus: string
    temperature: number | null | undefined
    vibration: number | null | undefined
    powerLoadKw: number | null | undefined
    outputRatePerHour: number | null | undefined
    continuousOperationLabel: string
    totalOperatingHoursLabel: string
    totalProducedCount: number
    predictive: PredictiveMachineItem | null
    staticProperties: Record<string, unknown>
}

const A4_WIDTH_PT = 595.28
const A4_HEIGHT_PT = 841.89
const CANVAS_W = 1488
const CANVAS_H = 2105
const FONT_SANS = 'Inter, "Segoe UI", system-ui, -apple-system, sans-serif'
const FONT_MONO = '"Cascadia Mono", "Consolas", ui-monospace, monospace'

function asciiBytes(str: string): Uint8Array {
    const out = new Uint8Array(str.length)
    for (let i = 0; i < str.length; i++) out[i] = str.charCodeAt(i) & 0xff
    return out
}

function concatBytes(chunks: Uint8Array[]): Uint8Array {
    const total = chunks.reduce((sum, c) => sum + c.length, 0)
    const out = new Uint8Array(total)
    let offset = 0
    for (const c of chunks) {
        out.set(c, offset)
        offset += c.length
    }
    return out
}

/**
 * Wraps a baseline JPEG byte stream into a standards-compliant single-page A4 PDF 1.4 binary.
 */
export function buildSinglePageJpegPdf(jpegBytes: Uint8Array, widthPx: number, heightPx: number): Uint8Array {
    const chunks: Uint8Array[] = []
    const offsets: number[] = [0]
    let pos = 0

    const push = (bytes: Uint8Array) => {
        chunks.push(bytes)
        pos += bytes.length
    }
    const pushStr = (s: string) => push(asciiBytes(s))

    // PDF header + binary hint comment
    pushStr('%PDF-1.4\n')
    push(new Uint8Array([0x25, 0xe2, 0xe3, 0xcf, 0xd3, 0x0a]))

    // 1: Catalog
    offsets.push(pos)
    pushStr('1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n')

    // 2: Pages
    offsets.push(pos)
    pushStr('2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n')

    // 3: Page
    offsets.push(pos)
    pushStr(
        `3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 ${A4_WIDTH_PT} ${A4_HEIGHT_PT}] /Resources << /XObject << /Im0 4 0 R >> >> /Contents 5 0 R >>\nendobj\n`,
    )

    // 4: Image XObject (raw DCT JPEG)
    offsets.push(pos)
    pushStr(
        `4 0 obj\n<< /Type /XObject /Subtype /Image /Width ${widthPx} /Height ${heightPx} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length ${jpegBytes.length} >>\nstream\n`,
    )
    push(jpegBytes)
    pushStr('\nendstream\nendobj\n')

    // 5: Page drawing content stream
    const content = `q\n${A4_WIDTH_PT} 0 0 ${A4_HEIGHT_PT} 0 0 cm\n/Im0 Do\nQ\n`
    offsets.push(pos)
    pushStr(`5 0 obj\n<< /Length ${content.length} >>\nstream\n${content}endstream\nendobj\n`)

    // Xref table (exact 20-byte entries per PDF 1.4 spec)
    const xrefPos = pos
    pushStr(`xref\n0 ${offsets.length}\n`)
    pushStr('0000000000 65535 f \n')
    for (let i = 1; i < offsets.length; i++) {
        pushStr(`${String(offsets[i]).padStart(10, '0')} 00000 n \n`)
    }

    pushStr(`trailer\n<< /Size ${offsets.length} /Root 1 0 R >>\nstartxref\n${xrefPos}\n%%EOF\n`)
    return concatBytes(chunks)
}

function dataUrlToUint8Array(dataUrl: string): Uint8Array {
    const commaIdx = dataUrl.indexOf(',')
    const base64 = commaIdx >= 0 ? dataUrl.slice(commaIdx + 1) : dataUrl
    const binary = window.atob(base64)
    const bytes = new Uint8Array(binary.length)
    for (let i = 0; i < binary.length; i++) {
        bytes[i] = binary.charCodeAt(i)
    }
    return bytes
}

function drawRoundedRect(
    ctx: CanvasRenderingContext2D,
    x: number,
    y: number,
    w: number,
    h: number,
    r: number,
) {
    const radius = Math.min(r, w / 2, h / 2)
    ctx.beginPath()
    ctx.moveTo(x + radius, y)
    ctx.arcTo(x + w, y, x + w, y + h, radius)
    ctx.arcTo(x + w, y + h, x, y + h, radius)
    ctx.arcTo(x, y + h, x, y, radius)
    ctx.arcTo(x, y, x + w, y, radius)
    ctx.closePath()
}

function fitText(ctx: CanvasRenderingContext2D, text: string, maxWidth: number): string {
    if (ctx.measureText(text).width <= maxWidth) return text
    let trimmed = text
    while (trimmed.length > 1 && ctx.measureText(`${trimmed}…`).width > maxWidth) {
        trimmed = trimmed.slice(0, -1)
    }
    return `${trimmed}…`
}

function formatNum(n: number | null | undefined, suffix = ''): string {
    if (typeof n !== 'number' || !Number.isFinite(n)) return '—'
    return `${n.toLocaleString('en-GB', { maximumFractionDigits: 2 })}${suffix}`
}

function statusPalette(status: string): { fg: string; bg: string } {
    switch (status) {
        case 'Running':
            return { fg: '#15803d', bg: '#dcfce7' }
        case 'Warning':
            return { fg: '#b45309', bg: '#fef3c7' }
        case 'Error':
            return { fg: '#b91c1c', bg: '#fee2e2' }
        case 'Maintenance':
            return { fg: '#1d4ed8', bg: '#dbeafe' }
        default:
            return { fg: '#475569', bg: '#e2e8f0' }
    }
}

function formatServiceHorizon(hours: number): string {
    if (hours >= 48) {
        const days = Math.round(hours / 24)
        return `~${days} ${days === 1 ? 'day' : 'days'}`
    }
    return `~${hours} ${hours === 1 ? 'hour' : 'hours'}`
}

function formatOrderLabel(n: number): string {
    if (n === 1) return '1st'
    if (n === 2) return '2nd'
    if (n === 3) return '3rd'
    return `${n}th`
}

function sanitizeFileSegment(raw: string): string {
    return raw.replace(/[^a-zA-Z0-9_-]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 48) || 'machine'
}

function renderReportCanvas(input: MachinePdfReportInput): HTMLCanvasElement {
    const { machine, displayStatus, predictive } = input
    const canvas = document.createElement('canvas')
    canvas.width = CANVAS_W
    canvas.height = CANVAS_H
    const ctx = canvas.getContext('2d')
    if (!ctx) throw new Error('Canvas 2D context unavailable for PDF export.')

    const padX = 72
    const innerW = CANVAS_W - padX * 2

    // Pure white A4 sheet
    ctx.fillStyle = '#ffffff'
    ctx.fillRect(0, 0, CANVAS_W, CANVAS_H)

    // 1. HEADER BANNER
    ctx.fillStyle = '#0f172a'
    ctx.fillRect(0, 0, CANVAS_W, 204)
    ctx.fillStyle = '#2563eb'
    ctx.fillRect(0, 0, CANVAS_W, 10)

    ctx.font = `700 18px ${FONT_SANS}`
    ctx.fillStyle = '#60a5fa'
    ctx.fillText('SMARTFACTORY CMMS  ·  MACHINE TECHNICAL DOSSIER', padX, 58)

    ctx.font = `800 42px ${FONT_SANS}`
    ctx.fillStyle = '#ffffff'
    const titleText = fitText(ctx, machine.name, innerW - 240)
    ctx.fillText(titleText, padX, 114)

    // Status pill on top right
    const stPal = statusPalette(displayStatus)
    ctx.font = `700 20px ${FONT_SANS}`
    const stLabel = displayStatus.toUpperCase()
    const stW = ctx.measureText(stLabel).width + 44
    drawRoundedRect(ctx, CANVAS_W - padX - stW, 78, stW, 44, 22)
    ctx.fillStyle = stPal.bg
    ctx.fill()
    ctx.fillStyle = stPal.fg
    ctx.fillText(stLabel, CANVAS_W - padX - stW + 22, 107)

    const generatedAt = new Date().toLocaleString('en-GB', {
        day: '2-digit',
        month: 'short',
        year: 'numeric',
        hour: '2-digit',
        minute: '2-digit',
    })
    const sourceLabel = machine.telemetrySource === 'RealDevice' ? 'IoT Device' : 'Simulated Asset'
    ctx.font = `500 20px ${FONT_SANS}`
    ctx.fillStyle = '#94a3b8'
    ctx.fillText(
        `Serial: ${machine.serialNumber || '—'}   ·   Category: ${machine.category || '—'}   ·   Source: ${sourceLabel}   ·   Generated: ${generatedAt}`,
        padX,
        164,
    )

    // 2. LIVE TELEMETRY SNAPSHOT (4 metric cards)
    let y = 240
    const metricGap = 24
    const metricW = (innerW - metricGap * 3) / 4
    const metrics = [
        { label: 'CURRENT TEMP', val: formatNum(input.temperature, ' °C'), color: '#0f172a' },
        { label: 'VIBRATION', val: formatNum(input.vibration, ' mm/s'), color: '#0f172a' },
        { label: 'ENERGY LOAD', val: formatNum(input.powerLoadKw, ' kW'), color: '#ca8a04' },
        {
            label: 'OUTPUT RATE',
            val: formatNum(input.outputRatePerHour, ' units/h'),
            color: (input.outputRatePerHour ?? 0) > 0 ? '#2563eb' : '#64748b',
        },
    ]
    metrics.forEach((m, i) => {
        const mx = padX + i * (metricW + metricGap)
        drawRoundedRect(ctx, mx, y, metricW, 118, 16)
        ctx.fillStyle = '#f8fafc'
        ctx.fill()
        ctx.strokeStyle = '#e2e8f0'
        ctx.lineWidth = 2
        ctx.stroke()

        ctx.font = `700 16px ${FONT_SANS}`
        ctx.fillStyle = '#64748b'
        ctx.fillText(m.label, mx + 22, y + 40)

        ctx.font = `800 34px ${FONT_MONO}`
        ctx.fillStyle = m.color
        ctx.fillText(fitText(ctx, m.val, metricW - 40), mx + 22, y + 92)
    })

    // 3. PREDICTIVE HEALTH SECTION
    y = 392
    drawRoundedRect(ctx, padX, y, innerW, 214, 18)
    ctx.fillStyle = '#ffffff'
    ctx.fill()
    ctx.strokeStyle = '#e2e8f0'
    ctx.lineWidth = 2
    ctx.stroke()

    ctx.font = `800 19px ${FONT_SANS}`
    ctx.fillStyle = '#1e293b'
    ctx.fillText('PREDICTIVE HEALTH', padX + 28, y + 42)

    if (predictive) {
        const riskText =
            predictive.riskLevel === 'Critical'
                ? 'CRITICAL RISK'
                : predictive.riskLevel === 'AtRisk'
                  ? 'WATCHLIST'
                  : 'HEALTHY'
        const riskFg =
            predictive.riskLevel === 'Critical'
                ? '#b91c1c'
                : predictive.riskLevel === 'AtRisk'
                  ? '#b45309'
                  : '#047857'
        const riskBg =
            predictive.riskLevel === 'Critical'
                ? '#fee2e2'
                : predictive.riskLevel === 'AtRisk'
                  ? '#fef3c7'
                  : '#d1fae5'

        ctx.font = `700 15px ${FONT_SANS}`
        const badgeW = ctx.measureText(riskText).width + 28
        drawRoundedRect(ctx, padX + 245, y + 20, badgeW, 30, 15)
        ctx.fillStyle = riskBg
        ctx.fill()
        ctx.fillStyle = riskFg
        ctx.fillText(riskText, padX + 259, y + 40)

        // Semicircle gauge on left
        const score = Math.max(0, Math.min(100, predictive.healthScore))
        const gaugeColor = score < 50 ? '#ef4444' : score < 75 ? '#f59e0b' : '#10b981'
        const cx = padX + 150
        const cy = y + 160
        const radius = 84

        ctx.beginPath()
        ctx.arc(cx, cy, radius, Math.PI, 2 * Math.PI, false)
        ctx.strokeStyle = '#e2e8f0'
        ctx.lineWidth = 20
        ctx.lineCap = 'butt'
        ctx.stroke()

        ctx.beginPath()
        ctx.arc(cx, cy, radius, Math.PI, Math.PI + (score / 100) * Math.PI, false)
        ctx.strokeStyle = gaugeColor
        ctx.lineWidth = 20
        ctx.stroke()

        ctx.font = `900 44px ${FONT_SANS}`
        ctx.fillStyle = gaugeColor
        ctx.textAlign = 'center'
        ctx.fillText(String(score), cx, cy - 4)
        ctx.font = `700 15px ${FONT_SANS}`
        ctx.fillStyle = '#64748b'
        ctx.fillText('HEALTH SCORE / 100', cx, cy + 28)
        ctx.textAlign = 'left'

        // 3 clean predictive tiles on right
        const tileStartX = padX + 310
        const tileGap = 20
        const tileW = (innerW - 338 - tileGap * 2) / 3
        const tileY = y + 72
        const tileH = 114
        const wearPct = Math.round(predictive.wearPercent)

        const pTiles = [
            { label: 'EST. TIME TO SERVICE', val: formatServiceHorizon(predictive.remainingUsefulLifeHours), bar: null as number | null },
            { label: 'MECHANICAL WEAR', val: `${wearPct}%`, bar: wearPct },
            { label: '7-DAY INCIDENTS', val: String(predictive.incidents7d), bar: null as number | null },
        ]
        pTiles.forEach((pt, idx) => {
            const tx = tileStartX + idx * (tileW + tileGap)
            drawRoundedRect(ctx, tx, tileY, tileW, tileH, 12)
            ctx.fillStyle = '#f8fafc'
            ctx.fill()
            ctx.strokeStyle = '#e2e8f0'
            ctx.lineWidth = 1.5
            ctx.stroke()

            ctx.font = `700 14px ${FONT_SANS}`
            ctx.fillStyle = '#64748b'
            ctx.fillText(pt.label, tx + 18, tileY + 32)

            ctx.font = `800 32px ${FONT_MONO}`
            ctx.fillStyle = '#0f172a'
            ctx.fillText(pt.val, tx + 18, tileY + 76)

            if (pt.bar !== null) {
                const bw = tileW - 36
                drawRoundedRect(ctx, tx + 18, tileY + 90, bw, 8, 4)
                ctx.fillStyle = '#e2e8f0'
                ctx.fill()
                drawRoundedRect(ctx, tx + 18, tileY + 90, Math.max(8, (bw * Math.min(100, pt.bar)) / 100), 8, 4)
                ctx.fillStyle = pt.bar >= 70 ? '#ef4444' : pt.bar >= 45 ? '#f59e0b' : '#10b981'
                ctx.fill()
            }
        })
    } else {
        ctx.font = `500 20px ${FONT_SANS}`
        ctx.fillStyle = '#64748b'
        ctx.fillText('Predictive health score was not available at export time.', padX + 28, y + 118)
    }

    // 4. TWO-COLUMN TECHNICAL LEDGER (Production & Reliability KPIs + Thresholds & Specs)
    y = 638
    const colGap = 28
    const colW = (innerW - colGap) / 2
    const ledgerH = 446

    // Left: Production & Reliability KPIs
    drawRoundedRect(ctx, padX, y, colW, ledgerH, 18)
    ctx.fillStyle = '#ffffff'
    ctx.fill()
    ctx.strokeStyle = '#e2e8f0'
    ctx.lineWidth = 2
    ctx.stroke()

    ctx.font = `800 19px ${FONT_SANS}`
    ctx.fillStyle = '#1e293b'
    ctx.fillText('PRODUCTION & RELIABILITY KPIs', padX + 26, y + 42)

    const mtbfText =
        machine.mtbfHours != null
            ? `${(machine.failureCount ?? 0) === 0 ? '>' : ''}${
                  machine.mtbfHours >= 100
                      ? Math.round(machine.mtbfHours).toLocaleString('en-GB')
                      : machine.mtbfHours.toFixed(1)
              }h`
            : '—'
    const scrapText =
        machine.scrapRatePercent != null ? `${machine.scrapRatePercent.toFixed(2)}%` : '—'

    const kpiRows: [string, string, string?][] = [
        ['Order in Line', formatOrderLabel(machine.orderInLine)],
        ['Continuous Operation', input.continuousOperationLabel],
        ['Cycle Time', `${machine.cycleTimeSeconds}s`],
        ['MTBF (Mean Time Btw Failures)', mtbfText],
        [
            'Scrap Rate',
            scrapText,
            machine.scrapRatePercent == null
                ? '#64748b'
                : machine.scrapRatePercent >= 3
                  ? '#dc2626'
                  : machine.scrapRatePercent >= 1
                    ? '#d97706'
                    : '#059669',
        ],
        ['Total Operating Hours', input.totalOperatingHoursLabel],
        ['Total Produced (Lifetime)', `${input.totalProducedCount.toLocaleString('en-GB')} units`, '#4f46e5'],
        ['Work Orders (Open / Total)', `${machine.openWorkOrders} / ${machine.totalWorkOrders}`],
    ]

    kpiRows.forEach(([label, val, valColor], idx) => {
        const ry = y + 72 + idx * 45
        if (idx > 0) {
            ctx.beginPath()
            ctx.moveTo(padX + 26, ry - 26)
            ctx.lineTo(padX + colW - 26, ry - 26)
            ctx.strokeStyle = '#f1f5f9'
            ctx.lineWidth = 1.5
            ctx.stroke()
        }
        ctx.font = `600 18px ${FONT_SANS}`
        ctx.fillStyle = '#475569'
        ctx.fillText(label, padX + 26, ry + 6)

        ctx.font = `700 19px ${FONT_MONO}`
        ctx.fillStyle = valColor ?? '#0f172a'
        ctx.textAlign = 'right'
        ctx.fillText(val, padX + colW - 26, ry + 6)
        ctx.textAlign = 'left'
    })

    // Right: Thresholds & Asset Specification
    const rightX = padX + colW + colGap
    drawRoundedRect(ctx, rightX, y, colW, ledgerH, 18)
    ctx.fillStyle = '#ffffff'
    ctx.fill()
    ctx.strokeStyle = '#e2e8f0'
    ctx.lineWidth = 2
    ctx.stroke()

    ctx.font = `800 19px ${FONT_SANS}`
    ctx.fillStyle = '#1e293b'
    ctx.fillText('THRESHOLDS & SPECIFICATIONS', rightX + 26, y + 42)

    const tempT = machine.alertThresholds?.find(t => t.metricType === 'Temperature')
    const vibT = machine.alertThresholds?.find(t => t.metricType === 'Vibration')
    const powerT = machine.alertThresholds?.find(t => t.metricType === 'PowerLoadKw' || t.metricType === 'Power')
    const installDate = machine.installationDate
        ? new Date(machine.installationDate).toLocaleDateString('en-GB', {
              day: '2-digit',
              month: 'short',
              year: 'numeric',
          })
        : '—'

    const specRows: [string, string][] = [
        ['Temp Limit (Warn / Crit)', tempT ? `${tempT.warningValue}°C / ${tempT.criticalValue}°C` : '—'],
        ['Vibration Limit (Warn / Crit)', vibT ? `${vibT.warningValue} / ${vibT.criticalValue} mm/s` : '—'],
        ...(powerT ? [['Power Limit (Warn / Crit)', `${powerT.warningValue} / ${powerT.criticalValue} kW`] as [string, string]] : []),
        ['Installation Date', installDate],
        ['Telemetry Source', sourceLabel],
        ...Object.entries(input.staticProperties)
            .slice(0, powerT ? 3 : 4)
            .map(([k, v]) => [k, String(v ?? '—')] as [string, string]),
    ]

    specRows.slice(0, 8).forEach(([label, val], idx) => {
        const ry = y + 72 + idx * 45
        if (idx > 0) {
            ctx.beginPath()
            ctx.moveTo(rightX + 26, ry - 26)
            ctx.lineTo(rightX + colW - 26, ry - 26)
            ctx.strokeStyle = '#f1f5f9'
            ctx.lineWidth = 1.5
            ctx.stroke()
        }
        ctx.font = `600 18px ${FONT_SANS}`
        ctx.fillStyle = '#475569'
        ctx.fillText(fitText(ctx, label, colW * 0.52), rightX + 26, ry + 6)

        ctx.font = `700 19px ${FONT_MONO}`
        ctx.fillStyle = '#0f172a'
        ctx.textAlign = 'right'
        ctx.fillText(fitText(ctx, val, colW * 0.42), rightX + colW - 26, ry + 6)
        ctx.textAlign = 'left'
    })

    // 5. RECENT TELEMETRY TREND PLOT
    y = 1116
    const chartH = 310
    drawRoundedRect(ctx, padX, y, innerW, chartH, 18)
    ctx.fillStyle = '#ffffff'
    ctx.fill()
    ctx.strokeStyle = '#e2e8f0'
    ctx.lineWidth = 2
    ctx.stroke()

    ctx.font = `800 19px ${FONT_SANS}`
    ctx.fillStyle = '#1e293b'
    ctx.fillText('RECENT TELEMETRY SNAPSHOT (TEMP °C & VIBRATION mm/s)', padX + 26, y + 42)

    // Legend
    ctx.fillStyle = '#ef4444'
    ctx.fillRect(CANVAS_W - padX - 310, y + 29, 18, 6)
    ctx.font = `700 16px ${FONT_SANS}`
    ctx.fillStyle = '#475569'
    ctx.fillText('Temperature', CANVAS_W - padX - 284, y + 38)
    ctx.fillStyle = '#2563eb'
    ctx.fillRect(CANVAS_W - padX - 150, y + 29, 18, 6)
    ctx.fillStyle = '#475569'
    ctx.fillText('Vibration', CANVAS_W - padX - 124, y + 38)

    const samples = [...(machine.latestTelemetry ?? [])].sort(
        (a, b) => telemetryTimestamp(a.timestamp) - telemetryTimestamp(b.timestamp),
    )

    if (samples.length < 2) {
        ctx.font = `500 19px ${FONT_SANS}`
        ctx.fillStyle = '#64748b'
        ctx.fillText('Insufficient saved telemetry samples to plot a recent trend.', padX + 26, y + 170)
    } else {
        const plotX = padX + 80
        const plotY = y + 72
        const plotW = innerW - 150
        const plotH = 186

        // Horizontal gridlines
        for (let g = 0; g <= 4; g++) {
            const gy = plotY + (plotH / 4) * g
            ctx.beginPath()
            ctx.moveTo(plotX, gy)
            ctx.lineTo(plotX + plotW, gy)
            ctx.strokeStyle = '#f1f5f9'
            ctx.lineWidth = 1.5
            ctx.stroke()
        }

        const temps = samples.map(s => s.temperature).filter((v): v is number => typeof v === 'number')
        const vibs = samples.map(s => s.vibration).filter((v): v is number => typeof v === 'number')

        const drawSeries = (vals: (number | null)[], minV: number, maxV: number, color: string) => {
            const span = Math.max(0.5, maxV - minV)
            ctx.beginPath()
            let started = false
            vals.forEach((v, idx) => {
                if (typeof v !== 'number') {
                    started = false
                    return
                }
                const px = plotX + (idx / (vals.length - 1)) * plotW
                const py = plotY + plotH - ((v - minV) / span) * plotH
                if (!started) {
                    ctx.moveTo(px, py)
                    started = true
                } else {
                    ctx.lineTo(px, py)
                }
            })
            ctx.strokeStyle = color
            ctx.lineWidth = 4
            ctx.lineJoin = 'round'
            ctx.lineCap = 'round'
            ctx.stroke()

            vals.forEach((v, idx) => {
                if (typeof v !== 'number') return
                const px = plotX + (idx / (vals.length - 1)) * plotW
                const py = plotY + plotH - ((v - minV) / span) * plotH
                ctx.beginPath()
                ctx.arc(px, py, 5, 0, 2 * Math.PI)
                ctx.fillStyle = color
                ctx.fill()
            })
        }

        if (temps.length > 0) {
            const minT = Math.floor(Math.min(...temps) - 2)
            const maxT = Math.ceil(Math.max(...temps) + 2)
            drawSeries(samples.map(s => s.temperature), minT, maxT, '#ef4444')
            ctx.font = `600 15px ${FONT_MONO}`
            ctx.fillStyle = '#ef4444'
            ctx.textAlign = 'right'
            ctx.fillText(`${maxT}°C`, plotX - 12, plotY + 6)
            ctx.fillText(`${minT}°C`, plotX - 12, plotY + plotH + 4)
            ctx.textAlign = 'left'
        }

        if (vibs.length > 0) {
            const minV = Math.max(0, Math.floor((Math.min(...vibs) - 0.3) * 10) / 10)
            const maxV = Math.ceil((Math.max(...vibs) + 0.3) * 10) / 10
            drawSeries(samples.map(s => s.vibration), minV, maxV, '#2563eb')
            ctx.font = `600 15px ${FONT_MONO}`
            ctx.fillStyle = '#2563eb'
            ctx.fillText(`${maxV.toFixed(1)}`, plotX + plotW + 12, plotY + 6)
            ctx.fillText(`${minV.toFixed(1)}`, plotX + plotW + 12, plotY + plotH + 4)
        }

        // Start & end timestamps
        ctx.font = `600 15px ${FONT_MONO}`
        ctx.fillStyle = '#64748b'
        const firstLabel = new Date(telemetryTimestamp(samples[0].timestamp)).toLocaleTimeString('en-GB')
        const lastLabel = new Date(telemetryTimestamp(samples[samples.length - 1].timestamp)).toLocaleTimeString('en-GB')
        ctx.fillText(firstLabel, plotX, plotY + plotH + 30)
        ctx.textAlign = 'right'
        ctx.fillText(lastLabel, plotX + plotW, plotY + plotH + 30)
        ctx.textAlign = 'left'
    }

    // 6. RECENT INCIDENTS TABLE
    y = 1458
    const tableH = 516
    drawRoundedRect(ctx, padX, y, innerW, tableH, 18)
    ctx.fillStyle = '#ffffff'
    ctx.fill()
    ctx.strokeStyle = '#e2e8f0'
    ctx.lineWidth = 2
    ctx.stroke()

    ctx.font = `800 19px ${FONT_SANS}`
    ctx.fillStyle = '#1e293b'
    ctx.fillText('RECENT INCIDENTS LOG', padX + 26, y + 42)

    // Table header bar
    ctx.fillStyle = '#f8fafc'
    ctx.fillRect(padX + 2, y + 62, innerW - 4, 44)
    ctx.font = `700 15px ${FONT_SANS}`
    ctx.fillStyle = '#64748b'
    ctx.fillText('TIMESTAMP', padX + 26, y + 90)
    ctx.fillText('EVENT', padX + 280, y + 90)
    ctx.fillText('SEVERITY', padX + 1015, y + 90)
    ctx.fillText('STATUS', padX + 1185, y + 90)

    const incidents = (machine.recentIncidents ?? []).slice(0, 5)
    if (incidents.length === 0) {
        ctx.font = `500 19px ${FONT_SANS}`
        ctx.fillStyle = '#64748b'
        ctx.fillText('No recorded incidents for this machine.', padX + 26, y + 160)
    } else {
        incidents.forEach((inc, idx) => {
            const ry = y + 106 + idx * 78
            if (idx > 0) {
                ctx.beginPath()
                ctx.moveTo(padX + 20, ry)
                ctx.lineTo(padX + innerW - 20, ry)
                ctx.strokeStyle = '#f1f5f9'
                ctx.lineWidth = 1.5
                ctx.stroke()
            }

            const ts = new Date(telemetryTimestamp(inc.triggeredAt)).toLocaleString('en-GB', {
                day: '2-digit',
                month: 'short',
                year: 'numeric',
                hour: '2-digit',
                minute: '2-digit',
            })
            ctx.font = `600 16px ${FONT_MONO}`
            ctx.fillStyle = '#475569'
            ctx.fillText(ts, padX + 26, ry + 44)

            ctx.font = `500 18px ${FONT_SANS}`
            ctx.fillStyle = '#1e293b'
            ctx.fillText(fitText(ctx, inc.message, 710), padX + 280, ry + 44)

            const isCrit = inc.severity === 'Critical'
            drawRoundedRect(ctx, padX + 1010, ry + 22, 130, 32, 8)
            ctx.fillStyle = isCrit ? '#fee2e2' : '#fef3c7'
            ctx.fill()
            ctx.font = `700 15px ${FONT_SANS}`
            ctx.fillStyle = isCrit ? '#b91c1c' : '#b45309'
            ctx.fillText(inc.severity || 'Warning', padX + 1026, ry + 43)

            const isActive = inc.status === 'Active'
            drawRoundedRect(ctx, padX + 1180, ry + 22, 138, 32, 8)
            ctx.fillStyle = isActive ? '#fee2e2' : '#dcfce7'
            ctx.fill()
            ctx.fillStyle = isActive ? '#b91c1c' : '#15803d'
            ctx.fillText(inc.status, padX + 1196, ry + 43)
        })
    }

    // 7. FOOTER
    ctx.beginPath()
    ctx.moveTo(padX, 2020)
    ctx.lineTo(CANVAS_W - padX, 2020)
    ctx.strokeStyle = '#e2e8f0'
    ctx.lineWidth = 2
    ctx.stroke()

    ctx.font = `500 16px ${FONT_MONO}`
    ctx.fillStyle = '#94a3b8'
    ctx.fillText(`SmartFactory CMMS  ·  Asset ID: ${machine.id}`, padX, 2058)
    ctx.textAlign = 'right'
    ctx.fillText('Page 1 of 1', CANVAS_W - padX, 2058)
    ctx.textAlign = 'left'

    return canvas
}

/**
 * Generates and downloads a real A4 PDF diagnostic report for the machine.
 */
export function exportMachineDetailsPdf(input: MachinePdfReportInput): string {
    const canvas = renderReportCanvas(input)
    const jpegDataUrl = canvas.toDataURL('image/jpeg', 0.94)
    const jpegBytes = dataUrlToUint8Array(jpegDataUrl)
    const pdfBytes = buildSinglePageJpegPdf(jpegBytes, canvas.width, canvas.height)

    const today = new Date().toISOString().slice(0, 10)
    const slug = sanitizeFileSegment(input.machine.serialNumber || input.machine.name)
    const fileName = `SmartFactory_${slug}_${today}.pdf`

    const copy = new Uint8Array(pdfBytes.byteLength)
    copy.set(pdfBytes)
    const blob = new Blob([copy.buffer], { type: 'application/pdf' })
    const url = URL.createObjectURL(blob)
    try {
        const a = document.createElement('a')
        a.href = url
        a.download = fileName
        document.body.appendChild(a)
        a.click()
        document.body.removeChild(a)
    } finally {
        window.setTimeout(() => URL.revokeObjectURL(url), 1000)
    }

    return fileName
}
