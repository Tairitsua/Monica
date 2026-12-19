using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Monica.UI.Hosting;
using Monica.UI.Shell.Support;

namespace Monica.DataChannel.UI.UIDataChannel.Support;

internal static class DataChannelBindings
{
    internal const string ModuleAsset = "_content/Monica.DataChannel.UI/js/data-channel-horizon.js";

    /// <summary>The handlers belong to the root element and require no interop on removal.</summary>
    internal static async Task AttachAsync(IJSRuntime js, UIBrowserLifetime lifetime, ElementReference root, string method)
    {
        try
        {
            await using var module = new JsModuleSession(js, $"./{ModuleAsset}", lifetime, JsModuleSession.DocumentResolver);
            await module.InvokeVoidAsync(method, root);
        }
        catch (JSDisconnectedException) { }
    }
}
