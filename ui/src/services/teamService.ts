import { apiClient } from './apiClient'
import type { CreateTeamUserPayload, TeamMember, TeamOverview, UpdateTeamUserPayload } from '../types/team'

export async function fetchTeamOverview(
    factoryHallId: string | null,
    signal?: AbortSignal,
): Promise<TeamOverview> {
    const params: Record<string, string> = {}
    if (factoryHallId) params.factoryHallId = factoryHallId
    const { data } = await apiClient.get<TeamOverview>('/team', { params, timeout: 20_000, signal })
    return data
}

export async function createTeamUser(payload: CreateTeamUserPayload): Promise<TeamMember> {
    const { data } = await apiClient.post<TeamMember>('/team/users', payload)
    return data
}

export async function updateTeamUser(id: string, payload: UpdateTeamUserPayload): Promise<void> {
    await apiClient.put(`/team/users/${id}`, payload)
}

export async function resetTeamUserPassword(id: string, newPassword: string): Promise<void> {
    await apiClient.post(`/team/users/${id}/reset-password`, { newPassword })
}
