using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.DataChannel.Abstractions.Communication;
using Monica.DataChannel.Models;
using Monica.UI.Icons;
using Monica.UI.Shared.Components.Visual;

namespace Monica.DataChannel.UI.UIDataChannel.Support;

/// <summary>Derived directory and ledger evidence from one detached management capture.</summary>
public sealed class DataChannelView
{
    public DataChannelView(DataChannelManagementSnapshot capture)
    {
        CapturedAt = capture.ExceptionSummary.ChannelSummaries.Select(summary => summary.CapturedAt).Append(capture.CapturedAt).Max();
        Setups = capture.Setups;
        var owners = new Dictionary<string, DataChannelSetupSnapshot>(StringComparer.Ordinal);
        foreach (var setup in Setups)
        {
            foreach (var id in setup.ChannelIds)
            {
                owners.TryAdd(id, setup);
            }
        }

        var evidence = capture.ExceptionSummary.ChannelSummaries.ToDictionary(item => item.ChannelId, StringComparer.Ordinal);
        Channels = capture.Channels.Select(channel => new ChannelEvidence(channel, evidence[channel.Id],
            owners.GetValueOrDefault(channel.Id))).ToArray();
        ById = Channels.ToDictionary(channel => channel.Id, StringComparer.Ordinal);
        Retaining = Channels.Where(channel => channel.Retained > 0)
            .OrderByDescending(channel => channel.Retained).ThenByDescending(channel => channel.Lifetime).ToArray();
        Historical = Channels.Where(channel => channel.HistoricalOnly).OrderByDescending(channel => channel.Lifetime).ToArray();
        Unavailable = Channels.Where(channel => channel.Initialization == "Unavailable").ToArray();
        Blocked = Channels.Where(channel => channel.Blocked.Count > 0).ToArray();
        CommitRecovering = Channels.Where(channel => channel.HasCommitRetry).ToArray();
        Backpressure = Channels.Where(channel => channel.HasBackpressure).ToArray();
        Held = Setups.Where(setup => setup.State == DataChannelSetupState.Held).ToArray();
        Attention = Channels.Count(channel => channel.NeedsAttention);
        TotalRetained = Channels.Sum(channel => (long)channel.Retained);
        TotalLifetime = Channels.Sum(channel => (long)channel.Lifetime);
    }

    internal DateTime CapturedAt { get; }
    public IReadOnlyList<DataChannelSetupSnapshot> Setups { get; }
    public IReadOnlyList<ChannelEvidence> Channels { get; }
    public IReadOnlyDictionary<string, ChannelEvidence> ById { get; }
    public IReadOnlyList<ChannelEvidence> Retaining { get; }
    public IReadOnlyList<ChannelEvidence> Historical { get; }
    public IReadOnlyList<ChannelEvidence> Unavailable { get; }
    public IReadOnlyList<ChannelEvidence> Blocked { get; }
    public IReadOnlyList<ChannelEvidence> CommitRecovering { get; }
    public IReadOnlyList<ChannelEvidence> Backpressure { get; }
    public IReadOnlyList<DataChannelSetupSnapshot> Held { get; }
    public int Attention { get; }
    public int Total => Channels.Count;
    public long TotalRetained { get; }
    public long TotalLifetime { get; }
    public long Trimmed => TotalLifetime - TotalRetained;
    public bool IsEmpty => Total == 0 && Setups.Count == 0;

    public int Count(string initialization) => Channels.Count(channel => channel.Initialization == initialization);
    public int Count(DataChannelSetupState state) => Setups.Count(setup => setup.State == state);

