using Microsoft.AspNetCore.WebUtilities;
using Monica.UI.Shared.Components.Visual;
using Monica.AI.KnowledgeBase.Models;

namespace Monica.AI.UI.Shared.Support;

internal static class KnowledgeRetrievalRoutes
{
    internal const string CORPUS = "/ai/knowledge-bases";
    internal const string QUEUE = "/ai/rag/manage";
    internal const string LAB = "/ai/rag/debug";
    internal const string CHUNKERS = "/ai/rag/chunkers";

    internal static string Collection(string id, string? returnRoute = null)
    {
        var path = $"{CORPUS}/{Uri.EscapeDataString(id)}";
        return returnRoute is null ? path : QueryHelpers.AddQueryString(path, "return", returnRoute);
    }

    internal static string SafeReturn(string? url) =>
        url is not null && new[] { CORPUS, QUEUE, LAB, CHUNKERS }.Any(route =>
            url == route || url.StartsWith(route + "?", StringComparison.Ordinal)) ? url : CORPUS;

    internal static string Indexing(string id) => QueryHelpers.AddQueryString(QUEUE, "kb", id);
    internal static string Retrieve(string id) => QueryHelpers.AddQueryString(LAB, "kbs", id);
    internal static string Inspect(string type, string id, string? document = null) =>
        document is null ? $"{type}:{id}" : $"{type}:{id}::{document}";

    internal static MoVisualRole Role(DocumentStatus status) => status switch
    {
        DocumentStatus.Done => MoVisualRole.Success,
        DocumentStatus.Indexing => MoVisualRole.Info,
        DocumentStatus.Pending => MoVisualRole.Warning,
        DocumentStatus.Error => MoVisualRole.Error,
        _ => MoVisualRole.Neutral
    };

    internal static MoVisualRole StandingRole(string standing) => standing switch
    {
        "attention" => MoVisualRole.Error,
        "indexing" => MoVisualRole.Info,
        "ready" => MoVisualRole.Success,
        _ => MoVisualRole.Neutral
    };

    internal static MoVisualRole VectorRole(string state) => state switch
    {
        "Present" => MoVisualRole.Success,
        "Missing" => MoVisualRole.Warning,
        "Unavailable" or "StoreError" => MoVisualRole.Error,
        _ => MoVisualRole.Neutral
    };

    internal static bool Matches(string? filter, params string?[] values) =>
        string.IsNullOrWhiteSpace(filter) || values.Any(v =>
            v?.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase) == true);
}
