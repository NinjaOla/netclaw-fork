// -----------------------------------------------------------------------
// <copyright file="SessionClientDirectory.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace Netclaw.Daemon.Gateway;

/// <summary>
/// Finds the output target of a connection ID. A web chat page runs in this process and registers itself
/// here. Every other ID belongs to a <see cref="SessionHub"/> client. Both kinds use
/// <see cref="SessionRegistry"/> for admission, so this type decides delivery only.
/// </summary>
public sealed class SessionClientDirectory(IHubContext<SessionHub, ISessionHubClient> hubContext)
{
    private readonly ConcurrentDictionary<string, ISessionHubClient> _inProcess = new(StringComparer.Ordinal);

    public void Register(string connectionId, ISessionHubClient client)
    {
        if (!_inProcess.TryAdd(connectionId, client))
            throw new InvalidOperationException($"Connection '{connectionId}' is already registered.");
    }

    public void Unregister(string connectionId) => _inProcess.TryRemove(connectionId, out _);

    public ISessionHubClient Resolve(string connectionId)
        => _inProcess.TryGetValue(connectionId, out var client) ? client : hubContext.Clients.Client(connectionId);
}
