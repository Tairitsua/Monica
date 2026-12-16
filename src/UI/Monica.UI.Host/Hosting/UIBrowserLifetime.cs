using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.Extensions.Options;

namespace Monica.UI.Hosting;

/// <summary>
/// Signals permanent retirement of the Interactive Server circuit. Registered per scope by AddUIHost.
/// A temporary transport interruption leaves the token live so a reconnect can finish pending work.
/// </summary>
public sealed class UIBrowserLifetime : CircuitHandler, IDisposable
{
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TimeSpan _timeout;

    /// <summary>Uses the host's configured JS interop timeout for each browser call.</summary>
    public UIBrowserLifetime(IOptions<CircuitOptions> options)
    {
        _timeout = options.Value.JSInteropDefaultCallTimeout;
        Closed = _shutdown.Token;
    }

    /// <summary>Cancelled on circuit closure, before component and scoped service disposal.</summary>
    public CancellationToken Closed { get; }

    /// <summary>Starts one JS invocation bounded by permanent circuit closure and the configured interop timeout.</summary>
    /// <returns>A source owned by the caller. Pass its token to the invocation and dispose it when that call finishes.</returns>
    /// <remarks>Leave the source active across a temporary transport interruption. Each call needs a fresh timeout.</remarks>
    public CancellationTokenSource StartCall()
    {
        // Supplying a token to IJSRuntime replaces its default timeout.
        var call = CancellationTokenSource.CreateLinkedTokenSource(Closed);
        call.CancelAfter(_timeout);
        return call;
    }

    /// <inheritdoc />
    public override Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        _shutdown.Cancel();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => _shutdown.Dispose();
}
