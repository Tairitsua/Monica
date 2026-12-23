using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Monica.Authority.Identity.Abstractions;
using Monica.SignalR.Abstractions;

namespace Monica.SignalR.Models;

/// <summary>
/// One connection on the current hub instance. User projection and client proxy creation occur
/// on access so state-only filters can skip a connection without allocating either.
/// </summary>
public readonly struct SignalRLocalConnection<TContract, TUser>
    where TContract : class, ISignalRHubContract
    where TUser : ICurrentUser
{
    private readonly SignalRConnectionInfo _info;
    private readonly IHubClients<TContract> _clients;
    private readonly Func<ClaimsPrincipal, TUser> _projectUser;

    internal SignalRLocalConnection(SignalRConnectionInfo info, IHubClients<TContract> clients,
        Func<ClaimsPrincipal, TUser> projectUser)
    {
        _info = info;
        _clients = clients;
        _projectUser = projectUser;
    }

    /// <summary>Gets the SignalR identifier for this connection.</summary>
    public string ConnectionId => _info.ConnectionId;

    /// <summary>Gets the UTC time the server started tracking this connection.</summary>
    public DateTime ConnectionTime => _info.ConnectionTime;

    /// <summary>Projects the authenticated principal attached to this connection.</summary>
    public TUser User => _projectUser(_info.ClaimsPrincipal);

    /// <summary>Targets only this connection, including when the user has other sessions.</summary>
    public TContract Client => _clients.Client(ConnectionId);

    /// <summary>Reads the current state saved by this connection, or the default value when absent.</summary>
    public T? GetState<T>() => _info.GetState<T>();
}
