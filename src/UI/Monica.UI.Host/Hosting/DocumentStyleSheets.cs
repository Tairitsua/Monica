using System.Reflection;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.UI.Routing;

namespace Monica.UI.Hosting;

/// <summary>Builds both document manifests once, after route registration has finished.</summary>
internal sealed class DocumentStyleSheets
{
    private readonly IReadOnlyDictionary<UISurface, List<string>> _styles;

    public DocumentStyleSheets(IOptions<ModuleUIHostOption> options, IPageCatalog catalog)
    {
        var host = options.Value;
        var styles = host.StyleSheets.ToDictionary(pair => pair.Key, pair => new List<string>(pair.Value));
        var mixed = host.ConsoleDocument is not null && !host.IsConsoleOnly;

        if (Assembly.GetEntryAssembly() is { } entry && Metadata(entry, "Monica.UI.EntryCss") is { } files)
        {
            var surface = ResolveEntrySurface(host, catalog, entry, files);
            var bundle = Metadata(entry, "Monica.UI.EntryBundle")!;
            if (styles.Any(pair => pair.Key != surface && pair.Value.Contains(bundle, StringComparer.Ordinal)))
                throw new InvalidOperationException(
                    $"Entry style '{bundle}' belongs to {surface}. Remove the conflicting AddStyleSheet registration.");
            if (!styles[surface].Contains(bundle, StringComparer.Ordinal))
                styles[surface].Add(bundle);
        }

        foreach (var assembly in catalog.GetAdditionalAssemblies())
        {
            if (Metadata(assembly, "Monica.UI.ScopedCss") is not { } bundle)
                continue;

            var surface = host.PageAssemblies.Contains(assembly) ? UISurface.Product : UISurface.Console;
            if (!styles[surface].Contains(bundle, StringComparer.Ordinal))
                styles[surface].Add(bundle);
        }

        foreach (var (surface, overlays) in host.Overlays)
        {
            foreach (var assembly in overlays.Select(component => component.Assembly).Distinct())
                if (Metadata(assembly, "Monica.UI.ScopedCss") is { } bundle &&
                    !styles[surface].Contains(bundle, StringComparer.Ordinal))
                    styles[surface].Add(bundle);
        }

        if (mixed)
        {
            foreach (var path in styles.Values.SelectMany(list => list))
                if (path.EndsWith(".styles.css", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Aggregate style '{path}' cannot be shared between two documents.");
        }
        _styles = styles;
    }

    internal IReadOnlyList<string> For(UISurface surface) => _styles[surface];

    internal static UISurface ResolveEntrySurface(ModuleUIHostOption host, IPageCatalog catalog, Assembly entry, string files)
    {
        var product = host.ConsoleDocument is null || host.PageAssemblies.Contains(entry)
            || (!host.IsConsoleOnly && host.DefaultLayout.Assembly == entry);
        var console = host.IsConsoleOnly || host.ConsoleDocument?.Assembly == entry
            || catalog.GetRegisteredPages().Any(page => page.ComponentType.Assembly == entry);

        if (product && console)
            throw new InvalidOperationException(
                $"Product and Console both use the entry assembly. Split its isolated styles into separate Razor libraries: {files}.");
        if (!product && !console)
            return host.EntryStyleSheetSurface ?? throw new InvalidOperationException(
                $"Set {nameof(host.EntryStyleSheetSurface)} to Product or Console to assign the entry project's isolated styles: {files}.");

        var owner = product ? UISurface.Product : UISurface.Console;
        if (host.EntryStyleSheetSurface is { } declared && declared != owner)
            throw new InvalidOperationException(
                $"{nameof(host.EntryStyleSheetSurface)} is {declared}, but {owner} owns the entry project's isolated styles: {files}.");
        return owner;
    }

    private static string? Metadata(Assembly assembly, string key) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(item => item.Key == key)?.Value;
}
