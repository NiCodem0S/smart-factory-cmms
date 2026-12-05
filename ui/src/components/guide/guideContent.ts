export type GuideIconName =
    | 'compass'
    | 'dashboard'
    | 'factory'
    | 'cpu'
    | 'zap'
    | 'wrench'
    | 'chart'
    | 'alert'
    | 'calendar'
    | 'users'
    | 'settings'

export interface TourStep {
    id: string
    shortLabel: string
    title: string
    route: string
    sidebarPath: string
    icon: GuideIconName
    summary: string
    tryThis: string
    techTags: string[]
}

export interface PageGuide {
    id: string
    title: string
    icon: GuideIconName
    summary: string
    tryThis: string
    techTags: string[]
    relatedTourStepIndex?: number
}

export const TOUR_STEPS: TourStep[] = [
    {
        id: 'welcome',
        shortLabel: 'Overview',
        title: 'SmartFactory CMMS',
        route: '/dashboard',
        sidebarPath: '/dashboard',
        icon: 'compass',
        summary:
            'Every reading, alert, and production count runs live on the backend — nothing is hardcoded. You have full sandbox access to test controls, faults, and AI forecasts freely.',
        tryThis: 'Click Next to tour each module, or close anytime.',
        techTags: ['.NET 8', 'SignalR', 'Redis', 'ONNX AI'],
    },
    {
        id: 'dashboard',
        shortLabel: 'Live Ops',
        title: 'Live Operations',
        route: '/dashboard',
        sidebarPath: '/dashboard',
        icon: 'dashboard',
        summary:
            'Real-time plant overview: active alerts, power load, hall heatmap, and live line status.',
        tryThis: 'Click any heatmap tile, or open the violet Simulation Lab button.',
        techTags: ['SignalR Hub', 'Hall Scope', 'Live KPIs'],
    },
    {
        id: 'production',
        shortLabel: 'Lines',
        title: 'Production Lines',
        route: '/production',
        sidebarPath: '/production',
        icon: 'factory',
        summary:
            'Sequential lines with real dependencies: one faulted machine halts the entire line to 0 units/h.',
        tryThis: 'Click a line title to inspect OEE and energy usage.',
        techTags: ['Dependencies', 'Bottleneck', 'Line OEE'],
    },
    {
        id: 'machines',
        shortLabel: 'Fleet',
        title: 'Machine Fleet',
        route: '/machines',
        sidebarPath: '/machines',
        icon: 'cpu',
        summary:
            'Simulated twins and real IoT/PLC devices (SHA-256 keys) in Stress Radar or Sparkline Cards.',
        tryThis: 'Open Details on any machine for live charts, AI risk, and PDF export.',
        techTags: ['IoT Ingest', 'Chart.js', 'ONNX AI'],
    },
    {
        id: 'simulation',
        shortLabel: 'Simulation',
        title: 'Physics & Presets',
        route: '/simulation',
        sidebarPath: '/simulation',
        icon: 'zap',
        summary:
            '100ms backend physics engine: switch plant presets, toggle per-line auto-repair, or inject faults live.',
        tryThis: 'Pick a Factory Preset above or trigger a fault on any machine.',
        techTags: ['100ms Physics', 'Presets', 'Auto-Repair'],
    },
    {
        id: 'maintenance',
        shortLabel: 'Maintenance',
        title: 'Maintenance Kanban',
        route: '/maintenance',
        sidebarPath: '/maintenance',
        icon: 'wrench',
        summary:
            'Threshold breaches auto-log incidents; dispatch technicians and track repairs across Kanban columns.',
        tryThis: 'Drag a ticket to another column or click it to assign a technician.',
        techTags: ['Auto Incidents', 'Kanban', 'Deep Links'],
    },
    {
        id: 'analytics',
        shortLabel: 'Analytics',
        title: 'Analytics & ONNX AI',
        route: '/analytics',
        sidebarPath: '/analytics',
        icon: 'chart',
        summary:
            '7-day PyTorch CNN-GRU ONNX model (24h/72h failure risk) fused with Health Score, RUL, OEE, and CSV export.',
        tryThis: 'Scroll to Predictive Fleet Health to inspect AI forecasts or schedule a WO.',
        techTags: ['ONNX CNN-GRU', 'Health & RUL', 'OEE & CSV'],
    },
]

