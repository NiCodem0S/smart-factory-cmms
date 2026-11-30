import type { User } from './auth'

export interface SettingsProfile {
    id: string
    fullName: string
    email: string
    role: 'SuperAdmin' | 'HallAdmin' | 'Technician'
    factoryHallId: string | null
    factoryHallName: string | null
}

export interface ActiveSessionItem {
    id: string
    deviceSummary: string
    ipAddress: string | null
    createdAtUtc: string
    expiresAtUtc: string
    isCurrentSession: boolean
}

export interface PlantSystemSettings {
    siteName: string
    timezone: string
    currency: string
    peakPowerLimitMw: number
    slackWebhookUrl: string | null
    rawTelemetryRetentionDays: number
    enableEmailAlerts: boolean
    simulationAutomationEnabled: boolean
}

export interface SettingsHallItem {
    id: string
    name: string
    productionLinesCount: number
    activeMachinesCount: number
    assignedUsersCount: number
}

export interface SettingsRuntimeHealth {
    redisConnected: boolean
    defaultTickIntervalMs: number
    livePublishIntervalSeconds: number
    historySampleIntervalSeconds: number
    automationIntervalSeconds: number
    telemetryCleanupIntervalHours: number
    telemetryCleanupBatchSize: number
    automaticRepairMinSeconds: number
    automaticRepairMaxSeconds: number
    oldestTelemetryUtc: string | null
    newestTelemetryUtc: string | null
}

export interface DemoModeStatus {
    isEnabled: boolean
    isDemoOwner: boolean
    autoHealIntervalMinutes: number
    haltedLineHealMinutes: number
    softResetIntervalHours: number
    lastAutoHealAtUtc: string | null
    lastSoftResetAtUtc: string | null
    nextSoftResetAtUtc: string | null
}

export interface DemoAutoHealResult {
    healedLinesCount: number
    healedMachinesCount: number
    executedAtUtc: string
}

export interface DemoResetResult {
    removedExtraUsers: number
    removedExtraMachines: number
    removedExtraLines: number
    removedExtraProducts: number
    removedExtraHalls: number
    removedExtraWorkOrders: number
    resetProfilesCount: number
    healedLinesCount: number
    executedAtUtc: string
}

export interface SettingsOverview {
    profile: SettingsProfile
    sessions: ActiveSessionItem[]
    plantSettings: PlantSystemSettings
    halls: SettingsHallItem[]
    runtimeHealth: SettingsRuntimeHealth | null
    generatedAtUtc: string
    demoMode?: DemoModeStatus | null
}

export interface UpdateOwnProfileResponse {
    user: User
    token: string
}

export interface TelemetryPurgeResult {
    removedSamples: number
    retentionDays: number
    cutoffUtc: string
}
