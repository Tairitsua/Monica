using Microsoft.AspNetCore.SignalR;
using Monica.Authority.Identity.Abstractions;
using Monica.SignalR.Models;

namespace Monica.SignalR.Abstractions;

/// <summary>
/// Provides strongly typed server-side access to connected SignalR clients and user selections.
/// </summary>
/// <typeparam name="TContract">The typed client contract exposed by the hub.</typeparam>
/// <typeparam name="TUser">The application user projection used by the caller.</typeparam>
public interface ISignalRHubOperator<TContract, TUser>
    where TContract : class, ISignalRHubContract
    where TUser : ICurrentUser
{
    /// <summary>
    /// Targets known users, groups, connection IDs or the whole hub through the configured
    /// SignalR lifetime manager. A backplane can route these sends across instances.
    /// </summary>
    IHubClients<TContract> Clients { get; }

    /// <summary>Manages SignalR group membership.</summary>
    IGroupManager Groups { get; }

    /// <summary>
    /// Selects authenticated connections to this hub on this instance only, even with a backplane.
    /// Distributed handlers that select local recipients must receive events on each instance.
    /// Send through each connection's Client to preserve the selection.
    /// </summary>
    SignalRLocalClients<TContract, TUser> Local { get; }
}
