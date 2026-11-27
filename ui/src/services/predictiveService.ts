import { apiClient } from './apiClient'
import type { PredictiveHealthOverview, PredictiveMachineItem } from '../types/predictive'

export async function fetchPredictiveHealth(
    factoryHallId: string | null,
    signal?: AbortSignal,
): Promise<PredictiveHealthOverview> {
    const params: Record<string, string> = {}
    if (factoryHallId) params.factoryHallId = factoryHallId
    const { data } = await apiClient.get<PredictiveHealthOverview>('/predictive', {
        params,
        timeout: 20_000,
        signal,
    })
    return data
}

export async function fetchMachinePredictiveHealth(
    machineId: string,
    signal?: AbortSignal,
): Promise<PredictiveMachineItem> {
    const { data } = await apiClient.get<PredictiveMachineItem>(`/predictive/machines/${machineId}`, {
        timeout: 15_000,
        signal,
    })
    return data
}

export async function recalculatePredictiveHealth(
    factoryHallId: string | null,
): Promise<PredictiveHealthOverview> {
    const params: Record<string, string> = {}
    if (factoryHallId) params.factoryHallId = factoryHallId
    const { data } = await apiClient.post<PredictiveHealthOverview>('/predictive/recalculate', null, {
        params,
        timeout: 20_000,
    })
    return data
}
