using System.Runtime;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;
using Monica.Profiling.UI.Localization;
using Monica.Profiling.MemoryDiagnostics.Models;

namespace Monica.Profiling.UI.MemoryDiagnostics.Support;

internal static class MemoryAnalysisEvidence
{
    private static readonly JsonSerializerOptions JSON_OPTIONS = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<GCLatencyMode>() }
    };

    public static string ToJson(MemorySnapshot snapshot) => JsonSerializer.Serialize(snapshot, JSON_OPTIONS);

    public static string Route(NavigationManager navigation, string? target, string? tab = null) =>
        navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            ["inspect"] = target,
            ["tab"] = target is null ? null : tab ?? (target == "raw" ? "raw" : "focus")
        });

    public static string Generation(IStringLocalizer<MemoryAnalysisResource> text, int generation) => generation switch
    {
        3 => text["Gc:Generations:Names:Loh"],
        4 => text["Gc:Generations:Names:Poh"],
        _ => text["Common:Generation", generation]
    };

    public static string Latency(IStringLocalizer<MemoryAnalysisResource> text, GCLatencyMode mode) => mode switch
    {
        GCLatencyMode.Batch => text["Overview:Configuration:LatencyModes:Batch"],
        GCLatencyMode.Interactive => text["Overview:Configuration:LatencyModes:Interactive"],
        GCLatencyMode.LowLatency => text["Overview:Configuration:LatencyModes:LowLatency"],
        GCLatencyMode.SustainedLowLatency => text["Overview:Configuration:LatencyModes:SustainedLowLatency"],
        GCLatencyMode.NoGCRegion => text["Overview:Configuration:LatencyModes:NoGCRegion"],
        _ => text["Common:Unknown"]
    };

    public static string Policy(IStringLocalizer<MemoryAnalysisResource> text, bool serverGc) =>
        serverGc ? text["Overview:Configuration:ServerGc"] : text["Overview:Configuration:WorkstationGc"];
}
