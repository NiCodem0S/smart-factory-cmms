using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Memory;

namespace SmartFactoryCMMS.Api.Security;

/// Issues short-lived (20s), opaque SignalR WebSocket tickets (prefix "wst_") so raw JWT
/// Access Tokens never appear in WebSocket URL query strings or reverse-proxy access logs.
/// Tickets are scoped strictly to /hubs/telemetry and consumed upon WebSocket upgrade.
public sealed class WsTicketService(IMemoryCache cache)
{
    public const string Prefix = "wst_";
    public static readonly TimeSpan TicketLifetime = TimeSpan.FromSeconds(20);

    public static bool IsTicket(string? candidate) =>
        !string.IsNullOrEmpty(candidate) &&
        candidate.StartsWith(Prefix, StringComparison.Ordinal) &&
        candidate.Length <= 128;

    public string IssueTicket(string accessToken)
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        var ticket = Prefix + Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

        cache.Set(Key(ticket), accessToken, TicketLifetime);
        return ticket;
    }

    public string? ResolveTicket(string? ticket, bool consume)
    {
        if (!IsTicket(ticket))
        {
            return null;
        }

        var key = Key(ticket!);
        if (!cache.TryGetValue<string>(key, out var accessToken) || string.IsNullOrEmpty(accessToken))
        {
            return null;
        }

        if (consume)
        {
            cache.Remove(key);
        }

        return accessToken;
    }

    private static string Key(string ticket) => $"sec:ws-ticket:{ticket}";
}
