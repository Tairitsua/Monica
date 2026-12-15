using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Monica.DevOps.K8S.Exceptions;
using Monica.DevOps.Localization;
using Monica.DevOps.K8S.Models;
using Monica.DevOps.K8S.Services;
using Monica.DevOps.K8S.Services.Support;
using Monica.Core.Results;

namespace Monica.DevOps.K8S.Facades;

public class K8SFacade(
    IPermissionAuthorizer authorizer,
    K8SClusterService clusterService,
    K8SRestartService restartService,
    K8SScaleService scaleService,
    K8SMessageLocalizer messageLocalizer,
    IStringLocalizer<K8SResource> localizer,
    ILogger<K8SFacade> logger)
{
    /// <summary>Reads the current runtime settings and whether the provider has a password.</summary>
    public async Task<Result<K8SRuntimeConfigInfo>> GetRuntimeConfigAsync(CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRuntimeConfigInfo>();

        return await ExecuteAsync(
            () => clusterService.GetRuntimeConfigAsync(cancellationToken),
            ex => localizer["ServiceMessages:LoadRuntimeConfigFailed", messageLocalizer.TranslateExceptionMessage(ex)].Value,
            "Failed to load K8S runtime configuration.");
    }

    /// <summary>
    /// Replaces runtime settings and returns the committed snapshot without its password.
    /// A blank password preserves the stored value unless <see cref="K8SRuntimeConfigUpdate.ClearPassword"/> is set.
    /// Clearing and replacing a password together returns <see cref="ResultStatus.BadRequest"/>.
    /// </summary>
    public async Task<Result<K8SRuntimeConfigInfo>> SaveRuntimeConfigAsync(
        K8SRuntimeConfigUpdate update, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.ManageConfig, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRuntimeConfigInfo>();

        var result = await ExecuteAsync(
            () => clusterService.UpdateRuntimeConfigAsync(update, cancellationToken),
            ex => localizer["ServiceMessages:SaveRuntimeConfigFailed", messageLocalizer.TranslateExceptionMessage(ex)].Value,
            "Failed to save K8S runtime configuration.");
        return result.Data is { } saved
            ? result.WithMessage(messageLocalizer.GetRuntimeConfigSavedMessage(saved))
            : result;
    }

    public async Task<Result<List<K8SNamespaceInfo>>> ListNamespacesAsync(CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<List<K8SNamespaceInfo>>();

        return await ExecuteAsync(
            async () => (await clusterService.ListNamespacesAsync(cancellationToken)).ToList(),
            ex => localizer["ServiceMessages:ListNamespacesFailed", messageLocalizer.TranslateExceptionMessage(ex)].Value,
            "Failed to list K8S namespaces.");
    }

    /// <summary>Discovers namespaces and returns the scope and connection used for the same read.</summary>
    public async Task<Result<K8SNamespaceDiscovery>> DiscoverNamespaceScopeAsync(CancellationToken cancellationToken)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SNamespaceDiscovery>();
        return await ExecuteAsync(
            () => clusterService.DiscoverNamespaceScopeAsync(cancellationToken),
            ex => localizer["ServiceMessages:ListNamespacesFailed", messageLocalizer.TranslateExceptionMessage(ex)].Value,
            "Failed to list K8S namespaces.");
    }

    public async Task<Result<IReadOnlyList<K8SServiceSummary>>> ListServicesAsync(string namespaceName, CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<K8SServiceSummary>>();

        return await ExecuteAsync(
            () => clusterService.ListServicesAsync(namespaceName, cancellationToken),
            ex => messageLocalizer.TranslateExceptionMessage(ex),
            $"Failed to list K8S services for namespace {namespaceName}.");
    }

    public async Task<Result<K8SResourceListResult>> ListResourcesAsync(
        string namespaceName,
        K8SResourceType resourceType,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SResourceListResult>();

        return await ExecuteAsync(
            () => clusterService.ListResourcesAsync(namespaceName, resourceType, cancellationToken),
            ex => localizer["ServiceMessages:ListResourcesFailed", messageLocalizer.LocalizeResourceType(resourceType.ToDisplayName()), namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to list K8S resources of type {resourceType} for namespace {namespaceName}.");
    }

    public async Task<Result<K8SResourceListResult>> ListResourcesAsync(
        string namespaceName,
        string resourceType,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SResourceListResult>();

        return await TryMapResourceType(resourceType, parsedResourceType => ListResourcesAsync(namespaceName, parsedResourceType, cancellationToken));
    }

    /// <summary>
    /// Reads all supported kinds and their backing workload evidence using one runtime configuration snapshot.
    /// A failed read returns a failure result without a partial inventory.
    /// </summary>
    public async Task<Result<K8SNamespaceInventoryResult>> ListNamespaceInventoryAsync(
        string namespaceName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SNamespaceInventoryResult>();

        return await ExecuteAsync(
            () => clusterService.ListNamespaceInventoryAsync(namespaceName, cancellationToken),
            ex => messageLocalizer.TranslateExceptionMessage(ex),
            $"Failed to read K8S inventory for namespace {namespaceName}.");
    }

    public async Task<Result<K8SServiceDetails>> DescribeServiceAsync(
        string namespaceName,
        string serviceName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SServiceDetails>();

        return await ExecuteAsync(
            () => clusterService.DescribeServiceAsync(namespaceName, serviceName, cancellationToken),
            ex => messageLocalizer.TranslateExceptionMessage(ex),
            $"Failed to describe K8S service {serviceName} in namespace {namespaceName}.");
    }

    public async Task<Result<K8SResourceDetails>> DescribeResourceAsync(
        string namespaceName,
        K8SResourceType resourceType,
        string resourceName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SResourceDetails>();

        return await ExecuteAsync(
            () => clusterService.DescribeResourceAsync(namespaceName, resourceType, resourceName, cancellationToken),
            ex => localizer["ServiceMessages:DescribeResourceFailed", resourceName, namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to describe K8S resource {resourceType}/{resourceName} in namespace {namespaceName}.");
    }

    public async Task<Result<K8SResourceDetails>> DescribeResourceAsync(
        string namespaceName,
        string resourceType,
        string resourceName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SResourceDetails>();

        return await TryMapResourceType(resourceType, parsedResourceType => DescribeResourceAsync(namespaceName, parsedResourceType, resourceName, cancellationToken));
    }

    public async Task<Result<K8SPodDetails>> DescribePodAsync(
        string namespaceName,
        string podName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SPodDetails>();

        return await ExecuteAsync(
            () => clusterService.DescribePodAsync(namespaceName, podName, cancellationToken),
            ex => localizer["ServiceMessages:DescribePodFailed", podName, namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to describe K8S pod {podName} in namespace {namespaceName}.");
    }

    public async Task<Result<K8SRestartPreview>> GetServiceRestartPreviewAsync(
        string namespaceName,
        string serviceName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRestartPreview>();

        return await ExecuteAsync(
            () => restartService.GetRestartPreviewAsync(namespaceName, serviceName, cancellationToken),
            ex => localizer["ServiceMessages:BuildRestartPreviewFailed", serviceName, namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to build restart preview for K8S service {serviceName} in namespace {namespaceName}.",
            messageLocalizer.LocalizeRestartPreview);
    }

    public async Task<Result<K8SRestartPreview>> GetResourceRestartPreviewAsync(
        string namespaceName,
        K8SResourceType resourceType,
        string resourceName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRestartPreview>();

        return await ExecuteAsync(
            () => restartService.GetResourceRestartPreviewAsync(namespaceName, resourceType, resourceName, cancellationToken),
            ex => localizer["ServiceMessages:BuildRestartPreviewFailed", resourceName, namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to build restart preview for K8S resource {resourceType}/{resourceName} in namespace {namespaceName}.",
            messageLocalizer.LocalizeRestartPreview);
    }

    public async Task<Result<K8SRestartPreview>> GetResourceRestartPreviewAsync(
        string namespaceName,
        string resourceType,
        string resourceName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRestartPreview>();

        return await TryMapResourceType(resourceType, parsedResourceType => GetResourceRestartPreviewAsync(namespaceName, parsedResourceType, resourceName, cancellationToken));
    }

    public async Task<Result<K8SRestartPreview>> GetBatchRestartPreviewAsync(
        string namespaceName,
        K8SResourceType resourceType,
        IReadOnlyCollection<string> resourceNames,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRestartPreview>();

        return await ExecuteAsync(
            () => restartService.GetBatchRestartPreviewAsync(namespaceName, resourceType, resourceNames, cancellationToken),
            ex => localizer["ServiceMessages:BuildBatchRestartPreviewFailed", namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to build batch restart preview for K8S resource type {resourceType} in namespace {namespaceName}.",
            messageLocalizer.LocalizeRestartPreview);
    }

    public async Task<Result<K8SRestartPreview>> GetBatchRestartPreviewAsync(
        string namespaceName,
        string resourceType,
        IReadOnlyCollection<string> resourceNames,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRestartPreview>();

        return await TryMapResourceType(resourceType, parsedResourceType => GetBatchRestartPreviewAsync(namespaceName, parsedResourceType, resourceNames, cancellationToken));
    }

    public async Task<Result<K8SRestartPreview>> GetNamespaceRestartPreviewAsync(
        string namespaceName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRestartPreview>();

        return await ExecuteAsync(
            () => restartService.GetNamespaceRestartPreviewAsync(namespaceName, cancellationToken),
            ex => localizer["ServiceMessages:BuildNamespaceRestartPreviewFailed", namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to build namespace restart preview for namespace {namespaceName}.",
            messageLocalizer.LocalizeRestartPreview);
    }

    public async Task<Result<K8SRestartResult>> RestartServiceAsync(
        string namespaceName,
        string serviceName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRestartResult>();

        return await ExecuteAsync(
            () => restartService.RestartServiceAsync(namespaceName, serviceName, cancellationToken),
            ex => localizer["ServiceMessages:RestartResourceFailed", serviceName, namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to restart K8S service {serviceName} in namespace {namespaceName}.",
            messageLocalizer.LocalizeRestartResult);
    }

    public async Task<Result<K8SRestartResult>> RestartResourceAsync(
        string namespaceName,
        K8SResourceType resourceType,
        string resourceName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRestartResult>();

        return await ExecuteAsync(
            () => restartService.RestartResourcesAsync(namespaceName, resourceType, [resourceName], cancellationToken),
            ex => localizer["ServiceMessages:RestartResourceFailed", resourceName, namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to restart K8S resource {resourceType}/{resourceName} in namespace {namespaceName}.",
            messageLocalizer.LocalizeRestartResult);
    }

    public async Task<Result<K8SRestartResult>> RestartResourceAsync(
        string namespaceName,
        string resourceType,
        string resourceName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRestartResult>();

        return await TryMapResourceType(resourceType, parsedResourceType => RestartResourceAsync(namespaceName, parsedResourceType, resourceName, cancellationToken));
    }

    public async Task<Result<K8SRestartResult>> RestartResourcesAsync(
        string namespaceName,
        K8SResourceType resourceType,
        IReadOnlyCollection<string> resourceNames,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRestartResult>();

        return await ExecuteAsync(
            () => restartService.RestartResourcesAsync(namespaceName, resourceType, resourceNames, cancellationToken),
            ex => localizer["ServiceMessages:RestartResourcesFailed", namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to restart K8S resources of type {resourceType} in namespace {namespaceName}.",
            messageLocalizer.LocalizeRestartResult);
    }

    public async Task<Result<K8SRestartResult>> RestartResourcesAsync(
        string namespaceName,
        string resourceType,
        IReadOnlyCollection<string> resourceNames,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRestartResult>();

        return await TryMapResourceType(resourceType, parsedResourceType => RestartResourcesAsync(namespaceName, parsedResourceType, resourceNames, cancellationToken));
    }

    public async Task<Result<K8SRestartResult>> RestartNamespaceAsync(
        string namespaceName,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SRestartResult>();

        return await ExecuteAsync(
            () => restartService.RestartNamespaceAsync(namespaceName, cancellationToken),
            ex => localizer["ServiceMessages:RestartNamespaceFailed", namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to restart all K8S services in namespace {namespaceName}.",
            messageLocalizer.LocalizeRestartResult);
    }

    public async Task<Result<K8SScalePreview>> GetResourceScalePreviewAsync(
        string namespaceName,
        K8SResourceType resourceType,
        string resourceName,
        K8SScaleOperation operation,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SScalePreview>();

        return await ExecuteAsync(
            () => scaleService.GetResourceScalePreviewAsync(namespaceName, resourceType, resourceName, operation, cancellationToken),
            ex => localizer["ServiceMessages:BuildScalePreviewFailed", resourceName, namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to build {operation} preview for K8S resource {resourceType}/{resourceName} in namespace {namespaceName}.",
            messageLocalizer.LocalizeScalePreview);
    }

    public async Task<Result<K8SScalePreview>> GetResourceScalePreviewAsync(
        string namespaceName,
        string resourceType,
        string resourceName,
        K8SScaleOperation operation,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SScalePreview>();

        return await TryMapResourceType(resourceType, parsedResourceType => GetResourceScalePreviewAsync(namespaceName, parsedResourceType, resourceName, operation, cancellationToken));
    }

    public async Task<Result<K8SScalePreview>> GetBatchScalePreviewAsync(
        string namespaceName,
        K8SResourceType resourceType,
        IReadOnlyCollection<string> resourceNames,
        K8SScaleOperation operation,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SScalePreview>();

        return await ExecuteAsync(
            () => scaleService.GetBatchScalePreviewAsync(namespaceName, resourceType, resourceNames, operation, cancellationToken),
            ex => localizer["ServiceMessages:BuildBatchScalePreviewFailed", namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to build batch {operation} preview for K8S resource type {resourceType} in namespace {namespaceName}.",
            messageLocalizer.LocalizeScalePreview);
    }

    public async Task<Result<K8SScalePreview>> GetBatchScalePreviewAsync(
        string namespaceName,
        string resourceType,
        IReadOnlyCollection<string> resourceNames,
        K8SScaleOperation operation,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SScalePreview>();

        return await TryMapResourceType(resourceType, parsedResourceType => GetBatchScalePreviewAsync(namespaceName, parsedResourceType, resourceNames, operation, cancellationToken));
    }

    public async Task<Result<K8SScalePreview>> GetNamespaceScalePreviewAsync(
        string namespaceName,
        K8SScaleOperation operation,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SScalePreview>();

        return await ExecuteAsync(
            () => scaleService.GetNamespaceScalePreviewAsync(namespaceName, operation, cancellationToken),
            ex => localizer["ServiceMessages:BuildNamespaceScalePreviewFailed", namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to build namespace {operation} preview for namespace {namespaceName}.",
            messageLocalizer.LocalizeScalePreview);
    }

    public async Task<Result<K8SScaleResult>> ScaleResourceAsync(
        string namespaceName,
        K8SResourceType resourceType,
        string resourceName,
        K8SScaleOperation operation,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SScaleResult>();

        return await ExecuteAsync(
            () => scaleService.ScaleResourcesAsync(namespaceName, resourceType, [resourceName], operation, cancellationToken),
            ex => localizer["ServiceMessages:ScaleResourceFailed", resourceName, namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to execute {operation} for K8S resource {resourceType}/{resourceName} in namespace {namespaceName}.",
            messageLocalizer.LocalizeScaleResult);
    }

    public async Task<Result<K8SScaleResult>> ScaleResourceAsync(
        string namespaceName,
        string resourceType,
        string resourceName,
        K8SScaleOperation operation,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SScaleResult>();

        return await TryMapResourceType(resourceType, parsedResourceType => ScaleResourceAsync(namespaceName, parsedResourceType, resourceName, operation, cancellationToken));
    }

    public async Task<Result<K8SScaleResult>> ScaleResourcesAsync(
        string namespaceName,
        K8SResourceType resourceType,
        IReadOnlyCollection<string> resourceNames,
        K8SScaleOperation operation,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SScaleResult>();

        return await ExecuteAsync(
            () => scaleService.ScaleResourcesAsync(namespaceName, resourceType, resourceNames, operation, cancellationToken),
            ex => localizer["ServiceMessages:ScaleResourcesFailed", namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to execute {operation} for K8S resources of type {resourceType} in namespace {namespaceName}.",
            messageLocalizer.LocalizeScaleResult);
    }

    public async Task<Result<K8SScaleResult>> ScaleResourcesAsync(
        string namespaceName,
        string resourceType,
        IReadOnlyCollection<string> resourceNames,
        K8SScaleOperation operation,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SScaleResult>();

        return await TryMapResourceType(resourceType, parsedResourceType => ScaleResourcesAsync(namespaceName, parsedResourceType, resourceNames, operation, cancellationToken));
    }

    public async Task<Result<K8SScaleResult>> ScaleNamespaceAsync(
        string namespaceName,
        K8SScaleOperation operation,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(K8SPermissions.Operate, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<K8SScaleResult>();

        return await ExecuteAsync(
            () => scaleService.ScaleNamespaceAsync(namespaceName, operation, cancellationToken),
            ex => localizer["ServiceMessages:ScaleNamespaceFailed", namespaceName, messageLocalizer.TranslateExceptionMessage(ex)].Value,
            $"Failed to execute namespace {operation} for namespace {namespaceName}.",
            messageLocalizer.LocalizeScaleResult);
    }

    private async Task<Result<T>> TryMapResourceType<T>(
        string resourceType,
        Func<K8SResourceType, Task<Result<T>>> action)
    {
        if (!K8SResourceTypeExtensions.TryParse(resourceType, out var parsedResourceType))
        {
            return Result.Failure<T>(messageLocalizer.GetUnsupportedResourceTypeMessage(resourceType), ResultStatus.BadRequest);
        }

        return await action(parsedResourceType);
    }

    private async Task<Result<T>> ExecuteAsync<T>(
        Func<Task<T>> action,
        Func<Exception, string> failureMessageFactory,
        string logMessage,
        Func<T, T>? successTransform = null)
    {
        try
        {
            var result = await action();
            return Result.Success(successTransform == null ? result : successTransform(result));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "{LogMessage}", logMessage);
            return Result.Failure<T>(ex is K8SOperationException ? failureMessageFactory(ex) : localizer["ServiceMessages:OperationFailed"].Value, GetResultStatus(ex));
        }
    }

    private static ResultStatus GetResultStatus(Exception exception)
    {
        return exception switch
        {
            ArgumentException => ResultStatus.BadRequest,
            InvalidOperationException => ResultStatus.BadRequest,
            KeyNotFoundException => ResultStatus.BadRequest,
            FileNotFoundException => ResultStatus.BadRequest,
            K8SOperationException => ResultStatus.BadRequest,
            _ => ResultStatus.InternalError
        };
    }
}
