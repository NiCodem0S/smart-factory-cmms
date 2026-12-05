using Microsoft.AspNetCore.Identity;
using SmartFactoryCMMS.Api.Configuration;
using SmartFactoryCMMS.Api.Models;
using SmartFactoryCMMS.Api.Helpers.Enums;
using Microsoft.EntityFrameworkCore;

namespace SmartFactoryCMMS.Api.Data
{
    public static class DatabaseSeeder
    {
        public const string DefaultSiteName = "Smart Factory Warsaw - Plant 1";
        public const string DefaultTimezone = "Europe/Warsaw";
        public const string DefaultCurrency = "PLN";
        public const decimal DefaultPeakPowerLimitMw = 2.5m;
        public const int DefaultRetentionDays = 30;
        public const string DemoSeedPassword = "TestPassword123!";
        public const string PrimaryDemoAdminEmail = "admin@smartfactory.com";

        public static readonly IReadOnlySet<string> BaselineDemoEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            PrimaryDemoAdminEmail,
            "kierownik.hala1@smartfactory.com",
            "kierownik.hala2@smartfactory.com",
            "technician@smartfactory.com",
            "technician.hala2@smartfactory.com"
        };

        public static readonly IReadOnlySet<string> BaselineHallNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Hala Główna A (Automotive & Battery Assembly)",
            "Hala B (Obróbka Skrawaniem & Spawalnia)"
        };

        public static readonly IReadOnlySet<string> BaselineShiftNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Shift A (Morning)",
            "Shift B (Afternoon)",
            "Shift C (Night)"
        };

        public static readonly IReadOnlySet<string> BaselineProductSkus = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PROD-EV-BAT75",
            "PROD-ENG-V6ALU",
            "PROD-CHS-FR400"
        };

        public static readonly IReadOnlySet<string> BaselineLineNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "EV Battery Pack Assembly",
            "Engine Block CNC Machining",
            "Chassis Frame Welding & Coating"
        };

        public static readonly IReadOnlySet<string> BaselineAutoRepairDisabledLines = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Engine Block CNC Machining"
        };

        public static readonly IReadOnlyDictionary<string, SimulationPreset> BaselineMachineDefaultPresets =
            new Dictionary<string, SimulationPreset>(StringComparer.OrdinalIgnoreCase)
            {
                ["MC12-2022"] = SimulationPreset.Chaos,       // 5-Axis CNC Milling Center MC-12
                ["HP14-2024"] = SimulationPreset.WearAndTear, // Hydraulic Core Press HP-14
            };

        public static SimulationPreset GetDefaultPresetForMachine(string? serialNumber) =>
            !string.IsNullOrWhiteSpace(serialNumber) && BaselineMachineDefaultPresets.TryGetValue(serialNumber, out var preset)
                ? preset
                : SimulationPreset.Stable;

        public static bool GetDefaultAutoRepairForLine(string? lineName) =>
            string.IsNullOrWhiteSpace(lineName) || !BaselineAutoRepairDisabledLines.Contains(lineName);

        public static readonly IReadOnlySet<string> BaselineMachineSerials = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CF01-2024", "LW02-2023", "WB03-2023", "TD04-2024", "QC05-2023", "TR06-2024",
            "RL11-2023", "MC12-2022", "RD13-2023", "HP14-2024", "CMM15-2023",
            "SC21-2023", "SW22-2022", "DC23-2023", "TO24-2021", "US25-2023",
            "AC01-2022", "CH01-2022", "DE02-2023", "HPU02-2023"
        };

        public static void SeedOwnerAccount(ApplicationDbContext context, DemoModeOptions options)
        {
            if (string.IsNullOrWhiteSpace(options.OwnerEmail) || string.IsNullOrWhiteSpace(options.OwnerPassword))
            {
                return;
            }

            var normalizedEmail = options.OwnerEmail.Trim().ToLowerInvariant();
            if (BaselineDemoEmails.Contains(normalizedEmail))
            {
                throw new InvalidOperationException(
                    "DemoMode:OwnerEmail must not reuse one of the public demo accounts.");
            }

            if (options.OwnerPassword.Length < 12)
            {
                throw new InvalidOperationException(
                    "DemoMode:OwnerPassword must be at least 12 characters long.");
            }

            var hasher = new PasswordHasher<User>();
            var displayName = string.IsNullOrWhiteSpace(options.OwnerFullName)
                ? "Plant Owner"
                : options.OwnerFullName.Trim();

            var owner = context.Users.FirstOrDefault(u => u.Email.ToLower() == normalizedEmail);
            if (owner is null)
            {
                owner = new User
                {
                    Id = Guid.NewGuid(),
                    FullName = displayName,
                    Email = normalizedEmail,
                    Role = UserRole.SuperAdmin,
                    FactoryHallId = null,
                    IsActive = true
                };
                owner.PasswordHash = hasher.HashPassword(owner, options.OwnerPassword);
                context.Users.Add(owner);
            }
            else
            {
                owner.FullName = displayName;
                owner.Email = normalizedEmail;
                owner.Role = UserRole.SuperAdmin;
                owner.FactoryHallId = null;
                owner.IsActive = true;
                owner.PasswordHash = hasher.HashPassword(owner, options.OwnerPassword);
            }

            context.SaveChanges();
        }

        public static IReadOnlyList<Guid> EnsureDemoAccounts(ApplicationDbContext context, FactoryHall hall1, FactoryHall hall2)
        {
            var passwordHasher = new PasswordHasher<User>();
            var accessChangedUserIds = new List<Guid>();

            void UpsertDemoUser(string email, string fullName, UserRole role, Guid? hallId)
            {
                var existing = context.Users.FirstOrDefault(u => u.Email.ToLower() == email);
                if (existing is null)
                {
                    var created = new User
                    {
                        FullName = fullName,
                        Email = email,
                        Role = role,
                        FactoryHallId = hallId,
                        IsActive = true
                    };
                    created.PasswordHash = passwordHasher.HashPassword(created, DemoSeedPassword);
                    context.Users.Add(created);
                }
                else
                {
                    if (existing.Role != role || existing.FactoryHallId != hallId || !existing.IsActive)
                    {
                        accessChangedUserIds.Add(existing.Id);
                    }
                    existing.FullName = fullName;
                    existing.Role = role;
                    existing.FactoryHallId = hallId;
                    existing.IsActive = true;
                    existing.PasswordHash = passwordHasher.HashPassword(existing, DemoSeedPassword);
                }
            }

            UpsertDemoUser(PrimaryDemoAdminEmail, "David Martinez", UserRole.SuperAdmin, null);
            UpsertDemoUser("kierownik.hala1@smartfactory.com", "Marek Mickiewicz", UserRole.HallAdmin, hall1.Id);
            UpsertDemoUser("kierownik.hala2@smartfactory.com", "Piotr Nowak", UserRole.HallAdmin, hall2.Id);
            UpsertDemoUser("technician@smartfactory.com", "Anna Smith", UserRole.Technician, hall1.Id);
            UpsertDemoUser("technician.hala2@smartfactory.com", "Tomasz Wiśniewski", UserRole.Technician, hall2.Id);
            context.SaveChanges();
            return accessChangedUserIds;
        }

        public static void Seed(ApplicationDbContext context)
        {
            // 1. Seed system settings
            if (!context.SystemSettings.Any())
            {
                context.SystemSettings.Add(new SystemSettings
                {
                    SiteName = DefaultSiteName,
                    Timezone = DefaultTimezone,
                    Currency = DefaultCurrency,
                    PeakPowerLimitMw = DefaultPeakPowerLimitMw,
                    RawTelemetryRetentionDays = DefaultRetentionDays,
                    EnableEmailAlerts = true,
                    SimulationAutomationEnabled = true
                });
            }

            // 2. Seed work shifts
            var shiftA = context.WorkShifts.FirstOrDefault(s => s.Name == "Shift A (Morning)")
                ?? new WorkShift { Name = "Shift A (Morning)", StartTime = new TimeSpan(6, 0, 0), EndTime = new TimeSpan(14, 0, 0) };
            var shiftB = context.WorkShifts.FirstOrDefault(s => s.Name == "Shift B (Afternoon)")
                ?? new WorkShift { Name = "Shift B (Afternoon)", StartTime = new TimeSpan(14, 0, 0), EndTime = new TimeSpan(22, 0, 0) };
            var shiftC = context.WorkShifts.FirstOrDefault(s => s.Name == "Shift C (Night)")
                ?? new WorkShift { Name = "Shift C (Night)", StartTime = new TimeSpan(22, 0, 0), EndTime = new TimeSpan(6, 0, 0) };

            if (!context.WorkShifts.Any(s => s.Name == "Shift A (Morning)")) context.WorkShifts.Add(shiftA);
            if (!context.WorkShifts.Any(s => s.Name == "Shift B (Afternoon)")) context.WorkShifts.Add(shiftB);
            if (!context.WorkShifts.Any(s => s.Name == "Shift C (Night)")) context.WorkShifts.Add(shiftC);

            // 3. Factory Halls (needed for assigning users to halls)
            var hall1 = context.FactoryHalls.FirstOrDefault(h => h.Name.Contains("Hala Główna A"))
                ?? new FactoryHall { Name = "Hala Główna A (Automotive & Battery Assembly)" };
            var hall2 = context.FactoryHalls.FirstOrDefault(h => h.Name.Contains("Hala B"))
                ?? new FactoryHall { Name = "Hala B (Obróbka Skrawaniem & Spawalnia)" };

            if (!context.FactoryHalls.Any(h => h.Name.Contains("Hala Główna A"))) context.FactoryHalls.Add(hall1);
            if (!context.FactoryHalls.Any(h => h.Name.Contains("Hala B"))) context.FactoryHalls.Add(hall2);
            context.SaveChanges();

            // Normalize legacy 'Admin' role in raw SQL before EF queries UserRole enum
            if (context.Database.IsRelational())
            {
                context.Database.ExecuteSqlRaw(@"
                    UPDATE [Users] SET [Role] = 'SuperAdmin' WHERE [Role] = 'Admin';
                ");
            }

            // 4. Seed 5 public demo accounts with roles and hall assignments
            EnsureDemoAccounts(context, hall1, hall2);

            // Refresh references
            var adminUser = context.Users.First(u => u.Email == "admin@smartfactory.com");
            var technicianUser = context.Users.First(u => u.Email == "technician@smartfactory.com");
            shiftA = context.WorkShifts.First(s => s.Name == "Shift A (Morning)");
            shiftB = context.WorkShifts.First(s => s.Name == "Shift B (Afternoon)");
            shiftC = context.WorkShifts.First(s => s.Name == "Shift C (Night)");

            // 5. Seed factory infrastructure if not already seeded
            if (!context.ProductionLines.Any())
            {
            var productBattery = new Product
            {
                Name = "EV Battery Module 75kWh",
                SKUNumber = "PROD-EV-BAT75",
                Description = "High-density modular lithium-ion battery pack with integrated BMS"
            };

            var productEngine = new Product
            {
                Name = "Aluminum Engine Block V6",
                SKUNumber = "PROD-ENG-V6ALU",
                Description = "Precision machined lightweight aluminum automotive engine block"
            };

            var productChassis = new Product
            {
                Name = "Heavy Duty Chassis Frame",
                SKUNumber = "PROD-CHS-FR400",
                Description = "High-tensile robotic welded and e-coated commercial vehicle chassis"
            };

            context.Products.AddRange(productBattery, productEngine, productChassis);
            context.SaveChanges();

            // 7. Production Lines
            var line1 = new ProductionLine
            {
                Name = "EV Battery Pack Assembly",
                OrderInHall = 1,
                Status = "Running",
                CurrentProductId = productBattery.Id,
                FactoryHallId = hall1.Id,
                LastStatusChangedAt = DateTime.UtcNow.AddDays(-4).AddHours(-12)
            };

            var line2 = new ProductionLine
            {
                Name = "Engine Block CNC Machining",
                OrderInHall = 2,
                Status = "Warning",
                CurrentProductId = productEngine.Id,
                FactoryHallId = hall2.Id,
                AutoRepairEnabled = false,
                LastStatusChangedAt = DateTime.UtcNow.AddHours(-18).AddMinutes(-30)
            };

            var line3 = new ProductionLine
            {
                Name = "Chassis Frame Welding & Coating",
                OrderInHall = 3,
                Status = "Halted",
                CurrentProductId = productChassis.Id,
                FactoryHallId = hall2.Id,
                LastStatusChangedAt = DateTime.UtcNow.AddHours(-2).AddMinutes(-15)
            };

            context.ProductionLines.AddRange(line1, line2, line3);
            context.SaveChanges();

            // 8. Machines Setup
            var machines = new List<Machine>
            {
                // ==================== LINE 1: EV Battery Pack Assembly (Running) ====================
                new Machine
                {
                    Name = "Cell Infeed Feeder CF-01",
                    Category = "Conveyance",
                    SerialNumber = "CF01-2024",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddMonths(-18),
                    IsActive = true,
                    TotalOperatingHours = 2480.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-12),
                    ProductionLineId = line1.Id,
                    FactoryHallId = hall1.Id,
                    Icon = "Unarchive",
                    OrderInLine = 1,
                    CycleTimeSeconds = 4.0,
                    TotalProduced = 3420,
                    StaticProperties = "{\"NormTemp\": 35.0, \"BaseVib\": 1.2, \"NormPower\": 8.5}"
                },
                new Machine
                {
                    Name = "Laser Cell Welder LW-02",
                    Category = "Welding",
                    SerialNumber = "LW02-2023",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddMonths(-24),
                    IsActive = true,
                    TotalOperatingHours = 3850.5,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-10),
                    ProductionLineId = line1.Id,
                    FactoryHallId = hall1.Id,
                    Icon = "Fireplace",
                    OrderInLine = 2,
                    CycleTimeSeconds = 6.0,
                    TotalProduced = 3415,
                    StaticProperties = "{\"NormTemp\": 85.0, \"BaseVib\": 2.1, \"NormPower\": 42.0}"
                },
                new Machine
                {
                    Name = "BMS Wire Bonder WB-03",
                    Category = "Electronics",
                    SerialNumber = "WB03-2023",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddMonths(-14),
                    IsActive = true,
                    TotalOperatingHours = 1920.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-14),
                    ProductionLineId = line1.Id,
                    FactoryHallId = hall1.Id,
                    Icon = "Cable",
                    OrderInLine = 3,
                    CycleTimeSeconds = 5.0,
                    TotalProduced = 3412,
                    StaticProperties = "{\"NormTemp\": 48.0, \"BaseVib\": 1.0, \"NormPower\": 14.0}"
                },
                new Machine
                {
                    Name = "Thermal Dispenser TD-04",
                    Category = "Treatment",
                    SerialNumber = "TD04-2024",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddMonths(-8),
                    IsActive = true,
                    TotalOperatingHours = 890.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-7),
                    ProductionLineId = line1.Id,
                    FactoryHallId = hall1.Id,
                    Icon = "Shower",
                    OrderInLine = 4,
                    CycleTimeSeconds = 5.5,
                    TotalProduced = 3410,
                    StaticProperties = "{\"NormTemp\": 38.0, \"BaseVib\": 1.6, \"NormPower\": 12.0}"
                },
                new Machine
                {
                    Name = "Optical & Voltage Scanner QC-05",
                    Category = "Inspection",
                    SerialNumber = "QC05-2023",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddMonths(-11),
                    IsActive = true,
                    TotalOperatingHours = 1430.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-22),
                    ProductionLineId = line1.Id,
                    FactoryHallId = hall1.Id,
                    Icon = "BarcodeReader",
                    OrderInLine = 5,
                    CycleTimeSeconds = 4.5,
                    TotalProduced = 3408,
                    StaticProperties = "{\"NormTemp\": 28.0, \"BaseVib\": 0.3, \"NormPower\": 3.0}"
                },
                new Machine
                {
                    Name = "Tightening Robot TR-06",
                    Category = "Robotics",
                    SerialNumber = "TR06-2024",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddMonths(-6),
                    IsActive = true,
                    TotalOperatingHours = 720.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-15),
                    ProductionLineId = line1.Id,
                    FactoryHallId = hall1.Id,
                    Icon = "PrecisionManufacturing",
                    OrderInLine = 6,
                    CycleTimeSeconds = 6.0,
                    TotalProduced = 3405,
                    StaticProperties = "{\"NormTemp\": 52.0, \"BaseVib\": 2.4, \"NormPower\": 24.0}"
                },

                // ==================== LINE 2: Engine Block CNC Machining (Warning) ====================
                new Machine
                {
                    Name = "Raw Casting Loader RL-11",
                    Category = "Conveyance",
                    SerialNumber = "RL11-2023",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddYears(-2),
                    IsActive = true,
                    TotalOperatingHours = 3200.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-20),
                    ProductionLineId = line2.Id,
                    FactoryHallId = hall2.Id,
                    Icon = "Repartition",
                    OrderInLine = 1,
                    CycleTimeSeconds = 5.0,
                    TotalProduced = 1860,
                    StaticProperties = "{\"NormTemp\": 40.0, \"BaseVib\": 1.8, \"NormPower\": 9.5}"
                },
                new Machine
                {
                    Name = "5-Axis CNC Milling Center MC-12",
                    Category = "Milling",
                    SerialNumber = "MC12-2022",
                    Status = MachineStatus.Warning,
                    InstallationDate = DateTime.UtcNow.AddYears(-3),
                    IsActive = true,
                    TotalOperatingHours = 5120.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-2),
                    ProductionLineId = line2.Id,
                    FactoryHallId = hall2.Id,
                    Icon = "fa-cogs",
                    OrderInLine = 2,
                    CycleTimeSeconds = 8.0,
                    TotalProduced = 1852,
                    StaticProperties = "{\"NormTemp\": 74.0, \"BaseVib\": 4.5, \"NormPower\": 40.0}"
                },
                new Machine
                {
                    Name = "Robotic Drilling Unit RD-13",
                    Category = "Drilling",
                    SerialNumber = "RD13-2023",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddMonths(-16),
                    IsActive = true,
                    TotalOperatingHours = 2100.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-8),
                    ProductionLineId = line2.Id,
                    FactoryHallId = hall2.Id,
                    Icon = "Tune",
                    OrderInLine = 3,
                    CycleTimeSeconds = 6.5,
                    TotalProduced = 1845,
                    StaticProperties = "{\"NormTemp\": 62.0, \"BaseVib\": 2.8, \"NormPower\": 26.0}"
                },
                new Machine
                {
                    Name = "Hydraulic Core Press HP-14",
                    Category = "Pressing",
                    SerialNumber = "HP14-2024",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddMonths(-5),
                    IsActive = true,
                    TotalOperatingHours = 640.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-16),
                    ProductionLineId = line2.Id,
                    FactoryHallId = hall2.Id,
                    Icon = "Compress",
                    OrderInLine = 4,
                    CycleTimeSeconds = 7.0,
                    TotalProduced = 1840,
                    StaticProperties = "{\"NormTemp\": 56.0, \"BaseVib\": 4.2, \"NormPower\": 48.0}"
                },
                new Machine
                {
                    Name = "CMM Inspection Scanner CMM-15",
                    Category = "Inspection",
                    SerialNumber = "CMM15-2023",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddMonths(-12),
                    IsActive = true,
                    TotalOperatingHours = 1680.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-18),
                    ProductionLineId = line2.Id,
                    FactoryHallId = hall2.Id,
                    Icon = "SmartScreen",
                    OrderInLine = 5,
                    CycleTimeSeconds = 5.0,
                    TotalProduced = 1834,
                    StaticProperties = "{\"NormTemp\": 25.0, \"BaseVib\": 0.2, \"NormPower\": 2.5}"
                },

                // ==================== LINE 3: Chassis Frame Welding & Coating (Halted) ====================
                new Machine
                {
                    Name = "Frame Staging Carrier SC-21",
                    Category = "Conveyance",
                    SerialNumber = "SC21-2023",
                    Status = MachineStatus.Offline,
                    InstallationDate = DateTime.UtcNow.AddYears(-1),
                    IsActive = true,
                    TotalOperatingHours = 1240.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-4),
                    ProductionLineId = line3.Id,
                    FactoryHallId = hall2.Id,
                    Icon = "RvHookup",
                    OrderInLine = 1,
                    CycleTimeSeconds = 5.0,
                    TotalProduced = 960,
                    StaticProperties = "{\"NormTemp\": 36.0, \"BaseVib\": 1.5, \"NormPower\": 8.0}"
                },
                new Machine
                {
                    Name = "Robotic Spot Welder SW-22",
                    Category = "Welding",
                    SerialNumber = "SW22-2022",
                    Status = MachineStatus.Error,
                    InstallationDate = DateTime.UtcNow.AddYears(-2),
                    IsActive = true,
                    TotalOperatingHours = 3450.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-4),
                    ProductionLineId = line3.Id,
                    FactoryHallId = hall2.Id,
                    Icon = "ElectricCar",
                    OrderInLine = 2,
                    CycleTimeSeconds = 7.5,
                    TotalProduced = 955,
                    StaticProperties = "{\"NormTemp\": 138.0, \"BaseVib\": 3.0, \"NormPower\": 58.0}"
                },
                new Machine
                {
                    Name = "Dip Coating Station DC-23",
                    Category = "Treatment",
                    SerialNumber = "DC23-2023",
                    Status = MachineStatus.Offline,
                    InstallationDate = DateTime.UtcNow.AddMonths(-10),
                    IsActive = true,
                    TotalOperatingHours = 1100.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-4),
                    ProductionLineId = line3.Id,
                    FactoryHallId = hall2.Id,
                    Icon = "ViewQuilt",
                    OrderInLine = 3,
                    CycleTimeSeconds = 9.0,
                    TotalProduced = 950,
                    StaticProperties = "{\"NormTemp\": 62.0, \"BaseVib\": 0.9, \"NormPower\": 19.0}"
                },
                new Machine
                {
                    Name = "Thermal Curing Oven TO-24",
                    Category = "Thermal",
                    SerialNumber = "TO24-2021",
                    Status = MachineStatus.Offline,
                    InstallationDate = DateTime.UtcNow.AddYears(-3),
                    IsActive = true,
                    TotalOperatingHours = 4900.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-4),
                    ProductionLineId = line3.Id,
                    FactoryHallId = hall2.Id,
                    Icon = "Microwave",
                    OrderInLine = 4,
                    CycleTimeSeconds = 10.0,
                    TotalProduced = 948,
                    StaticProperties = "{\"NormTemp\": 175.0, \"BaseVib\": 1.1, \"NormPower\": 72.0}"
                },
                new Machine
                {
                    Name = "Ultrasonic Weld Scanner US-25",
                    Category = "Inspection",
                    SerialNumber = "US25-2023",
                    Status = MachineStatus.Offline,
                    InstallationDate = DateTime.UtcNow.AddMonths(-14),
                    IsActive = true,
                    TotalOperatingHours = 1890.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-4),
                    ProductionLineId = line3.Id,
                    FactoryHallId = hall2.Id,
                    Icon = "Scale",
                    OrderInLine = 5,
                    CycleTimeSeconds = 6.0,
                    TotalProduced = 942,
                    StaticProperties = "{\"NormTemp\": 30.0, \"BaseVib\": 0.4, \"NormPower\": 3.8}"
                },

                // ==================== Standalone Utility Machines ====================
                new Machine
                {
                    Name = "Central Screw Compressor AC-01",
                    Category = "Utility",
                    SerialNumber = "AC01-2022",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddYears(-2),
                    IsActive = true,
                    TotalOperatingHours = 6200.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddDays(-10),
                    FactoryHallId = hall1.Id,
                    Icon = "Air",
                    TotalProduced = 0,
                    StaticProperties = "{\"NormTemp\": 76.0, \"BaseVib\": 6.8, \"NormPower\": 75.0}"
                },
                new Machine
                {
                    Name = "Process Chiller System CH-01",
                    Category = "Utility",
                    SerialNumber = "CH01-2022",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddYears(-3),
                    IsActive = true,
                    TotalOperatingHours = 7400.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddDays(-15),
                    FactoryHallId = hall1.Id,
                    Icon = "WindPower",
                    TotalProduced = 0,
                    StaticProperties = "{\"NormTemp\": 14.0, \"BaseVib\": 1.6, \"NormPower\": 90.0}"
                },
                new Machine
                {
                    Name = "Dust Extraction Unit DE-02",
                    Category = "Utility",
                    SerialNumber = "DE02-2023",
                    Status = MachineStatus.Maintenance,
                    InstallationDate = DateTime.UtcNow.AddMonths(-15),
                    IsActive = true,
                    TotalOperatingHours = 2300.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-11),
                    FactoryHallId = hall2.Id,
                    Icon = "FilterAlt",
                    TotalProduced = 0,
                    StaticProperties = "{\"NormTemp\": 44.0, \"BaseVib\": 3.2, \"NormPower\": 28.0}"
                },
                new Machine
                {
                    Name = "Central Hydraulic Power Unit HPU-02",
                    Category = "Utility",
                    SerialNumber = "HPU02-2023",
                    Status = MachineStatus.Running,
                    InstallationDate = DateTime.UtcNow.AddMonths(-18),
                    IsActive = true,
                    TotalOperatingHours = 2800.0,
                    LastStatusChangedAt = DateTime.UtcNow.AddHours(-8),
                    FactoryHallId = hall2.Id,
                    Icon = "PowerInput",
                    TotalProduced = 0,
                    StaticProperties = "{\"NormTemp\": 50.0, \"BaseVib\": 3.8, \"NormPower\": 38.0}"
                }
            };

            context.Machines.AddRange(machines);
            context.SaveChanges();

            // 9. Alert Thresholds
            var alertThresholds = new List<AlertThreshold>();
            foreach (var m in machines)
            {
                double bTemp = 50.0;
                double bVib = 2.0;
                double bPower = 20.0;

                if (!string.IsNullOrEmpty(m.StaticProperties))
                {
                    try
                    {
                        using var jsonDoc = System.Text.Json.JsonDocument.Parse(m.StaticProperties);
                        if (jsonDoc.RootElement.TryGetProperty("NormTemp", out var tProp)) bTemp = tProp.GetDouble();
                        if (jsonDoc.RootElement.TryGetProperty("BaseVib", out var vProp)) bVib = vProp.GetDouble();
                        if (jsonDoc.RootElement.TryGetProperty("NormPower", out var pProp)) bPower = pProp.GetDouble();
                    }
                    catch { }
                }

                alertThresholds.Add(new AlertThreshold
                {
                    MachineId = m.Id,
                    MetricType = "Temperature",
                    WarningValue = (decimal)Math.Round(bTemp + 15.0, 1),
                    CriticalValue = (decimal)Math.Round(bTemp + 30.0, 1)
                });

                alertThresholds.Add(new AlertThreshold
                {
                    MachineId = m.Id,
                    MetricType = "Vibration",
                    WarningValue = (decimal)Math.Round(bVib + 2.0, 1),
                    CriticalValue = (decimal)Math.Round(bVib + 4.0, 1)
                });

                alertThresholds.Add(new AlertThreshold
                {
                    MachineId = m.Id,
                    MetricType = "PowerLoadKw",
                    WarningValue = (decimal)Math.Round(bPower * 1.35, 1),
                    CriticalValue = (decimal)Math.Round(bPower * 1.7, 1)
                });
            }

            context.AlertThresholds.AddRange(alertThresholds);
            context.SaveChanges();

            // 10. Work Orders
            var workOrders = new List<WorkOrder>();
            var random = new Random(42);

            foreach (var machine in machines)
            {
                int woCount = machine.Status == MachineStatus.Error ? 3 : (machine.Status == MachineStatus.Warning || machine.Status == MachineStatus.Maintenance ? 2 : 1);

                for (int i = 0; i < woCount; i++)
                {
                    string status = machine.Status == MachineStatus.Error && i == 0 ? "InProgress"
                        : (machine.Status == MachineStatus.Maintenance && i == 0 ? "Open"
                        : (random.Next(0, 3) switch { 0 => "Open", 1 => "InProgress", _ => "Resolved" }));

                    var createdDate = DateTime.UtcNow.AddDays(-random.Next(1, 20));
                    var dueDate = createdDate.AddDays(random.Next(3, 10));
                    var resolvedDate = status == "Resolved" ? DateTime.UtcNow.AddDays(-random.Next(0, 10)) : (DateTime?)null;

                    string title = machine.Status == MachineStatus.Error && i == 0
                        ? $"Emergency Repair: {machine.Name} Failure Inspection"
                        : (machine.Status == MachineStatus.Warning && i == 0
                            ? $"Predictive Maintenance: Check Vibration on {machine.Name}"
                            : $"Scheduled Service: {machine.Name}");

                    workOrders.Add(new WorkOrder
                    {
                        TicketNumber = $"WO-{machine.SerialNumber}-{i + 1}",
                        MachineId = machine.Id,
                        Title = title,
                        Description = $"Comprehensive inspection, diagnostics, and calibration for {machine.Name}.",
                        Type = machine.Status == MachineStatus.Error ? "Critical" : (machine.Status == MachineStatus.Warning ? "Predictive" : "Routine"),
                        Status = status,
                        CreatedAt = createdDate,
                        DueDate = dueDate,
                        ResolvedAt = resolvedDate,
                        AssignedUserId = (i % 2 == 0) ? technicianUser.Id : adminUser.Id
                    });
                }
            }

            context.WorkOrders.AddRange(workOrders);
            context.SaveChanges();

            // 11. Incidents (at least 8 incidents per machine)
            var incidents = new List<Incident>();
            var incidentTemplates = new (string Message, string Severity)[]
            {
                ("Operating temperature exceeded warning threshold", "Warning"),
                ("Vibration spike detected on primary spindle bearing", "Warning"),
                ("Network latency timeout / telemetry packet drop detected", "Warning"),
                ("Coolant circulation pressure below nominal level", "Warning"),
                ("Feed rate deviation / minor material jam detected", "Warning"),
                ("Servo motor overload protection trip", "Critical"),
                ("Emergency stop (E-Stop) triggered on station", "Critical"),
                ("Safety barrier light curtain interrupted", "Warning"),
                ("Hydraulic pressure fluctuation during cycle", "Warning"),
                ("Optical inspection sensor calibration drift", "Warning")
            };

            foreach (var machine in machines)
            {
                int incidentCount = 8 + (Math.Abs(machine.Name.GetHashCode()) % 3); // 8, 9 or 10 incidents

                for (int i = 0; i < incidentCount; i++)
                {
                    var template = incidentTemplates[(i + Math.Abs(machine.Name.GetHashCode())) % incidentTemplates.Length];
                    string severity;
                    string incidentStatus;
                    DateTime triggeredAt;
                    string msg;

                    if (i == 0)
                    {
                        if (machine.Status == MachineStatus.Error)
                        {
                            severity = "Critical";
                            incidentStatus = "Active";
                            triggeredAt = DateTime.UtcNow.AddMinutes(-35);
                            msg = $"Critical Fault on {machine.Name}: Overload protection trip detected.";
                        }
                        else if (machine.Status == MachineStatus.Warning)
                        {
                            severity = "Warning";
                            incidentStatus = "Active";
                            triggeredAt = DateTime.UtcNow.AddHours(-2);
                            msg = $"Warning on {machine.Name}: Vibration exceeded warning threshold.";
                        }
                        else if (machine.Status == MachineStatus.Maintenance)
                        {
                            severity = "Warning";
                            incidentStatus = "Resolved";
                            triggeredAt = DateTime.UtcNow.AddHours(-11);
                            msg = $"Maintenance Notice: Filter replacement scheduled for {machine.Name}.";
                        }
                        else
                        {
                            severity = template.Severity;
                            incidentStatus = "Resolved";
                            triggeredAt = DateTime.UtcNow.AddDays(-1).AddHours(-random.Next(1, 10));
                            msg = $"{template.Message} on {machine.Name}.";
                        }
                    }
                    else
                    {
                        severity = template.Severity;
                        incidentStatus = i < 4 ? "Resolved" : "Archived";
                        triggeredAt = DateTime.UtcNow.AddDays(-(i * 3 + random.Next(0, 3))).AddHours(-random.Next(1, 20));
                        msg = $"{template.Message} on {machine.Name}.";
                    }

                    incidents.Add(new Incident
                    {
                        MachineId = machine.Id,
                        TriggeredAt = triggeredAt,
                        Message = msg,
                        Severity = severity,
                        Status = incidentStatus
                    });
                }
            }

            context.Incidents.AddRange(incidents);
            context.SaveChanges();

            // 12. Telemetry Readings
            var telemetryReads = new List<TelemetryRead>();

            foreach (var machine in machines)
            {
                double bTemp = 45.0;
                double bVib = 2.0;
                double bPower = 15.0;

                if (!string.IsNullOrEmpty(machine.StaticProperties))
                {
                    try
                    {
                        using var jsonDoc = System.Text.Json.JsonDocument.Parse(machine.StaticProperties);
                        if (jsonDoc.RootElement.TryGetProperty("NormTemp", out var tProp)) bTemp = tProp.GetDouble();
                        if (jsonDoc.RootElement.TryGetProperty("BaseVib", out var vProp)) bVib = vProp.GetDouble();
                        if (jsonDoc.RootElement.TryGetProperty("NormPower", out var pProp)) bPower = pProp.GetDouble();
                    }
                    catch { }
                }

                for (int i = 0; i < 10; i++)
                {
                    telemetryReads.Add(new TelemetryRead
                    {
                        MachineId = machine.Id,
                        Temperature = (decimal)Math.Round(bTemp + (random.NextDouble() * 4.0 - 2.0), 2),
                        Vibration = (decimal)Math.Round(bVib + (random.NextDouble() * 0.8 - 0.4), 2),
                        PowerLoadKw = (decimal)Math.Round(bPower + (random.NextDouble() * 3.0 - 1.5), 2),
                        NetworkLatencyMs = random.Next(12, 35),
                        Timestamp = DateTime.UtcNow.AddMinutes(-i * 5)
                    });
                }
            }

            context.TelemetryRead.AddRange(telemetryReads);
            context.SaveChanges();

            // 13. Production Logs
            var productionLogs = new List<ProductionLog>();

            foreach (var machine in machines.Where(m => m.ProductionLineId.HasValue))
            {
                for (int i = 0; i < 5; i++)
                {
                    productionLogs.Add(new ProductionLog
                    {
                        MachineId = machine.Id,
                        ShiftId = new[] { shiftA.Id, shiftB.Id, shiftC.Id }[random.Next(3)],
                        Timestamp = DateTime.UtcNow.AddDays(-i),
                        GoodParts = random.Next(400, 1200),
                        DefectiveParts = random.Next(0, 15),
                        AverageCycleTimeSeconds = (int)machine.CycleTimeSeconds,
                        IdealCycleTimeSeconds = (int)machine.CycleTimeSeconds,
                        ActiveOperatingSeconds = random.Next(18000, 28000)
                    });
                }
            }

            context.ProductionLogs.AddRange(productionLogs);
            context.SaveChanges();
            }

            // Ensure any existing database with fewer than 8 incidents per machine is backfilled
            var existingMachines = context.Machines.ToList();
            if (existingMachines.Any())
            {
                var newIncidents = new List<Incident>();
                var rand = new Random(100);
                var incidentTemplates = new (string Message, string Severity)[]
                {
                    ("Operating temperature exceeded warning threshold", "Warning"),
                    ("Vibration spike detected on primary spindle bearing", "Warning"),
                    ("Network latency timeout / telemetry packet drop detected", "Warning"),
                    ("Coolant circulation pressure below nominal level", "Warning"),
                    ("Feed rate deviation / minor material jam detected", "Warning"),
                    ("Servo motor overload protection trip", "Critical"),
                    ("Emergency stop (E-Stop) triggered on station", "Critical"),
                    ("Safety barrier light curtain interrupted", "Warning"),
                    ("Hydraulic pressure fluctuation during cycle", "Warning"),
                    ("Optical inspection sensor calibration drift", "Warning")
                };

                foreach (var m in existingMachines)
                {
                    int existingCount = context.Incidents.Count(inc => inc.MachineId == m.Id);
                    if (existingCount < 8)
                    {
                        int toAdd = 8 - existingCount;
                        for (int i = 0; i < toAdd; i++)
                        {
                            int idx = existingCount + i;
                            var template = incidentTemplates[(idx + Math.Abs(m.Name.GetHashCode())) % incidentTemplates.Length];
                            newIncidents.Add(new Incident
                            {
                                MachineId = m.Id,
                                TriggeredAt = DateTime.UtcNow.AddDays(-(idx * 3 + rand.Next(1, 4))).AddHours(-rand.Next(1, 20)),
                                Message = $"{template.Message} on {m.Name}.",
                                Severity = template.Severity,
                                Status = idx < 4 ? "Resolved" : "Archived"
                            });
                        }
                    }
                }

                if (newIncidents.Any())
                {
                    context.Incidents.AddRange(newIncidents);
                    context.SaveChanges();
                }
            }
        }

        /// Backfills realistic 7-day (168h) hourly telemetry baselines for machines with sparse history
        /// so the 7-day ONNX predictive maintenance model has immediate multi-day trends on first launch.
        public static void EnsureSevenDayTelemetryHistory(ApplicationDbContext context)
        {
            var machines = context.Machines
                .Include(m => m.SimulationProfile)
                .Include(m => m.AlertThresholds)
                .Where(m => m.IsActive)
                .ToList();

            if (machines.Count == 0) return;

            var nowUtc = DateTime.UtcNow;
            var currentHour = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, nowUtc.Hour, 0, 0, DateTimeKind.Utc);
            var from7d = currentHour.AddHours(-167);
            var machineIds = machines.Select(m => m.Id).ToArray();

            var existingHoursByMachine = context.TelemetryRead
                .AsNoTracking()
                .Where(t => t.Timestamp >= from7d && t.Timestamp <= nowUtc && machineIds.Contains(t.MachineId))
                .GroupBy(t => new { t.MachineId, t.Timestamp.Year, t.Timestamp.Month, t.Timestamp.Day, t.Timestamp.Hour })
                .Select(g => new { g.Key.MachineId, g.Key.Year, g.Key.Month, g.Key.Day, g.Key.Hour })
                .ToList()
                .GroupBy(x => x.MachineId)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(x => new DateTime(x.Year, x.Month, x.Day, x.Hour, 0, 0, DateTimeKind.Utc)).ToHashSet());

            var toInsert = new List<TelemetryRead>();

            foreach (var machine in machines)
            {
                existingHoursByMachine.TryGetValue(machine.Id, out var existingHours);
                if (existingHours is { Count: >= 120 })
                {
                    continue; // Already has rich multi-day history
                }

                var normTemp = machine.SimulationProfile?.NormalTemperature ?? 60.0;
                var baseVib = machine.SimulationProfile?.BaseVibration ?? 1.0;
                var normPower = machine.SimulationProfile?.NormalPowerKw ?? 15.0;

                if (machine.SimulationProfile is null && !string.IsNullOrWhiteSpace(machine.StaticProperties))
                {
                    try
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(machine.StaticProperties);
                        if (doc.RootElement.TryGetProperty("NormTemp", out var tp) && tp.TryGetDouble(out var tv)) normTemp = tv;
                        if (doc.RootElement.TryGetProperty("BaseVib", out var vp) && vp.TryGetDouble(out var vv)) baseVib = vv;
                        if (doc.RootElement.TryGetProperty("NormPower", out var pp) && pp.TryGetDouble(out var pv)) normPower = pv;
                    }
                    catch { }
                }

                var tempT = machine.AlertThresholds.FirstOrDefault(t => t.MetricType == "Temperature");
                var vibT = machine.AlertThresholds.FirstOrDefault(t => t.MetricType == "Vibration");
                var critTemp = tempT is not null ? (double)tempT.CriticalValue : normTemp + 30.0;
                var critVib = vibT is not null ? (double)vibT.CriticalValue : baseVib + 4.0;
                var tempSpan = Math.Max(10.0, critTemp - normTemp);
                var vibSpan = Math.Max(1.0, critVib - baseVib);

                var isMc12 = string.Equals(machine.SerialNumber, "MC12-2022", StringComparison.OrdinalIgnoreCase);
                var isHp14 = string.Equals(machine.SerialNumber, "HP14-2024", StringComparison.OrdinalIgnoreCase);
                var wear = Math.Clamp(machine.TotalOperatingHours / 8000.0, 0.05, 0.85);
                var rng = new Random(Math.Abs(machine.Id.GetHashCode()) ^ 20261205);

                for (var h = 0; h < 168; h++)
                {
                    var hourUtc = from7d.AddHours(h);
                    if (existingHours != null && existingHours.Contains(hourUtc))
                    {
                        continue;
                    }

                    // Shift diurnal factor
                    var shiftFactor = hourUtc.Hour is >= 6 and < 22 ? 1.0 : 0.94;
                    var deg = 0.0;
                    if (isMc12 && h >= 124)
                    {
                        // Last ~44 hours: progressive thermal degradation heading toward high 24h risk
                        var lin = (h - 124.0) / 44.0;
                        deg = Math.Pow(Math.Clamp(lin, 0.0, 1.0), 1.6);
                    }
                    else if (isHp14 && h >= 104)
                    {
                        // Last ~64 hours: gradual bearing vibration creep (Watchlist / 72h risk)
                        var lin = (h - 104.0) / 88.0;
                        deg = Math.Pow(Math.Clamp(lin, 0.0, 0.78), 1.5);
                    }

                    // 3 readings per hour (at :10, :30, :50) so avg/max/std are all meaningful
                    for (var s = 0; s < 3; s++)
                    {
                        var sampleTs = hourUtc.AddMinutes(10 + s * 20);
                        if (sampleTs > nowUtc) continue;

                        var tMean = normTemp + 10.0 * wear * 0.4 + (shiftFactor - 1.0) * 18.0;
                        var vMean = baseVib * (1.0 + wear * 0.35);
                        var pMean = normPower * (1.0 + wear * 0.06) * shiftFactor;
                        var tJitter = 0.65;
                        var vJitter = 0.10;

                        if (isMc12 && deg > 0)
                        {
                            tMean += tempSpan * (0.76 * deg);
                            tJitter = 0.8 + 1.8 * deg;
                            pMean *= 1.0 + 0.07 * deg;
                        }
                        else if (isHp14 && deg > 0)
                        {
                            vMean += vibSpan * (0.68 * deg);
                            vJitter = 0.12 + 0.42 * deg;
                            tMean += tempSpan * (0.18 * deg);
                        }

                        var tVal = Math.Clamp(tMean + (rng.NextDouble() * 2.0 - 1.0) * tJitter, 20.0, critTemp - 1.2);
                        var vVal = Math.Clamp(vMean + (rng.NextDouble() * 2.0 - 1.0) * vJitter, 0.05, critVib - 0.25);
                        var pVal = Math.Max(0.5, pMean + (rng.NextDouble() * 2.0 - 1.0) * (normPower * 0.05));

                        toInsert.Add(new TelemetryRead
                        {
                            Id = Guid.NewGuid(),
                            MachineId = machine.Id,
                            Timestamp = sampleTs,
                            Temperature = (decimal)Math.Round(tVal, 2),
                            Vibration = (decimal)Math.Round(vVal, 2),
                            PowerLoadKw = (decimal)Math.Round(pVal, 2)
                        });
                    }
                }
            }

            if (toInsert.Count > 0)
            {
                context.TelemetryRead.AddRange(toInsert);
                context.SaveChanges();
            }
        }
    }
}
