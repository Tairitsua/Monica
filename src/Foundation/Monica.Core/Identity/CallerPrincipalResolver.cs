using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Monica.Core.Identity;

/// <summary>Optional scoped bridge to the active interactive circuit. HTTP and prerender scopes remain inactive.</summary>
public interface ICircuitPrincipalAccessor
{
    /// <summary>True between interactive circuit open and close, including disconnected intervals.</summary>
    bool IsInCircuit { get; }

    /// <summary>The immediately available caller, or null while authentication is pending.</summary>
    ClaimsPrincipal? Current { get; }

    ValueTask<ClaimsPrincipal> GetPrincipalAsync(CancellationToken cancellationToken = default);
}

/// <summary>Resolves the explicit operation, active circuit, HTTP caller or an anonymous principal in that order.</summary>
public interface ICallerPrincipalResolver
{
    /// <summary>Current synchronous view. A pending interactive identity is anonymous until resolved.</summary>
    ClaimsPrincipal Principal { get; }

    /// <summary>Reads the live caller, awaiting interactive authentication when necessary.</summary>
    ValueTask<ClaimsPrincipal> GetPrincipalAsync(CancellationToken cancellationToken = default);
}

internal sealed class CallerPrincipalResolver(CallerPrincipalScope scope, IHttpContextAccessor http,
    ICircuitPrincipalAccessor? circuit = null) : ICallerPrincipalResolver
{
    public ClaimsPrincipal Principal => scope.Current ??
        (circuit is { IsInCircuit: true } ? circuit.Current : http.HttpContext?.User) ??
        new ClaimsPrincipal(new ClaimsIdentity());

    public ValueTask<ClaimsPrincipal> GetPrincipalAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (scope.Current is { } principal) return ValueTask.FromResult(principal);
        if (circuit is { IsInCircuit: true }) return circuit.GetPrincipalAsync(cancellationToken);
        return ValueTask.FromResult(http.HttpContext?.User ?? new ClaimsPrincipal(new ClaimsIdentity()));
    }
}

/// <summary>Registers shared caller resolution independently of JWT and HTTP middleware.</summary>
public static class CallerIdentityExtensions
{
    public static void AddCallerIdentity(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.TryAddSingleton<CallerPrincipalScope>();
        services.TryAddScoped<ICallerPrincipalResolver, CallerPrincipalResolver>();
    }
}