    public IEnumerable<ChannelEvidence> DirectoryRows(DataChannelQuery query, bool ignoreState = false)
    {
        var rows = Channels.Where(channel =>
            (query.Channel is null || channel.Id == query.Channel) &&
            (query.Transport is null || channel.MatchesTransport(query.Transport)) &&
            (query.Setup is null || channel.Setup?.Id == query.Setup) &&
            (query.Group is null || (query.Group == "ungrouped" && channel.Group is null) || channel.Group == query.Group) &&
            (ignoreState || query.State is null || (query.State == "Attention" ? channel.NeedsAttention : channel.Initialization == query.State)) &&
            channel.MatchesEvidence(query.Evidence) && channel.MatchesSearch(query.Search, exceptions: false));
        return query.Sort switch
        {
            "retained" => rows.OrderByDescending(channel => channel.Retained).ThenByDescending(channel => channel.Lifetime).ThenBy(channel => channel.Id),
            "lifetime" => rows.OrderByDescending(channel => channel.Lifetime).ThenByDescending(channel => channel.Retained).ThenBy(channel => channel.Id),
            "name" => rows.OrderBy(channel => channel.Id),
            _ => rows.OrderBy(channel => channel.Rank).ThenByDescending(channel => channel.Retained)
                .ThenByDescending(channel => channel.Lifetime).ThenBy(channel => channel.Id)
        };
    }

    public IEnumerable<ChannelEvidence> ExceptionRows(DataChannelQuery query, bool ignoreEvidence = false)
    {
        var rows = Channels.Where(channel =>
            (query.Channel is null || channel.Id == query.Channel) &&
            (ignoreEvidence || channel.MatchesEvidence(query.Evidence)) &&
            channel.MatchesSearch(query.Search, exceptions: true));
        return query.Sort switch
        {
            "lifetime" => rows.OrderByDescending(channel => channel.Lifetime).ThenByDescending(channel => channel.Retained).ThenBy(channel => channel.Id),
            "latest" => rows.OrderByDescending(channel => channel.Latest).ThenBy(channel => channel.Id),
            "name" => rows.OrderBy(channel => channel.Id),
            _ => rows.OrderByDescending(channel => channel.Retained).ThenByDescending(channel => channel.Lifetime).ThenBy(channel => channel.Id)
        };
    }

    public static bool ShowEmptySetup(DataChannelSetupSnapshot setup, DataChannelQuery query) =>
        setup.ChannelIds.Count == 0 && query.Channel is null && query.Group is null && query.Transport is null &&
        query.State is null && query.Evidence is null &&
        (query.Setup is null || query.Setup == setup.Id) &&
        (string.IsNullOrWhiteSpace(query.Search) ||
            new[] { setup.Id, setup.Owner, setup.ImplementationType }.Any(value => Contains(value, query.Search)));

    internal static bool Contains(string? value, string? query) =>
        value is not null && query is not null && value.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>One channel's local initialization, configured pipeline topology and shared-history evidence.</summary>
public sealed class ChannelEvidence
{
    internal IReadOnlyList<(long Sequence, DateTime Timestamp, string Type, string Message)> RetainedErrors { get; }

    public ChannelEvidence(DataChannelStatusInfo status, DataChannelExceptionSummaryItem summary, DataChannelSetupSnapshot? setup)
    {
        Status = status;
        Setup = setup;
        PipelineId = summary.PipelineId;
        Latest = summary.LatestException;
        RetainedErrors = summary.RetainedErrors;
        Initialization = DataChannelPresentation.Initialization(status);
        Configuration = status.Middlewares.Where(component => component.Stage == PipelineComponentStage.EndpointConfiguration)
            .OrderBy(component => component.Ordinal).ToArray();
        Transforms = status.Middlewares.Where(component => component.Stage == PipelineComponentStage.Transform)
            .OrderBy(component => component.Ordinal).ToArray();
        ToLocal = Transforms.Where(component => component.Direction == ChannelFlow.PeerToLocal).ToArray();
        ToPeer = Transforms.Where(component => component.Direction == ChannelFlow.LocalToPeer).ToArray();
        Tracks = status.Flow switch
        {
            ChannelFlow.PeerToLocal => [new(ConnectionDirection.Input, ToLocal)],
            ChannelFlow.LocalToPeer => [new(ConnectionDirection.Output, ToPeer)],
            ChannelFlow.Duplex => [new(ConnectionDirection.Input, ToLocal), new(ConnectionDirection.Output, ToPeer)],
            _ => [new(Direction, Transforms)]
        };
        CapturePoints = status.Middlewares.Where(component => component.CanDebugMessages).ToArray();
        var consumers = new[] { status.OuterEndpoint.InputStatus?.Progress, status.InnerEndpoint.InputStatus?.Progress }
            .OfType<InputDeliveryProgress>().ToArray();
        Blocked = consumers.SelectMany(progress => progress.BlockedPartitions).ToArray();
        CommitErrors = consumers.Select(progress => progress.LastCommitError).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        UncommittedRetry = consumers.Where(progress => progress.LastCommitError is not null).Sum(progress => (long)progress.UncommittedMessages);
        PausedByBackpressure = consumers.Sum(progress => (long)progress.BackpressurePausedPartitions);
        AssignedPartitions = consumers.Sum(progress => (long)progress.AssignedPartitions);
        UncommittedMessages = consumers.Sum(progress => (long)progress.UncommittedMessages);
    }

