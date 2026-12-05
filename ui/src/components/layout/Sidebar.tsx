import { X, LayoutDashboard, Factory, Cpu, AlertTriangle, Wrench, BarChart3, Zap, Settings, LogOut, CalendarClock, Users, Compass } from 'lucide-react'
import { useEffect, useRef } from 'react'
import { NavLink, Link } from 'react-router-dom'
import { useAuth } from '../../context/AuthContext'
import { useTheme } from '../../context/ThemeContext'
import { useProjectGuide } from '../../context/ProjectGuideContext'

interface SidebarProps {
    isOpen: boolean;
    setIsOpen: (val: boolean) => void;
}

export default function Sidebar({ isOpen, setIsOpen }: SidebarProps) {
    const { user, logout } = useAuth();
    const { theme } = useTheme();
    const { isOpen: isGuideOpen, activeHighlightPath, openGuide, disableGuide } = useProjectGuide();
    const isDark = theme === 'dark';
    const close = () => setIsOpen(false);
    const closeButton = useRef<HTMLButtonElement>(null);

    useEffect(() => {
        if (!isOpen) return;

        const trigger = document.activeElement;
        closeButton.current?.focus();
        return () => {
            if (trigger instanceof HTMLElement) trigger.focus();
        };
    }, [isOpen]);

    const getInitials = (name: string) => {
        if (!name) return 'U';
        const parts = name.trim().split(' ');
        if (parts.length >= 2) return `${parts[0][0]}${parts[1][0]}`.toUpperCase();
        return name.slice(0, 2).toUpperCase();
    };

    const formatRoleLabel = (role?: string) => {
        switch (role) {
            case 'SuperAdmin': return 'Super Admin';
            case 'HallAdmin': return 'Hall Admin';
            case 'Technician': return 'Technician';
            default: return role || 'User';
        }
    };

    const renderTourBeacon = (path: string) =>
        activeHighlightPath === path ? (
            <span className="ml-auto relative flex h-2 w-2 shrink-0" aria-hidden="true">
                <span className="animate-ping absolute inline-flex h-full w-full rounded-full bg-blue-400 opacity-75" />
                <span className="relative inline-flex rounded-full h-2 w-2 bg-blue-400" />
            </span>
        ) : null;

    return (
        <>
            {isOpen && (
                <div
                    className="fixed inset-0 z-110 bg-black/50 md:hidden"
                    onClick={close}
                />
            )}
            <aside id="app-sidebar" onKeyDown={event => {
                if (isOpen && event.key === 'Escape') close();
            }} className={`
                fixed inset-y-0 left-0 z-120 w-64 text-slate-300 flex flex-col border-r
                transform transition-transform duration-300 ease-in-out
                ${isOpen ? "translate-x-0" : "invisible -translate-x-full"}
                md:visible md:relative md:z-30 md:translate-x-0 shrink-0
            `} style={{
                background: isDark ? '#0d0f14' : '#0f172a',
                borderColor: isDark ? 'rgba(255, 255, 255, 0.08)' : '#1e293b',
            }}>
                {/* Logo & Brand Header */}
                <div
                    className="h-16 flex items-center justify-between px-6 border-b shrink-0"
                    style={{ borderColor: isDark ? 'rgba(255, 255, 255, 0.08)' : '#1e293b' }}
                >
                    <Link to="/dashboard" onClick={close} className="flex items-center gap-2.5 ">
                        <img src="/logo.png" alt="Smart Factory Logo" className="w-[33px] h-[33px] object-contain" />
                        <span className="text-[19px] font-bold text-white tracking-wider">
                            Smart<span className="text-blue-500">Factory</span>
                        </span>
                    </Link>
                    <button ref={closeButton} type="button" onClick={close} aria-label="Close navigation" className="md:hidden text-slate-400 hover:text-white">
                        <X className="w-6 h-6" />
                    </button>
                </div>

                {/* Navigation Groups */}
                <nav className="sidebar-navigation flex-1 py-6 space-y-1 overflow-y-auto">
                    {/* SECTION 1: OPERATIONS */}
                    <div className="px-6 text-[10px] font-bold text-slate-500 uppercase tracking-wider mb-2">
                        OPERATIONS
                    </div>
                    <NavLink
                        to="/dashboard"
                        onClick={close}
                        className={({ isActive }) =>
                            `flex items-center px-6 py-2.5 text-sm font-semibold transition-colors ${
                                isActive
                                    ? 'bg-blue-600/10 text-blue-400 border-r-4 border-blue-500'
                                    : 'text-slate-300 hover:bg-slate-800 hover:text-white'
                            }`
                        }
                    >
                        <LayoutDashboard className="w-4 h-4 mr-3 shrink-0 text-slate-400" />
                        <span>Live Dashboard</span>
                        {renderTourBeacon('/dashboard')}
                    </NavLink>
                    <NavLink
                        to="/production"
                        onClick={close}
                        className={({ isActive }) =>
                            `flex items-center px-6 py-2.5 text-sm font-semibold transition-colors ${
                                isActive
                                    ? 'bg-blue-600/10 text-blue-400 border-r-4 border-blue-500'
                                    : 'text-slate-300 hover:bg-slate-800 hover:text-white'
                            }`
                        }
                    >
                        <Factory className="w-4 h-4 mr-3 shrink-0 text-slate-400" />
                        <span>Production Lines</span>
                        {renderTourBeacon('/production')}
                    </NavLink>
                    <NavLink
                        to="/machines"
                        onClick={close}
                        className={({ isActive }) =>
                            `flex items-center px-6 py-2.5 text-sm font-semibold transition-colors ${
                                isActive
                                    ? 'bg-blue-600/10 text-blue-400 border-r-4 border-blue-500'
                                    : 'text-slate-300 hover:bg-slate-800 hover:text-white'
                            }`
                        }
                    >
                        <Cpu className="w-4 h-4 mr-3 shrink-0" />
                        <span>Machine Fleet</span>
                        {renderTourBeacon('/machines')}
                    </NavLink>
                    <NavLink to="/simulation" onClick={close} className={({ isActive }) => `flex items-center px-6 py-2.5 text-sm font-semibold ${isActive ? 'bg-blue-600/10 text-blue-400 border-r-4 border-blue-500' : 'text-slate-300 hover:bg-slate-800 hover:text-white'}`}>
                        <Zap className="w-4 h-4 mr-3 shrink-0" />
                        <span>Machine Simulation</span>
                        {renderTourBeacon('/simulation')}
                    </NavLink>
                    <NavLink
                        to="/incidents"
                        onClick={close}
                        className={({ isActive }) =>
                            `flex items-center px-6 py-2.5 text-sm font-semibold transition-colors ${
                                isActive
                                    ? 'bg-blue-600/10 text-blue-400 border-r-4 border-blue-500'
                                    : 'text-slate-300 hover:bg-slate-800 hover:text-white'
                            }`
                        }
                    >
                        <AlertTriangle className="w-4 h-4 mr-3 shrink-0" />
                        <span>Incident History</span>
                        {renderTourBeacon('/incidents')}
                    </NavLink>

                    {/* SECTION 2: PLANNING */}
                    <div className="px-6 text-[10px] font-bold text-slate-500 uppercase tracking-wider mt-6 mb-2">
                        PLANNING
                    </div>
                    <NavLink
                        to="/maintenance"
                        onClick={close}
                        className={({ isActive }) =>
                            `flex items-center px-6 py-2.5 text-sm font-semibold transition-colors ${
                                isActive
                                    ? 'bg-blue-600/10 text-blue-400 border-r-4 border-blue-500'
                                    : 'text-slate-300 hover:bg-slate-800 hover:text-white'
                            }`
                        }
                    >
                        <Wrench className="w-4 h-4 mr-3 shrink-0" />
                        <span>Maintenance</span>
                        {renderTourBeacon('/maintenance')}
                    </NavLink>
                    <NavLink
                        to="/analytics"
                        onClick={close}
                        className={({ isActive }) =>
                            `flex items-center px-6 py-2.5 text-sm font-semibold transition-colors ${
                                isActive
                                    ? 'bg-blue-600/10 text-blue-400 border-r-4 border-blue-500'
                                    : 'text-slate-300 hover:bg-slate-800 hover:text-white'
                            }`
                        }
                    >
                        <BarChart3 className="w-4 h-4 mr-3 shrink-0" />
                        <span>Analytics & Reports</span>
                        {renderTourBeacon('/analytics')}
                    </NavLink>
                    <NavLink
                        to="/planning"
                        onClick={close}
                        className={({ isActive }) =>
                            `flex items-center px-6 py-2.5 text-sm font-semibold transition-colors ${
                                isActive
                                    ? 'bg-blue-600/10 text-blue-400 border-r-4 border-blue-500'
                                    : 'text-slate-300 hover:bg-slate-800 hover:text-white'
                            }`
                        }
                    >
                        <CalendarClock className="w-4 h-4 mr-3 shrink-0" />
                        <span>Products & Shifts</span>
                        {renderTourBeacon('/planning')}
                    </NavLink>

                    {/* SECTION 3: SYSTEM */}
                    <div className="px-6 text-[10px] font-bold text-slate-500 uppercase tracking-wider mt-6 mb-2">
                        SYSTEM
                    </div>
                    {(user?.role === 'SuperAdmin' || user?.role === 'HallAdmin') && (
                        <NavLink
                            to="/team"
                            onClick={close}
                            className={({ isActive }) =>
                                `flex items-center px-6 py-2.5 text-sm font-semibold transition-colors ${
                                    isActive
                                        ? 'bg-blue-600/10 text-blue-400 border-r-4 border-blue-500'
                                        : 'text-slate-300 hover:bg-slate-800 hover:text-white'
                                }`
                            }
                        >
                            <Users className="w-4 h-4 mr-3 shrink-0" />
                            <span>Team & Access</span>
                            {renderTourBeacon('/team')}
                        </NavLink>
                    )}
                    <NavLink
                        to="/settings"
                        onClick={close}
                        className={({ isActive }) =>
                            `flex items-center px-6 py-2.5 text-sm font-semibold transition-colors ${
                                isActive
                                    ? 'bg-blue-600/10 text-blue-400 border-r-4 border-blue-500'
                                    : 'text-slate-300 hover:bg-slate-800 hover:text-white'
                            }`
                        }
                    >
                        <Settings className="w-4 h-4 mr-3 shrink-0" />
                        <span>Settings</span>
                        {renderTourBeacon('/settings')}
                    </NavLink>
                </nav>

                {/* Interactive Project Guide Launcher */}
                <div
                    className="px-3.5 py-2.5 border-t shrink-0"
                    style={{ borderColor: isDark ? 'rgba(255, 255, 255, 0.08)' : '#1e293b' }}
                >
                    <button
                        type="button"
                        onClick={() => {
                            if (isGuideOpen) {
                                disableGuide()
                            } else {
                                openGuide()
                            }
                            close()
                        }}
                        className={`w-full flex items-center justify-between gap-2 px-3 py-2 rounded-xl border text-xs font-semibold transition-colors cursor-pointer ${
                            isGuideOpen
                                ? 'bg-blue-500/15 border-blue-500/35 text-blue-300 hover:bg-blue-500/20'
                                : 'bg-white/[0.03] border-white/10 text-slate-300 hover:bg-white/[0.07] hover:text-white'
                        }`}
                    >
                        <span className="flex items-center gap-2 min-w-0">
                            <Compass className={`w-4 h-4 shrink-0 ${isGuideOpen ? 'text-blue-400' : 'text-slate-400'}`} />
                            <span className="truncate">Project Guide</span>
                        </span>
                        <span
                            className={`px-1.5 py-0.5 rounded text-[10px] font-bold uppercase tracking-wider shrink-0 ${
                                isGuideOpen
                                    ? 'bg-blue-500/25 text-blue-200'
                                    : 'bg-white/10 text-slate-400'
                            }`}
                        >
                            {isGuideOpen ? 'On' : 'Off'}
                        </span>
                    </button>
                </div>

                {/* User Profile Footer & Logout */}
                <div
                    className="p-3.5 border-t text-sm shrink-0 flex items-center justify-between gap-2"
                    style={{
                        background: isDark ? '#090a0d' : '#020617',
                        borderColor: isDark ? 'rgba(255, 255, 255, 0.08)' : '#1e293b',
                    }}
                >
                    <div className="flex items-center gap-2.5 min-w-0">
                        <div className="w-8 h-8 rounded-lg bg-blue-600/20 border border-blue-500/30 flex items-center justify-center text-xs text-blue-400 font-bold shrink-0">
                            {getInitials(user?.fullName || '')}
                        </div>
                        <div className="min-w-0">
                            <div className="font-semibold text-white text-xs truncate">
                                {user?.fullName || 'Guest User'}
                            </div>
                            <div className="text-[11px] text-slate-400 font-normal truncate mt-0.5">
                                ({formatRoleLabel(user?.role)})
                            </div>
                        </div>
                    </div>

                    <button
                        onClick={logout}
                        title="Sign Out"
                        className="p-1.5 text-slate-400 hover:text-red-400 hover:bg-slate-900 rounded-lg transition-colors shrink-0"
                    >
                        <LogOut className="w-4 h-4" />
                    </button>
                </div>
            </aside>
        </>
    )
}
