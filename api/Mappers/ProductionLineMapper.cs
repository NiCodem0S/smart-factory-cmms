using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Models;

namespace SmartFactoryCMMS.Api.Mappers;

public static class ProductionLineMapper
{
    public static ProductionLineDto ToDto(this ProductionLine entity) => new()
    {
        Id = entity.Id,
        Name = entity.Name,
        Status = entity.Status,
        OrderInHall = entity.OrderInHall,
        LastStatusChangedAt = entity.LastStatusChangedAt.HasValue
            ? DateTime.SpecifyKind(entity.LastStatusChangedAt.Value, DateTimeKind.Utc)
            : null,
        CurrentProductId = entity.CurrentProductId,
        FactoryHallId = entity.FactoryHallId,
        AutoRepairEnabled = entity.AutoRepairEnabled,
        Machines = entity.Machines
            .Where(m => m.IsActive)
            .OrderBy(m => m.OrderInLine)
            .Select(m => m.ToProductionLineDto())
            .ToList()
    };

    public static ProductionLine ToEntity(this CreateProductionLineDto dto) => new()
    {
        Name = dto.Name,
        Status = dto.Status,
        OrderInHall = dto.OrderInHall,
        FactoryHallId = dto.FactoryHallId,
        CurrentProductId = dto.CurrentProductId
    };
}
