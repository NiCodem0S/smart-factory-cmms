import { useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react'
import ReactDOM from 'react-dom'
import { Link } from 'react-router-dom'
import {
    Activity,
    ArrowUpRight,
    Building2,
    Check,
    Clock,
    Copy,
    Crown,
    Globe,
    KeyRound,
    Lock,
    Menu,
    Moon,
    RefreshCw,
    RotateCcw,
    Save,
    Search,
    Shield,
    ShieldCheck,
    Sun,
    TriangleAlert,
    UserPlus,
    Wrench,
    X,
} from 'lucide-react'
import { useAuth } from '../../context/AuthContext'
import { useFactory } from '../../context/FactoryContext'
import { NavigationContext } from '../../context/NavigationContext'
import { useTheme } from '../../context/ThemeContext'
import {
    createTeamUser,
    fetchTeamOverview,
    resetTeamUserPassword,
    updateTeamUser,
} from '../../services/teamService'
import { simulationError } from '../../services/simulationService'
import type { TeamMember, TeamOverview, TeamRole } from '../../types/team'
import Select from '../common/Select'
import { shortHallPillName } from '../live_dashboard/operations/operationsHelpers'
import '../live_dashboard/operations/operations-dashboard.css'

const PRIMARY_DEMO_ADMIN_EMAIL = 'admin@smartfactory.com'

interface RoleMeta {
    role: TeamRole
    label: string
    shortLabel: string
    tagline: string
    fg: string
    soft: string
    border: string
    gradient: string
    icon: typeof Crown
}

const ROLE_META: Record<TeamRole, RoleMeta> = {
    SuperAdmin: {
        role: 'SuperAdmin',
        label: 'Super Admin',
        shortLabel: 'Super',
        tagline: 'Plant-wide governance across all halls, shifts & admin clearances',
        fg: '#8b5cf6',
        soft: 'rgba(139, 92, 246, 0.13)',
        border: 'rgba(139, 92, 246, 0.36)',
        gradient: 'linear-gradient(135deg, rgba(139, 92, 246, 0.14) 0%, rgba(59, 130, 246, 0.04) 55%, transparent 100%)',
        icon: Crown,
    },
    HallAdmin: {
        role: 'HallAdmin',
        label: 'Hall Admin',
        shortLabel: 'Hall',
        tagline: 'Full operational ownership of assigned hall, lines & technician crew',
        fg: '#3b82f6',
        soft: 'rgba(59, 130, 246, 0.13)',
        border: 'rgba(59, 130, 246, 0.36)',
        gradient: 'linear-gradient(135deg, rgba(59, 130, 246, 0.14) 0%, rgba(16, 185, 129, 0.04) 55%, transparent 100%)',
        icon: ShieldCheck,
    },
    Technician: {
        role: 'Technician',
        label: 'Technician',
        shortLabel: 'Tech',
        tagline: 'Shop-floor diagnostics, incident response & work order execution',
        fg: '#10b981',
        soft: 'rgba(16, 185, 129, 0.13)',
        border: 'rgba(16, 185, 129, 0.36)',
        gradient: 'linear-gradient(135deg, rgba(16, 185, 129, 0.14) 0%, rgba(59, 130, 246, 0.03) 55%, transparent 100%)',
        icon: Wrench,
    },
}

interface CapabilityRule {
    id: string
    label: string
    detail: string
    allowed: TeamRole[]
}

const CAPABILITIES: CapabilityRule[] = [
    {
        id: 'telemetry',
        label: 'Live Telemetry & Fleet Diagnostics',
        detail: 'Monitor real-time sensor streams, wear models & predictive health scores',
        allowed: ['SuperAdmin', 'HallAdmin', 'Technician'],
    },
    {
        id: 'workorders',
        label: 'Incident Triage & Work Orders',
        detail: 'Acknowledge faults, dispatch predictive repairs & close maintenance tickets',
        allowed: ['SuperAdmin', 'HallAdmin', 'Technician'],
    },
    {
        id: 'lines',
        label: 'Production Lines & Product Catalog',
        detail: 'Switch active products on lines, manage SKUs & rotate IoT device keys',
        allowed: ['SuperAdmin', 'HallAdmin'],
    },
    {
        id: 'hall-crew',
        label: 'Hall Technician Provisioning',
        detail: 'Create technicians in assigned hall, reset credentials & revoke sessions',
        allowed: ['SuperAdmin', 'HallAdmin'],
    },
    {
        id: 'shifts',
        label: 'Work Shift Schedule Architecture',
        detail: 'Create, edit & retire plant-wide shift definitions across all halls',
        allowed: ['SuperAdmin'],
    },
    {
        id: 'global-gov',
        label: 'Cross-Hall & Admin Governance',
        detail: 'Switch across all factory halls, promote Hall Admins & manage Super Admins',
        allowed: ['SuperAdmin'],
    },
]

function initials(name: string): string {
    const parts = name.trim().split(/\s+/)
    if (parts.length >= 2) return `${parts[0][0]}${parts[1][0]}`.toUpperCase()
    return name.slice(0, 2).toUpperCase() || 'U'
}

function formatDueRelative(dueUtc: string | null): { text: string; overdue: boolean } | null {
    if (!dueUtc) return null
    const normalized = dueUtc.endsWith('Z') || dueUtc.includes('+') ? dueUtc : `${dueUtc}Z`
    const diffMs = new Date(normalized).getTime() - Date.now()
    const hours = Math.round(diffMs / 3_600_000)
    if (hours < 0) {
        const abs = Math.abs(hours)
        return { text: abs >= 48 ? `${Math.round(abs / 24)}d overdue` : `${abs}h overdue`, overdue: true }
    }
    if (hours < 24) return { text: `due in ${Math.max(1, hours)}h`, overdue: false }
    return { text: `due in ${Math.round(hours / 24)}d`, overdue: false }
}

interface RosterGroup {
    key: string
    label: string
    accent: string
    members: TeamMember[]
}

export default function TeamAccessPage() {
    const { user } = useAuth()
    const { halls, selectedHallId, setSelectedHallId, isLoadingHalls } = useFactory()
    const navigation = useContext(NavigationContext)
    const isSuperAdmin = user?.role === 'SuperAdmin'
    const isAdmin = isSuperAdmin || user?.role === 'HallAdmin'

    const { theme, toggleTheme } = useTheme()
    const [roleFilter, setRoleFilter] = useState<TeamRole | 'All'>('All')
    const [search, setSearch] = useState('')
    const [data, setData] = useState<TeamOverview | null>(null)
    const [loading, setLoading] = useState(true)
    const [refreshing, setRefreshing] = useState(false)
    const [error, setError] = useState<string | null>(null)

    // Master-detail selection + inline draft inspector state
    const [selectedId, setSelectedId] = useState<string | null>(null)
    const [draftName, setDraftName] = useState('')
    const [draftRole, setDraftRole] = useState<TeamRole>('Technician')
    const [draftHallId, setDraftHallId] = useState<string>('')
    const [savingInspector, setSavingInspector] = useState(false)
    const [togglingStatus, setTogglingStatus] = useState(false)
    const [copiedEmail, setCopiedEmail] = useState(false)

    // Add Member modal
    const [createModalOpen, setCreateModalOpen] = useState(false)
    const [newName, setNewName] = useState('')
    const [newEmail, setNewEmail] = useState('')
    const [newUserPassword, setNewUserPassword] = useState('')
    const [newRole, setNewRole] = useState<TeamRole>('Technician')
    const [newHallId, setNewHallId] = useState<string>('')

    // Reset password modal
    const [resetTarget, setResetTarget] = useState<TeamMember | null>(null)
    const [resetPasswordValue, setResetPasswordValue] = useState('')

    const [savingModal, setSavingModal] = useState(false)
    const [modalError, setModalError] = useState<string | null>(null)
    const [toast, setToast] = useState<string | null>(null)
    const toastTimerRef = useRef<number | null>(null)

    const showToast = (msg: string) => {
        setToast(msg)
        if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current)
        toastTimerRef.current = window.setTimeout(() => setToast(null), 3500)
    }

    useEffect(() => () => {
        if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current)
    }, [])

    const loadTeam = useCallback(
        async (signal?: AbortSignal, silent = false) => {
            if (!isAdmin) {
                setLoading(false)
                return
            }
            if (silent) setRefreshing(true)
            else setLoading(prev => prev || !data)
            try {
                const res = await fetchTeamOverview(isSuperAdmin ? selectedHallId : null, signal)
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
        [isAdmin, isSuperAdmin, selectedHallId],
    )

    useEffect(() => {
        const controller = new AbortController()
        void loadTeam(controller.signal, Boolean(data))
        return () => controller.abort()
    }, [loadTeam])

    const members = data?.members ?? []

    const filteredMembers = useMemo(() => {
        const q = search.trim().toLowerCase()
        return members.filter(m => {
            if (roleFilter !== 'All' && m.role !== roleFilter) return false
            if (!q) return true
            return (
                m.fullName.toLowerCase().includes(q) ||
                m.email.toLowerCase().includes(q) ||
                (m.factoryHallName ?? '').toLowerCase().includes(q)
            )
        })
    }, [members, roleFilter, search])

    // Spatial / clearance grouping (no plain table!)
    const rosterGroups = useMemo<RosterGroup[]>(() => {
        const groups: RosterGroup[] = []
        const activeSupers = filteredMembers.filter(m => m.isActive && m.role === 'SuperAdmin')
        if (activeSupers.length > 0) {
            groups.push({
                key: 'global',
                label: 'Global Command',
                accent: '#8b5cf6',
                members: activeSupers,
            })
        }

        const hallMap = new Map<string, { label: string; list: TeamMember[] }>()
        for (const m of filteredMembers) {
            if (!m.isActive || m.role === 'SuperAdmin') continue
            const key = m.factoryHallId ?? 'unassigned'
            const label = m.factoryHallName ? shortHallPillName(m.factoryHallName) : 'Unassigned Scope'
            const existing = hallMap.get(key)
            if (existing) existing.list.push(m)
            else hallMap.set(key, { label, list: [m] })
        }
        Array.from(hallMap.entries())
            .sort((a, b) => a[1].label.localeCompare(b[1].label))
            .forEach(([key, entry]) => {
                groups.push({
                    key: `hall-${key}`,
                    label: entry.label,
                    accent: '#3b82f6',
                    members: entry.list,
                })
            })

        const disabled = filteredMembers.filter(m => !m.isActive)
        if (disabled.length > 0) {
            groups.push({
                key: 'disabled',
                label: 'Suspended Access',
                accent: '#ef4444',
                members: disabled,
            })
        }

        return groups
    }, [filteredMembers])

    // Ensure a member is always selected when the roster has items
    useEffect(() => {
        if (filteredMembers.length === 0) {
            setSelectedId(null)
            return
        }
        if (!selectedId || !filteredMembers.some(m => m.id === selectedId)) {
            setSelectedId(filteredMembers[0].id)
        }
    }, [filteredMembers, selectedId])

    const selectedMember = useMemo(
        () => filteredMembers.find(m => m.id === selectedId) ?? members.find(m => m.id === selectedId) ?? null,
        [filteredMembers, members, selectedId],
    )

    // Sync inline inspector draft whenever the selected member changes or refreshes
    useEffect(() => {
        if (!selectedMember) return
        setDraftName(selectedMember.fullName)
        setDraftRole(selectedMember.role)
        setDraftHallId(selectedMember.factoryHallId ?? halls[0]?.id ?? '')
        setCopiedEmail(false)
    }, [
        selectedMember?.id,
        selectedMember?.fullName,
        selectedMember?.role,
        selectedMember?.factoryHallId,
        halls,
    ])

    const isDemoLocked = Boolean(user?.demoModeEnabled && !user?.isDemoOwner)
    const isProtectedDemoAdmin = Boolean(
        isDemoLocked &&
            selectedMember &&
            selectedMember.email.toLowerCase() === PRIMARY_DEMO_ADMIN_EMAIL,
    )
    const canEditSelected = !isDemoLocked && (selectedMember
        ? isSuperAdmin
            ? true
            : selectedMember.role === 'Technician' && !selectedMember.isCurrentUser
        : false)
    const canEditRoleScope = Boolean(
        selectedMember &&
            isSuperAdmin &&
            !selectedMember.isCurrentUser &&
            !isProtectedDemoAdmin,
    )

    const effectiveDraftHallId = draftRole === 'SuperAdmin' ? null : draftHallId || null
    const isDirty = Boolean(
        selectedMember &&
            ((canEditSelected && draftName.trim() !== selectedMember.fullName) ||
                (canEditRoleScope &&
                    (draftRole !== selectedMember.role ||
                        effectiveDraftHallId !== selectedMember.factoryHallId))),
    )

    const resetDraft = () => {
        if (!selectedMember) return
        setDraftName(selectedMember.fullName)
        setDraftRole(selectedMember.role)
        setDraftHallId(selectedMember.factoryHallId ?? halls[0]?.id ?? '')
    }

    const handleSaveInspector = async () => {
        if (!selectedMember || (!canEditSelected && !canEditRoleScope) || !isDirty) return
        const nextName = canEditSelected ? draftName.trim() : selectedMember.fullName
        const nextRole = canEditRoleScope ? draftRole : selectedMember.role
        const nextHallId = canEditRoleScope ? effectiveDraftHallId : selectedMember.factoryHallId
        if (nextName.length < 2) {
            showToast('Full name must be at least 2 characters.')
            return
        }
        setSavingInspector(true)
        try {
            await updateTeamUser(selectedMember.id, {
                fullName: nextName,
                role: nextRole,
                factoryHallId: nextHallId,
                isActive: selectedMember.isActive,
            })
            const securityNote =
                nextRole !== selectedMember.role || nextHallId !== selectedMember.factoryHallId
                    ? ' (active sessions revoked)'
                    : ''
            showToast(`Updated clearance for ${nextName}${securityNote}`)
            await loadTeam(undefined, true)
        } catch (err) {
            showToast(simulationError(err))
        } finally {
            setSavingInspector(false)
        }
    }

    const handleToggleActive = async (m: TeamMember) => {
        if (m.isCurrentUser || !canEditSelected) return
        setTogglingStatus(true)
        try {
            await updateTeamUser(m.id, {
                fullName: m.fullName,
                role: m.role,
                factoryHallId: m.factoryHallId,
                isActive: !m.isActive,
            })
            showToast(
                m.isActive
                    ? `Suspended ${m.fullName} & revoked refresh tokens`
                    : `Restored active access for ${m.fullName}`,
            )
            await loadTeam(undefined, true)
        } catch (err) {
            showToast(simulationError(err))
        } finally {
            setTogglingStatus(false)
        }
    }

    const openCreateModal = () => {
        setNewName('')
        setNewEmail('')
        setNewUserPassword('')
        setNewRole('Technician')
        setNewHallId(selectedHallId ?? user?.factoryHallId ?? halls[0]?.id ?? '')
        setModalError(null)
        setCreateModalOpen(true)
    }

    const handleCreateUser = async (e: React.FormEvent) => {
        e.preventDefault()
        setSavingModal(true)
        setModalError(null)
        try {
            const created = await createTeamUser({
                fullName: newName.trim(),
                email: newEmail.trim(),
                password: newUserPassword,
                role: newRole,
                factoryHallId: newRole === 'SuperAdmin' ? null : newHallId || null,
            })
            setCreateModalOpen(false)
            setSelectedId(created.id)
            showToast(`Provisioned ${created.fullName} (${ROLE_META[created.role].label})`)
            await loadTeam(undefined, true)
        } catch (err) {
            setModalError(simulationError(err))
        } finally {
            setSavingModal(false)
        }
    }

    const handleResetPassword = async (e: React.FormEvent) => {
        e.preventDefault()
        if (!resetTarget) return
        setSavingModal(true)
        setModalError(null)
        try {
            await resetTeamUserPassword(resetTarget.id, resetPasswordValue)
            showToast(`Password rotated for ${resetTarget.fullName} (sessions revoked)`)
            setResetTarget(null)
            setResetPasswordValue('')
        } catch (err) {
            setModalError(simulationError(err))
        } finally {
            setSavingModal(false)
        }
    }

    const copyEmail = async (email: string) => {
        try {
            await navigator.clipboard.writeText(email)
            setCopiedEmail(true)
            window.setTimeout(() => setCopiedEmail(false), 1800)
        } catch {
            // Clipboard fallback silently ignored
        }
    }

    const hallOptions = isSuperAdmin
        ? [{ value: null, label: 'All Factory Halls' }, ...halls.map(h => ({ value: h.id, label: h.name }))]
        : halls.map(h => ({ value: h.id, label: h.name }))
    const assignedHall = halls.find(h => h.id === (selectedHallId ?? user?.factoryHallId))
    const showHallPills = isSuperAdmin && halls.length > 0 && halls.length <= 3

    const activePreviewMeta = selectedMember
        ? ROLE_META[canEditRoleScope ? draftRole : selectedMember.role]
        : ROLE_META.Technician

    if (!isAdmin) {
        return (
            <div className="sf-ops-root flex flex-col min-h-full items-center justify-center p-8 text-center" data-theme={theme}>
                <div className="max-w-md space-y-2.5">
                    <Shield className="w-9 h-9 mx-auto text-amber-500" />
                    <h1 className="text-base font-bold">Restricted Clearance</h1>
                    <p className="text-xs" style={{ color: 'var(--sf-muted)' }}>
                        Identity & Access Studio is restricted to Super Admin and Hall Admin operators.
                    </p>
                </div>
            </div>
        )
    }

    return (
        <div className="sf-ops-root flex flex-col h-full min-h-full relative" data-theme={theme}>
            {/* Top Header */}
            <header
                className="sticky top-0 z-30 min-h-16 sm:h-16 border-b px-4 md:px-6 py-2 sm:py-0 flex flex-wrap items-center justify-between gap-3 backdrop-blur-md shrink-0"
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
                        Team & Access
                    </h1>
                </div>

                <div className="flex items-center flex-wrap gap-2">
                    {showHallPills ? (
                        <div
                            className="inline-flex items-center p-1 rounded-xl border gap-0.5"
                            style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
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
                            <span>{shortHallPillName(assignedHall.name)}</span>
                        </span>
                    ) : null}

                    <button
                        type="button"
                        disabled={isDemoLocked}
                        onClick={openCreateModal}
                        title={isDemoLocked ? 'User provisioning is locked in public demo mode' : undefined}
                        className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold shadow-xs cursor-pointer transition-colors disabled:opacity-45 disabled:cursor-not-allowed"
                    >
                        {isDemoLocked ? <Lock className="w-3.5 h-3.5" /> : <UserPlus className="w-3.5 h-3.5" />}
                        <span>{isDemoLocked ? 'Locked in Demo' : 'Provision Member'}</span>
                    </button>

                    <button
                        type="button"
                        disabled={refreshing}
                        onClick={() => void loadTeam(undefined, true)}
                        className="inline-flex items-center justify-center p-2 rounded-xl border cursor-pointer disabled:opacity-50"
                        style={{
                            background: 'var(--sf-surface)',
                            borderColor: 'var(--sf-border)',
                            color: 'var(--sf-text-2)',
                        }}
                        aria-label="Refresh team"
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

            {error && (
                <div
                    role="alert"
                    className="border-b px-5 py-2.5 flex items-center gap-2.5 text-xs shrink-0"
                    style={{ background: 'var(--sf-warning-bg)', borderColor: 'var(--sf-warning)' }}
                >
                    <TriangleAlert className="w-4 h-4 shrink-0" style={{ color: 'var(--sf-warning)' }} />
                    <span className="flex-1">{error}</span>
                    <button type="button" onClick={() => void loadTeam(undefined, true)} className="font-bold underline cursor-pointer">
                        Retry
                    </button>
                </div>
            )}

            {/* FULL-BLEED SPLIT-PANE IDENTITY STUDIO (zero KPI cards, zero charts, zero tables) */}
            {!data && loading ? (
                <div className="flex-1 flex items-center justify-center gap-2.5 text-sm" style={{ color: 'var(--sf-muted)' }}>
                    <Activity className="w-5 h-5 animate-pulse" style={{ color: 'var(--sf-accent)' }} />
                    <span>Loading identity clearances and hall roster…</span>
                </div>
            ) : (
                <div className="flex-1 flex flex-col lg:flex-row min-h-0 overflow-hidden" style={{ background: 'var(--sf-surface)' }}>
                    {/* LEFT PANE: SPATIAL CREW ROSTER */}
                    <aside
                        className="w-full lg:w-[360px] xl:w-[390px] shrink-0 border-b lg:border-b-0 lg:border-r flex flex-col min-h-[280px] max-h-[42vh] lg:max-h-none"
                        style={{ borderColor: 'var(--sf-border)', background: 'var(--sf-surface-2)' }}
                    >
                        {/* Flush Search + Role Segmented Rail */}
                        <div className="px-3.5 pt-3 pb-2.5 border-b space-y-2.5 shrink-0" style={{ borderColor: 'var(--sf-border)' }}>
                            <div className="relative">
                                <Search
                                    className="w-3.5 h-3.5 absolute left-3 top-1/2 -translate-y-1/2 pointer-events-none"
                                    style={{ color: 'var(--sf-muted)' }}
                                />
                                <input
                                    type="text"
                                    value={search}
                                    onChange={e => setSearch(e.target.value)}
                                    placeholder="Filter operator, email or hall…"
                                    className="w-full pl-8 pr-7 py-1.5 rounded-lg border text-xs outline-none transition-colors focus:border-blue-500"
                                    style={{
                                        background: 'var(--sf-surface)',
                                        borderColor: 'var(--sf-border)',
                                        color: 'var(--sf-text)',
                                    }}
                                />
                                {search && (
                                    <button
                                        type="button"
                                        onClick={() => setSearch('')}
                                        className="absolute right-2 top-1/2 -translate-y-1/2 p-0.5 cursor-pointer"
                                        style={{ color: 'var(--sf-muted)' }}
                                        aria-label="Clear search"
                                    >
                                        <X className="w-3 h-3" />
                                    </button>
                                )}
                            </div>

                            <div className="flex items-center gap-1 overflow-x-auto">
                                {(isSuperAdmin
                                    ? (['All', 'SuperAdmin', 'HallAdmin', 'Technician'] as const)
                                    : (['All', 'HallAdmin', 'Technician'] as const)
                                ).map(r => {
                                    const active = roleFilter === r
                                    const meta = r === 'All' ? null : ROLE_META[r]
                                    return (
                                        <button
                                            key={r}
                                            type="button"
                                            onClick={() => setRoleFilter(r)}
                                            className="inline-flex items-center px-2.5 py-1 rounded-md text-[11px] font-bold transition-all cursor-pointer shrink-0"
                                            style={
                                                active
                                                    ? {
                                                          background: meta ? meta.soft : 'var(--sf-surface)',
                                                          color: meta ? meta.fg : 'var(--sf-text)',
                                                          boxShadow: 'inset 0 0 0 1px ' + (meta ? meta.border : 'var(--sf-border-strong)'),
                                                      }
                                                    : { color: 'var(--sf-muted)' }
                                            }
                                        >
                                            <span>{r === 'All' ? 'All' : meta?.shortLabel}</span>
                                        </button>
                                    )
                                })}
                            </div>
                        </div>

                        {/* Grouped Crew Stream */}
                        <div className="flex-1 overflow-y-auto">
                            {rosterGroups.length === 0 ? (
                                <div className="py-12 px-6 text-center text-xs space-y-1.5" style={{ color: 'var(--sf-muted)' }}>
                                    <p className="font-semibold">No operators match this filter.</p>
                                    <button
                                        type="button"
                                        onClick={() => {
                                            setSearch('')
                                            setRoleFilter('All')
                                        }}
                                        className="text-blue-500 font-bold hover:underline cursor-pointer"
                                    >
                                        Clear filters
                                    </button>
                                </div>
                            ) : (
                                rosterGroups.map((group, groupIdx) => (
                                    <div key={group.key}>
                                        <div
                                            className={`sticky top-0 z-10 px-3.5 py-1.5 text-[10px] font-extrabold uppercase tracking-widest flex items-center backdrop-blur-sm border-b ${groupIdx > 0 ? 'border-t' : ''}`}
                                            style={{
                                                background: 'color-mix(in srgb, var(--sf-surface-2) 92%, transparent)',
                                                borderColor: 'var(--sf-border)',
                                                color: 'var(--sf-muted)',
                                            }}
                                        >
                                            <span className="flex items-center gap-1.5">
                                                <span
                                                    className="w-1.5 h-1.5 rounded-full"
                                                    style={{ background: group.accent }}
                                                />
                                                {group.label}
                                            </span>
                                        </div>

                                        <div>
                                            {group.members.map((m, memberIdx) => {
                                                const meta = ROLE_META[m.role]
                                                const isSelected = selectedMember?.id === m.id
                                                const normalCount = Math.max(0, m.openWorkOrders - m.criticalOpenWorkOrders)
                                                const critDots = Math.min(4, m.criticalOpenWorkOrders)
                                                const normDots = Math.min(Math.max(0, 5 - critDots), normalCount)
                                                const overflowDots = Math.max(0, m.openWorkOrders - (critDots + normDots))

                                                return (
                                                    <button
                                                        key={m.id}
                                                        type="button"
                                                        onClick={() => setSelectedId(m.id)}
                                                        className={`w-full text-left px-3.5 py-2.5 flex items-center gap-3 relative transition-colors cursor-pointer ${memberIdx > 0 ? 'border-t' : ''}`}
                                                        style={{
                                                            background: isSelected ? 'var(--sf-surface)' : 'transparent',
                                                            borderColor: 'color-mix(in srgb, var(--sf-border) 75%, transparent)',
                                                            opacity: m.isActive ? 1 : 0.65,
                                                        }}
                                                    >
                                                        {/* Selected left accent rail */}
                                                        <span
                                                            className="absolute left-0 top-1.5 bottom-1.5 w-[3px] rounded-r-full transition-opacity"
                                                            style={{
                                                                background: m.isActive ? meta.fg : '#ef4444',
                                                                opacity: isSelected ? 1 : 0,
                                                            }}
                                                        />

                                                        {/* Monogram emblem with presence dot */}
                                                        <div className="relative shrink-0">
                                                            <div
                                                                className="w-9 h-9 rounded-xl flex items-center justify-center text-xs font-extrabold tracking-tight"
                                                                style={{
                                                                    background: m.isActive ? meta.soft : 'var(--sf-border)',
                                                                    color: m.isActive ? meta.fg : 'var(--sf-muted)',
                                                                    boxShadow: isSelected ? `inset 0 0 0 1.5px ${meta.border}` : undefined,
                                                                }}
                                                            >
                                                                {initials(m.fullName)}
                                                            </div>
                                                            <span
                                                                className="absolute -bottom-0.5 -right-0.5 w-2.5 h-2.5 rounded-full border-2"
                                                                style={{
                                                                    background: m.isActive ? '#10b981' : '#ef4444',
                                                                    borderColor: isSelected ? 'var(--sf-surface)' : 'var(--sf-surface-2)',
                                                                }}
                                                                title={m.isActive ? 'Active clearance' : 'Access suspended'}
                                                            />
                                                        </div>

                                                        {/* Name, role & email */}
                                                        <div className="min-w-0 flex-1">
                                                            <div className="flex items-center gap-1.5">
                                                                <span className="text-xs font-bold truncate">
                                                                    {m.fullName}
                                                                </span>
                                                                {m.isCurrentUser && (
                                                                    <span className="text-[9px] font-extrabold uppercase tracking-wider px-1.5 py-0.2 rounded bg-blue-500/15 text-blue-500 shrink-0">
                                                                        You
                                                                    </span>
                                                                )}
                                                            </div>
                                                            <div className="flex items-center gap-1.5 mt-0.5 text-[11px] truncate">
                                                                <span className="font-semibold shrink-0" style={{ color: meta.fg }}>
                                                                    {meta.shortLabel}
                                                                </span>
                                                                <span className="opacity-35">·</span>
                                                                <span className="truncate" style={{ color: 'var(--sf-muted)' }}>
                                                                    {m.email}
                                                                </span>
                                                            </div>
                                                        </div>

                                                        {/* Micro Ticket Dot-Pips (not a chart!) */}
                                                        <div
                                                            className="shrink-0 flex flex-col items-end gap-1"
                                                            title={
                                                                m.openWorkOrders > 0
                                                                    ? `${m.openWorkOrders} open work orders (${m.criticalOpenWorkOrders} critical, ${m.overdueWorkOrders} overdue)`
                                                                    : `${m.resolvedLast30d} resolved in last 30d`
                                                            }
                                                        >
                                                            {m.openWorkOrders > 0 ? (
                                                                <>
                                                                    <div className="flex items-center gap-1">
                                                                        {Array.from({ length: critDots }).map((_, i) => (
                                                                            <span key={`c-${i}`} className="w-1.5 h-1.5 rounded-full bg-red-500" />
                                                                        ))}
                                                                        {Array.from({ length: normDots }).map((_, i) => (
                                                                            <span key={`n-${i}`} className="w-1.5 h-1.5 rounded-full bg-blue-500" />
                                                                        ))}
                                                                        {overflowDots > 0 && (
                                                                            <span className="sf-ops-num text-[9.5px] font-bold" style={{ color: 'var(--sf-muted)' }}>
                                                                                +{overflowDots}
                                                                            </span>
                                                                        )}
                                                                    </div>
                                                                    <span className="sf-ops-num text-[10px] font-semibold" style={{ color: 'var(--sf-muted)' }}>
                                                                        {m.openWorkOrders} open
                                                                    </span>
                                                                </>
                                                            ) : (
                                                                <span
                                                                    className="sf-ops-num text-[10px] font-medium"
                                                                    style={{ color: 'var(--sf-muted)', opacity: 0.7 }}
                                                                >
                                                                    {m.resolvedLast30d > 0 ? `${m.resolvedLast30d} closed` : 'idle'}
                                                                </span>
                                                            )}
                                                        </div>
                                                    </button>
                                                )
                                            })}
                                        </div>
                                    </div>
                                ))
                            )}
                        </div>
                    </aside>

                    {/* RIGHT PANE: LIVE ACCESS, CLEARANCE & DISPATCH INSPECTOR */}
                    <main className="flex-1 overflow-y-auto min-w-0 flex flex-col">
                        {!selectedMember ? (
                            <div className="flex-1 flex flex-col items-center justify-center p-10 text-center gap-2" style={{ color: 'var(--sf-muted)' }}>
                                <Shield className="w-8 h-8 opacity-40" />
                                <p className="text-sm font-semibold">Select an operator from the roster</p>
                                <p className="text-xs max-w-sm">
                                    Inspect effective permissions, switch hall scope, rotate credentials, or review assigned floor work orders.
                                </p>
                            </div>
                        ) : (
                            <div className="flex-1 flex flex-col">
                                {/* 1. Atmospheric Clearance Hero Strip (Flush, no card border) */}
                                <div
                                    className="px-5 sm:px-8 py-6 border-b relative overflow-hidden"
                                    style={{
                                        borderColor: 'var(--sf-border)',
                                        backgroundImage: selectedMember.isActive
                                            ? activePreviewMeta.gradient
                                            : 'linear-gradient(135deg, rgba(239, 68, 68, 0.08) 0%, transparent 65%)',
                                    }}
                                >
                                    <div className="flex flex-wrap items-start justify-between gap-4">
                                        <div className="flex items-center gap-4 min-w-0">
                                            <div
                                                className="w-14 h-14 rounded-2xl flex items-center justify-center text-lg font-black tracking-tight shrink-0 relative"
                                                style={{
                                                    background: selectedMember.isActive
                                                        ? activePreviewMeta.soft
                                                        : 'var(--sf-error-bg)',
                                                    color: selectedMember.isActive
                                                        ? activePreviewMeta.fg
                                                        : 'var(--sf-error)',
                                                    boxShadow: `inset 0 0 0 1.5px ${
                                                        selectedMember.isActive
                                                            ? activePreviewMeta.border
                                                            : 'rgba(239,68,68,0.35)'
                                                    }`,
                                                }}
                                            >
                                                {initials(draftName || selectedMember.fullName)}
                                                <span
                                                    className="absolute -bottom-1 -right-1 w-3.5 h-3.5 rounded-full border-2"
                                                    style={{
                                                        background: selectedMember.isActive ? '#10b981' : '#ef4444',
                                                        borderColor: 'var(--sf-surface)',
                                                    }}
                                                />
                                            </div>

                                            <div className="min-w-0 space-y-1">
                                                <div className="flex items-center gap-2 flex-wrap">
                                                    <h2 className="text-lg sm:text-xl font-extrabold tracking-tight truncate">
                                                        {selectedMember.fullName}
                                                    </h2>
                                                    <span
                                                        className="text-[10.5px] font-extrabold uppercase tracking-wider px-2 py-0.5 rounded-md"
                                                        style={{
                                                            background: activePreviewMeta.soft,
                                                            color: activePreviewMeta.fg,
                                                        }}
                                                    >
                                                        {ROLE_META[selectedMember.role].label}
                                                    </span>
                                                    {selectedMember.isCurrentUser && (
                                                        <span className="text-[10px] font-bold px-2 py-0.5 rounded-md bg-blue-500/15 text-blue-500">
                                                            Active Session
                                                        </span>
                                                    )}
                                                </div>

                                                <div className="flex items-center flex-wrap gap-x-3 gap-y-1 text-xs" style={{ color: 'var(--sf-muted)' }}>
                                                    <button
                                                        type="button"
                                                        onClick={() => void copyEmail(selectedMember.email)}
                                                        className="inline-flex items-center gap-1.5 hover:underline cursor-pointer"
                                                        title="Click to copy email"
                                                    >
                                                        <span>{selectedMember.email}</span>
                                                        {copiedEmail ? (
                                                            <Check className="w-3 h-3 text-emerald-500" />
                                                        ) : (
                                                            <Copy className="w-3 h-3 opacity-60" />
                                                        )}
                                                    </button>
                                                    <span className="opacity-35">·</span>
                                                    <span className="sf-ops-num text-[11px] opacity-80">
                                                        ID {selectedMember.id.slice(0, 8).toUpperCase()}
                                                    </span>
                                                    <span className="opacity-35">·</span>
                                                    <span className="inline-flex items-center gap-1">
                                                        {selectedMember.factoryHallName ? (
                                                            <>
                                                                <Building2 className="w-3 h-3" />
                                                                {shortHallPillName(selectedMember.factoryHallName)}
                                                            </>
                                                        ) : (
                                                            <>
                                                                <Globe className="w-3 h-3" />
                                                                All Factory Halls
                                                            </>
                                                        )}
                                                    </span>
                                                </div>
                                            </div>
                                        </div>

                                        {/* Immediate Security Actions: Tactile Access Switch + Reset Password */}
                                        <div className="flex items-center gap-2.5 flex-wrap">
                                            <button
                                                type="button"
                                                disabled={!canEditSelected || selectedMember.isCurrentUser || togglingStatus}
                                                onClick={() => void handleToggleActive(selectedMember)}
                                                title={
                                                    selectedMember.isCurrentUser
                                                        ? 'Anti-lockout: you cannot suspend your own account'
                                                        : !canEditSelected
                                                          ? 'Managed by Super Admin'
                                                          : selectedMember.isActive
                                                            ? 'Click to suspend account & revoke active refresh tokens'
                                                            : 'Click to restore active access'
                                                }
                                                className="inline-flex items-center gap-2.5 px-3 py-1.5 rounded-full border text-xs font-bold transition-all cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed"
                                                style={{
                                                    background: 'var(--sf-surface)',
                                                    borderColor: selectedMember.isActive
                                                        ? 'rgba(16, 185, 129, 0.4)'
                                                        : 'rgba(239, 68, 68, 0.45)',
                                                    color: selectedMember.isActive ? 'var(--sf-running)' : 'var(--sf-error)',
                                                }}
                                            >
                                                <span
                                                    className="relative inline-flex h-4 w-7 items-center rounded-full transition-colors"
                                                    style={{
                                                        background: selectedMember.isActive ? '#10b981' : '#ef4444',
                                                    }}
                                                >
                                                    <span
                                                        className={`inline-block h-3 w-3 transform rounded-full bg-white transition-transform ${
                                                            selectedMember.isActive ? 'translate-x-3.5' : 'translate-x-0.5'
                                                        }`}
                                                    />
                                                </span>
                                                <span>
                                                    {togglingStatus
                                                        ? 'Updating…'
                                                        : selectedMember.isActive
                                                          ? 'Access Active'
                                                          : 'Suspended'}
                                                </span>
                                            </button>

                                            {canEditSelected && (
                                                <button
                                                    type="button"
                                                    onClick={() => {
                                                        setResetTarget(selectedMember)
                                                        setResetPasswordValue('')
                                                        setModalError(null)
                                                    }}
                                                    className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-full border text-xs font-bold cursor-pointer transition-colors hover:border-blue-500"
                                                    style={{
                                                        background: 'var(--sf-surface)',
                                                        borderColor: 'var(--sf-border)',
                                                        color: 'var(--sf-text-2)',
                                                    }}
                                                >
                                                    <KeyRound className="w-3.5 h-3.5" />
                                                    <span>Rotate Password</span>
                                                </button>
                                            )}
                                        </div>
                                    </div>
                                </div>

                                {/* 2. Interactive Clearance Tier & Scope Workbench */}
                                <section className="px-5 sm:px-8 py-5 border-b space-y-4" style={{ borderColor: 'var(--sf-border)' }}>
                                    <div className="flex flex-wrap items-center justify-between gap-2">
                                        <div>
                                            <h3 className="text-[11px] font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                                Clearance Level
                                            </h3>
                                            <p className="text-xs mt-0.5" style={{ color: 'var(--sf-muted)' }}>
                                                {canEditRoleScope
                                                    ? isDemoLocked
                                                        ? 'Select a role to preview permission changes live below — saving revokes stale sessions and resets automatically on demo reset.'
                                                        : 'Select a role to preview permission changes live below — saving revokes stale sessions.'
                                                    : isProtectedDemoAdmin
                                                      ? 'Protected primary demo account · David Martinez cannot be demoted in public demo mode.'
                                                      : selectedMember.isCurrentUser
                                                        ? 'Anti-lockout · You cannot change the role of your own active account.'
                                                        : 'Read-only view · Super Admin clearance is required to modify this account.'}
                                            </p>
                                        </div>

                                        {isDirty && (
                                            <div className="flex items-center gap-2">
                                                <button
                                                    type="button"
                                                    onClick={resetDraft}
                                                    disabled={savingInspector}
                                                    className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded-lg border text-xs font-semibold cursor-pointer"
                                                    style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-text-2)' }}
                                                >
                                                    <RotateCcw className="w-3.5 h-3.5" />
                                                    <span>Discard</span>
                                                </button>
                                                <button
                                                    type="button"
                                                    onClick={() => void handleSaveInspector()}
                                                    disabled={savingInspector}
                                                    className="inline-flex items-center gap-1.5 px-3.5 py-1.5 rounded-lg bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold cursor-pointer disabled:opacity-50"
                                                >
                                                    <Save className="w-3.5 h-3.5" />
                                                    <span>{savingInspector ? 'Applying…' : 'Apply Changes'}</span>
                                                </button>
                                            </div>
                                        )}
                                    </div>

                                    {/* Architectural 3-Column Clearance Selector Strip */}
                                    <div
                                        className="grid grid-cols-1 md:grid-cols-3 rounded-xl border overflow-hidden"
                                        style={{ borderColor: 'var(--sf-border)' }}
                                    >
                                        {(['SuperAdmin', 'HallAdmin', 'Technician'] as const).map((tier, tierIdx) => {
                                            const meta = ROLE_META[tier]
                                            const TierIcon = meta.icon
                                            const selected = (canEditRoleScope ? draftRole : selectedMember.role) === tier
                                            const tierLocked =
                                                !canEditRoleScope || (!isSuperAdmin && tier !== 'Technician')
                                            return (
                                                <button
                                                    key={tier}
                                                    type="button"
                                                    disabled={tierLocked}
                                                    onClick={() => setDraftRole(tier)}
                                                    className={`text-left p-3.5 transition-all relative cursor-pointer disabled:cursor-not-allowed ${tierIdx > 0 ? 'border-t md:border-t-0 md:border-l' : ''}`}
                                                    style={{
                                                        background: selected ? meta.soft : 'transparent',
                                                        borderColor: 'var(--sf-border)',
                                                        opacity: tierLocked && !selected ? 0.45 : 1,
                                                    }}
                                                >
                                                    {selected && (
                                                        <span
                                                            className="absolute top-0 left-0 right-0 h-[2.5px]"
                                                            style={{ background: meta.fg }}
                                                        />
                                                    )}
                                                    <div className="flex items-center justify-between gap-2">
                                                        <span
                                                            className="inline-flex items-center gap-1.5 text-xs font-extrabold"
                                                            style={{ color: selected ? meta.fg : 'var(--sf-text)' }}
                                                        >
                                                            <TierIcon className="w-3.5 h-3.5" />
                                                            {meta.label}
                                                        </span>
                                                        {selected ? (
                                                            <span
                                                                className="w-4 h-4 rounded-full flex items-center justify-center text-white"
                                                                style={{ background: meta.fg }}
                                                            >
                                                                <Check className="w-2.5 h-2.5" />
                                                            </span>
                                                        ) : tierLocked ? (
                                                            <Lock className="w-3 h-3" style={{ color: 'var(--sf-muted)' }} />
                                                        ) : null}
                                                    </div>
                                                    <p className="text-[11px] leading-snug mt-1.5" style={{ color: 'var(--sf-muted)' }}>
                                                        {meta.tagline}
                                                    </p>
                                                </button>
                                            )
                                        })}
                                    </div>

                                    {/* Inline Name + Hall Scope Row */}
                                    <div className="grid grid-cols-1 md:grid-cols-2 gap-4 pt-1">
                                        <div>
                                            <label
                                                className="block text-[10.5px] font-bold uppercase tracking-wider mb-1.5"
                                                style={{ color: 'var(--sf-muted)' }}
                                            >
                                                Operator Display Name
                                            </label>
                                            <input
                                                type="text"
                                                disabled={!canEditSelected}
                                                value={draftName}
                                                onChange={e => setDraftName(e.target.value)}
                                                className="w-full px-3 py-2 rounded-lg border text-xs font-semibold outline-none focus:border-blue-500 disabled:opacity-60"
                                                style={{
                                                    background: 'var(--sf-surface-2)',
                                                    borderColor: 'var(--sf-border)',
                                                    color: 'var(--sf-text)',
                                                }}
                                            />
                                        </div>

                                        <div>
                                            <label
                                                className="block text-[10.5px] font-bold uppercase tracking-wider mb-1.5"
                                                style={{ color: 'var(--sf-muted)' }}
                                            >
                                                Assigned Factory Hall
                                            </label>
                                            {(canEditRoleScope ? draftRole : selectedMember.role) === 'SuperAdmin' ? (
                                                <div
                                                    className="px-3 py-2 rounded-lg border text-xs font-semibold flex items-center gap-2"
                                                    style={{
                                                        background: ROLE_META.SuperAdmin.soft,
                                                        borderColor: ROLE_META.SuperAdmin.border,
                                                        color: ROLE_META.SuperAdmin.fg,
                                                    }}
                                                >
                                                    <Globe className="w-3.5 h-3.5 shrink-0" />
                                                    <span>Global Scope — Access to all factory halls</span>
                                                </div>
                                            ) : (
                                                <div className="flex flex-wrap gap-1.5">
                                                    {halls.map(h => {
                                                        const active = (canEditRoleScope ? draftHallId : selectedMember.factoryHallId) === h.id
                                                        const hallLocked = !canEditRoleScope || !isSuperAdmin
                                                        return (
                                                            <button
                                                                key={h.id}
                                                                type="button"
                                                                disabled={hallLocked}
                                                                onClick={() => setDraftHallId(h.id)}
                                                                className="inline-flex items-center gap-1.5 px-3 py-2 rounded-lg border text-xs font-semibold transition-all cursor-pointer disabled:cursor-not-allowed disabled:opacity-65"
                                                                style={
                                                                    active
                                                                        ? {
                                                                              background: 'var(--sf-accent-soft)',
                                                                              borderColor: 'var(--sf-accent)',
                                                                              color: 'var(--sf-accent)',
                                                                          }
                                                                        : {
                                                                              background: 'var(--sf-surface-2)',
                                                                              borderColor: 'var(--sf-border)',
                                                                              color: 'var(--sf-text-2)',
                                                                          }
                                                                }
                                                            >
                                                                <Building2 className="w-3.5 h-3.5 shrink-0" />
                                                                <span>{shortHallPillName(h.name)}</span>
                                                            </button>
                                                        )
                                                    })}
                                                </div>
                                            )}
                                        </div>
                                    </div>
                                </section>

                                {/* 3. Live Capability Matrix (with real-time +GAINED / -REVOKED preview diff!) */}
                                <section className="px-5 sm:px-8 py-5 border-b space-y-3" style={{ borderColor: 'var(--sf-border)' }}>
                                    <div className="flex items-center justify-between gap-2 flex-wrap">
                                        <h3 className="text-[11px] font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                            Live Permission Matrix
                                        </h3>
                                        {canEditRoleScope && draftRole !== selectedMember.role ? (
                                            <span
                                                className="text-[11px] font-bold px-2 py-0.5 rounded-full"
                                                style={{
                                                    background: activePreviewMeta.soft,
                                                    color: activePreviewMeta.fg,
                                                }}
                                            >
                                                Previewing {ROLE_META[selectedMember.role].label} → {activePreviewMeta.label}
                                            </span>
                                        ) : (
                                            <span className="text-[11px] sf-ops-num" style={{ color: 'var(--sf-muted)' }}>
                                                {
                                                    CAPABILITIES.filter(c =>
                                                        selectedMember.isActive && c.allowed.includes(selectedMember.role),
                                                    ).length
                                                }
                                                /{CAPABILITIES.length} capabilities active
                                            </span>
                                        )}
                                    </div>

                                    <div className="grid grid-cols-1 md:grid-cols-2 gap-x-8 gap-y-2.5">
                                        {CAPABILITIES.map(cap => {
                                            const currentHas = selectedMember.isActive && cap.allowed.includes(selectedMember.role)
                                            const previewRole = canEditRoleScope ? draftRole : selectedMember.role
                                            const nextHas = selectedMember.isActive && cap.allowed.includes(previewRole)
                                            const gained = !currentHas && nextHas
                                            const revoked = currentHas && !nextHas

                                            return (
                                                <div
                                                    key={cap.id}
                                                    className="flex items-start gap-3 py-2 border-b transition-opacity"
                                                    style={{
                                                        borderColor: 'color-mix(in srgb, var(--sf-border) 70%, transparent)',
                                                        opacity: nextHas || revoked ? 1 : 0.5,
                                                    }}
                                                >
                                                    <div
                                                        className="w-6 h-6 rounded-lg flex items-center justify-center shrink-0 mt-0.5"
                                                        style={{
                                                            background: gained
                                                                ? 'var(--sf-running-bg)'
                                                                : revoked
                                                                  ? 'var(--sf-error-bg)'
                                                                  : nextHas
                                                                    ? activePreviewMeta.soft
                                                                    : 'var(--sf-surface-2)',
                                                            color: gained
                                                                ? 'var(--sf-running)'
                                                                : revoked
                                                                  ? 'var(--sf-error)'
                                                                  : nextHas
                                                                    ? activePreviewMeta.fg
                                                                    : 'var(--sf-muted)',
                                                        }}
                                                    >
                                                        {nextHas ? <Check className="w-3.5 h-3.5" /> : <Lock className="w-3 h-3" />}
                                                    </div>
                                                    <div className="min-w-0 flex-1">
                                                        <div className="flex items-center gap-2 flex-wrap">
                                                            <span className="text-xs font-bold">{cap.label}</span>
                                                            {gained && (
                                                                <span
                                                                    className="text-[9.5px] font-extrabold uppercase px-1.5 py-0.2 rounded"
                                                                    style={{ background: 'var(--sf-running-bg)', color: 'var(--sf-running)' }}
                                                                >
                                                                    + Gained
                                                                </span>
                                                            )}
                                                            {revoked && (
                                                                <span
                                                                    className="text-[9.5px] font-extrabold uppercase px-1.5 py-0.2 rounded"
                                                                    style={{ background: 'var(--sf-error-bg)', color: 'var(--sf-error)' }}
                                                                >
                                                                    − Revoked
                                                                </span>
                                                            )}
                                                        </div>
                                                        <p className="text-[11px] mt-0.5 leading-snug" style={{ color: 'var(--sf-muted)' }}>
                                                            {cap.detail}
                                                        </p>
                                                    </div>
                                                </div>
                                            )
                                        })}
                                    </div>
                                </section>

                                {/* 4. Live Assigned Maintenance Queue (Pure typographic feed — zero cards, zero charts) */}
                                <section className="px-5 sm:px-8 py-5 space-y-3 flex-1">
                                    <div className="flex flex-wrap items-baseline justify-between gap-2">
                                        <div className="space-y-0.5">
                                            <h3 className="text-[11px] font-extrabold uppercase tracking-widest" style={{ color: 'var(--sf-muted)' }}>
                                                Assigned Maintenance Queue
                                            </h3>
                                            <p className="text-xs sf-ops-num" style={{ color: 'var(--sf-text-2)' }}>
                                                <strong>{selectedMember.openWorkOrders}</strong> open
                                                {selectedMember.criticalOpenWorkOrders > 0 && (
                                                    <span className="font-bold ml-1.5" style={{ color: 'var(--sf-error)' }}>
                                                        ({selectedMember.criticalOpenWorkOrders} critical)
                                                    </span>
                                                )}
                                                <span className="mx-2 opacity-35">·</span>
                                                <strong>{selectedMember.resolvedLast30d}</strong> closed in 30d
                                                {selectedMember.avgResolutionHours !== null && (
                                                    <span style={{ color: 'var(--sf-muted)' }}>
                                                        {' '}· avg {selectedMember.avgResolutionHours.toFixed(1)}h turnaround
                                                    </span>
                                                )}
                                            </p>
                                        </div>

                                        <Link
                                            to="/maintenance"
                                            className="inline-flex items-center gap-1 text-xs font-bold hover:underline"
                                            style={{ color: 'var(--sf-accent)' }}
                                        >
                                            <span>Open Maintenance Board</span>
                                            <ArrowUpRight className="w-3.5 h-3.5" />
                                        </Link>
                                    </div>

                                    {selectedMember.assignedTickets.length === 0 ? (
                                        <div
                                            className="py-6 border-t text-xs flex items-center gap-2"
                                            style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-muted)' }}
                                        >
                                            <Check className="w-4 h-4 text-emerald-500 shrink-0" />
                                            <span>No open work orders assigned to {selectedMember.fullName} right now.</span>
                                        </div>
                                    ) : (
                                        <div className="border-t" style={{ borderColor: 'var(--sf-border)' }}>
                                            {selectedMember.assignedTickets.map((ticket, ticketIdx) => {
                                                const isCrit = ticket.type === 'Critical'
                                                const due = formatDueRelative(ticket.dueDateUtc)
                                                return (
                                                    <div
                                                        key={ticket.id}
                                                        className={`py-2.5 flex flex-wrap sm:flex-nowrap items-center justify-between gap-3 ${ticketIdx > 0 ? 'border-t' : ''}`}
                                                        style={{ borderColor: 'var(--sf-border)' }}
                                                    >
                                                        <div className="flex items-center gap-2.5 min-w-0 flex-1">
                                                            <span
                                                                className="w-2 h-2 rounded-full shrink-0"
                                                                style={{
                                                                    background: isCrit
                                                                        ? '#ef4444'
                                                                        : ticket.type === 'Predictive'
                                                                          ? '#8b5cf6'
                                                                          : '#3b82f6',
                                                                }}
                                                            />
                                                            <Link
                                                                to={`/maintenance?workOrderId=${ticket.id}`}
                                                                className="sf-ops-num text-[11px] font-bold shrink-0 hover:underline"
                                                                style={{ color: 'var(--sf-muted)' }}
                                                                title="Open work order details in Maintenance"
                                                            >
                                                                {ticket.ticketNumber}
                                                            </Link>
                                                            <Link
                                                                to={`/maintenance?workOrderId=${ticket.id}`}
                                                                className="text-xs font-semibold truncate hover:underline"
                                                                title="Open work order details in Maintenance"
                                                            >
                                                                {ticket.title}
                                                            </Link>
                                                        </div>

                                                        <div className="flex items-center gap-3 shrink-0 text-[11px]">
                                                            <Link
                                                                to={`/machines/${ticket.machineId}`}
                                                                className="inline-flex items-center gap-0.5 font-semibold hover:underline"
                                                                style={{ color: 'var(--sf-accent)' }}
                                                            >
                                                                <span>{ticket.machineName}</span>
                                                                <ArrowUpRight className="w-3 h-3" />
                                                            </Link>
                                                            <span
                                                                className="px-1.5 py-0.5 rounded font-bold text-[10px]"
                                                                style={{
                                                                    background: isCrit ? 'var(--sf-error-bg)' : 'var(--sf-surface-2)',
                                                                    color: isCrit ? 'var(--sf-error)' : 'var(--sf-text-2)',
                                                                }}
                                                            >
                                                                {ticket.status}
                                                            </span>
                                                            {due && (
                                                                <span
                                                                    className="sf-ops-num inline-flex items-center gap-1 font-semibold"
                                                                    style={{ color: due.overdue ? 'var(--sf-error)' : 'var(--sf-muted)' }}
                                                                >
                                                                    <Clock className="w-3 h-3" />
                                                                    {due.text}
                                                                </span>
                                                            )}
                                                        </div>
                                                    </div>
                                                )
                                            })}
                                        </div>
                                    )}
                                </section>
                            </div>
                        )}
                    </main>
                </div>
            )}

            {/* Provision New Member Modal */}
            {createModalOpen &&
                ReactDOM.createPortal(
                    <div
                        className="fixed inset-0 z-50 bg-slate-950/55 backdrop-blur-xs flex items-center justify-center p-4"
                        onClick={() => setCreateModalOpen(false)}
                    >
                        <form
                            onSubmit={e => void handleCreateUser(e)}
                            onClick={e => e.stopPropagation()}
                            className="sf-ops-root rounded-2xl shadow-2xl border w-full max-w-md overflow-hidden"
                            data-theme={theme}
                            style={{
                                background: 'var(--sf-surface)',
                                borderColor: 'var(--sf-border)',
                                color: 'var(--sf-text)',
                            }}
                        >
                            <div
                                className="px-5 py-4 border-b flex items-center justify-between"
                                style={{ borderColor: 'var(--sf-border)' }}
                            >
                                <div className="flex items-center gap-2">
                                    <UserPlus className="w-4 h-4 text-blue-500" />
                                    <h2 className="text-sm font-extrabold">Provision Team Member</h2>
                                </div>
                                <button
                                    type="button"
                                    onClick={() => setCreateModalOpen(false)}
                                    className="p-1 cursor-pointer"
                                    style={{ color: 'var(--sf-muted)' }}
                                >
                                    <X className="w-4 h-4" />
                                </button>
                            </div>

                            <div className="p-5 space-y-3.5 text-xs">
                                {modalError && (
                                    <div
                                        className="p-2.5 rounded-lg border font-medium"
                                        style={{
                                            background: 'var(--sf-error-bg)',
                                            borderColor: 'var(--sf-error)',
                                            color: 'var(--sf-error)',
                                        }}
                                    >
                                        {modalError}
                                    </div>
                                )}

                                <div>
                                    <label className="block font-bold mb-1">Full Name</label>
                                    <input
                                        required
                                        minLength={2}
                                        maxLength={120}
                                        value={newName}
                                        onChange={e => setNewName(e.target.value)}
                                        placeholder="e.g. Anna Kowalska"
                                        className="w-full px-3 py-2 rounded-xl border outline-none focus:border-blue-500"
                                        style={{
                                            background: 'var(--sf-surface-2)',
                                            borderColor: 'var(--sf-border)',
                                            color: 'var(--sf-text)',
                                        }}
                                    />
                                </div>

                                <div>
                                    <label className="block font-bold mb-1">Email</label>
                                    <input
                                        type="email"
                                        required
                                        value={newEmail}
                                        onChange={e => setNewEmail(e.target.value)}
                                        placeholder="anna.kowalska@smartfactory.local"
                                        className="w-full px-3 py-2 rounded-xl border outline-none focus:border-blue-500"
                                        style={{
                                            background: 'var(--sf-surface-2)',
                                            borderColor: 'var(--sf-border)',
                                            color: 'var(--sf-text)',
                                        }}
                                    />
                                </div>

                                <div>
                                    <label className="block font-bold mb-1">Initial Password (min 8 chars)</label>
                                    <input
                                        type="password"
                                        required
                                        minLength={8}
                                        value={newUserPassword}
                                        onChange={e => setNewUserPassword(e.target.value)}
                                        className="w-full px-3 py-2 rounded-xl border outline-none focus:border-blue-500"
                                        style={{
                                            background: 'var(--sf-surface-2)',
                                            borderColor: 'var(--sf-border)',
                                            color: 'var(--sf-text)',
                                        }}
                                    />
                                </div>

                                <div className="grid grid-cols-2 gap-3">
                                    <div>
                                        <label className="block font-bold mb-1">Clearance Role</label>
                                        <select
                                            value={newRole}
                                            onChange={e => setNewRole(e.target.value as TeamRole)}
                                            disabled={!isSuperAdmin}
                                            className="w-full px-3 py-2 rounded-xl border outline-none focus:border-blue-500 disabled:opacity-60"
                                            style={{
                                                background: 'var(--sf-surface-2)',
                                                borderColor: 'var(--sf-border)',
                                                color: 'var(--sf-text)',
                                            }}
                                        >
                                            <option value="Technician">Technician</option>
                                            {isSuperAdmin && <option value="HallAdmin">Hall Admin</option>}
                                            {isSuperAdmin && <option value="SuperAdmin">Super Admin</option>}
                                        </select>
                                    </div>

                                    {newRole !== 'SuperAdmin' && (
                                        <div>
                                            <label className="block font-bold mb-1">Factory Hall</label>
                                            <select
                                                required
                                                value={newHallId}
                                                onChange={e => setNewHallId(e.target.value)}
                                                disabled={!isSuperAdmin}
                                                className="w-full px-3 py-2 rounded-xl border outline-none focus:border-blue-500 disabled:opacity-60"
                                                style={{
                                                    background: 'var(--sf-surface-2)',
                                                    borderColor: 'var(--sf-border)',
                                                    color: 'var(--sf-text)',
                                                }}
                                            >
                                                {halls.map(h => (
                                                    <option key={h.id} value={h.id}>
                                                        {h.name}
                                                    </option>
                                                ))}
                                            </select>
                                        </div>
                                    )}
                                </div>
                            </div>

                            <div
                                className="px-5 py-3.5 border-t flex justify-end gap-2"
                                style={{ borderColor: 'var(--sf-border)', background: 'var(--sf-surface-2)' }}
                            >
                                <button
                                    type="button"
                                    onClick={() => setCreateModalOpen(false)}
                                    className="px-3.5 py-1.5 rounded-xl border text-xs font-semibold cursor-pointer"
                                    style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-text-2)' }}
                                >
                                    Cancel
                                </button>
                                <button
                                    type="submit"
                                    disabled={savingModal}
                                    className="px-4 py-1.5 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold cursor-pointer disabled:opacity-50"
                                >
                                    {savingModal ? 'Provisioning…' : 'Create Account'}
                                </button>
                            </div>
                        </form>
                    </div>,
                    document.body,
                )}

            {/* Rotate Password Modal */}
            {resetTarget &&
                ReactDOM.createPortal(
                    <div
                        className="fixed inset-0 z-50 bg-slate-950/55 backdrop-blur-xs flex items-center justify-center p-4"
                        onClick={() => setResetTarget(null)}
                    >
                        <form
                            onSubmit={e => void handleResetPassword(e)}
                            onClick={e => e.stopPropagation()}
                            className="sf-ops-root rounded-2xl shadow-2xl border w-full max-w-sm overflow-hidden"
                            data-theme={theme}
                            style={{
                                background: 'var(--sf-surface)',
                                borderColor: 'var(--sf-border)',
                                color: 'var(--sf-text)',
                            }}
                        >
                            <div
                                className="px-5 py-4 border-b flex items-center justify-between"
                                style={{ borderColor: 'var(--sf-border)' }}
                            >
                                <div className="flex items-center gap-2">
                                    <KeyRound className="w-4 h-4 text-amber-500" />
                                    <h2 className="text-sm font-extrabold">Rotate Password</h2>
                                </div>
                                <button
                                    type="button"
                                    onClick={() => setResetTarget(null)}
                                    className="p-1 cursor-pointer"
                                    style={{ color: 'var(--sf-muted)' }}
                                >
                                    <X className="w-4 h-4" />
                                </button>
                            </div>

                            <div className="p-5 space-y-3 text-xs">
                                {modalError && (
                                    <div
                                        className="p-2.5 rounded-lg border font-medium"
                                        style={{
                                            background: 'var(--sf-error-bg)',
                                            borderColor: 'var(--sf-error)',
                                            color: 'var(--sf-error)',
                                        }}
                                    >
                                        {modalError}
                                    </div>
                                )}
                                <p style={{ color: 'var(--sf-muted)' }}>
                                    Set a new password for <strong>{resetTarget.fullName}</strong>. All active refresh tokens for this operator will be immediately revoked.
                                </p>
                                <div>
                                    <label className="block font-bold mb-1">New Password (min 8 chars)</label>
                                    <input
                                        type="password"
                                        required
                                        minLength={8}
                                        value={resetPasswordValue}
                                        onChange={e => setResetPasswordValue(e.target.value)}
                                        className="w-full px-3 py-2 rounded-xl border outline-none focus:border-blue-500"
                                        style={{
                                            background: 'var(--sf-surface-2)',
                                            borderColor: 'var(--sf-border)',
                                            color: 'var(--sf-text)',
                                        }}
                                    />
                                </div>
                            </div>

                            <div
                                className="px-5 py-3.5 border-t flex justify-end gap-2"
                                style={{ borderColor: 'var(--sf-border)', background: 'var(--sf-surface-2)' }}
                            >
                                <button
                                    type="button"
                                    onClick={() => setResetTarget(null)}
                                    className="px-3.5 py-1.5 rounded-xl border text-xs font-semibold cursor-pointer"
                                    style={{ borderColor: 'var(--sf-border)', color: 'var(--sf-text-2)' }}
                                >
                                    Cancel
                                </button>
                                <button
                                    type="submit"
                                    disabled={savingModal}
                                    className="px-4 py-1.5 rounded-xl bg-blue-600 hover:bg-blue-700 text-white text-xs font-bold cursor-pointer disabled:opacity-50"
                                >
                                    {savingModal ? 'Rotating…' : 'Confirm Rotation'}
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
