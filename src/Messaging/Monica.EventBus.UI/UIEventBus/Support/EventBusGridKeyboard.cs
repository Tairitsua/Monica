using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Monica.UI.Shell.Support;

namespace Monica.EventBus.UI.UIEventBus.Support;

/// <summary>Attaches one keyboard handler owned by the grid element for its entire DOM lifetime.</summary>
internal static class EventBusGridKeyboard
{
    internal const string ModuleAsset = "_content/Monica.EventBus.UI/js/event-bus-matrix.js";

    internal static async Task AttachAsync(IJSRuntime js, ElementReference grid, bool wrap)
    {
        try
        {
            await using var module = await js.InvokeAsync<IJSObjectReference>(JsModuleSession.DocumentResolver, $"./{ModuleAsset}");
            await module.InvokeVoidAsync("attach", grid, wrap);
        }
        catch (JSDisconnectedException) { }
    }
}
