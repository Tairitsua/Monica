using System.Collections.Concurrent;
using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace Monica.AI.Services.Support;

/// <summary>Optional hint for priming a large tool catalog with the current domain.</summary>
public static class ChatToolHints
{
    /// <summary>Tool name prefix to prioritize for this request. Never changes authorization.</summary>
    public static AIChatRuntimeContextKey<string> Domain { get; } = new("monica.tools.domain");
}

/// <summary>One menu per turn, retained across approval. Only schemas for activated functions reach the model.</summary>
internal sealed class ChatToolMenu
{
    private const int PAGE_SIZE = 12;
    private readonly Dictionary<string, AIFunction> _catalog = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _active = new(StringComparer.Ordinal);

    internal bool Initialize(IReadOnlyList<AITool> tools, string? domain)
    {
        if (tools.Count <= 32) return false;
        foreach (var tool in tools.OfType<AIFunction>().OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            _catalog.Add(tool.Name, tool);
            if (_active.Count < PAGE_SIZE && !string.IsNullOrWhiteSpace(domain)
                && tool.Name.StartsWith(domain + "_", StringComparison.OrdinalIgnoreCase)) _active.TryAdd(tool.Name, 0);
        }
        return _catalog.Count > 0;
    }

    [Description("Find available functions by domain, name or purpose. Matching native functions become available on the next model request. Use one keyword and page from zero.")]
    internal object SearchTools(string keyword, int page = 0)
    {
        var matches = _catalog.Values.Where(t => t.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || t.Description.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            .Skip(Math.Clamp(page, 0, _catalog.Count / PAGE_SIZE) * PAGE_SIZE).Take(PAGE_SIZE + 1).ToArray();
        var items = matches.Take(PAGE_SIZE).Select(t => new { t.Name, t.Description }).ToArray();
        foreach (var item in items) _active.TryAdd(item.Name, 0);
        return new { items, more = matches.Length > PAGE_SIZE };
    }

    internal void SelectSchemas(ChatOptions options)
    {
        if (options.Tools is not { } tools) return;
        // The SDK dispatches by name. Validate the merged set, including dynamic providers,
        // before hiding inactive schemas or allowing a name to identify an approval.
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var function in tools.OfType<AIFunction>())
            if (!names.Add(function.Name))
                throw new InvalidOperationException($"Duplicate chat function '{function.Name}'.");
        if (_catalog.Count > 0)
            options.Tools = tools.Where(t => !_catalog.ContainsKey(t.Name) || _active.ContainsKey(t.Name)).ToList();
    }
}
