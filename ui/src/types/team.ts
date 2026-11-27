export type TeamRole = 'SuperAdmin' | 'HallAdmin' | 'Technician'

export interface TeamSummary {
    totalUsers: number
    activeUsers: number
    superAdminsCount: number
    hallAdminsCount: number
    techniciansCount: number
    totalOpenWorkOrders: number
    unassignedOpenWorkOrders: number
}

export interface TeamAssignedTicket {
    id: string
    ticketNumber: string
    machineId: string
    machineName: string
    title: string
    type: string
    status: string
    dueDateUtc: string | null
}

export interface TeamMember {
    id: string
    fullName: string
    email: string
    role: TeamRole
    isActive: boolean
    factoryHallId: string | null
    factoryHallName: string | null
    openWorkOrders: number
    criticalOpenWorkOrders: number
    overdueWorkOrders: number
    resolvedLast30d: number
    avgResolutionHours: number | null
    isCurrentUser: boolean
    assignedTickets: TeamAssignedTicket[]
}

export interface TeamOverview {
    summary: TeamSummary
    members: TeamMember[]
    generatedAtUtc: string
}

export interface CreateTeamUserPayload {
    fullName: string
    email: string
    password: string
    role: TeamRole
    factoryHallId: string | null
}

export interface UpdateTeamUserPayload {
    fullName: string
    role: TeamRole
    factoryHallId: string | null
    isActive: boolean
}
