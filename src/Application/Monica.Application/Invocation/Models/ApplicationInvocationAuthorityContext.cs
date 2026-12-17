using Monica.ApplicationModel.Models;

namespace Monica.Application.Invocation.Models;

/// <summary>Trusted declaration and positional inputs supplied to the product routing policy.</summary>
/// <remarks>Policies for remote-only operations must be declared on the contract.</remarks>
public sealed record ApplicationInvocationAuthorityContext(ApplicationOperationDefinition Operation, IReadOnlyList<object?> Arguments)
{
    /// <summary>Optionally enters product routing state around this local dispatch, after the authority decision.</summary>
    /// <remarks>The invoker disposes the lease after awaited execution, including cancellation and failure. Nested calls resolve their own policy.</remarks>
    public Func<Guid, IDisposable>? EnterLocalScope { get; set; }

    /// <summary>Optionally stamps the newly built remote message with trusted product transport metadata.</summary>
    /// <remarks>Do not change the destination, payload or caller identity. This is never invoked for local dispatch or a rejected transaction.</remarks>
    public Action<HttpRequestMessage>? ConfigureRemoteRequest { get; set; }
}

/// <summary>An explicit logical destination in a startup-configured HTTP provider scope.</summary>
/// <param name="AppId">The logical destination AppId, independently of its resolved network address.</param>
/// <param name="ProviderKey">An authority provider key, or null for the ordinary API provider.</param>
public sealed record ApplicationInvocationDestination(string AppId, string? ProviderKey = null);
