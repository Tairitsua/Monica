using System.Globalization;
using Microsoft.Extensions.Localization;
using Monica.DataChannel.UI.Localization;
using Monica.DataChannel.Models;
using Monica.UI.Icons;
using Monica.UI.Shared.Components.Visual;

namespace Monica.DataChannel.UI.UIDataChannel.Support;

/// <summary>Formats captured DataChannel evidence without reading live host state.</summary>
internal static class DataChannelPresentation
{
    public static string Initialization(DataChannelStatusInfo channel) => channel switch
    {
        { IsInitializing: true } => "Initializing",
        { IsNotAvailable: true } => "Unavailable",
        { IsInitialized: true } => "Initialized",
        _ => "NotInitialized"
    };
    public static MoVisualRole InitializationRole(DataChannelStatusInfo channel) => Initialization(channel) switch
    {
        "Initializing" => MoVisualRole.Info, "Unavailable" => MoVisualRole.Error,
        "Initialized" => MoVisualRole.Success, _ => MoVisualRole.Neutral
    };
    public static string InitializationIcon(DataChannelStatusInfo channel) => Initialization(channel) switch
    {
        "Initializing" => MoIcons.Refresh,
        "Unavailable" => MoIcons.Error,
        "Initialized" => MoIcons.Success,
        _ => MoIcons.Circle
    };
    public static string KindKey(PipelineComponentKind kind) => kind switch
    {
        PipelineComponentKind.Endpoint => "Endpoint",
        PipelineComponentKind.TransformMiddleware => "Transform",
        PipelineComponentKind.MonitorMiddleware => "Monitor",
        PipelineComponentKind.EndpointMiddleware => "EndpointMiddleware",
        PipelineComponentKind.InfoDisplayMiddleware => "Information",
        PipelineComponentKind.BaseMiddleware => "Base", _ => "Unknown"
    };
    public static string Group(string? groupId, IStringLocalizer<DataChannelResource> localizer) =>
        string.IsNullOrEmpty(groupId) ? localizer["Workbench:Ungrouped"].Value : groupId;

    public static string FailurePolicy(PartitionedInputStatus input, IStringLocalizer<DataChannelResource> localizer)
    {
        var action = input.Disposition switch
        {
            InputFailureDisposition.Block => localizer["KafkaInput:Block"].Value,
            InputFailureDisposition.DeadLetter => localizer["KafkaInput:DeadLetter"].Value,
            InputFailureDisposition.LogAndSkip => localizer["KafkaInput:LogAndSkip"].Value,
            _ => input.Disposition.ToString()
        };
        return input.MaxAttempts == 1
            ? localizer["KafkaInput:AfterOneFailure", action].Value
            : localizer["KafkaInput:AfterFailures", action, input.MaxAttempts].Value;
    }
}