    public DataChannelStatusInfo Status { get; }
    public DataChannelSetupSnapshot? Setup { get; }
    public string PipelineId { get; }
    public DateTime? Latest { get; }
    public string Initialization { get; }
    public IReadOnlyList<PipelineComponentInfo> Configuration { get; }
    public IReadOnlyList<PipelineComponentInfo> Transforms { get; }
    public IReadOnlyList<PipelineComponentInfo> ToLocal { get; }
    public IReadOnlyList<PipelineComponentInfo> ToPeer { get; }
    internal IReadOnlyList<ChannelTrack> Tracks { get; }
    internal string Transport => DataChannelVisual.Transport(Status.OuterEndpoint);
    public IReadOnlyList<PipelineComponentInfo> CapturePoints { get; }
    public bool HasToLocal => Status.Flow is ChannelFlow.PeerToLocal or ChannelFlow.Duplex;
    public bool HasToPeer => Status.Flow is ChannelFlow.LocalToPeer or ChannelFlow.Duplex;
    public long? FilteredMessages => Transforms.Any(component => component.FilteredMessages.HasValue)
        ? Transforms.Sum(component => component.FilteredMessages.GetValueOrDefault())
        : null;
    public int ActiveCaptureCount => CapturePoints.Count(component => component.IsDebuggerActive);
    public IReadOnlyList<BlockedInputPartition> Blocked { get; }
    public IReadOnlyList<string> CommitErrors { get; }
    public long UncommittedRetry { get; }
    public long PausedByBackpressure { get; }
    public long AssignedPartitions { get; }
    public long UncommittedMessages { get; }
    public bool HasCommitRetry => CommitErrors.Count > 0;
    public bool HasBackpressure => PausedByBackpressure > 0;

