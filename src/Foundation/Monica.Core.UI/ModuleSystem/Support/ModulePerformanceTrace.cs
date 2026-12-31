using System.Globalization;
using Microsoft.Extensions.Localization;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.UI.Localization;
using Monica.UI.Shared.Components.Visual;
using static Monica.Core.UI.ModuleSystem.Support.ModuleWorkbenchEvidence;
using Kind = Monica.Core.Modularity.Diagnostics.Models.ModuleDiagnosticsTraceSpanKind;

namespace Monica.Core.UI.ModuleSystem.Support;

/// <summary>Shares the snapshot's localized intervals and baseline matches between the timeline and its ledger.</summary>
internal sealed class ModulePerformanceTrace
{
    internal ModulePerformanceTrace(ModuleDiagnosticsSnapshot snapshot, ModuleDiagnosticsComparison? comparison,
        IStringLocalizer<ModuleSystemResource> localizer)
    {
        Snapshot = snapshot;
        Comparison = comparison;
        var matches = comparison?.MatchSpans(snapshot);
        Spans = snapshot.TraceSpans.OrderBy(span => span.StartedOffsetMs).ThenBy(span => span.EndedOffsetMs)
            .Select(span => new ModulePerformanceSpan(span, ModuleDiagnosticsDisplay.TraceSpan(span, snapshot, localizer),
                matches?.GetValueOrDefault(span.SpanId))).ToArray();
        ById = Spans.ToDictionary(row => row.Span.SpanId, StringComparer.Ordinal);
        Kinds = Spans.Select(row => row.Span.Kind).Distinct().Order().ToArray();
        Work = Spans.Where(row => row.Span.Kind == Kind.StartupWork).OrderByDescending(row => row.Span.DurationMs).ToArray();
        Longest = Spans.Where(row => row.Span.Kind == Kind.ModuleCallback).MaxBy(row => row.Span.DurationMs);
        // Worker waits overlap. The barrier's elapsed interval is authoritative, never their sum.
        Blocking = snapshot.BlockingChain.GroupBy(segment => segment.BarrierSpanId)
            .Select(group =>
            {
                var barrier = ById.GetValueOrDefault(group.Key);
                return new BlockingGroup(barrier, barrier?.Span.DurationMs ?? group.Max(segment => segment.BlockingDurationMs),
                    group.OrderByDescending(segment => segment.BlockingDurationMs).ToArray());
            }).OrderByDescending(group => group.WaitMs).ToArray();

        var end = Math.Max(1, Math.Max(snapshot.Summary.TotalCompositionDurationMs, comparison?.Baseline.Summary.TotalCompositionDurationMs ?? 0));
        Full = new(0, Math.Max(end, Spans.Select(row => row.Span.EndedOffsetMs).DefaultIfEmpty().Max()));
    }

    internal ModuleDiagnosticsSnapshot Snapshot { get; }
    internal ModuleDiagnosticsComparison? Comparison { get; }
    internal ModulePerformanceSpan[] Spans { get; }
    internal IReadOnlyDictionary<string, ModulePerformanceSpan> ById { get; }
    internal Kind[] Kinds { get; }
    internal ModulePerformanceSpan[] Work { get; }
    internal ModulePerformanceSpan? Longest { get; }
    internal BlockingGroup[] Blocking { get; }
    internal ModuleTimelineWindow Full { get; }

    internal sealed record BlockingGroup(ModulePerformanceSpan? Barrier, double WaitMs, ModuleBlockingChainSegment[] Segments);

    internal ModulePerformanceSpan? Selection(ModuleWorkbenchRoute route)
    {
        if (route.Get("span") is { } id && ById.TryGetValue(id, out var selected)) return selected;
        if (route.Get("budget") == nameof(ModulePerformanceBudgetKind.ServiceRegistration)) return null;
        return Blocking.FirstOrDefault()?.Barrier ?? Longest ?? Spans.FirstOrDefault();
    }

    internal string? Filter(ModuleWorkbenchRoute route) =>
        route.Get("kind") is { } filter && Kinds.Any(kind => kind.ToString() == filter) ? filter : null;

