using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Monica.Authority.Identity.Abstractions;
using Monica.SignalR.Abstractions;

namespace Monica.SignalR.Models;

/// <summary>
/// A process-local view of authenticated clients for one concrete hub. User lookups describe
/// presence only. Filter and send by connection when tabs can have different permissions or state.
/// </summary>
/// <param name="hubType">The concrete hub type recorded when the connection opened.</param>
/// <param name="registry">The current process's connection registry.</param>
/// <param name="clients">The typed clients for this hub.</param>
/// <param name="projectUser">Projects a connection principal into the application's user type.</param>
public sealed class SignalRLocalClients<TContract, TUser>(
    Type hubType,
    ISignalRConnectionRegistry registry,
    IHubClients<TContract> clients,
    Func<ClaimsPrincipal, TUser> projectUser)
    where TContract : class, ISignalRHubContract
    where TUser : ICurrentUser
{
    /// <summary>
    /// Each enumeration reads a fresh snapshot. Multiple connections for one user stay separate.
    /// Connection state remains live and a connection can close after the snapshot.
    /// </summary>
    public IEnumerable<SignalRLocalConnection<TContract, TUser>> Connections
    {
        get
        {
            foreach (var info in registry.GetConnectionInfos())
            {
                if (info.HubType == hubType)
                    yield return new(info, clients, projectUser);
            }
        }
    }

    /// <summary>Returns one local user per nonblank user ID.</summary>
    public IReadOnlyList<TUser> GetUsers() => Connections
        .Select(connection => connection.User)
        .Where(user => !string.IsNullOrWhiteSpace(user.Id))
        .DistinctBy(user => user.Id)
        .ToList();

    /// <summary>Returns the first local user matching the exact username, or null if absent.</summary>
    public TUser? GetUser(string username) => string.IsNullOrWhiteSpace(username)
        ? default
        : Connections.Select(connection => connection.User)
            .FirstOrDefault(user => string.Equals(user.Username, username, StringComparison.Ordinal));

    /// <summary>Returns whether a connection for this user ID is tracked on this hub and instance.</summary>
    public bool IsUserOnline(string userId) => !string.IsNullOrWhiteSpace(userId)
        && Connections.Any(connection => string.Equals(connection.User.Id, userId, StringComparison.Ordinal));
}
