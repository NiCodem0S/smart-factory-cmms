using System.ComponentModel.DataAnnotations;

namespace SmartFactoryCMMS.Api.Configuration;

public sealed class DemoModeOptions
{
    public const string SectionName = "DemoMode";

    /// When true, public demo accounts cannot mutate protected settings, credentials,
    /// factory topology, or simulation profiles; only the secret Owner account can.
    public bool Enabled { get; set; } = false;

    /// Secret Owner account email configured strictly via User Secrets or VPS env vars
    /// (DemoMode__OwnerEmail). Never commit this value to appsettings.json.
    public string? OwnerEmail { get; set; }

    /// Secret Owner account password configured strictly via User Secrets or VPS env vars
    /// (DemoMode__OwnerPassword). Never commit this value to appsettings.json.
    public string? OwnerPassword { get; set; }

    /// Display name for the hidden Owner SuperAdmin account.
    public string OwnerFullName { get; set; } = "Plant Owner";

    /// How often the demo Auto-Heal worker checks for stalled/halted production lines.
    [Range(1, 1440)]
    public int AutoHealIntervalMinutes { get; set; } = 5;

    /// How long a baseline production line may stay Halted before Auto-Heal resumes it.
    [Range(1, 1440)]
    public int HaltedLineHealMinutes { get; set; } = 10;

    /// How often the demo Soft Reset restores baseline entities while preserving telemetry history.
    [Range(1, 168)]
    public int SoftResetIntervalHours { get; set; } = 4;
}
