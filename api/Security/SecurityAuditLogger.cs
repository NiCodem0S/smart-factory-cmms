namespace SmartFactoryCMMS.Api.Security;

/// Structured security audit logger emitting consistent Serilog events for sensitive operations.
public sealed class SecurityAuditLogger(ILogger<SecurityAuditLogger> logger)
{
    public void Record(
        string action,
        string outcome,
        string? actor = null,
        string? target = null,
        string? ipAddress = null,
        string? detail = null)
    {
        logger.LogInformation(
            "[SECURITY_AUDIT] Action={Action} Outcome={Outcome} Actor={Actor} Target={Target} Ip={Ip} Detail={Detail}",
            action,
            outcome,
            actor ?? "anonymous",
            target ?? "-",
            ipAddress ?? "-",
            detail ?? "-");
    }
}
