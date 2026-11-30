using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Models;

namespace SmartFactoryCMMS.Api.Mappers;

public static class FactoryHallMapper
{
    public static FactoryHallDto ToDto(this FactoryHall entity) => new()
    {
        Id = entity.Id,
        Name = entity.Name
    };
}
