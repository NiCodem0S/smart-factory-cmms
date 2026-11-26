import { apiClient } from './apiClient'
import type { AnalyticsOverview, AnalyticsRange } from '../types/analytics'

export async function fetchAnalyticsOverview(
    range: AnalyticsRange,
    factoryHallId: string | null,
    signal?: AbortSignal,
    forceRefresh = false,
): Promise<AnalyticsOverview> {
    const params: Record<string, string> = { range }
    if (factoryHallId) params.factoryHallId = factoryHallId
    if (forceRefresh) params.refresh = 'true'

    const { data } = await apiClient.get<AnalyticsOverview>('/analytics', {
        params,
        timeout: 25_000,
        signal,
    })
    return data
}

export async function downloadAnalyticsCsv(
    range: AnalyticsRange,
    factoryHallId: string | null,
): Promise<string> {
    const params: Record<string, string> = { range }
    if (factoryHallId) params.factoryHallId = factoryHallId

    const response = await apiClient.get<Blob>('/analytics/export', {
        params,
        responseType: 'blob',
        timeout: 30_000,
    })

    const disposition = response.headers['content-disposition'] as string | undefined
    const fileMatch = disposition?.match(/filename="?([^";]+)"?/i)
    const fileName = fileMatch?.[1] ?? `smartfactory-analytics-${range}.csv`

    const url = window.URL.createObjectURL(response.data)
    const link = document.createElement('a')
    link.href = url
    link.download = fileName
    document.body.appendChild(link)
    link.click()
    link.remove()
    window.URL.revokeObjectURL(url)
    return fileName
}
