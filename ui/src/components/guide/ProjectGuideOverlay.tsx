import {
    AlertTriangle,
    ArrowLeft,
    ArrowRight,
    BarChart3,
    CalendarClock,
    CheckCircle2,
    ChevronDown,
    ChevronUp,
    Compass,
    Cpu,
    Factory,
    LayoutDashboard,
    Lightbulb,
    MapPin,
    Play,
    Settings,
    Users,
    Wrench,
    X,
    Zap,
} from 'lucide-react'
import { useLocation } from 'react-router-dom'
import { useProjectGuide } from '../../context/ProjectGuideContext'
import { useTheme } from '../../context/ThemeContext'
import { resolvePageGuide, TOUR_STEPS, type GuideIconName } from './guideContent'

function GuideIcon({ name, className = 'w-4 h-4' }: { name: GuideIconName; className?: string }) {
    switch (name) {
        case 'dashboard':
            return <LayoutDashboard className={className} />
        case 'factory':
            return <Factory className={className} />
        case 'cpu':
            return <Cpu className={className} />
        case 'zap':
            return <Zap className={className} />
        case 'wrench':
            return <Wrench className={className} />
        case 'chart':
            return <BarChart3 className={className} />
        case 'alert':
            return <AlertTriangle className={className} />
        case 'calendar':
            return <CalendarClock className={className} />
        case 'users':
            return <Users className={className} />
        case 'settings':
            return <Settings className={className} />
        default:
            return <Compass className={className} />
    }
}

