export type AnalyticsRange = '7d' | '30d' | '90d'

export interface AnalyticsKpiSummary {
    estimatedEnergyKwh: number
    avgMachinePowerKw: number | null
    telemetrySamplesCount: number
    sampleIntervalSeconds: number
    windowGoodParts: number
    windowDefectiveParts: number
    scrapRatePercent: number
    allTimeFinishedUnits: number
    hasProductionLogs: boolean
    oeePercent: number
    availabilityPercent: number
    performancePercent: number
    qualityPercent: number
    mttrHours: number | null
    resolvedWorkOrdersCount: number
    proactiveMaintenancePercent: number
    totalWorkOrdersCount: number
    totalIncidentsCount: number
    warningIncidentsCount: number
    criticalIncidentsCount: number
}

export interface AnalyticsDailyTrend {
    label: string
    dateUtc: string
    goodParts: number
    defectiveParts: number
    oeePercent: number
    availabilityPercent: number
    performancePercent: number
    qualityPercent: number
    estimatedEnergyKwh: number
    telemetrySamples: number
    warningIncidents: number
    criticalIncidents: number
}

export interface AnalyticsHeatmapCell {
    dayOfWeek: number // 0 = Mon .. 6 = Sun
    hour: number // 0..23
    count: number
}

export interface AnalyticsLineOutput {
    productionLineId: string
    lineName: string
    factoryHallName: string
    productName: string | null
    productSku: string | null
    lineStatus: string
    stationCount: number
    finishedUnitsAllTime: number
    totalStationOpsAllTime: number
    windowGoodParts: number
    windowOeePercent: number | null
    bottleneckMachineName: string | null
    bottleneckCycleSeconds: number
    estimatedEnergyKwh: number
}

export interface AnalyticsWearPoint {
    machineId: string
    machineName: string
    serialNumber: string | null
    category: string
    factoryHallName: string
    productionLineName: string | null
    status: string
    operatingHours: number
    wearPercent: number
    wearSource: 'Simulation' | 'Lifecycle' | string
    totalProduced: number
    incidentCount: number
    criticalIncidentCount: number
    estimatedEnergyKwh: number
}

export interface AnalyticsCategoryEnergy {
    category: string
    machineCount: number
    estimatedEnergyKwh: number
    avgMachinePowerKw: number
    incidentCount: number
    criticalIncidentCount: number
}

export interface AnalyticsShiftMetric {
    shiftId: string
    shiftName: string
    windowLabel: string
    goodParts: number
    defectiveParts: number
    scrapRatePercent: number
    oeePercent: number
}

export interface AnalyticsOverview {
    range: AnalyticsRange
    fromUtc: string
    toUtc: string
    kpis: AnalyticsKpiSummary
    dailyTrends: AnalyticsDailyTrend[]
    faultHeatmap: AnalyticsHeatmapCell[]
    productionLines: AnalyticsLineOutput[]
    wearProfiles: AnalyticsWearPoint[]
    categories: AnalyticsCategoryEnergy[]
    shifts: AnalyticsShiftMetric[]
    generatedAtUtc: string
}
