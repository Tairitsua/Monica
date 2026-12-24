using Microsoft.Extensions.Logging;
using Monica.Core.ObservableInstance.Models;
using Monica.UI.Shared.Components.Visual;

namespace Monica.Core.UI.ObservableInstance.Models;

/// <summary>Projects one detached registry capture into resource and exception evidence for the workbench.</summary>
public sealed class ObservableEvidence
{
    internal ObservableEvidence(ObservableInstanceCapture capture)
    {
        Capture = capture;
        Resources = capture.Instances.Select(instance => new ResourceEvidence(instance))
            .OrderBy(item => item.Priority).ThenByDescending(item => item.Retained)
            .ThenByDescending(item => item.EvictedExceptions).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        ById = Resources.ToDictionary(item => item.Id, StringComparer.Ordinal);
        Groups = Resources.GroupBy(item => item.GroupKey).OrderByDescending(group => group.Count())
            .ThenBy(group => group.First().Group ?? "\uffff", StringComparer.OrdinalIgnoreCase).ToArray();
        Types = Resources.GroupBy(item => item.TypeKey).OrderByDescending(group => group.Count())
            .ThenBy(group => group.First().Snapshot.Resource.ResourceType.Name ?? "\uffff", StringComparer.OrdinalIgnoreCase).ToArray();
        Exceptions = Resources.SelectMany(item => item.RetainedExceptions.Select(entry => new ExceptionRow(item, entry)))
            .OrderByDescending(item => item.Entry.Timestamp).ThenBy(item => item.Source.Id, StringComparer.Ordinal)
            .ThenByDescending(item => item.Entry.Sequence).ToArray();
        ExceptionTypes = Exceptions.GroupBy(item => item.Type).OrderByDescending(group => group.Count())
            .ThenBy(group => group.First().ShortType, StringComparer.OrdinalIgnoreCase).ToArray();
        Bursts = FindBursts(Exceptions);
        Unhealthy = Resources.Where(item => item.Health is RuntimeResourceHealth.Unhealthy or RuntimeResourceHealth.Degraded).ToArray();
        WithEvidence = Resources.Where(item => item.Standing == "withEvidence").ToArray();
        Evicted = Resources.Where(item => item.EvictedExceptions > 0).ToArray();
        ReviewCount = Resources.Count(item => item.NeedsReview);
        SourceCount = Resources.Count(item => item.Retained > 0);
    }

    internal ObservableInstanceCapture Capture { get; }
    internal DateTime ReadAt => Capture.ReadAt;
    internal DateTime StartAt => Resources.Length == 0 ? ReadAt : Resources.Min(item => item.Snapshot.Resource.RegisteredAt);
    internal ResourceEvidence[] Resources { get; }
    internal IReadOnlyDictionary<string, ResourceEvidence> ById { get; }
    internal IGrouping<string, ResourceEvidence>[] Groups { get; }
    internal IGrouping<string, ResourceEvidence>[] Types { get; }
    internal ExceptionRow[] Exceptions { get; }
    internal IGrouping<string, ExceptionRow>[] ExceptionTypes { get; }
    internal ResourceEvidence[] Unhealthy { get; }
    internal ResourceEvidence[] WithEvidence { get; }
    internal ResourceEvidence[] Evicted { get; }
    internal int ReviewCount { get; }
    internal int SourceCount { get; }
    internal long EvictedExceptions => Resources.Sum(item => item.EvictedExceptions);
    internal IReadOnlyList<ExceptionBurst> Bursts { get; }

    private static ExceptionBurst[] FindBursts(ExceptionRow[] exceptions)
    {
        var bursts = new List<ExceptionBurst>();
        var ordered = exceptions.OrderBy(item => item.Entry.Timestamp).ToArray();
        for (var start = 0; start < ordered.Length;)
        {
            var end = start + 1;
            while (end < ordered.Length && ordered[end].Entry.Timestamp - ordered[start].Entry.Timestamp <= TimeSpan.FromSeconds(30))
                end++;

            var entries = ordered[start..end];
            var resources = entries.Select(item => item.Source).DistinctBy(item => item.Id).ToArray();
            if (resources.Length >= 2)
            {
                bursts.Add(new ExceptionBurst(entries, resources));
                start = end;
            }
            else
            {
                // A late record from this resource may still correlate with another registration.
                start++;
            }
        }

        return bursts.OrderByDescending(burst => burst.Resources.Length).ThenByDescending(burst => burst.Entries.Length)
            .ThenByDescending(burst => burst.End).ToArray();
    }
}

