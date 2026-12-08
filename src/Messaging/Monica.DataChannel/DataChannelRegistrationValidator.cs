using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Pipeline;
using Monica.DataChannel.Providers.Default;

namespace Monica.DataChannel;

/// <summary>A static declaration error. A null stage or direction indicates an endpoint or channel-level issue.</summary>
public sealed record ChannelRegistrationIssue(string ChannelId, ChannelFlow? Direction, int? StageIndex, string Reason);

/// <summary>Checks channel declarations without opening connections, creating a DI container or running handlers.</summary>
public static class DataChannelRegistrationValidator
{
    /// <summary>Checks the entire set, including duplicate identities, per-slot options and directional types.</summary>
    public static IReadOnlyList<ChannelRegistrationIssue> Validate(IEnumerable<ChannelOptions> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var issues = new List<ChannelRegistrationIssue>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            if (definition is null)
            {
                issues.Add(new(string.Empty, null, null, "Missing channel definition."));
                continue;
            }
            if (!ids.Add(definition.Id)) issues.Add(new(definition.Id, null, null, "Duplicate channel ID."));
            Compile(definition, issues);
        }
        return issues;
    }

    internal static TypedChannelPlan Require(ChannelOptions definition)
    {
        var issues = new List<ChannelRegistrationIssue>();
        var plan = Compile(definition, issues);
        if (issues.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, issues.Select(i =>
                $"Channel '{i.ChannelId}', {i.Direction}, stage {i.StageIndex}: {i.Reason}")));
        return plan!;
    }

    private static TypedChannelPlan? Compile(ChannelOptions definition, List<ChannelRegistrationIssue> issues)
    {
        var id = definition.Id;
        var flow = definition.Flow;
        var start = issues.Count;
        if (string.IsNullOrWhiteSpace(id)) issues.Add(new(id, null, null, "Channel ID is required."));
        if (!Enum.IsDefined(flow)) issues.Add(new(id, null, null, "Unknown channel flow."));
        if (definition.DrainTimeout <= TimeSpan.Zero || definition.DrainTimeout.TotalMilliseconds > int.MaxValue)
            issues.Add(new(id, null, null, "DrainTimeout must be a positive supported timer interval."));
        var local = Endpoint(definition.Local, localSide: true);
        var peer = Endpoint(definition.Peer, localSide: false);
        if (issues.Count != start) return null;
        var toLocal = Direction(ChannelFlow.PeerToLocal, definition.Peer, definition.Local, definition.ToLocalMiddleware);
        var toPeer = Direction(ChannelFlow.LocalToPeer, definition.Local, definition.Peer, definition.ToPeerMiddleware);
        return issues.Count != start ? null : new(local!, peer!, definition.Local.GetType(), flow, toLocal, toPeer, definition.DrainTimeout,
            flow != ChannelFlow.PeerToLocal && definition.Local is ApplicationEndpointOptions application ? application.SourceType : null);

        CommunicationOptions? Endpoint(IChannelEndpointOptions endpoint, bool localSide)
        {
            try
            {
                if (localSide && endpoint is ApplicationEndpointOptions) return new DefaultEndpointOptions();
                if (endpoint is not CommunicationOptions transport)
                    throw new ArgumentException("A provider transport endpoint is required.");
                var input = localSide ? flow != ChannelFlow.PeerToLocal : flow != ChannelFlow.LocalToPeer;
                var output = localSide ? flow != ChannelFlow.LocalToPeer : flow != ChannelFlow.PeerToLocal;
                return transport.ForFlow(input && output ? ConnectionDirection.InputAndOutput :
                    input ? ConnectionDirection.Input : ConnectionDirection.Output);
            }
            catch (Exception error)
            {
                issues.Add(new(id, null, null, $"{(localSide ? "Local" : "Peer")}: {error.Message}"));
                return null;
            }
        }

        ChannelDeliveryPlan? Direction(ChannelFlow direction, IChannelEndpointOptions source, IChannelEndpointOptions target,
            IReadOnlyList<Middleware> slots)
        {
            if (flow != ChannelFlow.Duplex && flow != direction)
            {
                if (slots is not { Count: 0 }) issues.Add(new(id, direction, null, "Disabled direction has configured steps."));
                return null;
            }
            int? index = null;
            try
            {
                var sourceType = source.SourceType ?? throw new ArgumentException("Source cannot emit messages.");
                var current = sourceType;
                var steps = new List<ChannelStep>();
                var position = 0;
                foreach (var slot in slots)
                {
                    index = position++;
                    if (slot is null) throw new ArgumentException("Missing middleware registration.");
                    var step = ChannelStep.Compile(slot.StepType, slot.Options, false, direction == ChannelFlow.PeerToLocal);
                    Connect(step.Input);
                    steps.Add(step);
                    current = step.Output;
                }
                index = position;
                var handler = (target as ApplicationEndpointOptions)?.Receiver;
                Type destinationType;
                if (handler is not null)
                {
                    var receiver = ChannelStep.Compile(handler, null, true, false);
                    destinationType = receiver.Input;
                    Connect(destinationType);
                    steps.Add(receiver);
                }
                else
                {
                    destinationType = target.DestinationType ?? throw new ArgumentException("Destination cannot accept messages.");
                    Connect(destinationType);
                }
                return new(direction, steps.ToArray(), handler is not null, sourceType, destinationType);

                void Connect(Type expected)
                {
                    if (!expected.IsAssignableFrom(current))
                        throw new ArgumentException($"Cannot deliver {current} to a stage expecting {expected}.");
                }
            }
            catch (Exception error)
            {
                var component = index is { } i && slots is not null && i < slots.Count ? slots[i]?.StepType.Name : null;
                issues.Add(new(id, direction, index, component is null ? error.Message : $"{component}: {error.Message}"));
                return null;
            }
        }
    }
}

internal sealed record TypedChannelPlan(CommunicationOptions Local, CommunicationOptions Peer, Type LocalDeclaration, ChannelFlow Flow,
    ChannelDeliveryPlan? ToLocal, ChannelDeliveryPlan? ToPeer, TimeSpan DrainTimeout, Type? WriterType);
