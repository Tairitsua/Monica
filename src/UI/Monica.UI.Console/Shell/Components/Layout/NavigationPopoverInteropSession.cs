using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Monica.UI.Hosting;

namespace Monica.UI.Shell.Components.Layout;

/// <summary>Owns one navigation menu's pointer observer and publishes its rendered state.</summary>
internal sealed class NavigationPopoverInteropSession(
    IJSRuntime jsRuntime,
    NavigationPopover callbackTarget,
    UIBrowserLifetime lifetime) : NavigationObserver<NavigationPopover>(jsRuntime, callbackTarget, lifetime)
{
    private (bool HoverEnabled, long Version)? _closed;

    internal Task SynchronizeAsync(
        ElementReference activator,
        string popupId,
        bool enabled,
        bool open,
        bool openedByHover,
        bool focusFirst,
        bool restoreFocus,
        long pointerVersion)
        => SerializeAsync(async () =>
        {
            // A parent rerender need not contact the browser for every unchanged, closed category.
            if (!open && !restoreFocus && _closed == (enabled, pointerVersion))
                return;

            if (!Connected)
                await ConnectAsync("MoShell.createNavigationPopoverObserver", activator, popupId,
                    enabled, open, openedByHover, focusFirst, restoreFocus, pointerVersion);
            else
                await SendAsync("synchronize", enabled, open, openedByHover, focusFirst, restoreFocus, pointerVersion);

            _closed = open ? null : (enabled, pointerVersion);
        });
}