internal sealed class ResourceEvidence(ObservableInstanceSnapshot snapshot)
{
    internal ObservableInstanceSnapshot Snapshot { get; } = snapshot;
    internal string Id => Snapshot.Identity.InstanceId;
    internal string Name => Snapshot.Resource.Name;
    internal string? Group => string.IsNullOrEmpty(Snapshot.Resource.GroupId) ? null : Snapshot.Resource.GroupId;
    internal string GroupKey => Group is { } group ? $"group:{group}" : "ungrouped";
    internal string TypeKey => Snapshot.Resource.ResourceType.FullName is { } type ? $"type:{type}" : "untyped";
    internal RuntimeResourceHealth Health => Snapshot.Resource.Health;
    internal IReadOnlyList<ExceptionEvidence> RetainedExceptions => Snapshot.Window?.Entries ?? [];
    internal int Retained => Snapshot.Window?.Retained ?? 0;
    internal long EvictedExceptions => Snapshot.Window?.Evicted ?? 0;
    internal bool AtCapacity => Snapshot.Window is { } window && window.Retained >= window.Capacity;
    internal bool NeedsReview => Health is RuntimeResourceHealth.Unhealthy or RuntimeResourceHealth.Degraded || Retained > 0 || EvictedExceptions > 0 || Snapshot.Window?.Incomplete == true;
    internal long? LatestException => Retained > 0 ? Snapshot.Window?.Total : null;
    internal MoVisualRole HealthRole => Snapshot.Resource.Health switch
    {
        RuntimeResourceHealth.Degraded => MoVisualRole.Warning,
        RuntimeResourceHealth.Unhealthy => MoVisualRole.Error,
        RuntimeResourceHealth.Healthy => MoVisualRole.Success,
        _ => MoVisualRole.Neutral
    };

    internal int Priority => Snapshot.Resource.Health switch
    {
        RuntimeResourceHealth.Unhealthy => 1,
        RuntimeResourceHealth.Degraded => 2,
        _ when Retained > 0 => 3,
        _ when EvictedExceptions > 0 => 4,
        _ when Health == RuntimeResourceHealth.Unknown => 5,
        _ => 6
    };

    internal string Standing => Priority switch
    {
        0 => "critical",
        1 => "error",
        2 => "warning",
        3 => "withEvidence",
        4 => "evicted",
        5 => "unknown",
        _ => "healthy"
    };

    internal MoVisualRole StandingRole => Priority switch
    {
        0 or 1 or 3 => MoVisualRole.Error,
        2 or 4 => MoVisualRole.Warning,
        5 => MoVisualRole.Neutral,
        _ => MoVisualRole.Success
    };

    internal bool MatchesText(string search) => ObservableText.Contains(search, Id, Name, Snapshot.Resource.ResourceType.FullName,
        Snapshot.Resource.InstanceKey, Group, Snapshot.Resource.State, Snapshot.Resource.RoleId, Snapshot.Identity.RegistrationId);

    internal static MoVisualRole LevelRole(LogLevel? level) => level switch
    {
        LogLevel.Critical or LogLevel.Error => MoVisualRole.Error,
        LogLevel.Warning => MoVisualRole.Warning,
        LogLevel.Information => MoVisualRole.Info,
        LogLevel.Debug or LogLevel.Trace => MoVisualRole.Secondary,
        _ => MoVisualRole.Neutral
    };
}

internal sealed record ExceptionRow(ResourceEvidence Source, ExceptionEvidence Entry)
{
    internal ExceptionEvidence Exception => Entry;
    internal string Type => Exception.TypeName;
    internal string ShortType => ObservableText.ShortType(Type);
    internal string Level => Entry.Level.ToString();
}

internal sealed record ExceptionBurst(ExceptionRow[] Entries, ResourceEvidence[] Resources)
{
    internal DateTime Start => Entries[0].Entry.Timestamp;
    internal DateTime End => Entries[^1].Entry.Timestamp;
    internal DateTime Center => Start + (End - Start) / 2;
}

internal static class ObservableText
{
    internal static string ShortType(string type)
    {
        // A dot in a generic argument is not the enclosing type's namespace delimiter.
        var argument = type.IndexOf('<');
        var end = argument < 0 ? type.Length : argument;
        var dot = end == 0 ? -1 : type.LastIndexOf('.', end - 1);
        return type[(dot + 1)..];
    }

    internal static bool Contains(string search, params string?[] fields) =>
        fields.Any(field => field?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);

    internal static string Preview(string text, int limit)
    {
        var end = text.AsSpan().IndexOfAny('\r', '\n');
        var length = end < 0 ? text.Length : end;
        return text[..Math.Min(length, limit)];
    }
}
