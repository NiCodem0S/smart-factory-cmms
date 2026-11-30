import axios from 'axios'
import { apiClient } from './apiClient'
import type {
    ActiveSessionItem,
    DemoAutoHealResult,
    DemoResetResult,
    PlantSystemSettings,
    SettingsHallItem,
    SettingsOverview,
    TelemetryPurgeResult,
    UpdateOwnProfileResponse,
} from '../types/settings'

function isNotFound(err: unknown): boolean {
    return axios.isAxiosError(err) && err.response?.status === 404
}

export async function fetchSettingsOverview(signal?: AbortSignal): Promise<SettingsOverview> {
    const { data } = await apiClient.get<SettingsOverview>('/settings', {
        timeout: 20_000,
        signal,
    })
    return data
}

/**
 * Fetches active sessions under /api/auth/sessions so the HttpOnly refresh cookie
 * (scoped to Path=/api/auth) is included and the active browser session is accurately flagged.
 */
export async function fetchActiveSessions(signal?: AbortSignal): Promise<ActiveSessionItem[]> {
    const { data } = await apiClient.get<ActiveSessionItem[]>('/auth/sessions', {
        timeout: 15_000,
        signal,
    })
    return data
}

export async function updateOwnProfile(payload: {
    fullName: string
    email: string
}): Promise<UpdateOwnProfileResponse> {
    const { data } = await apiClient.put<UpdateOwnProfileResponse>('/settings/profile', payload)
    return data
}

export async function changeOwnPassword(payload: {
    currentPassword: string
    newPassword: string
}): Promise<{ message: string; revokedOtherSessions: number }> {
    try {
        const { data } = await apiClient.post<{ message: string; revokedOtherSessions: number }>(
            '/auth/change-password',
            payload,
        )
        return data
    } catch (err) {
        if (!isNotFound(err)) throw err
        const { data } = await apiClient.post<{ message: string; revokedOtherSessions: number }>(
            '/settings/change-password',
            payload,
        )
        return data
    }
}

export async function revokeUserSession(sessionId: string): Promise<void> {
    try {
        await apiClient.delete(`/auth/sessions/${sessionId}`)
    } catch (err) {
        if (!isNotFound(err)) throw err
        await apiClient.delete(`/settings/sessions/${sessionId}`)
    }
}

export async function revokeAllOtherSessions(): Promise<{ revokedCount: number }> {
    try {
        const { data } = await apiClient.post<{ revokedCount: number }>('/auth/sessions/revoke-others')
        return data
    } catch (err) {
        if (!isNotFound(err)) throw err
        const { data } = await apiClient.post<{ revokedCount: number }>('/settings/sessions/revoke-others')
        return data
    }
}

export async function updatePlantSettings(payload: PlantSystemSettings): Promise<PlantSystemSettings> {
    const { data } = await apiClient.put<PlantSystemSettings>('/settings/plant', payload)
    return data
}

export async function updateTelemetryRetention(rawTelemetryRetentionDays: number): Promise<PlantSystemSettings> {
    const { data } = await apiClient.put<PlantSystemSettings>('/settings/retention', {
        rawTelemetryRetentionDays,
    })
    return data
}

export async function createSettingsHall(name: string): Promise<SettingsHallItem> {
    const { data } = await apiClient.post<SettingsHallItem>('/settings/halls', { name })
    return data
}

export async function renameSettingsHall(hallId: string, name: string): Promise<SettingsHallItem> {
    const { data } = await apiClient.put<SettingsHallItem>(`/settings/halls/${hallId}`, { name })
    return data
}

export async function deleteSettingsHall(hallId: string): Promise<void> {
    await apiClient.delete(`/settings/halls/${hallId}`)
}

export async function triggerTelemetryRetentionPurge(): Promise<TelemetryPurgeResult> {
    const { data } = await apiClient.post<TelemetryPurgeResult>('/settings/retention/purge')
    return data
}

export async function triggerDemoAutoHeal(): Promise<DemoAutoHealResult> {
    const { data } = await apiClient.post<DemoAutoHealResult>('/settings/demo/auto-heal')
    return data
}

export async function triggerDemoSoftReset(): Promise<DemoResetResult> {
    const { data } = await apiClient.post<DemoResetResult>('/settings/demo/reset')
    return data
}
