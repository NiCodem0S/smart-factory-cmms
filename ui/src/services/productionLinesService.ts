import { apiClient } from './apiClient'
import {
    CreateProductionLineDto,
    ProductionLineDetails,
    ProductionLineDetailsRange,
    ProductionLineDto,
} from '../types/production'

export async function fetchLinesByHallId(
    factoryHallId?: string | null,
    signal?: AbortSignal
): Promise<ProductionLineDto[]> {
    const response = await apiClient.get<ProductionLineDto[]>(`/ProductionLines`, {
        params: factoryHallId ? { factoryHallId } : {},
        signal
    })

    return response.data
}

export async function fetchProductionLineDetails(
    lineId: string,
    range: ProductionLineDetailsRange = '7d',
    signal?: AbortSignal
): Promise<ProductionLineDetails> {
    const response = await apiClient.get<ProductionLineDetails>(`/ProductionLines/${lineId}/details`, {
        params: { range },
        timeout: 20_000,
        signal,
    })

    return response.data
}

export async function haltLineById(
    lineId: string,
    signal?: AbortSignal
): Promise<{ message: string }> {
    const response = await apiClient.post<{ message: string }>(`/ProductionLines/${lineId}/halt`, null, {
        signal
    })

    return response.data
}

export async function startLineById(
    lineId: string,
    signal?: AbortSignal
): Promise<{ message: string; line?: ProductionLineDto }> {
    const response = await apiClient.post<{ message: string; line?: ProductionLineDto }>(`/ProductionLines/${lineId}/start`, null, {
        signal
    })

    return response.data
}

export async function createProductionLine(
    data: CreateProductionLineDto,
    signal?: AbortSignal
): Promise<ProductionLineDto> {
    const response = await apiClient.post<ProductionLineDto>(`/ProductionLines`, data, {
        signal
    })

    return response.data
}