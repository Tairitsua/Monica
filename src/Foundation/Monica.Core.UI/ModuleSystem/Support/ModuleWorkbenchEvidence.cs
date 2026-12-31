using System.Collections.Immutable;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Models;
using Monica.UI.Shared.Components.Visual;

namespace Monica.Core.UI.ModuleSystem.Support;

internal sealed class ModuleWorkbenchEvidence(ImmutableArray<ModuleDiagnosticsModule> modules, ModuleDiagnosticsTopology topology)
{
    internal ModuleWorkbenchEvidence(ModuleDiagnosticsSnapshot snapshot) : this(snapshot.Modules, snapshot.Topology) { }

    internal int FailedModuleCount { get; } = modules.Count(module => module.ErrorCount > 0);

    internal ModuleDiagnosticsModule[] Active { get; } = modules.Where(module => module.IsActive).ToArray();

    internal KeyValuePair<ModuleOrigin, int>[] Origins { get; } = CountOrigins(modules);

    internal KeyValuePair<ModuleOrigin, int>[] ActiveOrigins { get; } =
        CountOrigins(modules.Where(module => module.IsActive));

    private static KeyValuePair<ModuleOrigin, int>[] CountOrigins(IEnumerable<ModuleDiagnosticsModule> source) =>
        source.CountBy(module => module.Origin).OrderBy(pair => pair.Key).ToArray();

    internal IReadOnlyDictionary<ModuleKey, ModuleDiagnosticsModule> Modules { get; } =
        modules.ToDictionary(module => module.ModuleKey);

    internal IReadOnlyDictionary<string, ModuleDiagnosticsModule> ById { get; } =
        modules.ToDictionary(module => module.ModuleKey.Id, StringComparer.Ordinal);

    private readonly ILookup<ModuleKey, ModuleKey> _requires =
        topology.Edges.ToLookup(edge => edge.SourceModule, edge => edge.TargetModule);

    private readonly ILookup<ModuleKey, ModuleKey> _dependents =
        topology.Edges.ToLookup(edge => edge.TargetModule, edge => edge.SourceModule);

    internal IEnumerable<ModuleDiagnosticsModule> Requires(ModuleKey key) =>
        _requires[key].Select(required => Modules[required]);

    internal IEnumerable<ModuleDiagnosticsModule> Dependents(ModuleKey key) =>
        _dependents[key].Select(dependent => Modules[dependent]);

    internal IReadOnlySet<ModuleKey> Upstream(ModuleKey key) => Traverse(key, id => _requires[id]);
    internal IReadOnlySet<ModuleKey> Downstream(ModuleKey key) => Traverse(key, id => _dependents[id]);

    internal IReadOnlySet<ModuleKey> Neighborhood(ModuleKey key, int hops) =>
        Traverse(key, id => _requires[id].Concat(_dependents[id]), hops);

    private HashSet<ModuleKey> Traverse(
        ModuleKey root, Func<ModuleKey, IEnumerable<ModuleKey>> adjacent, int maxDistance = int.MaxValue)
    {
        var visited = new HashSet<ModuleKey> { root };
        var pending = new Queue<(ModuleKey Key, int Distance)>();
        pending.Enqueue((root, 0));
        while (pending.TryDequeue(out var item))
        {
            if (item.Distance == maxDistance)
                continue;

            foreach (var next in adjacent(item.Key))
            {
                if (Modules[next].IsActive && visited.Add(next))
                    pending.Enqueue((next, item.Distance + 1));
            }
        }

        visited.Remove(root);
        return visited;
    }

    internal static double Cost(ModuleDiagnosticsModule module) =>
        module.SerialCallbackDurationMs + module.StartupWorkDurationMs;

    internal static double Duration(ModuleDiagnosticsTraceSpan span) =>
        Math.Max(0, span.EndedOffsetMs - span.StartedOffsetMs);

    internal static MoVisualRole CapabilityRole(string capability) => capability switch
    {
        "core" => MoVisualRole.Primary,
        "web" => MoVisualRole.Third,
        "ui" => MoVisualRole.Info,
        _ => MoVisualRole.Neutral
    };

    internal static string Capability(ModuleDiagnosticsModule module) =>
        module.IsUiModule ? "ui" : module.IsWebModule ? "web" : "core";

    internal static string Role(ModuleDiagnosticsModule module) =>
        (module.ErrorCount > 0 ? MoVisualRole.Error : CapabilityRole(Capability(module))).ToCssClass();

    internal static bool MatchesCapability(ModuleDiagnosticsModule module, string capability) => capability switch
    {
        "core" => !module.IsUiModule && !module.IsWebModule,
        "web" => module.IsWebModule,
        "ui" => module.IsUiModule,
        "webHost" => module.RequiresWebHost,
        _ => true
    };

    internal static MoVisualRole TimingRole(ModuleDiagnosticsTraceSpanKind kind) => kind switch
    {
        ModuleDiagnosticsTraceSpanKind.ModuleCallback => MoVisualRole.Primary,
        ModuleDiagnosticsTraceSpanKind.StartupWork => MoVisualRole.Info,
        ModuleDiagnosticsTraceSpanKind.StartupBarrier => MoVisualRole.Warning,
        _ => MoVisualRole.Third
    };

    internal static string Percent(double amount, double total) =>
        (total > 0 ? Math.Clamp(amount / total, 0, 1) : 0).ToString("0.###%", CultureInfo.InvariantCulture);

    internal static MoVisualRole FindingRole(ModuleDiagnosticFindingSeverity level) => level switch
    {
        ModuleDiagnosticFindingSeverity.Error => MoVisualRole.Error,
        ModuleDiagnosticFindingSeverity.Warning => MoVisualRole.Warning,
        _ => MoVisualRole.Info
    };

    internal static string Signed(double value) =>
        value > 0 ? $"+{ModuleDiagnosticsDisplay.Duration(value)}"
        : value < 0 ? $"−{ModuleDiagnosticsDisplay.Duration(-value)}"
        : ModuleDiagnosticsDisplay.Duration(0);

    internal static (string Value, string Unit) DisplayDuration(double milliseconds)
    {
        var parts = ModuleDiagnosticsDisplay.Duration(milliseconds).Split(' ', 2);
        return (parts[0], parts[1]);
    }

    internal static RenderFragment ValueMark(string text, MoVisualRole role = MoVisualRole.Primary, string? href = null) =>
        builder =>
        {
            builder.OpenComponent<MoValueMark>(0);
            builder.AddComponentParameter(1, nameof(MoValueMark.Role), role);
            builder.AddComponentParameter(2, nameof(MoValueMark.Href), href);
            builder.AddComponentParameter(3, nameof(MoValueMark.ChildContent), (RenderFragment)(content => content.AddContent(0, text)));
            builder.CloseComponent();
        };
}
