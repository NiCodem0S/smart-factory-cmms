import { createContext, useContext, useState, useEffect, ReactNode, useCallback } from 'react';
import { User, LoginCredentials } from '../types/auth';
import { authService } from '../services/authService';
import { setAccessToken, setOnSessionExpired } from '../services/apiClient';

interface AuthContextType {
    user: User | null;
    token: string | null;
    isAuthenticated: boolean;
    isLoading: boolean;
    login: (credentials: LoginCredentials) => Promise<void>;
    logout: () => Promise<void>;
    updateCurrentUser: (nextUser: User, nextToken?: string) => void;
}

const AuthContext = createContext<AuthContextType | undefined>(undefined);

export function AuthProvider({ children }: { children: ReactNode }) {
    const [user, setUser] = useState<User | null>(null);
    const [token, setToken] = useState<string | null>(null);
    const [isLoading, setIsLoading] = useState<boolean>(true);

    const logout = useCallback(async () => {
        try {
            await authService.logout();
        } catch (err) {
            console.error("Logout error:", err);
        } finally {
            setUser(null);
            setToken(null);
            setAccessToken(null);
        }
    }, []);

    useEffect(() => {
        setOnSessionExpired(() => {
            setUser(null);
            setToken(null);
            setAccessToken(null);
        });
    }, []);

    useEffect(() => {
        let active = true;
        const initAuth = async () => {
            try {
                const data = await authService.refreshToken();
                if (!active) return;
                setUser(data.user);
                setToken(data.token);
                setAccessToken(data.token);
            } catch {
                if (!active) return;
                setUser(null);
                setToken(null);
                setAccessToken(null);
            } finally {
                if (active) setIsLoading(false);
            }
        };

        initAuth();
        return () => { active = false; };
    }, []);

    const login = async (credentials: LoginCredentials) => {
        const response = await authService.login(credentials);
        setUser(response.user);
        setToken(response.token);
        setAccessToken(response.token);
    };

    const updateCurrentUser = useCallback((nextUser: User, nextToken?: string) => {
        setUser(nextUser);
        if (nextToken) {
            setToken(nextToken);
            setAccessToken(nextToken);
        }
    }, []);

    return (
        <AuthContext.Provider
            value={{
                user,
                token,
                isAuthenticated: !!token && !!user,
                isLoading,
                login,
                logout,
                updateCurrentUser,
            }}
        >
            {children}
        </AuthContext.Provider>
    );
}

export const useAuth = () => {
    const context = useContext(AuthContext);
    if (!context) {
        throw new Error('useAuth must be used within an AuthProvider');
    }
    return context;
};
