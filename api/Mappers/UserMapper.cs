using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Models;

namespace SmartFactoryCMMS.Api.Mappers;

public static class UserMapper
{
    public static UserDto ToDto(this User entity) => new()
    {
        Id = entity.Id,
        FullName = entity.FullName,
        Email = entity.Email,
        Role = entity.Role,
        FactoryHallId = entity.FactoryHallId,
        FactoryHallName = entity.FactoryHall?.Name,
        IsActive = entity.IsActive
    };
}
