using Microsoft.Extensions.Options;
using SmartFactoryCMMS.Api.Configuration;
using SmartFactoryCMMS.Api.DTOs;
using SmartFactoryCMMS.Api.Services.Abstract;

namespace SmartFactoryCMMS.Api.Security;

public interface IDemoModeService
{
    bool IsEnabled { get; }
    DemoModeOptions Options { get; }
    bool IsOwnerEmail(string? email);
    bool IsOwner(IUserContext user);
    bool IsRestricted(IUserContext user);
    bool ShouldHideUser(string? email, IUserContext viewer);
    DemoModeStatusDto GetStatus(IUserContext user);
    void RecordAutoHeal(DateTime executedAtUtc);
    void RecordSoftReset(DateTime executedAtUtc, DateTime nextScheduledAtUtc);
    void SetNextSoftReset(DateTime nextScheduledAtUtc);
}

public sealed class DemoModeService : IDemoModeService
{
    public static readonly IDemoModeService Disabled = new DemoModeService(
        Microsoft.Extensions.Options.Options.Create(new DemoModeOptions { Enabled = false }));

    private readonly DemoModeOptions _options;
    private readonly string? _normalizedOwnerEmail;
    private readonly object _sync = new();
    private DateTime? _lastAutoHealAtUtc;
    private DateTime? _lastSoftResetAtUtc;
    private DateTime? _nextSoftResetAtUtc;

    public DemoModeService(IOptions<DemoModeOptions> options)
    {
        _options = options.Value;
        _normalizedOwnerEmail = string.IsNullOrWhiteSpace(_options.OwnerEmail)
            ? null
            : _options.OwnerEmail.Trim().ToLowerInvariant();
    }

    public bool IsEnabled => _options.Enabled;
    public DemoModeOptions Options => _options;

    public bool IsOwnerEmail(string? email)
    {
        if (string.IsNullOrEmpty(_normalizedOwnerEmail) || string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        return string.Equals(email.Trim(), _normalizedOwnerEmail, StringComparison.OrdinalIgnoreCase);
    }

    public bool IsOwner(IUserContext user) =>
        user.IsAuthenticated && user.IsSuperAdmin && IsOwnerEmail(user.Email);

    public bool IsRestricted(IUserContext user) =>
        IsEnabled && !IsOwner(user);

    public bool ShouldHideUser(string? email, IUserContext viewer) =>
        IsEnabled && IsOwnerEmail(email) && !IsOwner(viewer);

    public DemoModeStatusDto GetStatus(IUserContext user)
    {
        lock (_sync)
        {
            return new DemoModeStatusDto(
                IsEnabled,
                IsOwner(user),
                _options.AutoHealIntervalMinutes,
                _options.HaltedLineHealMinutes,
                _options.SoftResetIntervalHours,
                _lastAutoHealAtUtc,
                _lastSoftResetAtUtc,
                _nextSoftResetAtUtc);
        }
    }

    public void RecordAutoHeal(DateTime executedAtUtc)
    {
        lock (_sync)
        {
            _lastAutoHealAtUtc = DateTime.SpecifyKind(executedAtUtc, DateTimeKind.Utc);
        }
    }

    public void RecordSoftReset(DateTime executedAtUtc, DateTime nextScheduledAtUtc)
    {
        lock (_sync)
        {
            _lastSoftResetAtUtc = DateTime.SpecifyKind(executedAtUtc, DateTimeKind.Utc);
            _nextSoftResetAtUtc = DateTime.SpecifyKind(nextScheduledAtUtc, DateTimeKind.Utc);
        }
    }

    public void SetNextSoftReset(DateTime nextScheduledAtUtc)
    {
        lock (_sync)
        {
            _nextSoftResetAtUtc = DateTime.SpecifyKind(nextScheduledAtUtc, DateTimeKind.Utc);
        }
    }
}
