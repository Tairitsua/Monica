using Microsoft.AspNetCore.SignalR;
using Monica.Authority.Identity.Models;
using Monica.SignalR.Abstractions;
using Monica.SignalR.Models;

namespace Monica.SignalR.Metrics;

/// <summary>
/// Wraps strongly typed SignalR hub clients and instruments returned client proxies.
/// </summary>
internal sealed class SignalRSendMetricsHubClients<TContract>(
    IHubClients<TContract> inner,
    SignalRSendMetrics metrics,
    string hubName,
    ISignalRConnectionRegistry connectionRegistry)
    : IHubClients<TContract>
    where TContract : class
{
    /// <inheritdoc />
    public TContract All => Track(inner.All, SignalRSendTarget.Create(SignalRSendTargetKind.All));

    /// <inheritdoc />
    public TContract AllExcept(IReadOnlyList<string> excludedConnectionIds)
    {
        return Track(
            inner.AllExcept(excludedConnectionIds),
            SignalRSendTarget.Create(SignalRSendTargetKind.AllExcept, excludedConnectionIds, metrics.IncludeTargetIdentifiers));
    }

    /// <inheritdoc />
    public TContract Client(string connectionId)
    {
        return Track(
            inner.Client(connectionId),
            SignalRSendTarget.Create(SignalRSendTargetKind.Client, connectionId, metrics.IncludeTargetIdentifiers));
    }

    /// <inheritdoc />
    public TContract Clients(IReadOnlyList<string> connectionIds)
    {
        return Track(
            inner.Clients(connectionIds),
            SignalRSendTarget.Create(SignalRSendTargetKind.Clients, connectionIds, metrics.IncludeTargetIdentifiers));
    }

    /// <inheritdoc />
    public TContract Group(string groupName)
    {
        return Track(
            inner.Group(groupName),
            SignalRSendTarget.Create(SignalRSendTargetKind.Group, groupName, metrics.IncludeTargetIdentifiers));
    }

    /// <inheritdoc />
    public TContract Groups(IReadOnlyList<string> groupNames)
    {
        return Track(
            inner.Groups(groupNames),
            SignalRSendTarget.Create(SignalRSendTargetKind.Groups, groupNames, metrics.IncludeTargetIdentifiers));
    }

    /// <inheritdoc />
    public TContract GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds)
    {
        var identifiers = new[] { groupName }
            .Concat(excludedConnectionIds)
            .ToList();

        return Track(
            inner.GroupExcept(groupName, excludedConnectionIds),
            SignalRSendTarget.Create(SignalRSendTargetKind.GroupExcept, identifiers, metrics.IncludeTargetIdentifiers));
    }

    /// <inheritdoc />
    public TContract User(string userId)
    {
        return Track(
            inner.User(userId),
            metrics.IncludeTargetIdentifiers
                ? DescribeUsers(SignalRSendTargetKind.User, [userId])
                : SignalRSendTarget.Create(SignalRSendTargetKind.User));
    }

    /// <inheritdoc />
    public TContract Users(IReadOnlyList<string> userIds)
    {
        return Track(
            inner.Users(userIds),
            metrics.IncludeTargetIdentifiers
                ? DescribeUsers(SignalRSendTargetKind.Users, userIds)
                : SignalRSendTarget.Create(SignalRSendTargetKind.Users, userIds, false));
    }

    private TContract Track(TContract clientProxy, SignalRSendTarget target)
    {
        return metrics.IsEnabled
            ? SignalRSendMetricsDispatch<TContract>.Create(clientProxy, metrics, hubName, target)
            : clientProxy;
    }

    private SignalRSendTarget DescribeUsers(SignalRSendTargetKind kind, IReadOnlyList<string> userIds)
    {
        // Consult one connection snapshot and keep the first nonblank name for each requested user.
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var userId in userIds)
        {
            if (!string.IsNullOrEmpty(userId))
            {
                names[userId] = string.Empty;
            }
        }

        var remaining = names.Count;
        if (remaining == 0)
        {
            return SignalRSendTarget.Create(kind, userIds, true);
        }

        foreach (var connection in connectionRegistry.GetConnectionInfos())
        {
            var principal = connection.ClaimsPrincipal;
            var id = principal.FindFirst(AuthorityClaimTypes.UserId)?.Value;
            if (id is null || !names.TryGetValue(id, out var current) || current.Length != 0)
            {
                continue;
            }

            var name = principal.Identity?.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            names[id] = name;
            if (--remaining == 0)
            {
                break;
            }
        }

        return SignalRSendTarget.Create(kind, userIds, true, names);
    }
}
