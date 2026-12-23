using Microsoft.Extensions.Localization;
using Monica.EventBus.UI.Localization;

namespace Monica.EventBus.UI.Support;

internal static class EventBusPresentation
{
    internal static string KeyText(string? key, IStringLocalizer<EventBusResource> localizer) => key switch
    {
        null => localizer["Services:Common:DefaultProviderKeyWithNoKey"].Value,
        "" => localizer["Workbench:EmptyKey"].Value,
        _ when string.IsNullOrWhiteSpace(key) => localizer["Workbench:WhitespaceKey", key.Length].Value,
        _ => key
    };
}
