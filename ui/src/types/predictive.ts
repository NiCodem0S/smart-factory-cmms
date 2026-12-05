export type PredictiveRiskLevel = 'Critical' | 'AtRisk' | 'Healthy'

export interface PredictiveSummary {
    fleetHealthScore: number
    criticalRiskCount: number
    atRiskCount: number
    healthyCount: number
    lowestRulHours: number | null
    lowestRulMachineName: string | null
    lastCalculatedAtUtc: string | null
    mlModelVersion?: string | null
    mlModelPrAuc24h?: number | null
}

export interface PredictiveComponentRisk {
    component: string
    affectedMachines: number
    avgHealthScore: number
}

export type MlInferenceStatus = 'Active' | 'WarmingUp' | 'Unavailable'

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
    mlFailureRisk24hPercent?: number | null
    mlFailureRisk72hPercent?: number | null
    mlPredictedRulHours?: number | null
    mlPredictedFault?: string | null
    mlDriver?: string | null
    mlModelVersion?: string | null
    mlStatus?: MlInferenceStatus | string | null
    mlObservedHours?: number | null
}

export function formatMlFaultLabel(fault: string | null | undefined): string {
    switch (fault) {
        case 'ThermalDegradation':
            return 'Thermal Degradation'
        case 'BearingVibration':
            return 'Bearing Vibration'
        case 'MechanicalOverload':
            return 'Mechanical Overload'
        case 'Healthy':
            return 'Nominal Pattern'
        default:
            return fault ?? 'Unknown'
    }
}

export function formatMlRulHorizon(hours: number | null | undefined): string {
    if (hours === null || hours === undefined) return '—'
    if (hours >= 320) return '>14 days'
    if (hours >= 48) {
        const days = (hours / 24).toFixed(1).replace(/\.0$/, '')
        return `~${days}d`
    }
    return `~${Math.round(hours)}h`
}

export interface PredictiveHealthOverview {
    summary: PredictiveSummary
    componentRisks: PredictiveComponentRisk[]
    machines: PredictiveMachineItem[]
    generatedAtUtc: string
}
