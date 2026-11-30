using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace SmartFactoryCMMS.Api.Security;

/// Tracks active SignalR connections per user to enforce connection caps (anti-DoS)
/// and allow immediate server-side disconnect upon account deactivation, role change, or hall reassignment.
public sealed class HubConnectionTracker
{
    public const int MaxConnectionsPerUser = 8;

    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, HubCallerContext>> _byUser = new();
    private readonly ConcurrentDictionary<string, Guid> _connectionOwners = new();

    public bool TryRegister(Guid userId, HubCallerContext context)
    {
        var userConnections = _byUser.GetOrAdd(userId, _ => new ConcurrentDictionary<string, HubCallerContext>());
        lock (userConnections)
        {
            if (userConnections.Count >= MaxConnectionsPerUser && !userConnections.ContainsKey(context.ConnectionId))
            {
                return false;
            }

            userConnections[context.ConnectionId] = context;
            _connectionOwners[context.ConnectionId] = userId;
            return true;
        }
    }

    public void Unregister(string connectionId)
    {
        if (!_connectionOwners.TryRemove(connectionId, out var userId))
        {
            return;
        }

        if (_byUser.TryGetValue(userId, out var userConnections))
        {
            lock (userConnections)
            {
                userConnections.TryRemove(connectionId, out _);
                if (userConnections.IsEmpty)
                {
                    _byUser.TryRemove(userId, out _);
                }
            }
        }
    }

    public int DisconnectUser(Guid userId)
    {
        if (!_byUser.TryRemove(userId, out var userConnections))
        {
            return 0;
        }

        var aborted = 0;
        foreach (var (connId, ctx) in userConnections)
        {
            _connectionOwners.TryRemove(connId, out _);
            try
            {
                ctx.Abort();
                aborted++;
            }
            catch
            {
                // Connection already closed
            }
        }

        return aborted;
    }

    public int GetConnectionCount(Guid userId) =>
        _byUser.TryGetValue(userId, out var conns) ? conns.Count : 0;
}
