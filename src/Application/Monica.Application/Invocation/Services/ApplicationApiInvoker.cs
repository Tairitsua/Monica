using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.ApplicationModel.Abstractions;
using Monica.Core.ApplicationRoles;
using Monica.Core.Identity;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.Modules;
using Monica.Application.Invocation.Abstractions;
using Monica.Application.Invocation.Extensions;
using Monica.Application.Invocation.Models;
using Monica.ApplicationModel.Models;

namespace Monica.Application.Invocation.Services;

internal sealed class ApplicationApiInvoker(
    IApplicationModel model,
    ILocalApiInvoker local,
    IRemoteCallClient remote,
    IHttpClientFactory clients,
    ApplicationApiClientCatalog catalog,
    IJsonSerializerOptionsProvider serializer,
    IOptions<ModuleApiClientOption> apiClientOptions,
    IEnumerable<IApplicationInvocationAuthorityPolicy> authorities,
    IServiceProvider services,
    IRoleHealthStateProvider? roleHealth = null,
    IRoleQuarantineRequestMetrics? metrics = null,
    ICircuitPrincipalAccessor? circuit = null) : IApplicationApiInvoker
{
    private readonly IApplicationInvocationAuthorityPolicy? _authority = authorities.SingleOrDefault();

    public Task<TResponse> InvokeAsync<TResponse>(string operationId, object?[] arguments,
        CancellationToken cancellationToken = default, ApiTransaction transaction = ApiTransaction.Shared)
        where TResponse : class, IRemoteResultEnvelope<TResponse>
        => ApiTransactionPolicy.ExecuteAsync(services, transaction,
            () => InvokeCoreAsync<TResponse>(operationId, arguments, cancellationToken, transaction));

    private async Task<TResponse> InvokeCoreAsync<TResponse>(string operationId, object?[] arguments,
        CancellationToken cancellationToken, ApiTransaction transaction) where TResponse : class, IRemoteResultEnvelope<TResponse>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var operation = model.GetOperation(operationId);
        if (operation.ContractMethod is null || operation.ContractMethod.ReturnType != typeof(Task<TResponse>))
            throw new InvalidOperationException($"Operation '{operationId}' does not expose this application contract.");
        var authority = _authority is null ? null : new ApplicationInvocationAuthorityContext(operation, arguments);
        var destination = authority is null ? null : await _authority!.ResolveAsync(authority, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (destination is null && operation.Binding is { } binding &&
            (operation.RequiredRole is null || model.IsRoleActive(operation.RoleId)))
        {
            if (roleHealth?.IsRoleFaulted(operation.RoleId) == true)
            {
                metrics?.RecordLocalRejection(operation.RoleId);
                return TResponse.CreateRemoteFailure(ResultStatus.ServiceUnavailable, RoleUnavailableException.MessageForRole(operation.RoleId));
            }
            var invocationId = Guid.NewGuid();
            using var routing = authority?.EnterLocalScope?.Invoke(invocationId);
            return await local.InvokeAsync<TResponse>(binding, arguments, cancellationToken, transaction, invocationId);
        }
        if (operation.Exposure == ApplicationOperationExposure.LocalOnly)
            throw new InvalidOperationException($"Operation '{operationId}' requires an eligible implementation in this process.");
        destination ??= new ApplicationInvocationDestination(model.ResolveRoleAppId(operation.RoleId));
        if (operation.RequiredRole is { } required && model.ResolveRoleAppId(required) != destination.AppId)
            throw new InvalidOperationException($"Authority destination '{destination.AppId}' conflicts with the owner of required role '{required}'.");
        ApiTransactionPolicy.EnsureRemoteAllowed(services, transaction);
        var callers = circuit is { IsInCircuit: true } ? services.GetRequiredService<CallerPrincipalScope>() : null;
        using var identity = callers is { Current: null }
            ? callers.Use(await circuit!.GetPrincipalAsync(cancellationToken))
            : null;
        var endpoint = operation.HttpBindings.Single(b => b.Canonical);
        using var client = clients.CreateClient(catalog.GetClientName(destination.AppId, destination.ProviderKey));
        return await remote.InvokeAsync<TResponse>(client, token =>
        {
            token.ThrowIfCancellationRequested();
            var (uri, body) = HttpApiRequestExtensions.BindOperation(operation.ContractMethod, arguments, endpoint, serializer.DateTimeFormat);
            var message = new HttpRequestMessage(new HttpMethod(endpoint.Method), uri);
            try
            {
                if (body is not null)
                    message.Content = JsonContent.Create(body, body.GetType(), options: serializer.SerializerOptions);
                authority?.ConfigureRemoteRequest?.Invoke(message);
                return ValueTask.FromResult(message);
            }
            catch
            {
                message.Dispose();
                throw;
            }
        }, new RemoteCallContext(new ApiServiceDescriptor(operation.DomainId, destination.AppId), operationId,
            endpoint.Route, apiClientOptions.Value.ProviderTransport), cancellationToken);
    }
}
