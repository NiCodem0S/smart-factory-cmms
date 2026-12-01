using Microsoft.EntityFrameworkCore;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Mappers;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Repositories.Abstract;
using SmartFactoryCMMS.Api.Services;
using SmartFactoryCMMS.Api.Services.Abstract;
using SmartFactoryCMMS.Api.Simulation;

namespace SmartFactoryCMMS.Api.Repositories;

public class ProductionLinesRepository(ApplicationDbContext db, IFactoryHallRepository halls,
    IUserContext user, SimulationOrchestrator runtime) : IProductionLinesRepository
{
    public async Task<List<ProductionLineDto>?> GetProductionLinesByHallsId(Guid? hallsId, CancellationToken ct = default)
    {
        if (!user.IsSuperAdmin)
        {
            hallsId = user.FactoryHallId;
            if (!hallsId.HasValue) return new();
        }
        var query = db.ProductionLines.AsNoTracking();
        if (hallsId.HasValue)
        {
            var hallExists = await db.FactoryHalls.AsNoTracking().AnyAsync(h => h.Id == hallsId.Value, ct);
            if (!hallExists) return null;
            query = query.Where(l => l.FactoryHallId == hallsId.Value);
        }
        var lines = await query
            .OrderBy(l => l.OrderInHall ?? int.MaxValue)
            .ThenBy(l => l.Name)
            .Select(l => new ProductionLineDto
            {
                Id = l.Id,
                Name = l.Name,
                Status = l.Status,
                OrderInHall = l.OrderInHall,
                LastStatusChangedAt = l.LastStatusChangedAt,
                CurrentProductId = l.CurrentProductId,
                FactoryHallId = l.FactoryHallId,
                AutoRepairEnabled = l.AutoRepairEnabled,
                Machines = l.Machines
                    .Where(m => m.IsActive)
                    .OrderBy(m => m.OrderInLine)
                    .Select(m => new MachineProductionLineDto
                    {
                        Id = m.Id,
                        Name = m.Name,
                        Category = m.Category,
                        SerialNumber = m.SerialNumber ?? string.Empty,
                        Status = m.Status,
                        InstallationDate = m.InstallationDate,
                        StaticProperties = m.StaticProperties,
                        IsActive = m.IsActive,
                        TotalOperatingHours = m.TotalOperatingHours,
                        LastStatusChangedAt = m.LastStatusChangedAt,
                        Icon = m.Icon,
                        TotalProduced = m.TotalProduced,
                        CycleTimeSeconds = m.CycleTimeSeconds,
                        OrderInLine = m.OrderInLine
                    })
                    .ToList()
            })
            .ToListAsync(ct);

        foreach (var line in lines)
        {
            if (line.LastStatusChangedAt.HasValue)
            {
                line.LastStatusChangedAt = DateTime.SpecifyKind(line.LastStatusChangedAt.Value, DateTimeKind.Utc);
            }
            foreach (var machine in line.Machines)
            {
                if (machine.LastStatusChangedAt.HasValue)
                {
                    machine.LastStatusChangedAt = DateTime.SpecifyKind(machine.LastStatusChangedAt.Value, DateTimeKind.Utc);
                }
            }
        }

        return lines;
    }

    public async Task<ProductionLineDto> CreateProductionLineAsync(CreateProductionLineDto dto, CancellationToken ct = default)
    {
        var actor = SimulationActor.From(user);
        actor.RequireAdmin(); actor.RequireHall(dto.FactoryHallId);
        if (await halls.GetFactoryHallByIdAsync(dto.FactoryHallId, ct) is null)
            throw new SimulationRequestException(404, "Factory hall not found.");

        if (dto.CurrentProductId.HasValue)
        {
            var productExists = await db.Products.AsNoTracking().AnyAsync(p => p.Id == dto.CurrentProductId.Value, ct);
            if (!productExists)
                throw new SimulationRequestException(404, "Selected product was not found.");
        }

        var line = dto.ToEntity();
        line.Id = Guid.NewGuid();
        line.Status = ProductionLinePolicy.Halted;
        line.LastStatusChangedAt = DateTime.UtcNow;
        line.CurrentProductId = dto.CurrentProductId;
        db.ProductionLines.Add(line);
        await db.SaveChangesAsync(ct);
        return line.ToDto();
    }

    public async Task<bool> StopProductionLineAsync(Guid id, CancellationToken ct = default)
    {
        await runtime.SetLineAsync(id, SimulationActor.From(user), start: false, ct);
        return true;
    }

    public async Task<(bool Success, string Message, ProductionLineDto? Line)> StartProductionLineAsync(Guid id, CancellationToken ct = default)
    {
        var line = await runtime.SetLineAsync(id, SimulationActor.From(user), start: true, ct);
        return (true, "Production line started.", line.ToDto());
    }
}
