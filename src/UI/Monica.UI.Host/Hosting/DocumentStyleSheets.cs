using System.Reflection;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.UI.Shell.Support;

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
            if (mixed)
                throw new InvalidOperationException(
                    $"Move entry project styles into a product or Console Razor class library before mixing documents: {files}.");
            styles[host.IsConsoleOnly ? UISurface.Console : UISurface.Product].Add(Metadata(entry, "Monica.UI.EntryBundle")!);
        }

        foreach (var assembly in catalog.GetAdditionalAssemblies())
        {
            if (Metadata(assembly, "Monica.UI.ScopedCss") is not { } bundle)
                continue;

            var surface = host.PageAssemblies.Contains(assembly) ? UISurface.Product : UISurface.Console;
            if (!styles[surface].Contains(bundle, StringComparer.Ordinal))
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

    private static string? Metadata(Assembly assembly, string key) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(item => item.Key == key)?.Value;
}
