using Monica.Core.Results;

namespace Monica.Core.Authorization.Models;

/// <summary>Classifies a permission decision independently of transport.</summary>
public enum PermissionFailureKind { None, Unauthenticated, Forbidden }

/// <summary>UI presentation only. RequiresResource never grants access.</summary>
public enum PermissionAvailability { Allowed, Denied, RequiresResource }

/// <summary>The outcome of one check. ReasonCode is a safe message key, never a requirement or policy description.</summary>
public readonly record struct PermissionDecision(bool IsAllowed, PermissionFailureKind FailureKind, string? ReasonCode)
{
    /// <summary>Projects a denial to a safe response, keeping host diagnostics out of the payload.</summary>
    public Result ToFailure() => FailureKind switch
    {
        PermissionFailureKind.Unauthenticated => Result.Failure("Authentication required.", ResultStatus.Unauthorized),
        PermissionFailureKind.Forbidden => Result.Failure("Access denied.", ResultStatus.Forbidden),
        _ => throw new InvalidOperationException("An allowed decision cannot be projected as a failure.")
    };

    /// <summary>Projects a denial to a typed response.</summary>
    public Result<T> ToFailure<T>() => Result.FromFailure<T>(ToFailure());
}
