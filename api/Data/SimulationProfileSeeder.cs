using Microsoft.EntityFrameworkCore;
using SmartFactoryCMMS.Api.Simulation;

namespace SmartFactoryCMMS.Api.Data;

public static class SimulationProfileSeeder
{
    /// Only fills missing profiles. Never changes an existing profile or launch request.
    public static int Seed(ApplicationDbContext context)
    {
        var machines = context.Machines
            .Where(m => m.IsActive && m.TelemetrySource == Helpers.Enums.TelemetrySource.Simulated && m.SimulationProfile == null)
            .ToList();

        foreach (var machine in machines)
        {
            machine.SimulationProfile = context.CreateDefaultSimulationProfile(machine);
        }

        if (machines.Count > 0)
        {
            context.SaveChanges();
        }

        return machines.Count;
    }

    /// Applies startup baseline simulation presets (e.g. MC-12 -> Chaos, HP-14 -> WearAndTear)
    /// and baseline per-line auto-repair defaults (e.g. Engine Block CNC Machining -> disabled).
    public static void ApplyBaselineDefaults(ApplicationDbContext context)
    {
        var changed = false;

        var defaultPresetSerials = DatabaseSeeder.BaselineMachineDefaultPresets.Keys.ToArray();
        var targetMachines = context.Machines
            .Include(m => m.SimulationProfile)
            .Where(m => m.IsActive &&
                        m.TelemetrySource == Helpers.Enums.TelemetrySource.Simulated &&
                        m.SerialNumber != null)
            .ToList()
            .Where(m => defaultPresetSerials.Contains(m.SerialNumber!, StringComparer.OrdinalIgnoreCase))
            .ToList();

        foreach (var machine in targetMachines)
        {
            var desiredPreset = DatabaseSeeder.GetDefaultPresetForMachine(machine.SerialNumber);
            var defaults = context.CreateDefaultSimulationProfile(machine);
            if (machine.SimulationProfile is null)
            {
                machine.SimulationProfile = defaults;
                changed = true;
            }
            else if (machine.SimulationProfile.Preset != desiredPreset)
            {
                SimulationProfileFactory.ApplyPresetDefaults(machine.SimulationProfile, defaults);
                SimulationProfileFactory.SynchronizeNominalProperties(machine);
                changed = true;
            }
        }

        var baselineLines = context.ProductionLines
            .ToList()
            .Where(l => DatabaseSeeder.BaselineLineNames.Contains(l.Name))
            .ToList();

        foreach (var line in baselineLines)
        {
            var desiredAutoRepair = DatabaseSeeder.GetDefaultAutoRepairForLine(line.Name);
            if (line.AutoRepairEnabled != desiredAutoRepair)
            {
                line.AutoRepairEnabled = desiredAutoRepair;
                changed = true;
            }
        }

        if (changed)
        {
            context.SaveChanges();
        }
    }
}
