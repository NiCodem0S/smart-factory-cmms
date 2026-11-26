import type { MachineProductionLineDto } from './machine'

export interface ProductionLineDto {
    id: string
    name: string
    status: string
    orderInHall: number | null
    lastStatusChangedAt: string | null
    factoryHallId: string
    currentProductId?: string | null
    machines?: MachineProductionLineDto[]
}

export interface CreateProductionLineDto {
    name: string
    status: string
    orderInHall?: number | null
    factoryHallId: string
    currentProductId?: string | null
}

export type ProductionLineDetailsRange = '7d' | '30d'

export interface ProductionLineStation {
    id: string
    name: string
    serialNumber: string | null
    category: string
    status: string
    orderInLine: number
    cycleTimeSeconds: number
    isBottleneck: boolean
    totalProduced: number
    totalOperatingHours: number
    avgPowerLoadKw: number | null
    estimatedEnergyKwh: number
    activeIncidentsCount: number
    windowIncidentsCount: number
    icon: string | null
}

export interface ProductionLineDailyPoint {
    label: string
    dateUtc: string
    goodParts: number
    defectiveParts: number
    estimatedEnergyKwh: number
}

export interface ProductionLineIncident {
    id: string
    machineId: string
    machineName: string
    severity: string
    status: string
    message: string
    triggeredAtUtc: string
}

export interface ProductionLineWorkOrder {
    id: string
    ticketNumber: string
    machineId: string
    machineName: string
    title: string
    type: string
    status: string
    createdAtUtc: string
    dueDateUtc: string | null
}

export interface ProductionLineDetails {
    id: string
    name: string
    status: string
    orderInHall: number | null
    lastStatusChangedAtUtc: string | null
    factoryHallId: string
    factoryHallName: string
    productName: string | null
    productSku: string | null
    productDescription: string | null
    range: ProductionLineDetailsRange
    theoreticalUnitsPerHour: number
    bottleneckMachineId: string | null
    bottleneckMachineName: string | null
    bottleneckCycleSeconds: number
    finishedUnitsAllTime: number
    windowGoodParts: number
    windowDefectiveParts: number
    windowOeePercent: number | null
    estimatedEnergyKwh: number
    activeIncidentsCount: number
    openWorkOrdersCount: number
    stations: ProductionLineStation[]
    dailyTrend: ProductionLineDailyPoint[]
    recentIncidents: ProductionLineIncident[]
    openWorkOrders: ProductionLineWorkOrder[]
    generatedAtUtc: string
}
