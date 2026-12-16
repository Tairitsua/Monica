using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Monica.DataChannel.UI.UIDataChannel.Support;

internal static class DataChannelBindings
{
    internal const string ModulePath = "./_content/Monica.DataChannel.UI/js/data-channel-horizon.js";

    /// <summary>The handlers belong to the root element and require no interop on removal.</summary>
    internal static async Task AttachAsync(IJSRuntime js, ElementReference root, string method)
    {
        try
        {
            await using var module = await js.InvokeAsync<IJSObjectReference>("import", ModulePath);
            await module.InvokeVoidAsync(method, root);
        }
        catch (JSDisconnectedException) { }
    }
}
