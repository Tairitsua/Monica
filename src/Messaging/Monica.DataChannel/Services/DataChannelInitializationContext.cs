using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Monica.Core.Identity;

namespace Monica.DataChannel.Services;

/// <summary>Identifies the host startup or the operator behind the current DataChannel initialization.</summary>
/// <remarks>
/// Registered once per host. Capture <see cref="Current"/> in the endpoint's InitAsync before detaching finite
/// startup work. The context is cleared when initialization returns, including in inherited execution contexts.
/// Direct calls outside the hosted initializer and management facade have no implicit initiator.
/// </remarks>
public sealed class DataChannelInitializationContext(CallerPrincipalScope callers, IHttpContextAccessor http)
{
    private readonly AsyncLocal<Frame?> _current = new();

    /// <summary>Gets the initiator during initialization. Do not retain it in a long-running processor.</summary>
    public DataChannelInitiator? Current => _current.Value?.Initiator;

    internal IDisposable BeginAutomatic() => Begin(callers.Current ?? http.HttpContext?.User);
    internal IDisposable BeginManual(ClaimsPrincipal principal) => Begin(principal);

    private IDisposable Begin(ClaimsPrincipal? principal)
    {
        var frame = new Frame(this, _current.Value, new DataChannelInitiator(callers, principal));
        _current.Value = frame;
        return frame;
    }

    private sealed class Frame(DataChannelInitializationContext owner, Frame? parent, DataChannelInitiator initiator)
        : IDisposable
    {
        internal DataChannelInitiator? Initiator { get; private set; } = initiator;

        public void Dispose()
        {
            Initiator = null;
            owner._current.Value = parent;
        }
    }
}

/// <summary>One bounded initialization's origin. No identity is installed automatically on channel workers.</summary>
public sealed class DataChannelInitiator
{
    private readonly CallerPrincipalScope _callers;
    private readonly ClaimsPrincipal? _operator;

    internal DataChannelInitiator(CallerPrincipalScope callers, ClaimsPrincipal? principal)
    {
        _callers = callers;
        _operator = principal is null ? null : new ClaimsPrincipal(principal.Identities.Select(identity => identity.Clone()));
    }

    /// <summary>True only for host initialization without an existing caller. Explicit anonymous users are operators.</summary>
    public bool IsAutomatic => _operator is null;

    /// <summary>Restores the operator for a finite startup action, or returns null for automatic initialization.</summary>
    public IDisposable? UseOperator() => _operator is null ? null : _callers.Use(_operator);
}
