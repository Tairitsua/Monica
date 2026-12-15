using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Monica.Core.Identity;

namespace Monica.UI.Hosting;

internal sealed class CircuitPrincipalAccessor(AuthenticationStateProvider authentication)
    : CircuitHandler, ICircuitPrincipalAccessor
{
    public bool IsInCircuit { get; private set; }

    public ClaimsPrincipal? Current
    {
        get
        {
            var state = authentication.GetAuthenticationStateAsync();
            return state.IsCompletedSuccessfully ? state.Result.User : null;
        }
    }

    public override Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        IsInCircuit = true;
        return Task.CompletedTask;
    }

    public override Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        IsInCircuit = false;
        return Task.CompletedTask;
    }

    public async ValueTask<ClaimsPrincipal> GetPrincipalAsync(CancellationToken cancellationToken = default)
        => (await authentication.GetAuthenticationStateAsync().WaitAsync(cancellationToken)).User;
}
