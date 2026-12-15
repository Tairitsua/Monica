using Monica.Core.Authorization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Monica.Modules;
using Monica.SignalR.Facades;
using Monica.SignalR.UI.Localization;
using Monica.SignalR.UI.UISignalR.Support;

namespace Monica.SignalR.UI.UISignalR.State;

/// <summary>
/// Creates page-owned SignalR debug state and its isolated browser session.
/// </summary>
public sealed class SignalRDebugPageStateFactory(
    IPermissionAuthorizer authorizer,
    IOptions<ModuleSignalRUIOption> options,
    SignalRFacade signalRFacade,
    IJSRuntime jsRuntime,
    SignalRInvocationArgumentParser argumentParser,
    SignalRDebugTestTokenService testTokenService,
    IStringLocalizer<SignalRResource> localizer)
{
    /// <summary>
    /// Creates a fresh state tree for one rendered debug page.
    /// </summary>
    public SignalRDebugPageState Create()
    {
        var jsClient = new SignalRDebugJsClient(jsRuntime, argumentParser, localizer);
        return new SignalRDebugPageState(authorizer, options, signalRFacade, jsClient, testTokenService);
    }
}
