using AutoMapper;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Models;
using System.Text.Json;

namespace SmartFactoryCMMS.Api.Mappers
{
    public class MachineMappingProfile : Profile
    {
        public MachineMappingProfile() 
        {
            CreateMap<UpdateMachineDto, Machine>()
                .ForMember(dest => dest.AutomaticRepairAtUtc, opt => opt.Ignore())
                .ForMember(dest => dest.Status, opt => opt.Ignore())
                .ForMember(dest => dest.SimulationEnabled, opt => opt.Ignore())
                .ForMember(dest => dest.SimulationProfile, opt => opt.Ignore())
                .ForMember(dest => dest.SimulationCheckpoint, opt => opt.Ignore())
                .ForMember(dest => dest.TelemetrySource, opt => opt.Ignore())
                .ForMember(dest => dest.DeviceKeyHash, opt => opt.Ignore())
                .ForMember(dest => dest.DeviceKeyPrefix, opt => opt.Ignore())
                .ForMember(dest => dest.ExpectedIntervalSeconds, opt => opt.Ignore())
                .ForMember(dest => dest.OfflineTimeoutSeconds, opt => opt.Ignore())
                .ForMember(dest => dest.SupportedMetrics, opt => opt.Ignore())
                .ForMember(dest => dest.AlertThresholds, opt => opt.Ignore())
                .ForMember(dest => dest.StaticProperties, opt => opt.Ignore())
                .ForMember(dest => dest.Icon, opt => opt.MapFrom((src, dest) =>
                    string.IsNullOrEmpty(src.Icon) ? dest.Icon ?? "PrecisionManufacturing" : src.Icon));

            // Machine → MachineListDto (for table view)
            CreateMap<Machine, MachineListDto>()
                .ForMember(props => props.ActiveWorkOrdersCount,
                    confg => confg.MapFrom(src => src.WorkOrders.Count(wo => wo.Status != "Done")));

            // Machine → MachineDetailDto (for details page)
            CreateMap<Machine, MachineDetailDto>()
                .ForMember(props => props.DeviceKey, confg => confg.Ignore())
                .ForMember(props => props.MtbfHours, confg => confg.Ignore())
                .ForMember(props => props.FailureCount, confg => confg.Ignore())
                .ForMember(props => props.ScrapRatePercent, confg => confg.Ignore())
                .ForMember(props => props.TotalWorkOrders,
                    confg => confg.MapFrom(src => src.WorkOrders.Count))
                .ForMember(props => props.OpenWorkOrders,
                    confg => confg.MapFrom(src => src.WorkOrders.Count(wo => wo.Status != "Done")))
                .ForMember(props => props.LatestTelemetry,
                    confg => confg.MapFrom(src => src.TelemetryReads.OrderByDescending(t => t.Timestamp).Take(10)))
                .ForMember(props => props.RecentIncidents,
                    confg => confg.MapFrom(src => src.Incidents.OrderByDescending(i => i.TriggeredAt).Take(5)))
                .ForMember(props => props.ActiveAlerts,
                    confg => confg.MapFrom(src => src.Incidents.Where(i => i.Status == "Active").Take(5)));
            
            CreateMap<Machine, MachineProductionLineDto>()
            .ForMember(dest => dest.ActiveAlerts, 
                opt => opt.MapFrom(src => src.Incidents.Where(i => i.Status == "Active")));

            CreateMap<CreateMachineDto, Machine>()
                .ForMember(dest => dest.AutomaticRepairAtUtc, opt => opt.Ignore())
                .ForMember(dest => dest.Status, opt => opt.Ignore())
                .ForMember(dest => dest.SimulationEnabled, opt => opt.Ignore())
                .ForMember(dest => dest.SimulationProfile, opt => opt.Ignore())
                .ForMember(dest => dest.SimulationCheckpoint, opt => opt.Ignore())
                .ForMember(dest => dest.DeviceKeyHash, opt => opt.Ignore())
                .ForMember(dest => dest.DeviceKeyPrefix, opt => opt.Ignore())
                .ForMember(dest => dest.SupportedMetrics, opt => opt.MapFrom((src, dest) =>
                    src.SupportedMetrics != null && src.SupportedMetrics.Count > 0
                        ? JsonSerializer.Serialize(src.SupportedMetrics)
                        : null))
                .ForMember(dest => dest.StaticProperties, opt => opt.MapFrom((src, dest) => 
                    JsonSerializer.Serialize(new { src.NormTemp, src.BaseVib, src.NormPower})))
                .ForMember(dest => dest.Icon, opt => opt.MapFrom(src =>
                    string.IsNullOrEmpty(src.Icon) ? "PrecisionManufacturing" : src.Icon));
            
            CreateMap<CreateAlertThresholdDto, AlertThreshold>().ReverseMap(); //Mapowanie dziala w obie strony
            // TelemetryRead → TelemetryReadDto
            CreateMap<TelemetryRead, TelemetryReadDto>();
            CreateMap<SimulationProfile, SimulationProfileDto>();

            // Incident → IncidentDto
            CreateMap<Incident, IncidentDto>();

            CreateMap<Incident, AlertDto>()
                .ForMember(dest => dest.Acknowledged,
                    opt => opt.MapFrom(src => src.Status != "Active"));      
        }
    }
}
