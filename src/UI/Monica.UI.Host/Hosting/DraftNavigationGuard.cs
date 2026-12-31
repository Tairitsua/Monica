using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;

namespace Monica.UI.Hosting;

// A layout and a modal editor can overlap. Both observe the same document's complete set of dirty regions.
internal sealed class DraftNavigationGuard(NavigationManager navigation, IJSRuntime js, UIBrowserLifetime lifetime, Monica.UI.Routing.UIDestinationNavigator? destinations = null)
{
    private int _owners;
    private IDisposable? _registration;
    private JsModuleSession _drafts = null!;
    private string? _destination;
    private Task<bool>? _confirmation;

    internal void Attach()
    {
        if (_owners++ != 0) return;
        _drafts = new JsModuleSession(js, "./_content/Monica.UI.Host/js/drafts.js", lifetime);
        _registration = navigation.RegisterLocationChangingHandler(BeforeNavigationAsync);
    }

    internal ValueTask DetachAsync()
    {
        if (--_owners != 0) return ValueTask.CompletedTask;
        _registration!.Dispose();
        _registration = null;
        _destination = null;
        _confirmation = null;
        return _drafts.DisposeAsync();
    }

    private async ValueTask BeforeNavigationAsync(LocationChangingContext context)
    {
        try
        {
            // A second click can replace the pending navigation while the browser is still confirming it.
            if (_confirmation is not { IsCompleted: false } || _destination != context.TargetLocation)
            {
                _destination = context.TargetLocation;
                _confirmation = _drafts.InvokeAsync<bool>("confirmDeparture", navigation.Uri, _destination).AsTask();
            }

            if (!await _confirmation)
            {
                context.PreventNavigation();
                destinations?.Cancel(context.TargetLocation);
            }
        }
        catch (OperationCanceledException)
        {
            // NavigationManager ignores cancellation. A missing confirmation must veto the visit explicitly.
            context.PreventNavigation();
        }
        catch (JSDisconnectedException)
        {
            context.PreventNavigation();
        }
    }
}