    internal bool MatchesTransport(string transport) =>
        string.Equals(DataChannelVisual.Transport(Status.OuterEndpoint), transport, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(DataChannelVisual.Transport(Status.InnerEndpoint), transport, StringComparison.OrdinalIgnoreCase);
    public PipelineComponentInfo? Debugger => CapturePoints.FirstOrDefault(component => component.IsDebuggerActive) ??
        CapturePoints.FirstOrDefault();

    public PipelineComponentInfo? FindDebugger(string? key) => key is null
        ? Debugger
        : CapturePoints.FirstOrDefault(component => DataChannelVisual.MatchesKey(component, key));
    public ConnectionDirection? Direction => Status.Flow switch
    {
        ChannelFlow.PeerToLocal => ConnectionDirection.Input,
        ChannelFlow.LocalToPeer => ConnectionDirection.Output,
        ChannelFlow.Duplex => ConnectionDirection.InputAndOutput,
        _ => Status.OuterEndpoint.EndpointDirection
    };
    public string Id => Status.Id;
    public string? Group => string.IsNullOrEmpty(Status.GroupId) ? null : Status.GroupId;
    public int Retained => Status.ExceptionCount;
    public int Capacity => Status.MaxHistorySize;
    public int Lifetime => Status.TotalExceptionCount;
    public int Trimmed => Math.Max(0, Lifetime - Retained);
    public bool HistoricalOnly => Retained == 0 && Lifetime > 0;
    public bool NeedsAttention => Initialization == "Unavailable" || Blocked.Count > 0 || HasCommitRetry || Retained > 0 || HasBackpressure;
    public bool CanReinitialize => !Status.IsInitializing && (Setup is null ||
        Setup is { Mode: not ActivationMode.Disabled, State: DataChannelSetupState.Running or DataChannelSetupState.Failed });
    public int Rank => Initialization == "Unavailable" ? 0 : Blocked.Count > 0 ? 1 : HasCommitRetry ? 2 : Retained > 0 ? 3 :
        HasBackpressure ? 4 : Initialization == "Initializing" ? 5 : HistoricalOnly ? 6 : Initialization == "NotInitialized" ? 7 : 8;
    public bool IsRunningClean => Rank == 8;
    public MoVisualRole StandingRole => Rank switch
    {
        <= 3 => MoVisualRole.Error,
        4 or 6 => MoVisualRole.Warning,
        5 => MoVisualRole.Info,
        7 => MoVisualRole.Neutral,
        _ => MoVisualRole.Success
    };

    public bool MatchesEvidence(string? evidence) => evidence switch
    {
        "retained" => Retained > 0,
        "historical" => HistoricalOnly,
        "clean" => Lifetime == 0,
        "none" => Retained == 0,
        _ => true
    };

    public bool MatchesSearch(string? query, bool exceptions)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        if (DataChannelView.Contains(Id, query) || DataChannelView.Contains(Group, query)) return true;
        if (DataChannelView.Contains(PipelineId, query) || DataChannelView.Contains(Status.OuterEndpoint.TypeName, query)) return true;
        if (exceptions) return RetainedErrors.Any(entry => DataChannelView.Contains(entry.Type, query) ||
            DataChannelView.Contains(entry.Message, query));
        return DataChannelView.Contains(Setup?.Id, query) || DataChannelView.Contains(Setup?.Owner, query) ||
            DataChannelView.Contains(Setup?.ImplementationType, query) ||
            DataChannelView.Contains(Status.InnerEndpoint.TypeName, query) || DataChannelView.Contains(Status.OuterEndpoint.TypeName, query) ||
            Status.Middlewares.Any(component => DataChannelView.Contains(component.TypeName, query));
    }

