import { apiClient } from './apiClient'
import type {
    PlanningOverview,
    PlanningProduct,
    PlanningShift,
    UpsertProductPayload,
    UpsertShiftPayload,
} from '../types/planning'

export async function fetchPlanningOverview(
    factoryHallId: string | null,
    signal?: AbortSignal,
): Promise<PlanningOverview> {
    const params: Record<string, string> = {}
    if (factoryHallId) params.factoryHallId = factoryHallId
    const { data } = await apiClient.get<PlanningOverview>('/planning', { params, timeout: 20_000, signal })
    return data
}

export async function createProduct(payload: UpsertProductPayload): Promise<PlanningProduct> {
    const { data } = await apiClient.post<PlanningProduct>('/planning/products', payload)
    return data
}

export async function updateProduct(id: string, payload: UpsertProductPayload): Promise<PlanningProduct> {
    const { data } = await apiClient.put<PlanningProduct>(`/planning/products/${id}`, payload)
    return data
}

export async function deleteProduct(id: string): Promise<void> {
    await apiClient.delete(`/planning/products/${id}`)
}

export async function assignLineProduct(lineId: string, productId: string | null): Promise<void> {
    await apiClient.put(`/planning/lines/${lineId}/product`, { productId })
}

export async function createShift(payload: UpsertShiftPayload): Promise<PlanningShift> {
    const { data } = await apiClient.post<PlanningShift>('/planning/shifts', payload)
    return data
}

export async function updateShift(id: string, payload: UpsertShiftPayload): Promise<void> {
    await apiClient.put(`/planning/shifts/${id}`, payload)
}

export async function deleteShift(id: string): Promise<void> {
    await apiClient.delete(`/planning/shifts/${id}`)
}
