using AutoMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartFactoryCMMS.Api.Configuration;
using SmartFactoryCMMS.Api.Data;
using SmartFactoryCMMS.Api.Helpers.Enums;
using SmartFactoryCMMS.Api.Mappers;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Repositories;
using SmartFactoryCMMS.Api.Services.Abstract;
using Xunit;

namespace SmartFactoryCMMS.Api.Tests;

public sealed class MachineDetailsKpiTests
{
    private sealed class StubUserContext(UserRole role, Guid? hallId) : IUserContext
    {
        public Guid? UserId => Guid.NewGuid();
        public string? Email => "admin@smartfactory.local";
        public UserRole? Role => role;
        public Guid? FactoryHallId => hallId;
        public bool IsAuthenticated => true;
        public bool IsSuperAdmin => role == UserRole.SuperAdmin;
        public bool IsHallAdmin => role == UserRole.HallAdmin;
        public bool IsTechnician => role == UserRole.Technician;
        public bool HasAccessToHall(Guid targetHallId) => IsSuperAdmin || FactoryHallId == targetHallId;
    }

    private static ApplicationDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static IMapper CreateMapper() =>
        new MapperConfiguration(cfg => cfg.AddProfile<MachineMappingProfile>(), NullLoggerFactory.Instance).CreateMapper();

    [Fact]
    public async Task MachineDetailsComputesRealMtbfWithEpisodeDeduplicationAndScrapRate()
    {
        await using var db = CreateDb();
        var hall = new FactoryHall { Id = Guid.NewGuid(), Name = "Hall A" };
        var shift = new WorkShift { Id = Guid.NewGuid(), Name = "Shift A", StartTime = new TimeSpan(6, 0, 0), EndTime = new TimeSpan(14, 0, 0) };
        var machine = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "Laser Welder LW-02",
            Category = "Welding",
            SerialNumber = "LW02-2023",
            FactoryHallId = hall.Id,
            Status = MachineStatus.Offline,
            TotalOperatingHours = 2_000.0,
            IsActive = true
        };
        var cleanMachine = new Machine
        {
            Id = Guid.NewGuid(),
            Name = "Clean Press CP-01",
            Category = "Press",
            SerialNumber = "CP01-2024",
            FactoryHallId = hall.Id,
            Status = MachineStatus.Offline,
            TotalOperatingHours = 1_500.0,
            IsActive = true
        };

        var episode1 = new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc);
        var episode2 = new DateTime(2026, 11, 22, 14, 0, 0, DateTimeKind.Utc);

        db.FactoryHalls.Add(hall);
        db.WorkShifts.Add(shift);
        db.Machines.AddRange(machine, cleanMachine);

        // 3 Critical alerts in the same hour collapse into 1 episode + 1 in another hour = 2 episodes total
        db.Incidents.AddRange(
            new Incident { Id = Guid.NewGuid(), MachineId = machine.Id, Severity = "Critical", Status = "Resolved", Message = "Overheat #1", TriggeredAt = episode1.AddMinutes(1) },
            new Incident { Id = Guid.NewGuid(), MachineId = machine.Id, Severity = "Critical", Status = "Resolved", Message = "Overheat #2", TriggeredAt = episode1.AddMinutes(2) },
            new Incident { Id = Guid.NewGuid(), MachineId = machine.Id, Severity = "Critical", Status = "Resolved", Message = "Overheat #3", TriggeredAt = episode1.AddMinutes(3) },
            new Incident { Id = Guid.NewGuid(), MachineId = machine.Id, Severity = "Critical", Status = "Resolved", Message = "Overload", TriggeredAt = episode2 },
            new Incident { Id = Guid.NewGuid(), MachineId = machine.Id, Severity = "Warning", Status = "Resolved", Message = "Minor warn", TriggeredAt = episode2.AddHours(3) }
        );

        // Production logs: 980 good + 20 defective = 2.00% scrap rate
        db.ProductionLogs.AddRange(
            new ProductionLog { Id = Guid.NewGuid(), MachineId = machine.Id, ShiftId = shift.Id, Timestamp = episode1, GoodParts = 490, DefectiveParts = 10 },
            new ProductionLog { Id = Guid.NewGuid(), MachineId = machine.Id, ShiftId = shift.Id, Timestamp = episode2, GoodParts = 490, DefectiveParts = 10 }
        );
        await db.SaveChangesAsync();

        var repo = new MachineRepository(
            db,
            CreateMapper(),
            new StubUserContext(UserRole.SuperAdmin, null),
            null!,
            Options.Create(new SimulationOptions()));

        var detail = await repo.GetMachineDetailsAsync(machine.Id);
        Assert.NotNull(detail);
        Assert.Equal(2, detail.FailureCount);
        Assert.Equal(1000.0, detail.MtbfHours);
        Assert.Equal(2.0, detail.ScrapRatePercent);

        // Machine with 0 failures and 0 logs: MTBF equals total operating hours (0 failures) and ScrapRate is null
        var cleanDetail = await repo.GetMachineDetailsAsync(cleanMachine.Id);
        Assert.NotNull(cleanDetail);
        Assert.Equal(0, cleanDetail.FailureCount);
        Assert.Equal(1500.0, cleanDetail.MtbfHours);
        Assert.Null(cleanDetail.ScrapRatePercent);
    }
}