    public static string BarWidth(long value, long capacity, int minimum) =>
        (value == 0 ? 0 : Math.Clamp(100d * value / Math.Max(1, capacity), minimum, 100))
        .ToString("0.##", CultureInfo.InvariantCulture) + "%";
}

internal sealed record ChannelTrack(ConnectionDirection? Direction, IReadOnlyList<PipelineComponentInfo> Steps)
{
    public string Role => Direction switch
    {
        ConnectionDirection.Input => "mo-vl-role--info",
        ConnectionDirection.Output => "mo-vl-role--primary",
        _ => "mo-vl-role--third"
    };
}

internal static partial class DataChannelVisual
{
    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])|(?<=[._:/-])")]
    private static partial Regex IdentifierBoundary();

    public static RenderFragment BreakableIdentifier(string identifier) => builder =>
    {
        foreach (var part in IdentifierBoundary().Split(identifier))
        {
            builder.OpenElement(0, "wbr");
            builder.CloseElement();
            builder.AddContent(1, part);
        }
    };

    public static string SelectionKey(PipelineComponentInfo component) => component.SlotKey ?? component.ComponentKey;

    public static bool MatchesKey(PipelineComponentInfo component, string? key) =>
        key is not null && (key == component.SlotKey || key == component.ComponentKey);

    public static string LocalName(ChannelEvidence channel) =>
        channel.Status.LocalContract?.ReceiverType ??
        (channel.Status.LocalContract is { IsApplication: true, SourceType: { } writerType }
            ? WriterName(writerType) : EndpointName(channel.Status.InnerEndpoint));

    public static string WriterName(string type) => $"Writer<{type}>";

    public static string StepKindKey(PipelineComponentInfo component) => component.IsFilter ? "Typed:Filter" :
        component.CanDebugMessages && component.Direction is not null ? "Typed:Capture" :
        $"Pipeline:ComponentKinds:{DataChannelPresentation.KindKey(component.Type)}";

    public static string StepKindRole(PipelineComponentInfo component) => component.IsFilter ? "mo-vl-role--warning" :
        component.CanDebugMessages ? "mo-vl-role--info" : "mo-vl-role--third";

    public static string StepCountKey(int count) => count == 1 ? "Typed:SingleStep" : "Typed:Steps";

    public static string TrackTitleKey(bool toLocal) => toLocal ? "Typed:ToLocalTitle" : "Typed:ToPeerTitle";

    public static string TrackNameKey(ChannelFlow? direction) =>
        direction == ChannelFlow.LocalToPeer ? "Design:Sheet:ToPeer" : "Design:Sheet:ToLocal";

    public static string FramingTitleKey(string? lifetime) => lifetime switch
    {
        "Connection" => "Typed:Framing:Connection",
        "PortOpen" => "Typed:Framing:PortOpen",
        "Datagram" => "Typed:Framing:Datagram",
        "ConsecutiveSender" => "Typed:Framing:ConsecutiveSender",
        _ => "Typed:Framing:Title"
    };

    public static string ShortOwner(string owner) => owner[(owner.LastIndexOf('.') + 1)..];
    public static string BuilderName(string type) => string.Join('.', type.Split('.').TakeLast(2));
    public static string EndpointName(PipelineComponentInfo endpoint) =>
        endpoint.Name.EndsWith("Endpoint", StringComparison.Ordinal) && endpoint.Name.Length > "Endpoint".Length
            ? endpoint.Name[..^"Endpoint".Length] : endpoint.Name;
    public static string Transport(PipelineComponentInfo endpoint) => endpoint.Transport?.Name ?? (endpoint.Name switch
    {
        "ActiveMqEndpoint" => "ActiveMQ",
        "TcpServerEndpoint" or "TcpClientEndpoint" => "TCP",
        "UdpEndpoint" => "UDP",
        "SerialPortEndpoint" => "Serial",
        _ => EndpointName(endpoint)
    });
    public static string TransportIcon(PipelineComponentInfo endpoint) => Transport(endpoint) switch
    {
        "Kafka" => MoIcons.Layers,
        "ActiveMQ" => MoIcons.Inbox,
        "TCP" or "Serial" => MoIcons.Cable,
        "UDP" => MoIcons.Radio,
        _ => MoIcons.Globe
    };
    public static string DirectionIcon(ConnectionDirection? direction) => direction switch
    {
        ConnectionDirection.Input => MoIcons.ArrowLeft,
        ConnectionDirection.Output => MoIcons.ArrowRight,
        ConnectionDirection.InputAndOutput => MoIcons.ArrowLeftRight,
        _ => MoIcons.Minus
    };
    public static MoVisualRole InitRole(string state) => state switch
    {
        "Initialized" => MoVisualRole.Success, "Initializing" => MoVisualRole.Info,
        "Unavailable" => MoVisualRole.Error, _ => MoVisualRole.Neutral
    };
    public static MoVisualRole SetupRole(DataChannelSetupState state) => state switch
    {
        DataChannelSetupState.Running => MoVisualRole.Success,
        DataChannelSetupState.Failed => MoVisualRole.Error,
        DataChannelSetupState.Held => MoVisualRole.Warning,
        DataChannelSetupState.Starting or DataChannelSetupState.Stopping => MoVisualRole.Info,
        _ => MoVisualRole.Neutral
    };
}
