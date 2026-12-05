import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { TOUR_STEPS } from '../components/guide/guideContent'

export type GuideMode = 'tour' | 'page'

const DISMISSED_STORAGE_KEY = 'sf-project-guide-dismissed'
const COMPLETED_STORAGE_KEY = 'sf-project-guide-completed'

interface ProjectGuideContextValue {
    isOpen: boolean
    isMinimized: boolean
    isCompleted: boolean
    mode: GuideMode
    stepIndex: number
    totalSteps: number
    activeHighlightPath: string | null
    openGuide: (preferredMode?: GuideMode) => void
    disableGuide: () => void
    toggleMinimized: () => void
    setMode: (mode: GuideMode) => void
    goToStep: (index: number) => void
    nextStep: () => void
    prevStep: () => void
    completeTour: () => void
}

const ProjectGuideContext = createContext<ProjectGuideContextValue>({
    isOpen: false,
    isMinimized: false,
    isCompleted: false,
    mode: 'tour',
    stepIndex: 0,
    totalSteps: TOUR_STEPS.length,
    activeHighlightPath: null,
    openGuide: () => {},
    disableGuide: () => {},
    toggleMinimized: () => {},
    setMode: () => {},
    goToStep: () => {},
    nextStep: () => {},
    prevStep: () => {},
    completeTour: () => {},
})

function readFlag(key: string): boolean {
    try {
        return localStorage.getItem(key) === 'true'
    } catch {
        return false
    }
}

function writeFlag(key: string, value: boolean) {
    try {
        localStorage.setItem(key, value ? 'true' : 'false')
    } catch {
        // Ignore storage quota or private browsing errors
    }
}

export function ProjectGuideProvider({ children }: { children: ReactNode }) {
    const navigate = useNavigate()
    const location = useLocation()

    const [isOpen, setIsOpen] = useState<boolean>(() => !readFlag(DISMISSED_STORAGE_KEY))
    const [isMinimized, setIsMinimized] = useState<boolean>(false)
    const [isCompleted, setIsCompleted] = useState<boolean>(() => readFlag(COMPLETED_STORAGE_KEY))
    const [mode, setModeState] = useState<GuideMode>('tour')
    const [stepIndex, setStepIndex] = useState<number>(0)

    const navigateToStepRoute = useCallback(
        (index: number) => {
            const target = TOUR_STEPS[index]
            if (target && location.pathname !== target.route) {
                navigate(target.route)
            }
        },
        [location.pathname, navigate],
    )

    const openGuide = useCallback((preferredMode?: GuideMode) => {
        writeFlag(DISMISSED_STORAGE_KEY, false)
        setIsOpen(true)
        setIsMinimized(false)
        if (preferredMode) {
            setModeState(preferredMode)
        }
    }, [])

    const disableGuide = useCallback(() => {
        writeFlag(DISMISSED_STORAGE_KEY, true)
        setIsOpen(false)
        setIsMinimized(false)
    }, [])

    const toggleMinimized = useCallback(() => {
        setIsMinimized(prev => !prev)
    }, [])

    const setMode = useCallback((nextMode: GuideMode) => {
        setModeState(nextMode)
        setIsMinimized(false)
    }, [])

    const goToStep = useCallback(
        (index: number) => {
            const clamped = Math.max(0, Math.min(TOUR_STEPS.length - 1, index))
            setStepIndex(clamped)
            setModeState('tour')
            setIsMinimized(false)
            navigateToStepRoute(clamped)
        },
        [navigateToStepRoute],
    )

    const nextStep = useCallback(() => {
        if (stepIndex >= TOUR_STEPS.length - 1) {
            writeFlag(COMPLETED_STORAGE_KEY, true)
            writeFlag(DISMISSED_STORAGE_KEY, true)
            setIsCompleted(true)
            setIsOpen(false)
            setIsMinimized(false)
            return
        }
        goToStep(stepIndex + 1)
    }, [goToStep, stepIndex])

    const prevStep = useCallback(() => {
        goToStep(stepIndex - 1)
    }, [goToStep, stepIndex])

    const completeTour = useCallback(() => {
        writeFlag(COMPLETED_STORAGE_KEY, true)
        writeFlag(DISMISSED_STORAGE_KEY, true)
        setIsCompleted(true)
        setIsOpen(false)
        setIsMinimized(false)
    }, [])

    // Allow Escape to cleanly close the expanded guide when open
    useEffect(() => {
        if (!isOpen || isMinimized) return
        const onKeyDown = (event: KeyboardEvent) => {
            if (event.key === 'Escape') {
                disableGuide()
            }
        }
        window.addEventListener('keydown', onKeyDown)
        return () => window.removeEventListener('keydown', onKeyDown)
    }, [isOpen, isMinimized, disableGuide])

    const activeHighlightPath =
        isOpen && !isMinimized && mode === 'tour' ? TOUR_STEPS[stepIndex]?.sidebarPath ?? null : null

    return (
        <ProjectGuideContext.Provider
            value={{
                isOpen,
                isMinimized,
                isCompleted,
                mode,
                stepIndex,
                totalSteps: TOUR_STEPS.length,
                activeHighlightPath,
                openGuide,
                disableGuide,
                toggleMinimized,
                setMode,
                goToStep,
                nextStep,
                prevStep,
                completeTour,
            }}
        >
            {children}
        </ProjectGuideContext.Provider>
    )
}

export function useProjectGuide() {
    return useContext(ProjectGuideContext)
}
