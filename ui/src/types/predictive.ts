export type PredictiveRiskLevel = 'Critical' | 'AtRisk' | 'Healthy'

export interface PredictiveSummary {
    fleetHealthScore: number
    criticalRiskCount: number
    atRiskCount: number
    healthyCount: number
    lowestRulHours: number | null
    lowestRulMachineName: string | null
    lastCalculatedAtUtc: string | null
}

export interface PredictiveComponentRisk {
    component: string
    affectedMachines: number
    avgHealthScore: number
}

export interface PredictiveMachineItem {
    machineId: string
    machineName: string
    serialNumber: string | null
    category: string
    factoryHallName: string
    productionLineName: string | null
    status: string
    healthScore: number
    previousHealthScore: number | null
    healthDelta: number | null
    riskLevel: PredictiveRiskLevel
    remainingUsefulLifeHours: number
    predictedFailureComponent: string
    primaryDriver: string
    operatingHours: number
    wearPercent: number
    tempUtilizationPercent: number | null
    vibUtilizationPercent: number | null
    incidents7d: number
    criticalIncidents7d: number
    hasOpenPredictiveWorkOrder: boolean
    openPredictiveWorkOrderId?: string | null
    calculatedAtUtc: string
}

export interface PredictiveHealthOverview {
    summary: PredictiveSummary
    componentRisks: PredictiveComponentRisk[]
    machines: PredictiveMachineItem[]
    generatedAtUtc: string
}
