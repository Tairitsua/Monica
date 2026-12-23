using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Monica.Authority.Identity.Abstractions;
using Monica.Authority.Identity.Extensions;
using Monica.SignalR.Metrics;
using Monica.SignalR.Models;

namespace Monica.SignalR.Abstractions;

/// <summary>
/// Default hub operator that projects SignalR connection principals into <see cref="ICurrentUser"/>.
/// </summary>
/// <typeparam name="TContract">The typed client contract exposed by the hub.</typeparam>
/// <typeparam name="THub">The hub type.</typeparam>
public class CurrentUserSignalRHubOperator<TContract, THub>(
    IHubContext<THub, TContract> hubContext,
    ISignalRConnectionRegistry connectionRegistry,
    SignalRSendMetrics sendMetrics)
    : SignalRHubOperator<TContract, THub, ICurrentUser>(hubContext, connectionRegistry, sendMetrics)
    where TContract : class, ISignalRHubContract
    where THub : SignalRHub<TContract>
{
    /// <inheritdoc />
    protected override ICurrentUser ConvertToCurrentUser(ClaimsPrincipal claimsPrincipal)
    {
        return claimsPrincipal.AsCurrentUser();
    }
}

/// <summary>
/// Base class for strongly typed server-side SignalR operators.
/// </summary>
/// <typeparam name="TContract">The typed client contract exposed by the hub.</typeparam>
/// <typeparam name="THub">The hub type.</typeparam>
/// <typeparam name="TUser">The application user projection used by the caller.</typeparam>
public abstract class SignalRHubOperator<TContract, THub, TUser> : ISignalRHubOperator<TContract, TUser>
    where TContract : class, ISignalRHubContract
    where THub : SignalRHub<TContract>
    where TUser : ICurrentUser
{
    /// <summary>Uses the same instrumented clients for explicit targets and local connection sends.</summary>
    protected SignalRHubOperator(
        IHubContext<THub, TContract> hubContext,
        ISignalRConnectionRegistry connectionRegistry,
        SignalRSendMetrics sendMetrics)
    {
        Clients = sendMetrics.IsEnabled
            ? new SignalRSendMetricsHubClients<TContract>(hubContext.Clients, sendMetrics, typeof(THub).Name, connectionRegistry)
            : hubContext.Clients;
        Groups = hubContext.Groups;
        Local = new(typeof(THub), connectionRegistry, Clients, ConvertToCurrentUser);
    }

    /// <inheritdoc />
    public IHubClients<TContract> Clients { get; }

    /// <inheritdoc />
    public IGroupManager Groups { get; }

    /// <inheritdoc />
    public SignalRLocalClients<TContract, TUser> Local { get; }

    /// <summary>
    /// Converts the connection principal into the user projection used by the caller.
    /// </summary>
    protected abstract TUser ConvertToCurrentUser(ClaimsPrincipal claimsPrincipal);
}