const PAGE_GUIDES: Record<string, PageGuide> = {
    dashboard: {
        id: 'dashboard',
        title: 'Live Operations',
        icon: 'dashboard',
        summary:
            'Live telemetry hub streaming active alerts, plant power, hall heatmap, and line throughput in real time.',
        tryThis: 'Click a heatmap tile, or open the violet Simulation Lab button.',
        techTags: ['SignalR', 'Live Rollups', 'Multi-Hall'],
        relatedTourStepIndex: 1,
    },
    production: {
        id: 'production',
        title: 'Production Lines',
        icon: 'factory',
        summary:
            'One faulted station halts the whole line until cleared; speed follows the slowest bottleneck.',
        tryThis: 'Click a line title for OEE details, or start/halt lines in the header.',
        techTags: ['Dependencies', 'Bottleneck', 'OEE'],
        relatedTourStepIndex: 2,
    },
    'production-detail': {
        id: 'production-detail',
        title: 'Line Details',
        icon: 'factory',
        summary:
            'Single-line OEE dial, assigned product SKU, energy load, incidents, and station order.',
        tryThis: 'Switch 24h / 7d / 30d at the top, or click any station.',
        techTags: ['OEE Dial', 'Product SKU', 'Stations'],
        relatedTourStepIndex: 2,
    },
    machines: {
        id: 'machines',
        title: 'Machine Fleet',
        icon: 'cpu',
        summary:
            'All simulated and real IoT/PLC machines in Stress Radar or Sparkline Cards.',
        tryThis: 'Open Details on any machine, or click + Add Machine for IoT setup.',
        techTags: ['Stress Radar', 'IoT Keys', 'Sparklines'],
        relatedTourStepIndex: 3,
    },
    'machine-detail': {
        id: 'machine-detail',
        title: 'Machine Diagnostics',
        icon: 'cpu',
        summary:
            'Live sensor charts, Health Score, 7-day ONNX 24h/72h failure forecast, alert thresholds, and PDF export.',
        tryThis: 'Open Simulation Control Panel (bottom-right) to inject a live fault.',
        techTags: ['ONNX AI', 'Chart.js', 'PDF Report'],
        relatedTourStepIndex: 3,
    },
    simulation: {
        id: 'simulation',
        title: 'Simulation Workspace',
        icon: 'zap',
        summary:
            '100ms backend physics control: plant presets, per-line auto-repair, and live parameter tuning.',
        tryThis: 'Switch a Factory Preset or edit any machine profile below.',
        techTags: ['100ms Physics', 'Presets', 'Auto-Repair'],
        relatedTourStepIndex: 4,
    },
    incidents: {
        id: 'incidents',
        title: 'Incident History',
        icon: 'alert',
        summary:
            'Auto-logged Warning and Critical threshold breaches across simulated and IoT machines.',
        tryThis: 'Click any row for sensor snapshots or to spawn a work order.',
        techTags: ['Auto-Detection', 'Snapshots', 'WO Dispatch'],
        relatedTourStepIndex: 5,
    },
    maintenance: {
        id: 'maintenance',
        title: 'Maintenance Kanban',
        icon: 'wrench',
        summary:
            'Track Critical, Predictive, and Routine work orders from Open to Resolved.',
        tryThis: 'Drag a ticket across columns or click it to edit notes.',
        techTags: ['Drag & Drop', 'Predictive WOs', 'Deep Links'],
        relatedTourStepIndex: 5,
    },
    analytics: {
        id: 'analytics',
        title: 'Analytics & ONNX AI',
        icon: 'chart',
        summary:
            'Energy & output trends, fault heatmaps, CSV export, and 7-day ONNX neural failure forecasts.',
        tryThis: 'Scroll to Predictive Fleet Health to view AI risk or schedule a WO.',
        techTags: ['ONNX CNN-GRU', 'RUL', 'OEE & CSV'],
        relatedTourStepIndex: 6,
    },
    planning: {
        id: 'planning',
        title: 'Products & Shifts',
        icon: 'calendar',
        summary:
            'Manage product SKUs assigned to lines and configure 24-hour shift windows.',
        tryThis: 'Inspect the 24h shift bar or add a new product SKU.',
        techTags: ['SKU Catalog', '24h Shifts', 'RBAC'],
    },
    team: {
        id: 'team',
        title: 'Team & Access',
        icon: 'users',
        summary:
            'Role scoping (SuperAdmin, HallAdmin, Technician) with instant security-stamp session revocation.',
        tryThis: 'Select any user to inspect permissions and hall scope.',
        techTags: ['JWT + RBAC', 'Hall Isolation', 'Revocation'],
    },
    settings: {
        id: 'settings',
        title: 'System Settings',
        icon: 'settings',
        summary:
            'Profile, theme, active JWT sessions, factory halls, and SQL telemetry retention.',
        tryThis: 'Switch tabs on the left to inspect sessions or retention rules.',
        techTags: ['Sessions', 'Retention', 'Theme'],
    },
}

export function resolvePageGuide(pathname: string): PageGuide {
    if (pathname.startsWith('/production/')) return PAGE_GUIDES['production-detail']
    if (pathname.startsWith('/production')) return PAGE_GUIDES.production
    if (pathname.startsWith('/machines/')) return PAGE_GUIDES['machine-detail']
    if (pathname.startsWith('/machines')) return PAGE_GUIDES.machines
    if (pathname.startsWith('/simulation')) return PAGE_GUIDES.simulation
    if (pathname.startsWith('/incidents')) return PAGE_GUIDES.incidents
    if (pathname.startsWith('/maintenance')) return PAGE_GUIDES.maintenance
    if (pathname.startsWith('/analytics')) return PAGE_GUIDES.analytics
    if (pathname.startsWith('/planning')) return PAGE_GUIDES.planning
    if (pathname.startsWith('/team')) return PAGE_GUIDES.team
    if (pathname.startsWith('/settings')) return PAGE_GUIDES.settings
    return PAGE_GUIDES.dashboard
}