export default function ProjectGuideOverlay() {
    const {
        isOpen,
        isMinimized,
        mode,
        stepIndex,
        totalSteps,
        disableGuide,
        toggleMinimized,
        setMode,
        goToStep,
        nextStep,
        prevStep,
    } = useProjectGuide()
    const { theme } = useTheme()
    const location = useLocation()

    if (!isOpen) return null

    const isDark = theme === 'dark'
    const activeTourStep = TOUR_STEPS[stepIndex] ?? TOUR_STEPS[0]
    const nextTourStep = stepIndex < totalSteps - 1 ? TOUR_STEPS[stepIndex + 1] : null
    const pageGuide = resolvePageGuide(location.pathname)

    const isTour = mode === 'tour'
    const isLastStep = stepIndex === totalSteps - 1
    const isOnStepRoute = location.pathname === activeTourStep.route

    // Compact bottom-center minimized pill
    if (isMinimized) {
        return (
            <div
                className="sf-guide-card fixed bottom-4 left-1/2 -translate-x-1/2 md:left-[calc(50%+130px)] z-[105] flex items-center gap-1.5 rounded-full border pl-3.5 pr-2 py-2 shadow-xl backdrop-blur-md"
                style={{
                    background: isDark ? 'rgba(18, 20, 26, 0.94)' : 'rgba(255, 255, 255, 0.96)',
                    borderColor: isDark ? 'rgba(94, 162, 255, 0.35)' : 'rgba(37, 99, 235, 0.25)',
                    color: 'var(--sf-text)',
                }}
            >
                <button
                    type="button"
                    onClick={toggleMinimized}
                    className="flex items-center gap-2 text-[13px] font-semibold pr-2 cursor-pointer"
                    aria-label="Expand Project Guide"
                >
                    <span
                        className="w-5 h-5 rounded-full flex items-center justify-center shrink-0"
                        style={{ background: 'var(--sf-accent-soft)', color: 'var(--sf-accent)' }}
                    >
                        <Compass className="w-3.5 h-3.5" />
                    </span>
                    <span className="truncate max-w-[280px]">
                        {isTour
                            ? `Guide ${stepIndex + 1}/${totalSteps} · ${activeTourStep.shortLabel}`
                            : `Guide · ${pageGuide.title}`}
                    </span>
                    <ChevronUp className="w-4 h-4 shrink-0" style={{ color: 'var(--sf-muted)' }} />
                </button>
                <button
                    type="button"
                    onClick={disableGuide}
                    title="Disable project guide"
                    aria-label="Disable project guide"
                    className="p-1 rounded-full transition-colors cursor-pointer hover:opacity-80"
                    style={{ color: 'var(--sf-muted)' }}
                >
                    <X className="w-4 h-4" />
                </button>
            </div>
        )
    }

    const title = isTour ? activeTourStep.title : pageGuide.title
    const summary = isTour ? activeTourStep.summary : pageGuide.summary
    const tryThis = isTour ? activeTourStep.tryThis : pageGuide.tryThis
    const techTags = isTour ? activeTourStep.techTags : pageGuide.techTags
    const icon = isTour ? activeTourStep.icon : pageGuide.icon

    return (
        <aside
            role="region"
            aria-label="Interactive Project Guide"
            className="sf-guide-card fixed bottom-4 left-1/2 -translate-x-1/2 md:left-[calc(50%+130px)] w-[min(820px,calc(100vw-1.5rem))] md:w-[min(860px,calc(100vw-296px))] z-[105] flex flex-col rounded-2xl border overflow-hidden backdrop-blur-md"
            style={{
                background: isDark ? 'rgba(18, 20, 26, 0.96)' : 'rgba(255, 255, 255, 0.97)',
                borderColor: isDark ? 'rgba(94, 162, 255, 0.30)' : 'rgba(37, 99, 235, 0.24)',
                color: 'var(--sf-text)',
                boxShadow: isDark
                    ? '0 20px 50px -14px rgba(0, 0, 0, 0.85), 0 0 0 1px rgba(94, 162, 255, 0.12)'
                    : '0 18px 42px -14px rgba(15, 23, 42, 0.24), 0 0 0 1px rgba(37, 99, 235, 0.08)',
            }}
        >
            {/* Slim Header */}
            <div
                className="px-5 py-2.5 border-b flex items-center justify-between gap-3"
                style={{
                    background: isDark
                        ? 'linear-gradient(90deg, rgba(94, 162, 255, 0.12) 0%, rgba(18, 20, 26, 0.9) 65%)'
                        : 'linear-gradient(90deg, rgba(37, 99, 235, 0.08) 0%, rgba(248, 250, 252, 0.92) 65%)',
                    borderColor: 'var(--sf-border)',
                }}
            >
                <div className="flex items-center gap-2.5 min-w-0">
                    <span
                        className="w-7 h-7 rounded-lg flex items-center justify-center shrink-0"
                        style={{ background: 'var(--sf-accent)', color: '#ffffff' }}
                    >
                        <GuideIcon name={icon} className="w-4 h-4" />
                    </span>
                    <h2 className="text-[15px] font-extrabold tracking-tight truncate">
                        {title}
                    </h2>
                    {isTour && !isOnStepRoute && (
                        <button
                            type="button"
                            onClick={() => goToStep(stepIndex)}
                            className="shrink-0 px-2.5 py-0.5 rounded-md text-[11px] font-bold cursor-pointer"
                            style={{
                                background: 'var(--sf-accent-soft)',
                                color: 'var(--sf-accent)',
                            }}
                        >
                            Open page
                        </button>
                    )}
                </div>

                <div className="flex items-center gap-1.5 shrink-0">
                    <div
                        className="inline-flex items-center p-0.5 rounded-lg border"
                        style={{ background: 'var(--sf-bg)', borderColor: 'var(--sf-border)' }}
                        role="tablist"
                        aria-label="Guide mode"
                    >
                        <button
                            type="button"
                            role="tab"
                            aria-selected={isTour}
                            onClick={() => setMode('tour')}
                            className="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-md text-xs font-bold cursor-pointer transition-colors"
                            style={{
                                background: isTour ? 'var(--sf-surface)' : 'transparent',
                                color: isTour ? 'var(--sf-text)' : 'var(--sf-muted)',
                            }}
                        >
                            <Play className="w-3 h-3" style={{ color: isTour ? 'var(--sf-accent)' : undefined }} />
                            <span>Tour {stepIndex + 1}/{totalSteps}</span>
                        </button>
                        <button
                            type="button"
                            role="tab"
                            aria-selected={!isTour}
                            onClick={() => setMode('page')}
                            className="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-md text-xs font-bold cursor-pointer transition-colors"
                            style={{
                                background: !isTour ? 'var(--sf-surface)' : 'transparent',
                                color: !isTour ? 'var(--sf-text)' : 'var(--sf-muted)',
                            }}
                        >
                            <MapPin className="w-3 h-3" style={{ color: !isTour ? 'var(--sf-accent)' : undefined }} />
                            <span>Page</span>
                        </button>
                    </div>

                    <button
                        type="button"
                        onClick={toggleMinimized}
                        title="Minimize guide"
                        aria-label="Minimize guide"
                        className="p-1.5 rounded-lg transition-colors cursor-pointer hover:opacity-80"
                        style={{ color: 'var(--sf-muted)' }}
                    >
                        <ChevronDown className="w-4 h-4" />
                    </button>
                    <button
                        type="button"
                        onClick={disableGuide}
                        title="Disable guide"
                        aria-label="Disable guide"
                        className="p-1.5 rounded-lg transition-colors cursor-pointer hover:opacity-80"
                        style={{ color: 'var(--sf-muted)' }}
                    >
                        <X className="w-4 h-4" />
                    </button>
                </div>
            </div>

            {/* Clean Body */}
            <div className="px-5 py-3 space-y-2">
                <p className="text-[14px] leading-snug font-medium" style={{ color: 'var(--sf-text)' }}>
                    {summary}
                </p>

                <div className="flex flex-wrap items-center justify-between gap-2.5">
                    <div
                        className="inline-flex items-center gap-1.5 text-[13px] leading-snug min-w-0"
                        style={{ color: 'var(--sf-text-2)' }}
                    >
                        <Lightbulb className="w-4 h-4 shrink-0" style={{ color: 'var(--sf-accent)' }} />
                        <span>
                            <strong className="font-bold" style={{ color: 'var(--sf-text)' }}>Try: </strong>
                            {tryThis}
                        </span>
                    </div>

                    <div className="hidden md:flex items-center gap-1.5 shrink-0">
                        {techTags.map(tag => (
                            <span
                                key={tag}
                                className="px-2 py-0.5 rounded border font-mono text-[10.5px] font-semibold"
                                style={{
                                    background: 'var(--sf-surface-2)',
                                    borderColor: 'var(--sf-border)',
                                    color: 'var(--sf-muted)',
                                }}
                            >
                                {tag}
                            </span>
                        ))}
                    </div>
                </div>
            </div>

            {/* Footer */}
            <div
                className="px-5 py-2.5 border-t flex items-center justify-between gap-3"
                style={{ background: 'var(--sf-surface-2)', borderColor: 'var(--sf-border)' }}
            >
                <div className="flex items-center gap-3.5 min-w-0 flex-1">
                    <button
                        type="button"
                        onClick={disableGuide}
                        className="text-xs font-semibold opacity-75 hover:opacity-100 transition-opacity cursor-pointer shrink-0"
                        style={{ color: 'var(--sf-muted)' }}
                    >
                        Hide guide
                    </button>

                    {isTour && (
                        <div className="hidden sm:flex items-center gap-1.5 flex-1 max-w-[230px]" aria-label="Tour steps">
                            {TOUR_STEPS.map((step, idx) => {
                                const active = idx === stepIndex
                                const done = idx < stepIndex
                                return (
                                    <button
                                        key={step.id}
                                        type="button"
                                        onClick={() => goToStep(idx)}
                                        title={`${idx + 1}. ${step.shortLabel}`}
                                        aria-label={`Jump to step ${idx + 1}: ${step.shortLabel}`}
                                        aria-current={active ? 'step' : undefined}
                                        className="flex-1 py-1 cursor-pointer focus:outline-none"
                                    >
                                        <span
                                            className="block h-1.5 w-full rounded-full transition-all"
                                            style={{
                                                background: active
                                                    ? 'var(--sf-accent)'
                                                    : done
                                                      ? isDark
                                                          ? 'rgba(94, 162, 255, 0.45)'
                                                          : 'rgba(37, 99, 235, 0.4)'
                                                      : 'var(--sf-border-strong)',
                                            }}
                                        />
                                    </button>
                                )
                            })}
                        </div>
                    )}
                </div>

                {isTour ? (
                    <div className="flex items-center gap-2 shrink-0">
                        {stepIndex > 0 && (
                            <button
                                type="button"
                                onClick={prevStep}
                                className="inline-flex items-center gap-1 px-3 py-1.5 rounded-lg border text-xs font-semibold transition-colors cursor-pointer"
                                style={{
                                    background: 'var(--sf-surface)',
                                    borderColor: 'var(--sf-border-strong)',
                                    color: 'var(--sf-text-2)',
                                }}
                            >
                                <ArrowLeft className="w-3.5 h-3.5" />
                                <span>Back</span>
                            </button>
                        )}
                        <button
                            type="button"
                            onClick={nextStep}
                            className="inline-flex items-center gap-1.5 px-3.5 py-1.5 rounded-lg text-xs font-bold text-white transition-opacity hover:opacity-95 cursor-pointer"
                            style={{ background: 'var(--sf-accent)' }}
                        >
                            {isLastStep ? (
                                <>
                                    <CheckCircle2 className="w-3.5 h-3.5" />
                                    <span>Finish</span>
                                </>
                            ) : (
                                <>
                                    <span>Next: {nextTourStep?.shortLabel}</span>
                                    <ArrowRight className="w-3.5 h-3.5" />
                                </>
                            )}
                        </button>
                    </div>
                ) : (
                    <button
                        type="button"
                        onClick={() => {
                            if (pageGuide.relatedTourStepIndex !== undefined) {
                                goToStep(pageGuide.relatedTourStepIndex)
                            } else {
                                setMode('tour')
                            }
                        }}
                        className="inline-flex items-center gap-1.5 px-3.5 py-1.5 rounded-lg text-xs font-bold text-white transition-opacity hover:opacity-95 cursor-pointer shrink-0"
                        style={{ background: 'var(--sf-accent)' }}
                    >
                        <Play className="w-3.5 h-3.5" />
                        <span>Resume Tour</span>
                    </button>
                )}
            </div>
        </aside>
    )
}
