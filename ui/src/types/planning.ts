export interface PlanningProduct {
    id: string
    name: string
    skuNumber: string
    description: string | null
    assignedLineCount: number
    assignedLineNames: string[]
}

export interface PlanningLineAssignment {
    lineId: string
    lineName: string
    factoryHallName: string
    status: string
    stationCount: number
    currentProductId: string | null
    currentProductName: string | null
    currentProductSku: string | null
    bottleneckCycleSeconds?: number
    targetUnitsPerShift?: number
    referenceShiftHours?: number
    unitsLogged7d?: number
    oee7dPercent?: number | null
}

export interface PlanningShift {
    id: string
    name: string
    startTime: string
    endTime: string
    durationHours: number
    isActiveNow: boolean
    unitsLogged7d: number
    historicalLogsCount: number
}

export interface PlanningOverview {
    products: PlanningProduct[]
    lines: PlanningLineAssignment[]
    shifts: PlanningShift[]
    currentUtcTime: string
    generatedAtUtc: string
}

export interface UpsertProductPayload {
    name: string
    skuNumber: string
    description: string | null
}

export interface UpsertShiftPayload {
    name: string
    startTime: string
    endTime: string
}
