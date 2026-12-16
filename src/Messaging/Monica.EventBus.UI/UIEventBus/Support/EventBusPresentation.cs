using Microsoft.Extensions.Localization;
using Monica.EventBus.Models;
using Monica.EventBus.UI.Localization;
using Monica.UI.Shared.Components.Visual;

namespace Monica.EventBus.UI.UIEventBus.Support;

internal static class EventBusPresentation
{
    internal static MoVisualRole RuntimeRole(TopicSubscriptionRuntimeState state) => state switch
    {
        TopicSubscriptionRuntimeState.Healthy => MoVisualRole.Success,
        TopicSubscriptionRuntimeState.Subscribing => MoVisualRole.Info,
        TopicSubscriptionRuntimeState.Recovering => MoVisualRole.Warning,
        TopicSubscriptionRuntimeState.Failed => MoVisualRole.Error,
        _ => MoVisualRole.Neutral
    };

    internal static string KeyText(string? key, IStringLocalizer<EventBusResource> localizer) => key switch
    {
        null => localizer["Services:Common:DefaultProviderKeyWithNoKey"].Value,
        "" => localizer["Workbench:EmptyKey"].Value,
        _ when string.IsNullOrWhiteSpace(key) => localizer["Workbench:WhitespaceKey", key.Length].Value,
        _ => key
    };

}
