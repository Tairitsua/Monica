using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Monica.Core.Authorization.Exceptions;
using Monica.Core.Authorization.Models;
using Monica.Core.Execution;
using Monica.Core.Identity;

namespace Monica.Core.Authorization;

/// <summary>Authorizes non-MVC executions using the native combined policy and the current operation's caller.</summary>
public sealed class ExecutionAuthorizationBehavior<TInput, TResult>(
    ICallerPrincipalResolver caller,
    IAuthorizationPolicyProvider policies,
    IAuthorizationService authorization,
    IHttpContextAccessor http) : IExecutionBehavior<TInput, TResult>
{
    public async Task<TResult> ExecuteAsync(ExecutionContext<TInput> context, ExecutionDelegate<TResult> next)
    {
        var ct = context.CancellationToken;
        var descriptor = context.Descriptor;
        var data = ExecutionAuthorizationMetadata.GetAuthorizationData(descriptor.EntryMethod, descriptor.ComponentType);
        var principal = await caller.GetPrincipalAsync(ct);
        var policy = await AuthorizationPolicy.CombineAsync(policies, data);
        ct.ThrowIfCancellationRequested();
        var result = await authorization.AuthorizeAsync(principal, context.Target ?? (object?)context.Input, policy!);
        ct.ThrowIfCancellationRequested();
        if (result.Succeeded) return await next();
        if (principal.Identities.Any(i => i.IsAuthenticated) ||
            (result.Failure?.FailCalled == true && policy!.Requirements.Any(requirement =>
                requirement is PermissionPolicyCompiler.DeniedPermissionRequirement { Kind: PermissionRuleKind.Deny })))
            throw new AuthorizationException(AuthorizationException.ExceptionType.PermissionDenied);
        throw http.HttpContext?.Features.Get<AuthorizationException>()
              ?? new AuthorizationException(AuthorizationException.ExceptionType.NotLogin);
    }
}
