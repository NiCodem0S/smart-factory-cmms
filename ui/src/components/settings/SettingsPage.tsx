import { useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import {
    Activity,
    Building2,
    Check,
    Database,
    Eye,
    EyeOff,
    Globe,
    KeyRound,
    Laptop,
    Lock,
    LogOut,
    Menu,
    Moon,
    Pencil,
    Plus,
    RefreshCw,
    RotateCcw,
    Save,
    ShieldCheck,
    SlidersHorizontal,
    Smartphone,
    Sun,
    Trash2,
    TriangleAlert,
    User,
    X,
} from 'lucide-react'
import { useAuth } from '../../context/AuthContext'
import { useFactory } from '../../context/FactoryContext'
import { NavigationContext } from '../../context/NavigationContext'
import {
    changeOwnPassword,
    createSettingsHall,
    deleteSettingsHall,
    fetchActiveSessions,
    fetchSettingsOverview,
    renameSettingsHall,
    revokeAllOtherSessions,
    revokeUserSession,
    triggerDemoAutoHeal,
    triggerDemoSoftReset,
    triggerTelemetryRetentionPurge,
    updateOwnProfile,
    updatePlantSettings,
    updateTelemetryRetention,
} from '../../services/settingsService'
import { simulationError } from '../../services/simulationService'
import type {
    ActiveSessionItem,
    PlantSystemSettings,
    SettingsHallItem,
    SettingsOverview,
} from '../../types/settings'
import { shortHallPillName } from '../live_dashboard/operations/operationsHelpers'
import '../live_dashboard/operations/operations-dashboard.css'

const THEME_STORAGE_KEY = 'sf-operations-theme'

type SettingsTab = 'profile' | 'security' | 'plant' | 'halls' | 'telemetry'

const VALID_TABS: SettingsTab[] = ['profile', 'security', 'plant', 'halls', 'telemetry']

const TIMEZONES = [
    'UTC',
    'Europe/Warsaw',
    'Europe/Berlin',
    'Europe/London',
    'America/New_York',
    'America/Chicago',
    'Asia/Tokyo',
]

const CURRENCIES = ['PLN', 'EUR', 'USD', 'GBP']

const RETENTION_PRESETS = [7, 14, 30, 90, 365]

function initials(name: string): string {
    const parts = name.trim().split(/\s+/).filter(Boolean)
    if (parts.length >= 2) return `${parts[0][0]}${parts[1][0]}`.toUpperCase()
    return name.slice(0, 2).toUpperCase() || 'U'
}

function formatRoleLabel(role?: string): string {
    if (role === 'SuperAdmin') return 'Super Admin'
    if (role === 'HallAdmin') return 'Hall Admin'
    if (role === 'Technician') return 'Technician'
    return role || 'Operator'
}

function formatDateShort(utc?: string | null): string {
    if (!utc) return '—'
    const normalized = utc.endsWith('Z') || utc.includes('+') ? utc : `${utc}Z`
    const d = new Date(normalized)
    if (Number.isNaN(d.getTime())) return '—'
    return d.toLocaleString('en-GB', {
        day: '2-digit',
        month: 'short',
        year: 'numeric',
        hour: '2-digit',
        minute: '2-digit',
    })
}

function isMobileDevice(summary: string): boolean {
    const lower = summary.toLowerCase()
    return lower.includes('android') || lower.includes('ios')
}

function evaluatePasswordStrength(pw: string): { score: number; label: string; color: string } {
    if (!pw) return { score: 0, label: '', color: 'var(--sf-border-strong)' }
    let score = 0
    if (pw.length >= 8) score++
    if (pw.length >= 12) score++
    if (/[A-Z]/.test(pw) && /[a-z]/.test(pw)) score++
    if (/\d/.test(pw) && /[^A-Za-z0-9]/.test(pw)) score++
    if (score <= 1) return { score: 1, label: 'Weak', color: 'var(--sf-error)' }
    if (score === 2) return { score: 2, label: 'Fair', color: 'var(--sf-warning)' }
    if (score === 3) return { score: 3, label: 'Good', color: 'var(--sf-accent)' }
    return { score: 4, label: 'Strong', color: 'var(--sf-running)' }
}

function ToggleSwitch({
    checked,
    disabled,
    onToggle,
    label,
}: {
    checked: boolean
    disabled?: boolean
    onToggle: () => void
    label: string
}) {
    return (
        <button
            type="button"
            role="switch"
            aria-checked={checked}
            aria-label={label}
            disabled={disabled}
            onClick={onToggle}
            className="relative inline-flex items-center rounded-full transition-colors cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed shrink-0"
            style={{
                width: '40px',
                height: '22px',
                background: checked ? 'var(--sf-accent)' : 'var(--sf-border-strong)',
            }}
        >
            <span
                className="inline-block rounded-full bg-white shadow-xs transition-transform duration-150"
                style={{
                    width: '18px',
                    height: '18px',
                    transform: checked ? 'translateX(20px)' : 'translateX(2px)',
                }}
            />
        </button>
    )
}

export default function SettingsPage() {
    const { user, logout, updateCurrentUser } = useAuth()
    const { halls: contextHalls, selectedHallId, setSelectedHallId, refreshHalls } = useFactory()
    const navigation = useContext(NavigationContext)
    const [searchParams, setSearchParams] = useSearchParams()

    const isSuperAdmin = user?.role === 'SuperAdmin'
    const isAdmin = isSuperAdmin || user?.role === 'HallAdmin'

    const [theme, setTheme] = useState<'light' | 'dark'>(() =>
        localStorage.getItem(THEME_STORAGE_KEY) === 'dark' ? 'dark' : 'light',
    )

    const resolvedTab = useMemo<SettingsTab>(() => {
        const param = searchParams.get('tab') as SettingsTab | null
        if (param && VALID_TABS.includes(param)) {
            if (param === 'telemetry' && !isAdmin) return 'profile'
            return param
        }
        return 'profile'
    }, [searchParams, isAdmin])

    const setActiveTab = (tab: SettingsTab) => {
        setSearchParams(
            prev => {
                const next = new URLSearchParams(prev)
                if (tab === 'profile') next.delete('tab')
                else next.set('tab', tab)
                return next
            },
            { replace: true },
        )
    }

    const [data, setData] = useState<SettingsOverview | null>(null)
    const [sessions, setSessions] = useState<ActiveSessionItem[]>([])
    const [loading, setLoading] = useState(true)
    const [refreshing, setRefreshing] = useState(false)
    const [error, setError] = useState<string | null>(null)
    const hasLoadedRef = useRef(false)

    // Profile form (seeded immediately from AuthContext so Profile works even before API responds)
    const [profileName, setProfileName] = useState(() => user?.fullName ?? '')
    const [profileEmail, setProfileEmail] = useState(() => user?.email ?? '')
    const [savingProfile, setSavingProfile] = useState(false)

    // Password form
    const [currentPassword, setCurrentPassword] = useState('')
    const [newPassword, setNewPassword] = useState('')
    const [confirmPassword, setConfirmPassword] = useState('')
    const [showCurrentPw, setShowCurrentPw] = useState(false)
    const [showNewPw, setShowNewPw] = useState(false)
    const [showConfirmPw, setShowConfirmPw] = useState(false)
    const [savingPassword, setSavingPassword] = useState(false)

    // Sessions management
    const [revokingSessionId, setRevokingSessionId] = useState<string | null>(null)
    const [confirmRevokeOthers, setConfirmRevokeOthers] = useState(false)
    const [revokingAllSessions, setRevokingAllSessions] = useState(false)

    // Plant settings form
    const [plantDraft, setPlantDraft] = useState<PlantSystemSettings | null>(null)
    const [savingPlant, setSavingPlant] = useState(false)

    // Telemetry retention form (independent of plant form edits)
    const [retentionDaysDraft, setRetentionDaysDraft] = useState<number>(30)
    const [savingRetention, setSavingRetention] = useState(false)
    const [confirmPurge, setConfirmPurge] = useState(false)
    const [purgingTelemetry, setPurgingTelemetry] = useState(false)

    // Demo governance actions (secret Owner only)
    const [runningAutoHeal, setRunningAutoHeal] = useState(false)
    const [runningSoftReset, setRunningSoftReset] = useState(false)
    const [confirmSoftReset, setConfirmSoftReset] = useState(false)

    // Factory Halls CRUD
    const [newHallName, setNewHallName] = useState('')
    const [creatingHall, setCreatingHall] = useState(false)
    const [editingHallId, setEditingHallId] = useState<string | null>(null)
    const [editingHallName, setEditingHallName] = useState('')
    const [confirmDeleteHallId, setConfirmDeleteHallId] = useState<string | null>(null)
    const [busyHallId, setBusyHallId] = useState<string | null>(null)

    // Toast notification
    const [toast, setToast] = useState<{ text: string; tone: 'info' | 'error' } | null>(null)
    const toastTimerRef = useRef<number | null>(null)

    const showToast = useCallback((text: string, tone: 'info' | 'error' = 'info') => {
        setToast({ text, tone })
        if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current)
        toastTimerRef.current = window.setTimeout(() => setToast(null), 4000)
    }, [])

    useEffect(() => () => {
        if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current)
    }, [])

    // Keep profile defaults synced if AuthContext resolves after initial mount and no server data yet
    useEffect(() => {
        if (!hasLoadedRef.current && user) {
            setProfileName(prev => prev || user.fullName)
            setProfileEmail(prev => prev || user.email)
        }
    }, [user])

    const applyTheme = (next: 'light' | 'dark') => {
        setTheme(next)
        localStorage.setItem(THEME_STORAGE_KEY, next)
        window.dispatchEvent(new Event('sf-theme-change'))
    }

    const loadSettings = useCallback(async (signal?: AbortSignal, silent = false) => {
        if (silent || hasLoadedRef.current) setRefreshing(true)
        else setLoading(true)

        try {
            const [overviewResult, sessionsResult] = await Promise.allSettled([
                fetchSettingsOverview(signal),
                fetchActiveSessions(signal),
            ])

            if (signal?.aborted) return

            if (overviewResult.status === 'fulfilled') {
                const res = overviewResult.value
                hasLoadedRef.current = true
                setData(res)
                setProfileName(res.profile.fullName)
                setProfileEmail(res.profile.email)
                setPlantDraft(res.plantSettings)
                setRetentionDaysDraft(res.plantSettings.rawTelemetryRetentionDays)
                setSessions(
                    sessionsResult.status === 'fulfilled'
                        ? sessionsResult.value
                        : res.sessions,
                )
                setError(null)
            } else {
                const reason = overviewResult.reason
                if (
                    reason &&
                    typeof reason === 'object' &&
                    ('code' in reason && (reason as { code?: string }).code === 'ERR_CANCELED')
                ) {
                    return
                }
                if (sessionsResult.status === 'fulfilled') {
                    setSessions(sessionsResult.value)
                }
                setError(simulationError(reason))
            }
        } finally {
            if (!signal?.aborted) {
                setLoading(false)
                setRefreshing(false)
            }
        }
    }, [])

    useEffect(() => {
        const controller = new AbortController()
        void loadSettings(controller.signal, false)
        return () => controller.abort()
    }, [loadSettings])

    const activeProfile = useMemo(() => {
        if (data?.profile) return data.profile
        if (!user) return null
        return {
            id: user.id,
            fullName: user.fullName,
            email: user.email,
            role: user.role,
            factoryHallId: user.factoryHallId ?? null,
            factoryHallName: user.factoryHallName ?? null,
        }
    }, [data?.profile, user])

    const profileDirty = Boolean(
        activeProfile &&
            (profileName.trim() !== activeProfile.fullName ||
                profileEmail.trim().toLowerCase() !== activeProfile.email.toLowerCase()),
    )

    const plantDirty = Boolean(
        data &&
            plantDraft &&
            (plantDraft.siteName.trim() !== data.plantSettings.siteName ||
                plantDraft.timezone !== data.plantSettings.timezone ||
                plantDraft.currency !== data.plantSettings.currency ||
                Number(plantDraft.peakPowerLimitMw) !== Number(data.plantSettings.peakPowerLimitMw) ||
                (plantDraft.slackWebhookUrl ?? '').trim() !== (data.plantSettings.slackWebhookUrl ?? '') ||
                plantDraft.enableEmailAlerts !== data.plantSettings.enableEmailAlerts ||
                plantDraft.simulationAutomationEnabled !== data.plantSettings.simulationAutomationEnabled),
    )

    const retentionDirty = Boolean(
        data && Number(retentionDaysDraft) !== Number(data.plantSettings.rawTelemetryRetentionDays),
    )

    const displayHalls: SettingsHallItem[] = useMemo(() => {
        if (data?.halls) return data.halls
        return contextHalls.map(h => ({
            id: h.id,
            name: h.name,
            productionLinesCount: 0,
            activeMachinesCount: 0,
            assignedUsersCount: 0,
        }))
    }, [data?.halls, contextHalls])

    const demoMode = data?.demoMode ?? null
    const isDemoMode = Boolean(demoMode?.isEnabled ?? user?.demoModeEnabled)
    const isDemoOwner = Boolean(demoMode?.isDemoOwner ?? user?.isDemoOwner)
    const isDemoLocked = isDemoMode && !isDemoOwner
    const canEditPlant = isSuperAdmin && !isDemoLocked
    const canEditHalls = isSuperAdmin && !isDemoLocked
    const canEditRetention = isSuperAdmin && !isDemoLocked

    const otherSessionsCount = useMemo(
        () => sessions.filter(s => !s.isCurrentSession).length,
        [sessions],
    )

    const passwordStrength = useMemo(() => evaluatePasswordStrength(newPassword), [newPassword])
    const passwordMismatch = Boolean(confirmPassword && newPassword !== confirmPassword)

    const handleSaveProfile = async (e: React.FormEvent) => {
        e.preventDefault()
        if (!profileDirty || isDemoLocked) return
        setSavingProfile(true)
        try {
            const res = await updateOwnProfile({
                fullName: profileName.trim(),
                email: profileEmail.trim(),
            })
            updateCurrentUser(res.user, res.token)
            showToast('Profile details saved')
            await loadSettings(undefined, true)
        } catch (err) {
            showToast(simulationError(err), 'error')
        } finally {
            setSavingProfile(false)
        }
    }

    const handleChangePassword = async (e: React.FormEvent) => {
        e.preventDefault()
        if (isDemoLocked) return
        if (newPassword !== confirmPassword) {
            showToast('New password and confirmation do not match.', 'error')
            return
        }
        setSavingPassword(true)
        try {
            const res = await changeOwnPassword({
                currentPassword,
                newPassword,
            })
            setCurrentPassword('')
            setNewPassword('')
            setConfirmPassword('')
            setShowCurrentPw(false)
            setShowNewPw(false)
            setShowConfirmPw(false)
            showToast(
                res.revokedOtherSessions > 0
                    ? `Password updated (${res.revokedOtherSessions} other ${res.revokedOtherSessions === 1 ? 'session' : 'sessions'} revoked)`
                    : 'Password updated',
            )
            await loadSettings(undefined, true)
        } catch (err) {
            showToast(simulationError(err), 'error')
        } finally {
            setSavingPassword(false)
        }
    }

    const handleRevokeSession = async (sessionId: string) => {
        setRevokingSessionId(sessionId)
        try {
            await revokeUserSession(sessionId)
            showToast('Session revoked')
            await loadSettings(undefined, true)
        } catch (err) {
            showToast(simulationError(err), 'error')
        } finally {
            setRevokingSessionId(null)
        }
    }

    const handleRevokeOthers = async () => {
        setRevokingAllSessions(true)
        try {
            const res = await revokeAllOtherSessions()
            setConfirmRevokeOthers(false)
            showToast(
                res.revokedCount > 0
                    ? `Revoked ${res.revokedCount} other ${res.revokedCount === 1 ? 'session' : 'sessions'}`
                    : 'No other active sessions found',
            )
            await loadSettings(undefined, true)
        } catch (err) {
            showToast(simulationError(err), 'error')
        } finally {
            setRevokingAllSessions(false)
        }
    }

    const handleSavePlant = async (e: React.FormEvent) => {
        e.preventDefault()
        if (!plantDraft || !canEditPlant || !data) return
        setSavingPlant(true)
        try {
            const saved = await updatePlantSettings({
                ...plantDraft,
                siteName: plantDraft.siteName.trim(),
                slackWebhookUrl: plantDraft.slackWebhookUrl?.trim() || null,
                rawTelemetryRetentionDays: data.plantSettings.rawTelemetryRetentionDays,
            })
            setPlantDraft(saved)
            setData(prev => (prev ? { ...prev, plantSettings: saved } : prev))
            showToast('Plant configuration saved')
        } catch (err) {
            showToast(simulationError(err), 'error')
        } finally {
            setSavingPlant(false)
        }
    }

    const handleSaveRetention = async (e: React.FormEvent) => {
        e.preventDefault()
        if (!canEditRetention || !data) return
        const days = Math.round(Number(retentionDaysDraft))
        if (!Number.isFinite(days) || days < 1 || days > 3650) {
            showToast('Retention window must be between 1 and 3650 days.', 'error')
            return
        }
        setSavingRetention(true)
        try {
            let saved: PlantSystemSettings
            try {
                saved = await updateTelemetryRetention(days)
            } catch {
                // Graceful fallback if API binary has not been restarted yet for PUT /settings/retention
                saved = await updatePlantSettings({
                    ...data.plantSettings,
                    rawTelemetryRetentionDays: days,
                })
            }
            setRetentionDaysDraft(saved.rawTelemetryRetentionDays)
            setPlantDraft(prev => (prev ? { ...prev, rawTelemetryRetentionDays: saved.rawTelemetryRetentionDays } : saved))
            setData(prev => (prev ? { ...prev, plantSettings: saved } : prev))
            showToast(`Retention policy set to ${saved.rawTelemetryRetentionDays} days`)
        } catch (err) {
            showToast(simulationError(err), 'error')
        } finally {
            setSavingRetention(false)
        }
    }

    const handlePurgeTelemetry = async () => {
        if (!canEditRetention) return
        setPurgingTelemetry(true)
        try {
            const res = await triggerTelemetryRetentionPurge()
            setConfirmPurge(false)
            showToast(
                res.removedSamples > 0
                    ? `Purged ${res.removedSamples.toLocaleString('en-GB')} expired telemetry samples`
                    : `No samples older than ${res.retentionDays} days found`,
            )
            await loadSettings(undefined, true)
        } catch (err) {
            showToast(simulationError(err), 'error')
        } finally {
            setPurgingTelemetry(false)
        }
    }

    const handleRunDemoAutoHeal = async () => {
        if (!isDemoOwner) return
        setRunningAutoHeal(true)
        try {
            const res = await triggerDemoAutoHeal()
            showToast(
                res.healedLinesCount > 0 || res.healedMachinesCount > 0
                    ? `Auto-Heal restored ${res.healedLinesCount} line(s) and ${res.healedMachinesCount} machine(s)`
                    : 'All baseline lines and utility assets are already healthy',
            )
            await loadSettings(undefined, true)
        } catch (err) {
            showToast(simulationError(err), 'error')
        } finally {
            setRunningAutoHeal(false)
        }
    }

    const handleRunDemoSoftReset = async () => {
        if (!isDemoOwner) return
        setRunningSoftReset(true)
        try {
            const res = await triggerDemoSoftReset()
            setConfirmSoftReset(false)
            showToast(
                `Soft Reset complete: cleaned ${res.removedExtraWorkOrders} extra WOs, ${res.removedExtraLines} lines, ${res.removedExtraMachines} machines, reset ${res.resetProfilesCount} profiles`,
            )
            await Promise.all([loadSettings(undefined, true), refreshHalls()])
        } catch (err) {
            showToast(simulationError(err), 'error')
        } finally {
            setRunningSoftReset(false)
        }
    }

    const handleCreateHall = async (e: React.FormEvent) => {
        e.preventDefault()
        const name = newHallName.trim()
        if (name.length < 2 || !canEditHalls) return
        setCreatingHall(true)
        try {
            const created = await createSettingsHall(name)
            setNewHallName('')
            await Promise.all([loadSettings(undefined, true), refreshHalls()])
            showToast(`Added ${created.name}`)
        } catch (err) {
            showToast(simulationError(err), 'error')
        } finally {
            setCreatingHall(false)
        }
    }

    const handleRenameHall = async (hallId: string) => {
        const name = editingHallName.trim()
        if (name.length < 2 || !canEditHalls) return
        setBusyHallId(hallId)
        try {
            const updated = await renameSettingsHall(hallId, name)
            setEditingHallId(null)
            await Promise.all([loadSettings(undefined, true), refreshHalls()])
            showToast(`Renamed to ${updated.name}`)
        } catch (err) {
            showToast(simulationError(err), 'error')
        } finally {
            setBusyHallId(null)
        }
    }

    const handleDeleteHall = async (hallId: string, hallName: string) => {
        if (!canEditHalls) return
        setBusyHallId(hallId)
        try {
            await deleteSettingsHall(hallId)
            setConfirmDeleteHallId(null)
            if (selectedHallId === hallId) {
                setSelectedHallId(null)
            }
            await Promise.all([loadSettings(undefined, true), refreshHalls()])
            showToast(`Deleted ${hallName}`)
        } catch (err) {
            showToast(simulationError(err), 'error')
        } finally {
            setBusyHallId(null)
        }
    }

    const navItems: {
        id: SettingsTab
        label: string
        icon: typeof User
        visible: boolean
        badge?: string
        dotColor?: string
    }[] = [
        { id: 'profile', label: 'Profile & Workspace', icon: User, visible: true },
        {
            id: 'security',
            label: 'Security & Sessions',
            icon: ShieldCheck,
            visible: true,
            badge: sessions.length > 0 ? String(sessions.length) : undefined,
        },
        {
            id: 'plant',
            label: 'Plant Configuration',
            icon: SlidersHorizontal,
            visible: true,
            dotColor: plantDirty ? 'var(--sf-warning)' : undefined,
        },
        {
            id: 'halls',
            label: 'Factory Halls',
            icon: Building2,
            visible: true,
            badge: displayHalls.length > 0 ? String(displayHalls.length) : undefined,
        },
        {
            id: 'telemetry',
            label: 'Telemetry & Retention',
            icon: Database,
            visible: isAdmin,
            dotColor: data?.runtimeHealth
                ? data.runtimeHealth.redisConnected
                    ? 'var(--sf-running)'
                    : 'var(--sf-warning)'
                : undefined,
        },
    ]

    const inputStyle = {
        background: 'var(--sf-surface-2)',
        borderColor: 'var(--sf-border)',
        color: 'var(--sf-text)',
        colorScheme: theme as 'light' | 'dark',
    }

    const panelStyle = {
        background: 'var(--sf-surface)',
        borderColor: 'var(--sf-border)',
    }

    const renderUnavailableState = (sectionName: string) => (
        <div className="rounded-2xl border p-8 text-center space-y-3" style={panelStyle}>
            {loading ? (
                <div className="inline-flex items-center gap-2.5 text-xs font-semibold" style={{ color: 'var(--sf-muted)' }}>
                    <Activity className="w-4 h-4 animate-pulse" style={{ color: 'var(--sf-accent)' }} />
                    <span>Loading {sectionName}…</span>
                </div>
            ) : (
                <>
                    <TriangleAlert className="w-6 h-6 mx-auto" style={{ color: 'var(--sf-warning)' }} />
                    <div className="text-sm font-bold">Could not load {sectionName}</div>
                    <button
                        type="button"
                        onClick={() => void loadSettings(undefined, false)}
                        className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold cursor-pointer transition-colors"
                    >
                        <RefreshCw className="w-3.5 h-3.5" />
                        <span>Retry</span>
                    </button>
                </>
            )}
        </div>
    )

    return (
        <div
            className="sf-ops-root flex flex-col min-h-full relative"
            data-theme={theme}
            style={{ background: 'var(--sf-bg)' }}
        >
            {/* Sticky Top Bar */}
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
                        Settings
                    </h1>
                    {data?.plantSettings.siteName && (
                        <span
                            className="hidden sm:inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg border text-[11px] font-semibold truncate max-w-[280px]"
                            style={{
                                background: 'var(--sf-surface-2)',
                                borderColor: 'var(--sf-border)',
                                color: 'var(--sf-text-2)',
                            }}
                        >
                            <Building2 className="w-3 h-3 shrink-0" style={{ color: 'var(--sf-muted)' }} />
                            <span className="truncate">{data.plantSettings.siteName}</span>
                        </span>
                    )}
                    {isDemoMode && (
                        <span
                            className="hidden md:inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg border text-[11px] font-bold shrink-0"
                            style={
                                isDemoOwner
                                    ? {
                                          background: 'var(--sf-running-bg)',
                                          borderColor: 'color-mix(in srgb, var(--sf-running) 35%, transparent)',
                                          color: 'var(--sf-running)',
                                      }
                                    : {
                                          background: 'var(--sf-surface-2)',
                                          borderColor: 'var(--sf-border)',
                                          color: 'var(--sf-muted)',
                                      }
                            }
                            title={
                                isDemoOwner
                                    ? 'Signed in with private Plant Owner clearance'
                                    : 'Protected configuration is read-only in public demo mode; factory auto-heals and resets periodically'
                            }
                        >
                            {isDemoOwner ? (
                                <>
                                    <ShieldCheck className="w-3 h-3 shrink-0" />
                                    <span>Owner Clearance</span>
                                </>
                            ) : (
                                <>
                                    <Lock className="w-3 h-3 shrink-0" />
                                    <span>Public Demo · Resets every {demoMode?.softResetIntervalHours ?? 4}h</span>
                                </>
                            )}
                        </span>
                    )}
                </div>

                <div className="flex items-center gap-2">
                    <button
                        type="button"
                        disabled={refreshing}
                        onClick={() => void loadSettings(undefined, true)}
                        className="inline-flex items-center justify-center p-2 rounded-xl border cursor-pointer disabled:opacity-50"
                        style={{
                            background: 'var(--sf-surface)',
                            borderColor: 'var(--sf-border)',
                            color: 'var(--sf-text-2)',
                        }}
                        aria-label="Refresh settings"
                        title="Refresh"
                    >
                        <RefreshCw className={`w-4 h-4 ${refreshing ? 'animate-spin' : ''}`} />
                    </button>

                    <button
                        type="button"
                        onClick={() => applyTheme(theme === 'light' ? 'dark' : 'light')}
                        className="inline-flex items-center justify-center p-2 rounded-xl border cursor-pointer"
                        style={{
                            background: theme === 'dark' ? 'var(--sf-accent-soft)' : 'var(--sf-surface)',
                            borderColor: theme === 'dark' ? 'var(--sf-accent)' : 'var(--sf-border)',
                            color: theme === 'dark' ? 'var(--sf-accent)' : 'var(--sf-text-2)',
                        }}
                        aria-label="Toggle theme"
                        title={theme === 'light' ? 'Switch to Dark Mode' : 'Switch to Light Mode'}
                    >
                        {theme === 'light' ? <Moon className="w-4 h-4" /> : <Sun className="w-4 h-4" />}
                    </button>
                </div>
            </header>

            {/* Non-blocking Error Banner */}
            {error && (
                <div
                    role="alert"
                    className="border-b px-4 md:px-7 py-2.5 flex items-center gap-2.5 text-xs shrink-0"
                    style={{ background: 'var(--sf-warning-bg)', borderColor: 'var(--sf-warning)' }}
                >
                    <TriangleAlert className="w-4 h-4 shrink-0" style={{ color: 'var(--sf-warning)' }} />
                    <span className="flex-1 font-medium">{error}</span>
                    <button
                        type="button"
                        onClick={() => void loadSettings(undefined, false)}
                        className="font-bold underline cursor-pointer shrink-0"
                    >
                        Retry
                    </button>
                </div>
            )}

            {/* Main Two-Column Settings Shell (natural scroll, never collapses to 0px) */}
            <div className="flex-1 w-full max-w-[1280px] mx-auto px-4 sm:px-6 lg:px-8 py-6 lg:py-8">
                <div className="grid grid-cols-1 lg:grid-cols-[248px_minmax(0,1fr)] gap-6 lg:gap-8 items-start">
                    {/* LEFT NAVIGATION RAIL */}
                    <aside
                        className="rounded-2xl border overflow-hidden lg:sticky lg:top-[84px]"
                        style={panelStyle}
                    >
                        {/* Compact Operator Badge */}
                        {activeProfile && (
                            <div
                                className="px-4 py-3.5 border-b flex items-center gap-3"
                                style={{ borderColor: 'var(--sf-border)', background: 'var(--sf-surface-2)' }}
                            >
                                <div
                                    className="w-9 h-9 rounded-xl flex items-center justify-center text-xs font-black shrink-0"
                                    style={{
                                        background: 'var(--sf-accent-soft)',
                                        color: 'var(--sf-accent)',
                                    }}
                                >
                                    {initials(activeProfile.fullName)}
                                </div>
                                <div className="min-w-0 flex-1">
                                    <div className="text-xs font-extrabold truncate">{activeProfile.fullName}</div>
                                    <span
                                        className="inline-block mt-1 text-[10px] font-bold px-1.5 py-0.5 rounded-md leading-none"
                                        style={{
                                            background: 'var(--sf-accent-soft)',
                                            color: 'var(--sf-accent)',
                                        }}
                                    >
                                        {formatRoleLabel(activeProfile.role)}
                                    </span>
                                </div>
                            </div>
                        )}

                        {/* Navigation Tabs */}
                        <nav
                            aria-label="Settings sections"
                            className="p-2 flex lg:flex-col gap-1 overflow-x-auto"
                        >
                            {navItems
                                .filter(item => item.visible)
                                .map(item => {
                                    const Icon = item.icon
                                    const selected = resolvedTab === item.id
                                    return (
                                        <button
                                            key={item.id}
                                            type="button"
                                            onClick={() => setActiveTab(item.id)}
                                            className="relative flex items-center justify-between gap-2.5 px-3 py-2.5 rounded-xl text-xs font-bold transition-colors cursor-pointer shrink-0 text-left"
                                            style={{
                                                background: selected ? 'var(--sf-accent-soft)' : 'transparent',
                                                color: selected ? 'var(--sf-accent)' : 'var(--sf-text-2)',
                                            }}
                                        >
                                            <span className="flex items-center gap-2.5 min-w-0">
                                                <Icon className="w-4 h-4 shrink-0" />
                                                <span className="truncate">{item.label}</span>
                                            </span>
                                            <span className="flex items-center gap-1.5 shrink-0">
                                                {item.dotColor && (
                                                    <span
                                                        className="w-2 h-2 rounded-full"
                                                        style={{ background: item.dotColor }}
                                                    />
                                                )}
                                                {item.badge && (
                                                    <span
                                                        className="sf-ops-num text-[10.5px] font-extrabold px-1.5 py-0.5 rounded-md leading-none"
                                                        style={{
                                                            background: selected
                                                                ? 'color-mix(in srgb, var(--sf-accent) 16%, transparent)'
                                                                : 'var(--sf-surface-2)',
                                                            color: selected ? 'var(--sf-accent)' : 'var(--sf-muted)',
                                                        }}
                                                    >
                                                        {item.badge}
                                                    </span>
                                                )}
                                            </span>
                                        </button>
                                    )
                                })}
                        </nav>

                        {/* Sign Out Footer */}
                        <div
                            className="hidden lg:block p-2 border-t"
                            style={{ borderColor: 'var(--sf-border)' }}
                        >
                            <button
                                type="button"
                                onClick={() => void logout()}
                                className="w-full flex items-center gap-2.5 px-3 py-2 rounded-xl text-xs font-bold transition-colors cursor-pointer hover:opacity-85"
                                style={{ color: 'var(--sf-error)' }}
                            >
                                <LogOut className="w-4 h-4 shrink-0" />
                                <span>Sign Out</span>
                            </button>
                        </div>
                    </aside>

                    {/* RIGHT CONFIGURATION WORKBENCH */}
                    <section className="min-w-0 space-y-6">
                        {/* ===================================================== */}
                        {/* TAB 1: PROFILE & WORKSPACE                            */}
                        {/* ===================================================== */}
                        {resolvedTab === 'profile' && (
                            <>
                                {/* Account Identity & Profile Form */}
                                <form
                                    onSubmit={e => void handleSaveProfile(e)}
                                    className="rounded-2xl border overflow-hidden"
                                    style={panelStyle}
                                >
                                    <div
                                        className="px-6 py-4 border-b flex flex-wrap items-center justify-between gap-3"
                                        style={{ borderColor: 'var(--sf-border)' }}
                                    >
                                        <h2 className="text-xs font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                            Operator Account
                                        </h2>
                                        {activeProfile && (
                                            <div className="flex flex-wrap items-center gap-2">
                                                {isDemoLocked && (
                                                    <span
                                                        className="inline-flex items-center gap-1.5 text-[11px] font-bold px-2.5 py-1 rounded-full border"
                                                        style={{
                                                            background: 'var(--sf-surface-2)',
                                                            borderColor: 'var(--sf-border)',
                                                            color: 'var(--sf-muted)',
                                                        }}
                                                        title="Profile details are read-only in public demo mode"
                                                    >
                                                        <Lock className="w-3 h-3" />
                                                        Locked in Demo
                                                    </span>
                                                )}
                                                <span
                                                    className="inline-flex items-center gap-1.5 text-[11px] font-bold px-2.5 py-1 rounded-lg"
                                                    style={{
                                                        background: 'var(--sf-accent-soft)',
                                                        color: 'var(--sf-accent)',
                                                    }}
                                                >
                                                    {formatRoleLabel(activeProfile.role)}
                                                </span>
                                                <span
                                                    className="inline-flex items-center gap-1.5 text-[11px] font-semibold px-2.5 py-1 rounded-lg border"
                                                    style={{
                                                        background: 'var(--sf-surface-2)',
                                                        borderColor: 'var(--sf-border)',
                                                        color: 'var(--sf-text-2)',
                                                    }}
                                                >
                                                    {activeProfile.factoryHallName ? (
                                                        <>
                                                            <Building2 className="w-3 h-3" style={{ color: 'var(--sf-muted)' }} />
                                                            <span>{shortHallPillName(activeProfile.factoryHallName)}</span>
                                                        </>
                                                    ) : (
                                                        <>
                                                            <Globe className="w-3 h-3" style={{ color: 'var(--sf-muted)' }} />
                                                            <span>All Factory Halls</span>
                                                        </>
                                                    )}
                                                </span>
                                            </div>
                                        )}
                                    </div>

                                    <div className="p-6 grid grid-cols-1 sm:grid-cols-2 gap-4">
                                        <div>
                                            <label
                                                htmlFor="settings-full-name"
                                                className="block text-[11px] font-bold uppercase tracking-wider mb-1.5"
                                                style={{ color: 'var(--sf-muted)' }}
                                            >
                                                Full Name
                                            </label>
                                            <input
                                                id="settings-full-name"
                                                type="text"
                                                required
                                                minLength={2}
                                                maxLength={120}
                                                disabled={isDemoLocked}
                                                value={profileName}
                                                onChange={e => setProfileName(e.target.value)}
                                                className="w-full px-3.5 py-2.5 rounded-xl border text-xs font-semibold outline-none focus:border-blue-500 disabled:opacity-65 disabled:cursor-not-allowed"
                                                style={inputStyle}
                                            />
                                        </div>

                                        <div>
                                            <label
                                                htmlFor="settings-email"
                                                className="block text-[11px] font-bold uppercase tracking-wider mb-1.5"
                                                style={{ color: 'var(--sf-muted)' }}
                                            >
                                                Email Address
                                            </label>
                                            <input
                                                id="settings-email"
                                                type="email"
                                                required
                                                disabled={isDemoLocked}
                                                value={profileEmail}
                                                onChange={e => setProfileEmail(e.target.value)}
                                                className="w-full px-3.5 py-2.5 rounded-xl border text-xs font-semibold outline-none focus:border-blue-500 disabled:opacity-65 disabled:cursor-not-allowed"
                                                style={inputStyle}
                                            />
                                        </div>
                                    </div>

                                    <div
                                        className="px-6 py-3.5 border-t flex items-center justify-end gap-2"
                                        style={{ borderColor: 'var(--sf-border)', background: 'var(--sf-surface-2)' }}
                                    >
                                        {!isDemoLocked && profileDirty && activeProfile && (
                                            <button
                                                type="button"
                                                onClick={() => {
                                                    setProfileName(activeProfile.fullName)
                                                    setProfileEmail(activeProfile.email)
                                                }}
                                                className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-xl border text-xs font-bold cursor-pointer"
                                                style={{
                                                    background: 'var(--sf-surface)',
                                                    borderColor: 'var(--sf-border)',
                                                    color: 'var(--sf-text-2)',
                                                }}
                                            >
                                                <RotateCcw className="w-3.5 h-3.5" />
                                                <span>Reset</span>
                                            </button>
                                        )}
                                        <button
                                            type="submit"
                                            disabled={isDemoLocked || !profileDirty || savingProfile}
                                            title={isDemoLocked ? 'Profile details are locked in public demo mode' : undefined}
                                            className="inline-flex items-center gap-1.5 px-4 py-2 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold cursor-pointer disabled:opacity-45 disabled:cursor-not-allowed transition-colors"
                                        >
                                            {isDemoLocked ? <Lock className="w-3.5 h-3.5" /> : <Save className="w-3.5 h-3.5" />}
                                            <span>{isDemoLocked ? 'Locked in Demo' : savingProfile ? 'Saving…' : 'Save Profile'}</span>
                                        </button>
                                    </div>
                                </form>

                                {/* Interface Theme Picker */}
                                <div className="rounded-2xl border overflow-hidden" style={panelStyle}>
                                    <div
                                        className="px-6 py-4 border-b"
                                        style={{ borderColor: 'var(--sf-border)' }}
                                    >
                                        <h2 className="text-xs font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                            Interface Theme
                                        </h2>
                                    </div>

                                    <div className="p-6 grid grid-cols-1 sm:grid-cols-2 gap-4">
                                        {(
                                            [
                                                {
                                                    id: 'light',
                                                    label: 'Light Mode',
                                                    icon: Sun,
                                                    canvasBg: '#f1f5f9',
                                                    surfaceBg: '#ffffff',
                                                    railBg: '#0f172a',
                                                    accentBg: '#2563eb',
                                                },
                                                {
                                                    id: 'dark',
                                                    label: 'Dark Mode',
                                                    icon: Moon,
                                                    canvasBg: '#080d18',
                                                    surfaceBg: '#0f172a',
                                                    railBg: '#020617',
                                                    accentBg: '#38bdf8',
                                                },
                                            ] as const
                                        ).map(opt => {
                                            const active = theme === opt.id
                                            const Icon = opt.icon
                                            return (
                                                <button
                                                    key={opt.id}
                                                    type="button"
                                                    onClick={() => applyTheme(opt.id)}
                                                    className="rounded-2xl border p-4 text-left transition-all cursor-pointer space-y-3"
                                                    style={{
                                                        background: active ? 'var(--sf-accent-soft)' : 'var(--sf-surface-2)',
                                                        borderColor: active ? 'var(--sf-accent)' : 'var(--sf-border)',
                                                    }}
                                                >
                                                    <div
                                                        className="h-20 rounded-xl border overflow-hidden flex"
                                                        style={{
                                                            background: opt.canvasBg,
                                                            borderColor: 'rgba(148,163,184,0.28)',
                                                        }}
                                                    >
                                                        <div
                                                            className="w-9 h-full p-2 flex flex-col gap-1.5"
                                                            style={{ background: opt.railBg }}
                                                        >
                                                            <span className="h-1.5 w-full rounded-full" style={{ background: opt.accentBg }} />
                                                            <span className="h-1 w-4/5 rounded-full bg-slate-600" />
                                                            <span className="h-1 w-3/5 rounded-full bg-slate-700" />
                                                        </div>
                                                        <div className="flex-1 p-2.5 flex flex-col justify-between">
                                                            <div className="flex items-center justify-between">
                                                                <span className="h-1.5 w-16 rounded-full opacity-45 bg-slate-400" />
                                                                <span className="w-2 h-2 rounded-full" style={{ background: opt.accentBg }} />
                                                            </div>
                                                            <div className="grid grid-cols-3 gap-1.5">
                                                                {[0, 1, 2].map(k => (
                                                                    <div
                                                                        key={k}
                                                                        className="h-6 rounded-md"
                                                                        style={{ background: opt.surfaceBg }}
                                                                    />
                                                                ))}
                                                            </div>
                                                        </div>
                                                    </div>

                                                    <div className="flex items-center justify-between">
                                                        <span className="inline-flex items-center gap-2 text-xs font-extrabold">
                                                            <Icon className="w-3.5 h-3.5" />
                                                            {opt.label}
                                                        </span>
                                                        {active && (
                                                            <span className="w-5 h-5 rounded-full bg-blue-600 text-white flex items-center justify-center">
                                                                <Check className="w-3 h-3" />
                                                            </span>
                                                        )}
                                                    </div>
                                                </button>
                                            )
                                        })}
                                    </div>
                                </div>

                                {/* Active Workspace Scope */}
                                <div className="rounded-2xl border overflow-hidden" style={panelStyle}>
                                    <div
                                        className="px-6 py-4 border-b flex items-center justify-between gap-3"
                                        style={{ borderColor: 'var(--sf-border)' }}
                                    >
                                        <h2 className="text-xs font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                            Active Workspace Scope
                                        </h2>
                                        {!isSuperAdmin && (
                                            <span
                                                className="inline-flex items-center gap-1 text-[11px] font-semibold"
                                                style={{ color: 'var(--sf-muted)' }}
                                            >
                                                <Lock className="w-3 h-3" />
                                                Assigned Hall
                                            </span>
                                        )}
                                    </div>

                                    <div className="p-6">
                                        {isSuperAdmin ? (
                                            <div className="flex flex-wrap gap-2">
                                                <button
                                                    type="button"
                                                    onClick={() => {
                                                        setSelectedHallId(null)
                                                        showToast('Workspace scope set to All Factory Halls')
                                                    }}
                                                    className="inline-flex items-center gap-2 px-3.5 py-2 rounded-xl border text-xs font-bold cursor-pointer transition-colors"
                                                    style={{
                                                        background: selectedHallId === null ? 'var(--sf-accent-soft)' : 'var(--sf-surface-2)',
                                                        borderColor: selectedHallId === null ? 'var(--sf-accent)' : 'var(--sf-border)',
                                                        color: selectedHallId === null ? 'var(--sf-accent)' : 'var(--sf-text-2)',
                                                    }}
                                                >
                                                    <Globe className="w-3.5 h-3.5" />
                                                    <span>All Factory Halls</span>
                                                </button>
                                                {displayHalls.map(h => {
                                                    const active = selectedHallId === h.id
                                                    return (
                                                        <button
                                                            key={h.id}
                                                            type="button"
                                                            onClick={() => {
                                                                setSelectedHallId(h.id)
                                                                showToast(`Workspace scope set to ${shortHallPillName(h.name)}`)
                                                            }}
                                                            className="inline-flex items-center gap-2 px-3.5 py-2 rounded-xl border text-xs font-bold cursor-pointer transition-colors"
                                                            style={{
                                                                background: active ? 'var(--sf-accent-soft)' : 'var(--sf-surface-2)',
                                                                borderColor: active ? 'var(--sf-accent)' : 'var(--sf-border)',
                                                                color: active ? 'var(--sf-accent)' : 'var(--sf-text-2)',
                                                            }}
                                                        >
                                                            <Building2 className="w-3.5 h-3.5" />
                                                            <span>{h.name}</span>
                                                        </button>
                                                    )
                                                })}
                                            </div>
                                        ) : (
                                            <div className="flex items-center gap-2 text-xs font-bold">
                                                <Building2 className="w-4 h-4" style={{ color: 'var(--sf-accent)' }} />
                                                <span>{activeProfile?.factoryHallName ?? 'Unassigned'}</span>
                                            </div>
                                        )}
                                    </div>
                                </div>
                            </>
                        )}

                        {/* ===================================================== */}
                        {/* TAB 2: SECURITY & SESSIONS                            */}
                        {/* ===================================================== */}
                        {resolvedTab === 'security' && (
                            <>
                                {/* Change Password Panel */}
                                <form
                                    onSubmit={e => void handleChangePassword(e)}
                                    className="rounded-2xl border overflow-hidden"
                                    style={panelStyle}
                                >
                                    <div
                                        className="px-6 py-4 border-b flex flex-wrap items-center justify-between gap-2"
                                        style={{ borderColor: 'var(--sf-border)' }}
                                    >
                                        <div className="flex items-center gap-2">
                                            <KeyRound className="w-4 h-4 text-amber-500" />
                                            <h2 className="text-xs font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                                Change Password
                                            </h2>
                                        </div>
                                        {isDemoLocked && (
                                            <span
                                                className="inline-flex items-center gap-1.5 text-[11px] font-bold px-2.5 py-1 rounded-full border"
                                                style={{
                                                    background: 'var(--sf-surface-2)',
                                                    borderColor: 'var(--sf-border)',
                                                    color: 'var(--sf-muted)',
                                                }}
                                                title="Account credentials are locked in public demo mode"
                                            >
                                                <Lock className="w-3 h-3" />
                                                Locked in Demo
                                            </span>
                                        )}
                                    </div>

                                    <div className="p-6 space-y-4">
                                        <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
                                            <div>
                                                <label
                                                    htmlFor="settings-current-pw"
                                                    className="block text-[11px] font-bold uppercase tracking-wider mb-1.5"
                                                    style={{ color: 'var(--sf-muted)' }}
                                                >
                                                    Current Password
                                                </label>
                                                <div className="relative">
                                                    <input
                                                        id="settings-current-pw"
                                                        type={showCurrentPw ? 'text' : 'password'}
                                                        required
                                                        disabled={isDemoLocked}
                                                        autoComplete="current-password"
                                                        value={currentPassword}
                                                        onChange={e => setCurrentPassword(e.target.value)}
                                                        className="w-full pl-3.5 pr-9 py-2.5 rounded-xl border text-xs outline-none focus:border-blue-500 disabled:opacity-55 disabled:cursor-not-allowed"
                                                        style={inputStyle}
                                                    />
                                                    <button
                                                        type="button"
                                                        disabled={isDemoLocked}
                                                        onClick={() => setShowCurrentPw(v => !v)}
                                                        className="absolute right-2.5 top-1/2 -translate-y-1/2 p-1 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
                                                        style={{ color: 'var(--sf-muted)' }}
                                                        aria-label={showCurrentPw ? 'Hide password' : 'Show password'}
                                                    >
                                                        {showCurrentPw ? <EyeOff className="w-3.5 h-3.5" /> : <Eye className="w-3.5 h-3.5" />}
                                                    </button>
                                                </div>
                                            </div>

                                            <div>
                                                <label
                                                    htmlFor="settings-new-pw"
                                                    className="block text-[11px] font-bold uppercase tracking-wider mb-1.5"
                                                    style={{ color: 'var(--sf-muted)' }}
                                                >
                                                    New Password
                                                </label>
                                                <div className="relative">
                                                    <input
                                                        id="settings-new-pw"
                                                        type={showNewPw ? 'text' : 'password'}
                                                        required
                                                        disabled={isDemoLocked}
                                                        minLength={8}
                                                        maxLength={128}
                                                        autoComplete="new-password"
                                                        value={newPassword}
                                                        onChange={e => setNewPassword(e.target.value)}
                                                        className="w-full pl-3.5 pr-9 py-2.5 rounded-xl border text-xs outline-none focus:border-blue-500 disabled:opacity-55 disabled:cursor-not-allowed"
                                                        style={inputStyle}
                                                    />
                                                    <button
                                                        type="button"
                                                        disabled={isDemoLocked}
                                                        onClick={() => setShowNewPw(v => !v)}
                                                        className="absolute right-2.5 top-1/2 -translate-y-1/2 p-1 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
                                                        style={{ color: 'var(--sf-muted)' }}
                                                        aria-label={showNewPw ? 'Hide password' : 'Show password'}
                                                    >
                                                        {showNewPw ? <EyeOff className="w-3.5 h-3.5" /> : <Eye className="w-3.5 h-3.5" />}
                                                    </button>
                                                </div>
                                            </div>

                                            <div>
                                                <label
                                                    htmlFor="settings-confirm-pw"
                                                    className="block text-[11px] font-bold uppercase tracking-wider mb-1.5"
                                                    style={{ color: 'var(--sf-muted)' }}
                                                >
                                                    Confirm Password
                                                </label>
                                                <div className="relative">
                                                    <input
                                                        id="settings-confirm-pw"
                                                        type={showConfirmPw ? 'text' : 'password'}
                                                        required
                                                        disabled={isDemoLocked}
                                                        minLength={8}
                                                        maxLength={128}
                                                        autoComplete="new-password"
                                                        value={confirmPassword}
                                                        onChange={e => setConfirmPassword(e.target.value)}
                                                        className="w-full pl-3.5 pr-9 py-2.5 rounded-xl border text-xs outline-none focus:border-blue-500 disabled:opacity-55 disabled:cursor-not-allowed"
                                                        style={{
                                                            ...inputStyle,
                                                            borderColor: passwordMismatch ? 'var(--sf-error)' : 'var(--sf-border)',
                                                        }}
                                                    />
                                                    <button
                                                        type="button"
                                                        disabled={isDemoLocked}
                                                        onClick={() => setShowConfirmPw(v => !v)}
                                                        className="absolute right-2.5 top-1/2 -translate-y-1/2 p-1 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
                                                        style={{ color: 'var(--sf-muted)' }}
                                                        aria-label={showConfirmPw ? 'Hide password' : 'Show password'}
                                                    >
                                                        {showConfirmPw ? <EyeOff className="w-3.5 h-3.5" /> : <Eye className="w-3.5 h-3.5" />}
                                                    </button>
                                                </div>
                                            </div>
                                        </div>

                                        {/* Password Strength & Match Feedback */}
                                        {!isDemoLocked && (newPassword.length > 0 || passwordMismatch) && (
                                            <div className="flex flex-wrap items-center justify-between gap-3">
                                                {newPassword.length > 0 && (
                                                    <div className="flex items-center gap-2.5">
                                                        <div className="flex items-center gap-1">
                                                            {[1, 2, 3, 4].map(step => (
                                                                <span
                                                                    key={step}
                                                                    className="h-1.5 w-8 rounded-full transition-colors"
                                                                    style={{
                                                                        background:
                                                                            passwordStrength.score >= step
                                                                                ? passwordStrength.color
                                                                                : 'var(--sf-border)',
                                                                    }}
                                                                />
                                                            ))}
                                                        </div>
                                                        <span
                                                            className="text-[11px] font-bold"
                                                            style={{ color: passwordStrength.color }}
                                                        >
                                                            {passwordStrength.label}
                                                        </span>
                                                    </div>
                                                )}
                                                {passwordMismatch && (
                                                    <span className="text-[11px] font-bold" style={{ color: 'var(--sf-error)' }}>
                                                        Passwords do not match
                                                    </span>
                                                )}
                                            </div>
                                        )}
                                    </div>

                                    <div
                                        className="px-6 py-3.5 border-t flex items-center justify-end"
                                        style={{ borderColor: 'var(--sf-border)', background: 'var(--sf-surface-2)' }}
                                    >
                                        <button
                                            type="submit"
                                            disabled={
                                                isDemoLocked ||
                                                savingPassword ||
                                                !currentPassword ||
                                                newPassword.length < 8 ||
                                                passwordMismatch ||
                                                !confirmPassword
                                            }
                                            title={isDemoLocked ? 'Password changes are locked in public demo mode' : undefined}
                                            className="inline-flex items-center gap-1.5 px-4 py-2 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold cursor-pointer disabled:opacity-45 disabled:cursor-not-allowed transition-colors"
                                        >
                                            {isDemoLocked ? <Lock className="w-3.5 h-3.5" /> : <ShieldCheck className="w-3.5 h-3.5" />}
                                            <span>{isDemoLocked ? 'Locked in Demo' : savingPassword ? 'Updating…' : 'Update Password'}</span>
                                        </button>
                                    </div>
                                </form>

                                {/* Active Login Sessions */}
                                <div className="rounded-2xl border overflow-hidden" style={panelStyle}>
                                    <div
                                        className="px-6 py-4 border-b flex flex-wrap items-center justify-between gap-3"
                                        style={{ borderColor: 'var(--sf-border)' }}
                                    >
                                        <h2 className="text-xs font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                            Active Login Sessions ({sessions.length})
                                        </h2>

                                        {isDemoLocked ? (
                                            <span
                                                className="inline-flex items-center gap-1.5 text-[11px] font-bold px-2.5 py-1 rounded-full border"
                                                style={{
                                                    background: 'var(--sf-surface-2)',
                                                    borderColor: 'var(--sf-border)',
                                                    color: 'var(--sf-muted)',
                                                }}
                                                title="Revoking other visitors' sessions on shared demo accounts is disabled"
                                            >
                                                <Lock className="w-3 h-3" />
                                                Shared Demo Account
                                            </span>
                                        ) : otherSessionsCount > 0 && (
                                            <div className="flex items-center gap-2">
                                                {confirmRevokeOthers ? (
                                                    <>
                                                        <button
                                                            type="button"
                                                            disabled={revokingAllSessions}
                                                            onClick={() => void handleRevokeOthers()}
                                                            className="px-3 py-1.5 rounded-xl bg-red-600 hover:bg-red-700 text-white text-xs font-bold cursor-pointer disabled:opacity-50"
                                                        >
                                                            {revokingAllSessions
                                                                ? 'Revoking…'
                                                                : `Confirm Revoke (${otherSessionsCount})`}
                                                        </button>
                                                        <button
                                                            type="button"
                                                            onClick={() => setConfirmRevokeOthers(false)}
                                                            className="px-2.5 py-1.5 rounded-xl border text-xs font-bold cursor-pointer"
                                                            style={{
                                                                borderColor: 'var(--sf-border)',
                                                                color: 'var(--sf-text-2)',
                                                            }}
                                                        >
                                                            Cancel
                                                        </button>
                                                    </>
                                                ) : (
                                                    <button
                                                        type="button"
                                                        onClick={() => setConfirmRevokeOthers(true)}
                                                        className="px-3 py-1.5 rounded-xl border text-xs font-bold cursor-pointer transition-colors hover:border-red-500/60"
                                                        style={{
                                                            borderColor: 'var(--sf-border)',
                                                            color: 'var(--sf-error)',
                                                        }}
                                                    >
                                                        Revoke Other Sessions
                                                    </button>
                                                )}
                                            </div>
                                        )}
                                    </div>

                                    {loading && sessions.length === 0 ? (
                                        <div className="px-6 py-8 flex items-center justify-center gap-2 text-xs" style={{ color: 'var(--sf-muted)' }}>
                                            <Activity className="w-4 h-4 animate-pulse" style={{ color: 'var(--sf-accent)' }} />
                                            <span>Loading active sessions…</span>
                                        </div>
                                    ) : sessions.length === 0 ? (
                                        <div className="px-6 py-8 text-xs text-center" style={{ color: 'var(--sf-muted)' }}>
                                            No active refresh sessions recorded.
                                        </div>
                                    ) : (
                                        <div>
                                            {sessions.map((s, idx) => {
                                                const Mobile = isMobileDevice(s.deviceSummary)
                                                return (
                                                    <div
                                                        key={s.id}
                                                        className={`px-6 py-4 flex flex-wrap items-center justify-between gap-4 ${idx > 0 ? 'border-t' : ''}`}
                                                        style={{
                                                            borderColor: 'var(--sf-border)',
                                                            background: s.isCurrentSession ? 'var(--sf-surface-2)' : 'transparent',
                                                        }}
                                                    >
                                                        <div className="flex items-center gap-3.5 min-w-0">
                                                            <div
                                                                className="w-9 h-9 rounded-xl flex items-center justify-center shrink-0"
                                                                style={{
                                                                    background: s.isCurrentSession
                                                                        ? 'var(--sf-running-bg)'
                                                                        : 'var(--sf-surface-2)',
                                                                    color: s.isCurrentSession
                                                                        ? 'var(--sf-running)'
                                                                        : 'var(--sf-muted)',
                                                                }}
                                                            >
                                                                {Mobile ? (
                                                                    <Smartphone className="w-4 h-4" />
                                                                ) : (
                                                                    <Laptop className="w-4 h-4" />
                                                                )}
                                                            </div>
                                                            <div className="flex items-center gap-2 flex-wrap">
                                                                <span className="text-xs font-extrabold">
                                                                    {s.deviceSummary}
                                                                </span>
                                                                {s.isCurrentSession && (
                                                                    <span
                                                                        className="text-[10px] font-extrabold uppercase tracking-wider px-2 py-0.5 rounded-full"
                                                                        style={{
                                                                            background: 'var(--sf-running-bg)',
                                                                            color: 'var(--sf-running)',
                                                                        }}
                                                                    >
                                                                        Current Session
                                                                    </span>
                                                                )}
                                                            </div>
                                                        </div>

                                                        <div className="flex flex-wrap items-center gap-4 sm:gap-6 ml-auto">
                                                            <div className="text-right">
                                                                <div className="text-[10px] font-bold uppercase tracking-wider" style={{ color: 'var(--sf-muted)' }}>
                                                                    Signed In
                                                                </div>
                                                                <div className="sf-ops-num text-xs font-semibold">
                                                                    {formatDateShort(s.createdAtUtc)}
                                                                </div>
                                                            </div>
                                                            <div className="text-right">
                                                                <div className="text-[10px] font-bold uppercase tracking-wider" style={{ color: 'var(--sf-muted)' }}>
                                                                    Expires
                                                                </div>
                                                                <div className="sf-ops-num text-xs font-semibold">
                                                                    {formatDateShort(s.expiresAtUtc)}
                                                                </div>
                                                            </div>

                                                            {!s.isCurrentSession && !isDemoLocked && (
                                                                <button
                                                                    type="button"
                                                                    disabled={revokingSessionId === s.id}
                                                                    onClick={() => void handleRevokeSession(s.id)}
                                                                    className="px-2.5 py-1.5 rounded-lg border text-[11px] font-bold cursor-pointer transition-colors hover:border-red-500 disabled:opacity-45"
                                                                    style={{
                                                                        borderColor: 'var(--sf-border)',
                                                                        color: 'var(--sf-error)',
                                                                    }}
                                                                >
                                                                    {revokingSessionId === s.id ? '…' : 'Revoke'}
                                                                </button>
                                                            )}
                                                        </div>
                                                    </div>
                                                )
                                            })}
                                        </div>
                                    )}
                                </div>
                            </>
                        )}

                        {/* ===================================================== */}
                        {/* TAB 3: PLANT CONFIGURATION                            */}
                        {/* ===================================================== */}
                        {resolvedTab === 'plant' && (
                            !plantDraft ? (
                                renderUnavailableState('plant configuration')
                            ) : (
                                <form onSubmit={e => void handleSavePlant(e)} className="space-y-6">
                                    {/* Site & Limits Panel */}
                                    <div className="rounded-2xl border overflow-hidden" style={panelStyle}>
                                        <div
                                            className="px-6 py-4 border-b flex flex-wrap items-center justify-between gap-2"
                                            style={{ borderColor: 'var(--sf-border)' }}
                                        >
                                            <h2 className="text-xs font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                                Site Parameters
                                            </h2>
                                            {!canEditPlant && (
                                                <span
                                                    className="inline-flex items-center gap-1.5 text-[11px] font-bold px-2.5 py-1 rounded-full border"
                                                    style={{
                                                        background: 'var(--sf-surface-2)',
                                                        borderColor: 'var(--sf-border)',
                                                        color: 'var(--sf-muted)',
                                                    }}
                                                    title={
                                                        isSuperAdmin && isDemoLocked
                                                            ? 'Site configuration and webhook settings are locked in public demo mode'
                                                            : undefined
                                                    }
                                                >
                                                    <Lock className="w-3 h-3" />
                                                    {isSuperAdmin && isDemoLocked ? 'Locked in Demo' : 'Managed by Super Admin'}
                                                </span>
                                            )}
                                        </div>

                                        <div className="p-6 space-y-5">
                                            <div className="grid grid-cols-1 sm:grid-cols-2 gap-4">
                                                <div>
                                                    <label
                                                        htmlFor="settings-site-name"
                                                        className="block text-[11px] font-bold uppercase tracking-wider mb-1.5"
                                                        style={{ color: 'var(--sf-muted)' }}
                                                    >
                                                        Site Name
                                                    </label>
                                                    <input
                                                        id="settings-site-name"
                                                        type="text"
                                                        required
                                                        minLength={2}
                                                        maxLength={100}
                                                        disabled={!canEditPlant}
                                                        value={plantDraft.siteName}
                                                        onChange={e =>
                                                            setPlantDraft({ ...plantDraft, siteName: e.target.value })
                                                        }
                                                        className="w-full px-3.5 py-2.5 rounded-xl border text-xs font-semibold outline-none focus:border-blue-500 disabled:opacity-65 disabled:cursor-not-allowed"
                                                        style={inputStyle}
                                                    />
                                                </div>

                                                <div>
                                                    <label
                                                        htmlFor="settings-power-limit"
                                                        className="block text-[11px] font-bold uppercase tracking-wider mb-1.5"
                                                        style={{ color: 'var(--sf-muted)' }}
                                                    >
                                                        Peak Power Limit (MW)
                                                    </label>
                                                    <input
                                                        id="settings-power-limit"
                                                        type="number"
                                                        step="0.1"
                                                        min="0.1"
                                                        max="500"
                                                        required
                                                        disabled={!canEditPlant}
                                                        value={plantDraft.peakPowerLimitMw}
                                                        onChange={e =>
                                                            setPlantDraft({
                                                                ...plantDraft,
                                                                peakPowerLimitMw: Number(e.target.value),
                                                            })
                                                        }
                                                        className="w-full px-3.5 py-2.5 rounded-xl border sf-ops-num text-xs font-bold outline-none focus:border-blue-500 disabled:opacity-65 disabled:cursor-not-allowed"
                                                        style={inputStyle}
                                                    />
                                                </div>

                                                <div>
                                                    <label
                                                        htmlFor="settings-timezone"
                                                        className="block text-[11px] font-bold uppercase tracking-wider mb-1.5"
                                                        style={{ color: 'var(--sf-muted)' }}
                                                    >
                                                        Plant Timezone
                                                    </label>
                                                    <select
                                                        id="settings-timezone"
                                                        disabled={!canEditPlant}
                                                        value={plantDraft.timezone}
                                                        onChange={e =>
                                                            setPlantDraft({ ...plantDraft, timezone: e.target.value })
                                                        }
                                                        className="w-full px-3.5 py-2.5 rounded-xl border text-xs font-semibold outline-none focus:border-blue-500 disabled:opacity-65 disabled:cursor-not-allowed"
                                                        style={inputStyle}
                                                    >
                                                        {TIMEZONES.map(tz => (
                                                            <option key={tz} value={tz}>
                                                                {tz}
                                                            </option>
                                                        ))}
                                                    </select>
                                                </div>

                                                <div>
                                                    <label
                                                        htmlFor="settings-currency"
                                                        className="block text-[11px] font-bold uppercase tracking-wider mb-1.5"
                                                        style={{ color: 'var(--sf-muted)' }}
                                                    >
                                                        Reporting Currency
                                                    </label>
                                                    <select
                                                        id="settings-currency"
                                                        disabled={!canEditPlant}
                                                        value={plantDraft.currency}
                                                        onChange={e =>
                                                            setPlantDraft({ ...plantDraft, currency: e.target.value })
                                                        }
                                                        className="w-full px-3.5 py-2.5 rounded-xl border text-xs font-semibold outline-none focus:border-blue-500 disabled:opacity-65 disabled:cursor-not-allowed"
                                                        style={inputStyle}
                                                    >
                                                        {CURRENCIES.map(cur => (
                                                            <option key={cur} value={cur}>
                                                                {cur}
                                                            </option>
                                                        ))}
                                                    </select>
                                                </div>
                                            </div>

                                            {isSuperAdmin && (
                                                <div>
                                                    <div className="flex items-center justify-between gap-2 mb-1.5">
                                                        <label
                                                            htmlFor="settings-slack-webhook"
                                                            className="text-[11px] font-bold uppercase tracking-wider"
                                                            style={{ color: 'var(--sf-muted)' }}
                                                        >
                                                            Slack Alert Webhook URL (HTTPS)
                                                        </label>
                                                        <span
                                                            className="text-[10.5px] font-bold px-2 py-0.5 rounded-md"
                                                            style={{
                                                                background: !isDemoLocked && plantDraft.slackWebhookUrl?.trim()
                                                                    ? 'var(--sf-running-bg)'
                                                                    : 'var(--sf-surface-2)',
                                                                color: !isDemoLocked && plantDraft.slackWebhookUrl?.trim()
                                                                    ? 'var(--sf-running)'
                                                                    : 'var(--sf-muted)',
                                                            }}
                                                        >
                                                            {isDemoLocked
                                                                ? 'Owner Only'
                                                                : plantDraft.slackWebhookUrl?.trim()
                                                                  ? 'Configured'
                                                                  : 'Not Configured'}
                                                        </span>
                                                    </div>
                                                    <div className="flex items-center gap-2">
                                                        <input
                                                            id="settings-slack-webhook"
                                                            type="url"
                                                            disabled={!canEditPlant}
                                                            placeholder={
                                                                isDemoLocked
                                                                    ? 'Locked in public demo mode — owner only'
                                                                    : 'https://hooks.slack.com/services/...'
                                                            }
                                                            value={isDemoLocked ? '' : (plantDraft.slackWebhookUrl ?? '')}
                                                            onChange={e =>
                                                                setPlantDraft({
                                                                    ...plantDraft,
                                                                    slackWebhookUrl: e.target.value,
                                                                })
                                                            }
                                                            className="flex-1 px-3.5 py-2.5 rounded-xl border sf-ops-num text-xs outline-none focus:border-blue-500 disabled:opacity-65 disabled:cursor-not-allowed"
                                                            style={inputStyle}
                                                        />
                                                        {canEditPlant && plantDraft.slackWebhookUrl && (
                                                            <button
                                                                type="button"
                                                                onClick={() =>
                                                                    setPlantDraft({ ...plantDraft, slackWebhookUrl: '' })
                                                                }
                                                                className="p-2.5 rounded-xl border cursor-pointer"
                                                                style={{
                                                                    borderColor: 'var(--sf-border)',
                                                                    color: 'var(--sf-muted)',
                                                                }}
                                                                title="Clear webhook URL"
                                                                aria-label="Clear webhook URL"
                                                            >
                                                                <X className="w-3.5 h-3.5" />
                                                            </button>
                                                        )}
                                                    </div>
                                                </div>
                                            )}
                                        </div>
                                    </div>

                                    {/* Automation & Alert Controls Panel */}
                                    <div className="rounded-2xl border overflow-hidden" style={panelStyle}>
                                        <div
                                            className="px-6 py-4 border-b flex items-center justify-between gap-2"
                                            style={{ borderColor: 'var(--sf-border)' }}
                                        >
                                            <h2 className="text-xs font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                                Automation & Alerts
                                            </h2>
                                            {isSuperAdmin && isDemoLocked && (
                                                <span
                                                    className="inline-flex items-center gap-1.5 text-[11px] font-bold px-2.5 py-1 rounded-full border"
                                                    style={{
                                                        background: 'var(--sf-surface-2)',
                                                        borderColor: 'var(--sf-border)',
                                                        color: 'var(--sf-muted)',
                                                    }}
                                                >
                                                    <Lock className="w-3 h-3" />
                                                    Locked in Demo
                                                </span>
                                            )}
                                        </div>

                                        <div>
                                            {[
                                                {
                                                    key: 'auto',
                                                    label: 'Autonomous Simulation Recovery',
                                                    status: plantDraft.simulationAutomationEnabled ? 'Enabled' : 'Paused',
                                                    checked: plantDraft.simulationAutomationEnabled,
                                                    onToggle: () =>
                                                        setPlantDraft({
                                                            ...plantDraft,
                                                            simulationAutomationEnabled: !plantDraft.simulationAutomationEnabled,
                                                        }),
                                                },
                                                {
                                                    key: 'email',
                                                    label: 'Critical Incident Email Dispatch',
                                                    status: plantDraft.enableEmailAlerts ? 'Active' : 'Muted',
                                                    checked: plantDraft.enableEmailAlerts,
                                                    onToggle: () =>
                                                        setPlantDraft({
                                                            ...plantDraft,
                                                            enableEmailAlerts: !plantDraft.enableEmailAlerts,
                                                        }),
                                                },
                                            ].map((row, idx) => (
                                                <div
                                                    key={row.key}
                                                    className={`px-6 py-4 flex items-center justify-between gap-4 ${idx > 0 ? 'border-t' : ''}`}
                                                    style={{ borderColor: 'var(--sf-border)' }}
                                                >
                                                    <span className="text-xs font-extrabold">{row.label}</span>
                                                    <div className="flex items-center gap-3 shrink-0">
                                                        <span
                                                            className="text-[11px] font-bold"
                                                            style={{
                                                                color: row.checked
                                                                    ? 'var(--sf-running)'
                                                                    : 'var(--sf-muted)',
                                                            }}
                                                        >
                                                            {row.status}
                                                        </span>
                                                        <ToggleSwitch
                                                            checked={row.checked}
                                                            disabled={!canEditPlant}
                                                            onToggle={row.onToggle}
                                                            label={row.label}
                                                        />
                                                    </div>
                                                </div>
                                            ))}
                                        </div>

                                        {isSuperAdmin && (
                                            <div
                                                className="px-6 py-3.5 border-t flex items-center justify-end gap-2"
                                                style={{
                                                    borderColor: 'var(--sf-border)',
                                                    background: 'var(--sf-surface-2)',
                                                }}
                                            >
                                                {canEditPlant && plantDirty && data && (
                                                    <button
                                                        type="button"
                                                        onClick={() => setPlantDraft(data.plantSettings)}
                                                        className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-xl border text-xs font-bold cursor-pointer"
                                                        style={{
                                                            background: 'var(--sf-surface)',
                                                            borderColor: 'var(--sf-border)',
                                                            color: 'var(--sf-text-2)',
                                                        }}
                                                    >
                                                        <RotateCcw className="w-3.5 h-3.5" />
                                                        <span>Discard</span>
                                                    </button>
                                                )}
                                                <button
                                                    type="submit"
                                                    disabled={!canEditPlant || !plantDirty || savingPlant}
                                                    title={isDemoLocked ? 'Plant configuration is locked in public demo mode' : undefined}
                                                    className="inline-flex items-center gap-1.5 px-4 py-2 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold cursor-pointer disabled:opacity-45 disabled:cursor-not-allowed transition-colors"
                                                >
                                                    {isDemoLocked ? <Lock className="w-3.5 h-3.5" /> : <Save className="w-3.5 h-3.5" />}
                                                    <span>{isDemoLocked ? 'Locked in Demo' : savingPlant ? 'Saving…' : 'Save Plant Settings'}</span>
                                                </button>
                                            </div>
                                        )}
                                    </div>
                                </form>
                            )
                        )}

                        {/* ===================================================== */}
                        {/* TAB 4: FACTORY HALLS                                  */}
                        {/* ===================================================== */}
                        {resolvedTab === 'halls' && (
                            <div className="space-y-6">
                                {isSuperAdmin && (
                                    <form
                                        onSubmit={e => void handleCreateHall(e)}
                                        className="rounded-2xl border p-5 flex flex-col sm:flex-row items-stretch sm:items-center gap-3"
                                        style={panelStyle}
                                    >
                                        <input
                                            type="text"
                                            required
                                            disabled={!canEditHalls}
                                            minLength={2}
                                            maxLength={100}
                                            value={newHallName}
                                            onChange={e => setNewHallName(e.target.value)}
                                            placeholder={
                                                isDemoLocked
                                                    ? 'Adding factory halls is locked in public demo mode'
                                                    : 'New factory hall name (e.g. Hall C — Packaging & Logistics)'
                                            }
                                            className="flex-1 px-3.5 py-2.5 rounded-xl border text-xs font-semibold outline-none focus:border-blue-500 disabled:opacity-65 disabled:cursor-not-allowed"
                                            style={inputStyle}
                                        />
                                        <button
                                            type="submit"
                                            disabled={!canEditHalls || creatingHall || newHallName.trim().length < 2}
                                            title={isDemoLocked ? 'Factory hall management is locked in public demo mode' : undefined}
                                            className="inline-flex items-center justify-center gap-1.5 px-4 py-2.5 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold cursor-pointer disabled:opacity-45 disabled:cursor-not-allowed shrink-0 transition-colors"
                                        >
                                            {isDemoLocked ? <Lock className="w-3.5 h-3.5" /> : <Plus className="w-3.5 h-3.5" />}
                                            <span>{isDemoLocked ? 'Locked in Demo' : creatingHall ? 'Adding…' : 'Add Hall'}</span>
                                        </button>
                                    </form>
                                )}

                                <div className="rounded-2xl border overflow-hidden" style={panelStyle}>
                                    <div
                                        className="px-6 py-4 border-b flex flex-wrap items-center justify-between gap-2"
                                        style={{ borderColor: 'var(--sf-border)' }}
                                    >
                                        <h2 className="text-xs font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                            Configured Factory Halls ({displayHalls.length})
                                        </h2>
                                        {isSuperAdmin && selectedHallId !== null && (
                                            <button
                                                type="button"
                                                onClick={() => {
                                                    setSelectedHallId(null)
                                                    showToast('Scope reset to All Factory Halls')
                                                }}
                                                className="text-xs font-bold cursor-pointer"
                                                style={{ color: 'var(--sf-accent)' }}
                                            >
                                                Show All Halls
                                            </button>
                                        )}
                                    </div>

                                    {displayHalls.length === 0 ? (
                                        <div className="px-6 py-8 text-xs text-center" style={{ color: 'var(--sf-muted)' }}>
                                            No factory halls configured.
                                        </div>
                                    ) : (
                                        <div>
                                            {displayHalls.map((hall, idx) => {
                                                const isEditing = editingHallId === hall.id
                                                const isConfirmingDelete = confirmDeleteHallId === hall.id
                                                const isBusy = busyHallId === hall.id
                                                const isEmpty =
                                                    hall.activeMachinesCount === 0 && hall.productionLinesCount === 0
                                                const isSelectedScope = selectedHallId === hall.id
                                                const hasServerCounts = Boolean(data?.halls)

                                                return (
                                                    <div
                                                        key={hall.id}
                                                        className={`px-6 py-4 flex flex-wrap items-center justify-between gap-4 ${idx > 0 ? 'border-t' : ''}`}
                                                        style={{
                                                            borderColor: 'var(--sf-border)',
                                                            background: isSelectedScope
                                                                ? 'var(--sf-surface-2)'
                                                                : 'transparent',
                                                        }}
                                                    >
                                                        {isEditing ? (
                                                            <div className="flex items-center gap-2 flex-1 min-w-[220px]">
                                                                <input
                                                                    type="text"
                                                                    autoFocus
                                                                    value={editingHallName}
                                                                    onChange={e => setEditingHallName(e.target.value)}
                                                                    onKeyDown={e => {
                                                                        if (e.key === 'Enter') {
                                                                            e.preventDefault()
                                                                            void handleRenameHall(hall.id)
                                                                        } else if (e.key === 'Escape') {
                                                                            setEditingHallId(null)
                                                                        }
                                                                    }}
                                                                    className="flex-1 px-3 py-2 rounded-xl border text-xs font-bold outline-none focus:border-blue-500"
                                                                    style={inputStyle}
                                                                />
                                                                <button
                                                                    type="button"
                                                                    disabled={isBusy || editingHallName.trim().length < 2}
                                                                    onClick={() => void handleRenameHall(hall.id)}
                                                                    className="p-2 rounded-xl bg-blue-600 hover:bg-blue-700 text-white cursor-pointer disabled:opacity-45"
                                                                    title="Save name"
                                                                >
                                                                    <Check className="w-3.5 h-3.5" />
                                                                </button>
                                                                <button
                                                                    type="button"
                                                                    onClick={() => setEditingHallId(null)}
                                                                    className="p-2 rounded-xl border cursor-pointer"
                                                                    style={{
                                                                        borderColor: 'var(--sf-border)',
                                                                        color: 'var(--sf-muted)',
                                                                    }}
                                                                    title="Cancel"
                                                                >
                                                                    <X className="w-3.5 h-3.5" />
                                                                </button>
                                                            </div>
                                                        ) : (
                                                            <>
                                                                <div className="flex items-center gap-2.5 min-w-0 flex-1">
                                                                    <span className="text-xs font-extrabold truncate">
                                                                        {hall.name}
                                                                    </span>
                                                                    {isSelectedScope && (
                                                                        <span
                                                                            className="text-[10px] font-extrabold uppercase tracking-wider px-2 py-0.5 rounded-full shrink-0"
                                                                            style={{
                                                                                background: 'var(--sf-accent-soft)',
                                                                                color: 'var(--sf-accent)',
                                                                            }}
                                                                        >
                                                                            Active Scope
                                                                        </span>
                                                                    )}
                                                                </div>

                                                                {hasServerCounts && (
                                                                    <div className="flex items-center gap-5 shrink-0">
                                                                        <div className="text-right">
                                                                            <div className="text-[10px] font-bold uppercase tracking-wider" style={{ color: 'var(--sf-muted)' }}>
                                                                                Lines
                                                                            </div>
                                                                            <div className="sf-ops-num text-xs font-extrabold">
                                                                                {hall.productionLinesCount}
                                                                            </div>
                                                                        </div>
                                                                        <div className="text-right">
                                                                            <div className="text-[10px] font-bold uppercase tracking-wider" style={{ color: 'var(--sf-muted)' }}>
                                                                                Machines
                                                                            </div>
                                                                            <div className="sf-ops-num text-xs font-extrabold">
                                                                                {hall.activeMachinesCount}
                                                                            </div>
                                                                        </div>
                                                                        <div className="text-right">
                                                                            <div className="text-[10px] font-bold uppercase tracking-wider" style={{ color: 'var(--sf-muted)' }}>
                                                                                Crew
                                                                            </div>
                                                                            <div className="sf-ops-num text-xs font-extrabold">
                                                                                {hall.assignedUsersCount}
                                                                            </div>
                                                                        </div>
                                                                    </div>
                                                                )}

                                                                <div className="flex items-center gap-1.5 shrink-0">
                                                                    {isSuperAdmin && !isSelectedScope && (
                                                                        <button
                                                                            type="button"
                                                                            onClick={() => {
                                                                                setSelectedHallId(hall.id)
                                                                                showToast(`Scope switched to ${shortHallPillName(hall.name)}`)
                                                                            }}
                                                                            className="px-2.5 py-1.5 rounded-lg border text-[11px] font-bold cursor-pointer"
                                                                            style={{
                                                                                borderColor: 'var(--sf-border)',
                                                                                color: 'var(--sf-text-2)',
                                                                            }}
                                                                        >
                                                                            Select Scope
                                                                        </button>
                                                                    )}

                                                                    {isSuperAdmin && !isConfirmingDelete && (
                                                                        <>
                                                                            <button
                                                                                type="button"
                                                                                disabled={!canEditHalls}
                                                                                onClick={() => {
                                                                                    setConfirmDeleteHallId(null)
                                                                                    setEditingHallId(hall.id)
                                                                                    setEditingHallName(hall.name)
                                                                                }}
                                                                                className="p-1.5 rounded-lg border cursor-pointer disabled:opacity-35 disabled:cursor-not-allowed"
                                                                                style={{
                                                                                    borderColor: 'var(--sf-border)',
                                                                                    color: 'var(--sf-text-2)',
                                                                                }}
                                                                                title={isDemoLocked ? 'Locked in public demo mode' : 'Rename hall'}
                                                                                aria-label={`Rename ${hall.name}`}
                                                                            >
                                                                                <Pencil className="w-3.5 h-3.5" />
                                                                            </button>

                                                                            <button
                                                                                type="button"
                                                                                disabled={
                                                                                    !canEditHalls ||
                                                                                    !hasServerCounts ||
                                                                                    !isEmpty ||
                                                                                    displayHalls.length <= 1 ||
                                                                                    isBusy
                                                                                }
                                                                                onClick={() => setConfirmDeleteHallId(hall.id)}
                                                                                className="p-1.5 rounded-lg border cursor-pointer disabled:opacity-35 disabled:cursor-not-allowed"
                                                                                style={{
                                                                                    borderColor: 'var(--sf-border)',
                                                                                    color: 'var(--sf-error)',
                                                                                }}
                                                                                title={
                                                                                    isDemoLocked
                                                                                        ? 'Locked in public demo mode'
                                                                                        : !isEmpty
                                                                                          ? 'Remove machines and lines before deleting this hall'
                                                                                          : displayHalls.length <= 1
                                                                                            ? 'At least one factory hall must remain'
                                                                                            : 'Delete empty hall'
                                                                                }
                                                                                aria-label={`Delete ${hall.name}`}
                                                                            >
                                                                                <Trash2 className="w-3.5 h-3.5" />
                                                                            </button>
                                                                        </>
                                                                    )}

                                                                    {isSuperAdmin && isConfirmingDelete && (
                                                                        <>
                                                                            <button
                                                                                type="button"
                                                                                disabled={isBusy}
                                                                                onClick={() => void handleDeleteHall(hall.id, hall.name)}
                                                                                className="px-2.5 py-1.5 rounded-lg bg-red-600 hover:bg-red-700 text-white text-[11px] font-bold cursor-pointer disabled:opacity-50"
                                                                            >
                                                                                {isBusy ? '…' : 'Confirm Delete'}
                                                                            </button>
                                                                            <button
                                                                                type="button"
                                                                                onClick={() => setConfirmDeleteHallId(null)}
                                                                                className="px-2 py-1.5 rounded-lg border text-[11px] font-bold cursor-pointer"
                                                                                style={{
                                                                                    borderColor: 'var(--sf-border)',
                                                                                    color: 'var(--sf-text-2)',
                                                                                }}
                                                                            >
                                                                                Cancel
                                                                            </button>
                                                                        </>
                                                                    )}
                                                                </div>
                                                            </>
                                                        )}
                                                    </div>
                                                )
                                            })}
                                        </div>
                                    )}
                                </div>
                            </div>
                        )}

                        {/* ===================================================== */}
                        {/* TAB 5: TELEMETRY & RETENTION                          */}
                        {/* ===================================================== */}
                        {resolvedTab === 'telemetry' && isAdmin && (
                            !data?.runtimeHealth ? (
                                renderUnavailableState('telemetry diagnostics')
                            ) : (
                                <div className="space-y-6">
                                    {/* Pipeline Diagnostics Ledger */}
                                    <div className="rounded-2xl border overflow-hidden" style={panelStyle}>
                                        <div
                                            className="px-6 py-4 border-b flex items-center justify-between gap-3"
                                            style={{ borderColor: 'var(--sf-border)' }}
                                        >
                                            <h2 className="text-xs font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                                Telemetry Pipeline Diagnostics
                                            </h2>
                                            <span
                                                className="inline-flex items-center gap-1.5 text-[11px] font-extrabold px-2.5 py-1 rounded-full"
                                                style={{
                                                    background: data.runtimeHealth.redisConnected
                                                        ? 'var(--sf-running-bg)'
                                                        : 'var(--sf-warning-bg)',
                                                    color: data.runtimeHealth.redisConnected
                                                        ? 'var(--sf-running)'
                                                        : 'var(--sf-warning)',
                                                }}
                                            >
                                                <span
                                                    className="w-1.5 h-1.5 rounded-full"
                                                    style={{
                                                        background: data.runtimeHealth.redisConnected
                                                            ? 'var(--sf-running)'
                                                            : 'var(--sf-warning)',
                                                    }}
                                                />
                                                {data.runtimeHealth.redisConnected ? 'Redis Connected' : 'Redis Offline'}
                                            </span>
                                        </div>

                                        <div>
                                            {[
                                                {
                                                    label: 'Simulation Tick Interval',
                                                    val: `${data.runtimeHealth.defaultTickIntervalMs ?? 1000} ms`,
                                                },
                                                {
                                                    label: 'Live SignalR Broadcast Cadence',
                                                    val: `Every ${data.runtimeHealth.livePublishIntervalSeconds}s`,
                                                },
                                                {
                                                    label: 'SQL History Sampling Cadence',
                                                    val: `Every ${data.runtimeHealth.historySampleIntervalSeconds}s`,
                                                },
                                                {
                                                    label: 'Automation Loop Cadence',
                                                    val: `Every ${data.runtimeHealth.automationIntervalSeconds ?? 2}s`,
                                                },
                                                {
                                                    label: 'Autonomous Repair Delay Window',
                                                    val: `${data.runtimeHealth.automaticRepairMinSeconds}s – ${data.runtimeHealth.automaticRepairMaxSeconds}s`,
                                                },
                                                {
                                                    label: 'Scheduled Retention Sweep',
                                                    val: `Every ${data.runtimeHealth.telemetryCleanupIntervalHours}h (${(data.runtimeHealth.telemetryCleanupBatchSize ?? 5000).toLocaleString('en-GB')} rows/batch)`,
                                                },
                                                {
                                                    label: 'Oldest Stored Telemetry Sample',
                                                    val: formatDateShort(data.runtimeHealth.oldestTelemetryUtc),
                                                },
                                                {
                                                    label: 'Latest Stored Telemetry Sample',
                                                    val: formatDateShort(data.runtimeHealth.newestTelemetryUtc),
                                                },
                                            ].map((row, idx) => (
                                                <div
                                                    key={row.label}
                                                    className={`px-6 py-3.5 flex flex-wrap items-center justify-between gap-4 text-xs ${idx > 0 ? 'border-t' : ''}`}
                                                    style={{ borderColor: 'var(--sf-border)' }}
                                                >
                                                    <span className="font-semibold" style={{ color: 'var(--sf-text-2)' }}>
                                                        {row.label}
                                                    </span>
                                                    <span className="sf-ops-num font-extrabold">{row.val}</span>
                                                </div>
                                            ))}
                                        </div>
                                    </div>

                                    {/* Raw Telemetry Retention Policy */}
                                    <form
                                        onSubmit={e => void handleSaveRetention(e)}
                                        className="rounded-2xl border overflow-hidden"
                                        style={panelStyle}
                                    >
                                        <div
                                            className="px-6 py-4 border-b flex flex-wrap items-center justify-between gap-2"
                                            style={{ borderColor: 'var(--sf-border)' }}
                                        >
                                            <h2 className="text-xs font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                                Raw Telemetry Retention Policy
                                            </h2>
                                            {!canEditRetention && (
                                                <span
                                                    className="inline-flex items-center gap-1.5 text-[11px] font-bold px-2.5 py-1 rounded-full border"
                                                    style={{
                                                        background: 'var(--sf-surface-2)',
                                                        borderColor: 'var(--sf-border)',
                                                        color: 'var(--sf-muted)',
                                                    }}
                                                    title={
                                                        isSuperAdmin && isDemoLocked
                                                            ? 'Telemetry retention window is locked in public demo mode'
                                                            : undefined
                                                    }
                                                >
                                                    <Lock className="w-3 h-3" />
                                                    {isSuperAdmin && isDemoLocked ? 'Locked in Demo' : 'Managed by Super Admin'}
                                                </span>
                                            )}
                                        </div>

                                        <div className="p-6 space-y-5">
                                            <div className="flex flex-wrap items-end justify-between gap-4">
                                                <div className="space-y-2.5">
                                                    <label
                                                        htmlFor="settings-retention-days"
                                                        className="block text-[11px] font-bold uppercase tracking-wider"
                                                        style={{ color: 'var(--sf-muted)' }}
                                                    >
                                                        Retention Window (Days)
                                                    </label>
                                                    <div className="flex flex-wrap items-center gap-2">
                                                        <input
                                                            id="settings-retention-days"
                                                            type="number"
                                                            min={1}
                                                            max={3650}
                                                            required
                                                            disabled={!canEditRetention}
                                                            value={retentionDaysDraft}
                                                            onChange={e => setRetentionDaysDraft(Number(e.target.value))}
                                                            className="w-28 px-3.5 py-2 rounded-xl border sf-ops-num text-xs font-extrabold outline-none focus:border-blue-500 disabled:opacity-65 disabled:cursor-not-allowed"
                                                            style={inputStyle}
                                                        />
                                                        {isSuperAdmin && (
                                                            <div className="flex items-center gap-1">
                                                                {RETENTION_PRESETS.map(days => {
                                                                    const active = Number(retentionDaysDraft) === days
                                                                    return (
                                                                        <button
                                                                            key={days}
                                                                            type="button"
                                                                            disabled={!canEditRetention}
                                                                            onClick={() => setRetentionDaysDraft(days)}
                                                                            title={isDemoLocked ? 'Retention window is locked in public demo mode' : undefined}
                                                                            className="sf-ops-num px-2.5 py-2 rounded-xl border text-[11px] font-bold cursor-pointer transition-colors disabled:opacity-50 disabled:cursor-not-allowed"
                                                                            style={{
                                                                                background: active
                                                                                    ? 'var(--sf-accent-soft)'
                                                                                    : 'var(--sf-surface-2)',
                                                                                borderColor: active
                                                                                    ? 'var(--sf-accent)'
                                                                                    : 'var(--sf-border)',
                                                                                color: active
                                                                                    ? 'var(--sf-accent)'
                                                                                    : 'var(--sf-text-2)',
                                                                            }}
                                                                        >
                                                                            {days}d
                                                                        </button>
                                                                    )
                                                                })}
                                                            </div>
                                                        )}
                                                    </div>
                                                </div>

                                                {isSuperAdmin && (
                                                    <div className="flex items-center gap-2">
                                                        {canEditRetention && confirmPurge ? (
                                                            <>
                                                                <button
                                                                    type="button"
                                                                    disabled={purgingTelemetry}
                                                                    onClick={() => void handlePurgeTelemetry()}
                                                                    className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-xl bg-amber-600 hover:bg-amber-700 text-white text-xs font-bold cursor-pointer disabled:opacity-50"
                                                                >
                                                                    <Database className="w-3.5 h-3.5" />
                                                                    <span>
                                                                        {purgingTelemetry
                                                                            ? 'Purging…'
                                                                            : `Confirm Purge (>${data.plantSettings.rawTelemetryRetentionDays}d)`}
                                                                    </span>
                                                                </button>
                                                                <button
                                                                    type="button"
                                                                    onClick={() => setConfirmPurge(false)}
                                                                    className="px-3 py-2 rounded-xl border text-xs font-bold cursor-pointer"
                                                                    style={{
                                                                        borderColor: 'var(--sf-border)',
                                                                        color: 'var(--sf-text-2)',
                                                                    }}
                                                                >
                                                                    Cancel
                                                                </button>
                                                            </>
                                                        ) : (
                                                            <button
                                                                type="button"
                                                                disabled={!canEditRetention}
                                                                onClick={() => setConfirmPurge(true)}
                                                                title={isDemoLocked ? 'Manual telemetry purge is locked in public demo mode' : undefined}
                                                                className="inline-flex items-center gap-1.5 px-4 py-2 rounded-xl border text-xs font-bold cursor-pointer transition-colors hover:border-amber-500 disabled:opacity-45 disabled:cursor-not-allowed"
                                                                style={{
                                                                    background: 'var(--sf-surface-2)',
                                                                    borderColor: 'var(--sf-border)',
                                                                    color: 'var(--sf-text)',
                                                                }}
                                                            >
                                                                {isDemoLocked ? <Lock className="w-3.5 h-3.5" style={{ color: 'var(--sf-muted)' }} /> : <Database className="w-3.5 h-3.5 text-amber-500" />}
                                                                <span>Purge Expired Samples Now</span>
                                                            </button>
                                                        )}
                                                    </div>
                                                )}
                                            </div>
                                        </div>

                                        {isSuperAdmin && (
                                            <div
                                                className="px-6 py-3.5 border-t flex items-center justify-end gap-2"
                                                style={{
                                                    borderColor: 'var(--sf-border)',
                                                    background: 'var(--sf-surface-2)',
                                                }}
                                            >
                                                {canEditRetention && retentionDirty && (
                                                    <button
                                                        type="button"
                                                        onClick={() =>
                                                            setRetentionDaysDraft(
                                                                data.plantSettings.rawTelemetryRetentionDays,
                                                            )
                                                        }
                                                        className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-xl border text-xs font-bold cursor-pointer"
                                                        style={{
                                                            background: 'var(--sf-surface)',
                                                            borderColor: 'var(--sf-border)',
                                                            color: 'var(--sf-text-2)',
                                                        }}
                                                    >
                                                        <RotateCcw className="w-3.5 h-3.5" />
                                                        <span>Reset</span>
                                                    </button>
                                                )}
                                                <button
                                                    type="submit"
                                                    disabled={!canEditRetention || !retentionDirty || savingRetention}
                                                    title={isDemoLocked ? 'Telemetry retention window is locked in public demo mode' : undefined}
                                                    className="inline-flex items-center gap-1.5 px-4 py-2 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold cursor-pointer disabled:opacity-45 disabled:cursor-not-allowed transition-colors"
                                                >
                                                    {isDemoLocked ? <Lock className="w-3.5 h-3.5" /> : <Save className="w-3.5 h-3.5" />}
                                                    <span>{isDemoLocked ? 'Locked in Demo' : savingRetention ? 'Saving…' : 'Save Retention'}</span>
                                                </button>
                                            </div>
                                        )}
                                    </form>

                                    {/* Demo Sandbox Governance (Auto-Heal & Soft Reset) */}
                                    {isDemoMode && demoMode && (
                                        <div className="rounded-2xl border overflow-hidden" style={panelStyle}>
                                            <div
                                                className="px-6 py-4 border-b flex flex-wrap items-center justify-between gap-2"
                                                style={{ borderColor: 'var(--sf-border)' }}
                                            >
                                                <h2 className="text-xs font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                                    Demo Sandbox Auto-Heal & Soft Reset
                                                </h2>
                                                <span
                                                    className="inline-flex items-center gap-1.5 text-[11px] font-bold px-2.5 py-1 rounded-full border"
                                                    style={
                                                        isDemoOwner
                                                            ? {
                                                                  background: 'var(--sf-running-bg)',
                                                                  borderColor: 'color-mix(in srgb, var(--sf-running) 35%, transparent)',
                                                                  color: 'var(--sf-running)',
                                                              }
                                                            : {
                                                                  background: 'var(--sf-surface-2)',
                                                                  borderColor: 'var(--sf-border)',
                                                                  color: 'var(--sf-muted)',
                                                              }
                                                    }
                                                >
                                                    {isDemoOwner ? (
                                                        <>
                                                            <ShieldCheck className="w-3 h-3" />
                                                            Owner Controls Unlocked
                                                        </>
                                                    ) : (
                                                        <>
                                                            <Lock className="w-3 h-3" />
                                                            Automated Schedule
                                                        </>
                                                    )}
                                                </span>
                                            </div>

                                            <div>
                                                {[
                                                    {
                                                        label: 'Auto-Heal Check Cadence',
                                                        val: `Every ${demoMode.autoHealIntervalMinutes}m (resumes lines halted >${demoMode.haltedLineHealMinutes}m)`,
                                                    },
                                                    {
                                                        label: 'Soft Reset Cadence',
                                                        val: `Every ${demoMode.softResetIntervalHours}h (preserves telemetry & OEE history)`,
                                                    },
                                                    {
                                                        label: 'Last Auto-Heal Sweep',
                                                        val: formatDateShort(demoMode.lastAutoHealAtUtc),
                                                    },
                                                    {
                                                        label: 'Last Soft Reset',
                                                        val: formatDateShort(demoMode.lastSoftResetAtUtc),
                                                    },
                                                    {
                                                        label: 'Next Scheduled Soft Reset',
                                                        val: formatDateShort(demoMode.nextSoftResetAtUtc),
                                                    },
                                                ].map((row, idx) => (
                                                    <div
                                                        key={row.label}
                                                        className={`px-6 py-3.5 flex flex-wrap items-center justify-between gap-4 text-xs ${idx > 0 ? 'border-t' : ''}`}
                                                        style={{ borderColor: 'var(--sf-border)' }}
                                                    >
                                                        <span className="font-semibold" style={{ color: 'var(--sf-text-2)' }}>
                                                            {row.label}
                                                        </span>
                                                        <span className="sf-ops-num font-extrabold">{row.val}</span>
                                                    </div>
                                                ))}
                                            </div>

                                            {isDemoOwner && (
                                                <div
                                                    className="px-6 py-3.5 border-t flex flex-wrap items-center justify-end gap-2"
                                                    style={{
                                                        borderColor: 'var(--sf-border)',
                                                        background: 'var(--sf-surface-2)',
                                                    }}
                                                >
                                                    <button
                                                        type="button"
                                                        disabled={runningAutoHeal || runningSoftReset}
                                                        onClick={() => void handleRunDemoAutoHeal()}
                                                        className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-xl border text-xs font-bold cursor-pointer disabled:opacity-50"
                                                        style={{
                                                            background: 'var(--sf-surface)',
                                                            borderColor: 'var(--sf-border)',
                                                            color: 'var(--sf-text)',
                                                        }}
                                                    >
                                                        <Activity className="w-3.5 h-3.5" style={{ color: 'var(--sf-running)' }} />
                                                        <span>{runningAutoHeal ? 'Healing…' : 'Run Auto-Heal Now'}</span>
                                                    </button>

                                                    {confirmSoftReset ? (
                                                        <>
                                                            <button
                                                                type="button"
                                                                disabled={runningSoftReset}
                                                                onClick={() => void handleRunDemoSoftReset()}
                                                                className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-xl bg-amber-600 hover:bg-amber-700 text-white text-xs font-bold cursor-pointer disabled:opacity-50"
                                                            >
                                                                <RotateCcw className="w-3.5 h-3.5" />
                                                                <span>{runningSoftReset ? 'Resetting…' : 'Confirm Soft Reset'}</span>
                                                            </button>
                                                            <button
                                                                type="button"
                                                                onClick={() => setConfirmSoftReset(false)}
                                                                className="px-3 py-2 rounded-xl border text-xs font-bold cursor-pointer"
                                                                style={{
                                                                    borderColor: 'var(--sf-border)',
                                                                    color: 'var(--sf-text-2)',
                                                                }}
                                                            >
                                                                Cancel
                                                            </button>
                                                        </>
                                                    ) : (
                                                        <button
                                                            type="button"
                                                            disabled={runningAutoHeal || runningSoftReset}
                                                            onClick={() => setConfirmSoftReset(true)}
                                                            className="inline-flex items-center gap-1.5 px-4 py-2 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold cursor-pointer disabled:opacity-50 transition-colors"
                                                        >
                                                            <RotateCcw className="w-3.5 h-3.5" />
                                                            <span>Run Soft Reset Now</span>
                                                        </button>
                                                    )}
                                                </div>
                                            )}
                                        </div>
                                    )}
                                </div>
                            )
                        )}
                    </section>
                </div>
            </div>

            {/* Toast Notification */}
            {toast && (
                <div
                    role="status"
                    aria-live="polite"
                    className="sf-ops-toast fixed bottom-6 left-6 md:left-[280px] z-50 px-4 py-2.5 rounded-xl border text-xs font-semibold shadow-xl flex items-center gap-2 max-w-md"
                    style={{
                        background: 'var(--sf-surface)',
                        borderColor: toast.tone === 'error' ? 'var(--sf-error)' : 'var(--sf-accent)',
                        color: 'var(--sf-text)',
                    }}
                >
                    <span
                        className="w-2 h-2 rounded-full shrink-0"
                        style={{ background: toast.tone === 'error' ? 'var(--sf-error)' : 'var(--sf-accent)' }}
                    />
                    <span>{toast.text}</span>
                </div>
            )}
        </div>
    )
}