    internal ModuleTimelineWindow Detail(ModuleWorkbenchRoute route, ModulePerformanceSpan? selected)
    {
        if (route.Get("zoom") == "full") return Full;
        if (ModuleTimelineWindow.TryOffset(route.Get("t0"), out var start)
            && ModuleTimelineWindow.TryOffset(route.Get("t1"), out var end)
            && end > start && start < Full.End && end > 0)
            return Full.Frame(Math.Max(0, start), Math.Min(Full.End, end));

        if (selected is not null && (route.Get("zoom") == "selection"
            || (route.Get("span") == selected.Span.SpanId && !selected.IsParallel && !selected.IsCommit)))
            return Full.Focus(selected.Span.StartedOffsetMs, selected.Span.EndedOffsetMs);

        var parallel = Spans.Where(row => row.IsParallel || row.IsCommit).ToArray();
        if (parallel.Length == 0) return Full;
        var first = parallel[0].Span.StartedOffsetMs;
        var last = parallel.Max(row => row.Span.EndedOffsetMs);
        var focus = Full.Focus(first, last);
        // Avoid pulling adjacent serial work into the initial parallel detail.
        var left = Spans.Where(row => row.Span.EndedOffsetMs <= first)
            .Select(row => row.Span.EndedOffsetMs).Append(focus.Start).Max();
        var right = Spans.Where(row => row.Span.StartedOffsetMs >= last)
            .Select(row => row.Span.StartedOffsetMs).Append(focus.End).Min();
        return right - left > 0.5 ? new(left, right) : focus;
    }

    internal static void Select(ModuleWorkbenchRoute route, ModulePerformanceSpan row, bool focus = true, string? panel = null)
    {
        route.Replace(("span", row.Span.SpanId), ("budget", null), ("panel", panel ?? route.Get("panel")),
            ("zoom", focus ? "selection" : null), ("t0", null), ("t1", null));
    }

    internal static MoVisualRole DeltaRole(double value) =>
        value > 0 ? MoVisualRole.Warning : value < 0 ? MoVisualRole.Success : MoVisualRole.Neutral;
}

internal sealed record ModulePerformanceSpan(ModuleDiagnosticsTraceSpan Span, ModuleDiagnosticsTraceDisplay Label,
    ModuleDiagnosticsExportTraceSpan? Ghost)
{
    internal bool IsParallel => Span.Kind is Kind.StartupWork or Kind.StartupBarrier;
    internal bool IsCommit => Span.CallbackKind == ModuleCallbackKind.StartupWorkCommit;
    internal bool IsDiscovery => Span.SystemStage is not null and not ModuleSystemStage.ApplicationConfiguration;
    internal MoVisualRole Role => Span.IsFailed ? MoVisualRole.Error : IsDiscovery ? MoVisualRole.Info : TimingRole(Span.Kind);
    internal double? Delta => Ghost is null ? null : Span.DurationMs - Math.Max(0, Ghost.EndedOffsetMs - Ghost.StartedOffsetMs);
}

internal readonly record struct ModuleTimelineWindow(double Start, double End)
{
    internal const double MIN_WIDTH = 0.05;
    internal double Width => End - Start;

    internal static bool TryOffset(string? text, out double offset) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out offset) && double.IsFinite(offset);

    internal ModuleTimelineWindow Focus(double start, double end) =>
        Zoom((start + end) / 2, Math.Max(0.5, end - start) * 1.14);

    internal ModuleTimelineWindow Frame(double start, double end) => Zoom((start + end) / 2, end - start);

    internal ModuleTimelineWindow Zoom(double center, double width)
    {
        var size = Math.Clamp(width, MIN_WIDTH, Width);
        var start = Math.Clamp(center - size / 2, Start, End - size);
        return new(start, start + size);
    }

    internal bool Intersects(double start, double end) => start == end
        ? start >= Start && start <= End
        : start < End && end > Start;

    internal double Position(double ms) => Math.Clamp((ms - Start) / Width, 0, 1);

    internal string Box(double start, double end) =>
        FormattableString.Invariant($"left:{Position(start) * 100:0.####}%;width:{(Position(end) - Position(start)) * 100:0.####}%");

    internal IEnumerable<TimelineLane> Lanes(ModulePerformanceSpan[] spans, bool overview)
    {
        var window = this;
        var visible = spans.Where(row => window.Intersects(row.Span.StartedOffsetMs, row.Span.EndedOffsetMs));
        foreach (var group in visible.GroupBy(row => overview && row.IsParallel ? Kind.StartupWork : row.Span.Kind)
                     .OrderBy(group => group.Key))
        {
            if (overview && group.Key == Kind.StartupWork)
            {
                yield return new(group.Key, [group.ToList()], true);
                continue;
            }

            var tracks = new List<List<ModulePerformanceSpan>>();
            foreach (var row in group)
            {
                var track = tracks.FirstOrDefault(items => items[^1].Span.EndedOffsetMs <= row.Span.StartedOffsetMs);
                if (track is null) tracks.Add([row]);
                else track.Add(row);
            }

            yield return new(group.Key, tracks, false);
        }
    }

    internal sealed record TimelineLane(Kind Kind, List<List<ModulePerformanceSpan>> Tracks, bool Compact);
}
