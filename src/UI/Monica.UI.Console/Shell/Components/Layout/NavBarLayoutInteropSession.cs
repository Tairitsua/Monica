using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Monica.UI.Hosting;

namespace Monica.UI.Shell.Components.Layout;

/// <summary>Owns viewport measurements and desktop focus for one navigation bar.</summary>
internal sealed class NavBarLayoutInteropSession(
    IJSRuntime jsRuntime,
    NavBar callbackTarget,
    UIBrowserLifetime lifetime) : NavigationObserver<NavBar>(jsRuntime, callbackTarget, lifetime)
{
    internal Task InitializeAsync(
        ElementReference desktopNavigation,
        ElementReference measurementRail,
        int maximumVisibleCategories,
        int safetyMarginPixels)
        => Connected ? Task.CompletedTask : SerializeAsync(() => Connected
            ? ValueTask.CompletedTask
            : ConnectAsync("MoShell.createNavBarLayoutObserver",
                desktopNavigation, measurementRail, maximumVisibleCategories, safetyMarginPixels));

    internal Task FocusFirstAsync(ElementReference target)
        => SerializeAsync(() => Connected ? SendAsync("focusFirst", target) : ValueTask.CompletedTask);
}
