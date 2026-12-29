using Microsoft.Extensions.Logging;
using Monica.Core.ObservableInstance.Models;
using Monica.UI.Shared.Components.Visual;
using Monica.UI.Icons;

namespace Monica.Core.UI.ObservableInstance.Models;

/// <summary>Projects one detached registry capture into resource and exception evidence for the workbench.</summary>
public sealed class ObservableEvidence
{
    internal ObservableEvidence(ObservableInstanceCapture capture, string? role, ExceptionWindow? unassigned = null)
    {
        Unassigned = unassigned;
        Capture = role is null ? capture : capture with
        {
            Instances = capture.Instances.Where(instance => instance.Resource.RoleId == role).ToArray()
        };
        Resources = Capture.Instances.Select(instance => new ResourceEvidence(instance))
            .OrderBy(item => item.Priority).ThenByDescending(item => item.Retained)
            .ThenByDescending(item => item.EvictedExceptions).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        ById = Resources.ToDictionary(item => item.Id, StringComparer.Ordinal);
        Groups = Resources.GroupBy(item => item.GroupKey).OrderByDescending(group => group.Count())
            .ThenBy(group => group.First().Group ?? "\uffff", StringComparer.OrdinalIgnoreCase).ToArray();
        Types = Resources.GroupBy(item => item.TypeKey).OrderByDescending(group => group.Count())
            .ThenBy(group => group.First().Snapshot.Resource.ResourceType.Name ?? "\uffff", StringComparer.OrdinalIgnoreCase).ToArray();
        Exceptions = (unassigned is null
            ? Resources.SelectMany(item => item.RetainedExceptions.Select(entry => new ExceptionRow(item, entry)))
            : unassigned.Entries.Select(entry => new ExceptionRow(null, entry)))
            .OrderByDescending(item => item.Entry.Timestamp).ThenBy(item => item.Source?.Id, StringComparer.Ordinal)
            .ThenByDescending(item => item.Entry.Sequence).ToArray();
        ExceptionTypes = Exceptions.GroupBy(item => item.Type).OrderByDescending(group => group.Count())
            .ThenBy(group => group.First().ShortType, StringComparer.OrdinalIgnoreCase).ToArray();
        Unhealthy = Resources.Where(item => item.Health is RuntimeResourceHealth.Unhealthy or RuntimeResourceHealth.Degraded).ToArray();
        SourceCount = Resources.Count(item => item.Retained > 0);
    }

    internal ExceptionWindow? Unassigned { get; }
    internal bool Incomplete => Unassigned?.Incomplete ?? Resources.Any(item => item.Snapshot.Window?.Incomplete == true);
    internal long Partial => Unassigned?.Partial ?? Resources.Sum(item => item.Snapshot.Window?.Partial ?? 0);
    internal long Evicted => Unassigned?.Evicted ?? Resources.Sum(item => item.EvictedExceptions);
    internal long Cleared => Unassigned?.Cleared ?? Resources.Sum(item => item.Snapshot.Window?.Cleared ?? 0);
    internal long Total => Unassigned?.Total ?? Capture.LifetimeExceptions;
    internal int Retained => Unassigned?.Retained ?? Capture.RetainedExceptions;
    internal ObservableInstanceCapture Capture { get; }
    internal DateTime ReadAt => Capture.ReadAt;
    internal ResourceEvidence[] Resources { get; }
    internal IReadOnlyDictionary<string, ResourceEvidence> ById { get; }
    internal IGrouping<string, ResourceEvidence>[] Groups { get; }
    internal IGrouping<string, ResourceEvidence>[] Types { get; }
    internal ExceptionRow[] Exceptions { get; }
    internal IGrouping<string, ExceptionRow>[] ExceptionTypes { get; }
    internal ResourceEvidence[] Unhealthy { get; }
    internal int SourceCount { get; }

    // Strip unauthorized stack text before constructing the directory and its full-text index.
    internal static ExceptionWindow? WithoutStacks(ExceptionWindow? window) =>
        window is not { Entries.Count: > 0 } ? window : window with
        {
            Entries = window.Entries.Select(entry => entry with { Details = string.Empty }).ToArray()
        };
}

internal sealed class ResourceEvidence(ObservableInstanceSnapshot snapshot)
{
    internal static readonly (RuntimeResourceHealth State, MoVisualRole Role)[] HealthFacets =
    [
        (RuntimeResourceHealth.Unhealthy, MoVisualRole.Error), (RuntimeResourceHealth.Degraded, MoVisualRole.Warning),
        (RuntimeResourceHealth.Initializing, MoVisualRole.Info), (RuntimeResourceHealth.Healthy, MoVisualRole.Success),
        (RuntimeResourceHealth.Unknown, MoVisualRole.Neutral)
    ];

    internal ObservableInstanceSnapshot Snapshot { get; } = snapshot;
    internal string Id => Snapshot.Identity.InstanceId;
    internal string Name => Snapshot.Resource.Name;
    internal string? Group => string.IsNullOrEmpty(Snapshot.Resource.GroupId) ? null : Snapshot.Resource.GroupId;
    internal string GroupKey => Group ?? "__none";
    internal string TypeKey => Snapshot.Resource.ResourceTypeName;
    internal RuntimeResourceHealth Health => Snapshot.Resource.Health;
    internal IReadOnlyList<ExceptionEvidence> RetainedExceptions => Snapshot.Window?.Entries ?? [];
    internal int Retained => Snapshot.Window?.Retained ?? 0;
    internal long EvictedExceptions => Snapshot.Window?.Evicted ?? 0;
    internal bool AtCapacity => Snapshot.Window is { } window && window.Retained >= window.Capacity;
    internal MoVisualRole HealthRole => Snapshot.Resource.Health switch
    {
        RuntimeResourceHealth.Degraded => MoVisualRole.Warning,
        RuntimeResourceHealth.Unhealthy => MoVisualRole.Error,
        RuntimeResourceHealth.Healthy => MoVisualRole.Success,
        RuntimeResourceHealth.Initializing => MoVisualRole.Info,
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

    internal static string Icon(RuntimeResourceHealth health) => health switch
    {
        RuntimeResourceHealth.Healthy => MoIcons.Success,
        RuntimeResourceHealth.Degraded => MoIcons.Warning,
        RuntimeResourceHealth.Unhealthy => MoIcons.Error,
        RuntimeResourceHealth.Initializing => MoIcons.Clock,
        _ => MoIcons.Help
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

internal sealed record ExceptionRow(ResourceEvidence? Source, ExceptionEvidence Entry)
{
    internal string Key => FormattableString.Invariant($"{Source?.Snapshot.Identity.RegistrationId ?? "unassigned"}.{Entry.Sequence}");
    internal string Type => Entry.TypeName;
    internal string ShortType => ObservableText.ShortType(Type);
    internal string Level => Entry.Level.ToString();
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
}
