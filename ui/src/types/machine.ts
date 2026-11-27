export const machineStatuses = [
	'Running',
	'Warning',
	'Error',
	'Maintenance',
	'Offline'
] as const;

export type MachineStatus = typeof machineStatuses[number];

export type TelemetrySource = 'Simulated' | 'RealDevice';

export interface DeviceKeyResponseDto {
	machineId: string;
	deviceKey: string;
	deviceKeyPrefix: string;
	ingestEndpoint: string;
}

export interface MachineListDto {
	id: string
	name: string
	category: string
	serialNumber: string
	status: MachineStatus
	activeWorkOrdersCount: number
}

export interface MachineDetailDto {
	id: string
	name: string
	category: string
	serialNumber: string
	status: MachineStatus
	installationDate: string
	staticProperties: string | null
	isActive: boolean
	totalOperatingHours: number
	lastStatusChangedAt: string | null
	factoryHallId: string;
	productionLineId: string | null;

	// Production Tracking
	icon: string
	totalProduced: number
	cycleTimeSeconds: number
	orderInLine: number

	// Telemetry source & IoT device metadata
	telemetrySource: TelemetrySource
	externalDeviceId: string | null
	deviceKeyPrefix: string | null
	deviceKey?: string | null
	expectedIntervalSeconds: number
	offlineTimeoutSeconds: number
	supportedMetrics: string | null

	// Aggregated data
	totalWorkOrders: number
	openWorkOrders: number
	mtbfHours?: number | null
	failureCount?: number
	scrapRatePercent?: number | null
	latestTelemetry: TelemetryReadDto[]
	recentIncidents: IncidentDto[]
	activeAlerts: AlertDto[]
	alertThresholds: AlertThresholdsDto[];
}

export interface MachineProductionLineDto {
	id: string
	name: string
	category: string
	serialNumber: string
	status: MachineStatus
	installationDate: string
	staticProperties: string | null
	isActive: boolean
	totalOperatingHours: number
	lastStatusChangedAt: string | null

	// Production Tracking
	icon: string
	totalProduced: number
	cycleTimeSeconds: number
	orderInLine: number

	// Telemetry source & IoT device metadata
	telemetrySource?: TelemetrySource

	// Aggregated data
	activeAlerts: AlertDto[]
}

export interface CreateMachineDto {
	name: string
	category: string
	serialNumber: string
	status: MachineStatus
	cycleTimeSeconds: number
	orderInLine: number
	icon?: string
	factoryHallId: string
	productionLineId: string | null
	normTemp: number
	baseVib: number
	normPower: number
	telemetrySource?: TelemetrySource
	externalDeviceId?: string | null
	expectedIntervalSeconds?: number
	offlineTimeoutSeconds?: number
	supportedMetrics?: string[] | null
	alertThresholds: {
		metricType: string;
		warningValue: number;
		criticalValue: number;
	}[];
}

export interface TelemetryReadDto {
	id: string
	machineId: string
	temperature: number | null
	vibration: number | null
	powerLoadKw: number | null
	networkLatencyMs: number | null
	timestamp: string
}

export interface IncidentDto {
	id: string
	machineId: string
	triggeredAt: string
	message: string
	severity: string
	status: string
}

export interface AlertDto {
	id: string
	machineId: string
	severity: string
	message: string
	createdAt: string
	acknowledged: boolean
}

export interface AlertThresholdsDto {
	id: string,
	machineId: string,
	metricType: string,
	warningValue: number,
	criticalValue: number
}

export interface CreateAlertThresholdsDto {
	metricType: string,
	warningValue: number,
	criticalValue: number
}

export interface UpdateMachineDto {
	simulationProfileVersion?: number
	name: string
	category: string
	serialNumber: string | null
	status?: MachineStatus
	cycleTimeSeconds: number
	orderInLine: number
	icon?: string
	factoryHallId: string
	productionLineId: string | null
	normTemp: number
	baseVib: number
	normPower: number
	externalDeviceId?: string | null
	expectedIntervalSeconds?: number
	offlineTimeoutSeconds?: number
	supportedMetrics?: string[] | null
	alertThresholds?: CreateAlertThresholdsDto[];
}
