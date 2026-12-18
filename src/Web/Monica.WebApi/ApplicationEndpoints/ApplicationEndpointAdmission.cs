using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Core.ApplicationRoles;
using Monica.Core.Results;
using Monica.Core.Results.Services;

namespace Monica.WebApi.ApplicationEndpoints;

internal static class ApplicationEndpointAdmission
{
    public static async Task InvokeAsync(HttpContext context, RequestDelegate next, IApplicationModel model,
        IRoleHealthStateProvider health)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<ApplicationOperationEndpointMetadata>() is not { } endpoint)
        {
            await next(context);
            return;
        }

        var operation = endpoint.Operation;
        var roleId = operation.RoleId;
        var internalRpc = endpoint.Binding == operation.InternalRpcBinding;
        Activity.Current?.SetTag("monica.operation.id", operation.OperationId);
        Activity.Current?.SetTag("monica.transport", internalRpc ? "internal_rpc" : "public_http");
        Activity.Current?.SetTag("monica.transport.binding.id", endpoint.Binding.TransportBindingId);
        Activity.Current?.SetTag("monica.role.id", roleId);

        if (!model.IsRoleActive(roleId))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var policy = context.RequestServices.GetService<IApplicationOperationAdmissionPolicy>();
        var rejection = policy is null
            ? internalRpc ? StatusCodes.Status403Forbidden : (int?)null
            : await policy.GetRejectionStatusAsync(context, operation, endpoint.Binding, context.RequestAborted);
        if (rejection is { } status)
        {
            if (status is < 400 or > 599)
                throw new InvalidOperationException($"Application transport admission returned invalid HTTP status {status}.");
            context.Response.StatusCode = status;
            return;
        }

        if (health.IsRoleFaulted(roleId))
        {
            context.RequestServices.GetService<IRoleQuarantineRequestMetrics>()?.RecordHttpRejection(roleId);
            await ResultHttpProjection.ToMinimalApiResult(
                Result.Failure(RoleUnavailableException.MessageForRole(roleId), ResultStatus.ServiceUnavailable))
                .ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
