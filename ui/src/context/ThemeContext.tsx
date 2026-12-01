import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from 'react'

export type AppTheme = 'light' | 'dark'

export const THEME_STORAGE_KEY = 'sf-operations-theme'

interface ThemeContextValue {
    theme: AppTheme
    setTheme: (next: AppTheme) => void
    toggleTheme: () => void
}

const ThemeContext = createContext<ThemeContextValue>({
    theme: 'light',
    setTheme: () => {},
    toggleTheme: () => {},
})

function readStoredTheme(): AppTheme {
    try {
        return localStorage.getItem(THEME_STORAGE_KEY) === 'dark' ? 'dark' : 'light'
    } catch {
        return 'light'
    }
}

function applyThemeToDocument(theme: AppTheme) {
    if (typeof document === 'undefined') return
    document.documentElement.setAttribute('data-theme', theme)
    document.documentElement.style.colorScheme = theme
}

export function ThemeProvider({ children }: { children: ReactNode }) {
    const [theme, setThemeState] = useState<AppTheme>(() => {
        const initial = readStoredTheme()
        applyThemeToDocument(initial)
        return initial
    })

    useEffect(() => {
        applyThemeToDocument(theme)
        try {
            localStorage.setItem(THEME_STORAGE_KEY, theme)
        } catch {
            // Ignore storage quota / private mode failures
        }
    }, [theme])

    useEffect(() => {
        const onStorage = (e: StorageEvent) => {
            if (e.key === THEME_STORAGE_KEY) {
                setThemeState(e.newValue === 'dark' ? 'dark' : 'light')
            }
        }
        window.addEventListener('storage', onStorage)
        return () => window.removeEventListener('storage', onStorage)
    }, [])

    const setTheme = useCallback((next: AppTheme) => {
        setThemeState(next)
    }, [])

    const toggleTheme = useCallback(() => {
        setThemeState(prev => (prev === 'light' ? 'dark' : 'light'))
    }, [])

    return (
        <ThemeContext.Provider value={{ theme, setTheme, toggleTheme }}>
            {children}
        </ThemeContext.Provider>
    )
}

export function useTheme() {
    return useContext(ThemeContext)
}
