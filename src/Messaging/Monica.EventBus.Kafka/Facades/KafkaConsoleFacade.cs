using Monica.Core.Configuration;
using Microsoft.Extensions.Logging;
using Monica.Core.Authorization;
using Monica.Modules;
using Monica.Core.Extensions;
using Monica.Core.Results;
using Monica.EventBus.Kafka.Models;
using Monica.EventBus.Kafka.Services;

namespace Monica.EventBus.Kafka.Facades;

/// <summary>
/// Host-facing Kafka console entry point for management and inspection.
/// </summary>
public sealed class KafkaConsoleFacade(
    IPermissionAuthorizer authorizer,
    ILogger<KafkaConsoleFacade> logger,
    KafkaIntegrationService integrationService,
    KafkaClusterService clusterService,
    KafkaDashboardService dashboardService,
    KafkaTopicService topicService,
    KafkaConsumerGroupService consumerGroupService,
    KafkaPerformanceService performanceService)
{
    /// <summary>
    /// Gets the current Kafka EventBus integration state.
    /// </summary>
    public Task<Result<KafkaIntegrationSnapshot>> GetIntegrationAsync(CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.View, cancellationToken, () => integrationService.GetSnapshotAsync(cancellationToken), "Failed to load Kafka integration state");
    }

    /// <summary>
    /// Gets Kafka clusters visible to the console.
    /// </summary>
    public Task<Result<IReadOnlyList<KafkaClusterSummary>>> ListClustersAsync(CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.View, cancellationToken, () => clusterService.ListClustersAsync(cancellationToken), "Failed to load Kafka clusters");
    }

    /// <summary>Loads a fresh redacted edit or create draft and the exact revision for the confirmation.</summary>
    public Task<Result<KafkaClusterDraft>> OpenClusterEditorAsync(string? clusterId, CancellationToken cancellationToken = default) =>
        ExecuteAsync(KafkaPermissions.Manage, cancellationToken, () => clusterService.OpenAsync(clusterId, cancellationToken),
            "Failed to open the Kafka cluster editor");

    /// <summary>Commits an edit to the managed list. Host connections cannot be overridden.</summary>
    public Task<Result<OptionsWriteResult>> UpsertClusterAsync(KafkaClusterUpsertRequest request, CancellationToken cancellationToken = default) =>
        WriteClusterAsync(() => clusterService.SaveAsync(request, cancellationToken), cancellationToken);

    /// <summary>Removes a managed connection only at the reviewed revision.</summary>
    public Task<Result<OptionsWriteResult>> DeleteClusterAsync(string clusterId, OptionsRevision revision, CancellationToken cancellationToken = default) =>
        WriteClusterAsync(() => clusterService.DeleteAsync(clusterId, revision, cancellationToken), cancellationToken);

    private async Task<Result<OptionsWriteResult>> WriteClusterAsync(Func<Task<OptionsWriteResult>> operation, CancellationToken ct)
    {
        var result = await ExecuteAsync(KafkaPermissions.Manage, ct, operation, "Failed to save Kafka cluster settings");
        if (result.Data is not { IsSuccess: false } outcome) return result;
        result.Status = outcome.Status switch
        {
            OptionsWriteStatus.Conflict => ResultStatus.Conflict,
            OptionsWriteStatus.Forbidden => ResultStatus.Forbidden,
            OptionsWriteStatus.ValidationFailed => ResultStatus.BadRequest,
            _ => ResultStatus.InternalError
        };
        result.Message = outcome.Message;
        return result;
    }

    /// <summary>
    /// Tests direct Kafka connectivity for a cluster.
    /// </summary>
    public Task<Result<KafkaClusterSummary>> TestClusterAsync(string clusterId, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.Probe, cancellationToken, () => clusterService.TestConnectionAsync(clusterId, cancellationToken), "Failed to test Kafka cluster");
    }

    /// <summary>Verifies broker connectivity without enumerating topics or consumer groups.</summary>
    public Task<Result<KafkaClusterSummary>> ProbeBrokersAsync(string clusterId, CancellationToken cancellationToken = default) =>
        ExecuteAsync(KafkaPermissions.Probe, cancellationToken, () => clusterService.TestConnectionAsync(clusterId, includeInventory: false, cancellationToken), "Failed to test Kafka cluster");

    /// <summary>
    /// Gets a dashboard aggregate.
    /// </summary>
    public Task<Result<KafkaDashboardSnapshot>> GetDashboardAsync(string? clusterId = null, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.View, cancellationToken, () => dashboardService.GetDashboardAsync(clusterId, cancellationToken), "Failed to load Kafka dashboard");
    }

    /// <summary>
    /// Lists topics in a cluster.
    /// </summary>
    public Task<Result<IReadOnlyList<KafkaTopicSummary>>> ListTopicsAsync(string clusterId, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.View, cancellationToken, () => topicService.ListTopicsAsync(clusterId, cancellationToken), "Failed to load Kafka topics");
    }

    /// <summary>Reads topic definitions and retention without querying partition watermarks.</summary>
    public Task<Result<IReadOnlyList<KafkaTopicSummary>>> ListTopicDefinitionsAsync(string clusterId, CancellationToken cancellationToken = default) =>
        ExecuteAsync(KafkaPermissions.View, cancellationToken, () => topicService.ListDefinitionsAsync(clusterId, cancellationToken), "Failed to load Kafka topics");

    /// <summary>Enriches previously observed definitions with retained-record estimates for the same cluster.</summary>
    public Task<Result<IReadOnlyList<KafkaTopicSummary>>> EnrichTopicBacklogsAsync(string clusterId, IReadOnlyList<KafkaTopicSummary> topics, CancellationToken cancellationToken = default) =>
        ExecuteAsync(KafkaPermissions.View, cancellationToken, () => topicService.EnrichBacklogsAsync(clusterId, topics, cancellationToken), "Failed to load Kafka topic backlogs");

    /// <summary>
    /// Creates a topic.
    /// </summary>
    public Task<Result> CreateTopicAsync(KafkaTopicCreateRequest request, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.Manage, cancellationToken, () =>
        {
            ArgumentNullException.ThrowIfNull(request);
            return topicService.CreateTopicAsync(request, cancellationToken);
        }, "Kafka topic created", "Failed to create Kafka topic");
    }

    /// <summary>
    /// Deletes a topic.
    /// </summary>
    public Task<Result> DeleteTopicAsync(string clusterId, string topicName, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.Manage, cancellationToken, () => topicService.DeleteTopicAsync(clusterId, topicName, cancellationToken), "Kafka topic deleted", "Failed to delete Kafka topic");
    }

    /// <summary>
    /// Clears all retained records from every partition of a topic while keeping the topic itself.
    /// </summary>
    public Task<Result> ClearTopicMessagesAsync(
        string clusterId,
        string topicName,
        CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.Manage, cancellationToken,
            () => topicService.ClearTopicMessagesAsync(clusterId, topicName, cancellationToken),
            "Kafka topic messages cleared",
            "Failed to clear Kafka topic messages");
    }

    /// <summary>
    /// Increases the partition count for a topic.
    /// </summary>
    public Task<Result> IncreasePartitionsAsync(KafkaTopicPartitionRequest request, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.Manage, cancellationToken, () =>
        {
            ArgumentNullException.ThrowIfNull(request);
            return topicService.IncreasePartitionsAsync(request, cancellationToken);
        }, "Kafka topic partitions updated", "Failed to update Kafka partitions");
    }

    /// <summary>
    /// Updates topic retention.
    /// </summary>
    public Task<Result> UpdateRetentionAsync(KafkaTopicRetentionRequest request, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.Manage, cancellationToken, () =>
        {
            ArgumentNullException.ThrowIfNull(request);
            return topicService.UpdateRetentionAsync(request, cancellationToken);
        }, "Kafka topic retention updated", "Failed to update Kafka retention");
    }

    /// <summary>
    /// Reads a bounded sample of recent messages from a topic.
    /// </summary>
    public Task<Result<KafkaTopicMessageBatch>> ReadTopicMessagesAsync(KafkaTopicMessagesRequest request, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.View, cancellationToken, () =>
        {
            ArgumentNullException.ThrowIfNull(request);
            return topicService.ReadMessagesAsync(request, cancellationToken);
        }, "Failed to read Kafka topic messages");
    }

    /// <summary>
    /// Gets partition-level retained-message inventory for a topic.
    /// </summary>
    public Task<Result<KafkaTopicBacklogSnapshot>> GetTopicBacklogAsync(
        string clusterId,
        string topicName,
        CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.View, cancellationToken,
            () => topicService.GetTopicBacklogAsync(clusterId, topicName, cancellationToken),
            "Failed to load Kafka topic backlog");
    }

    /// <summary>
    /// Lists consumer groups.
    /// </summary>
    public Task<Result<IReadOnlyList<KafkaConsumerGroupSummary>>> ListConsumerGroupsAsync(string clusterId, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.View, cancellationToken, () => consumerGroupService.ListConsumerGroupsAsync(clusterId, cancellationToken), "Failed to load Kafka consumer groups");
    }

    /// <summary>
    /// Lists consumer groups associated with one topic.
    /// </summary>
    /// <param name="clusterId">Target cluster identifier.</param>
    /// <param name="topicName">Target topic name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A result containing consumer groups associated with the topic.</returns>
    public Task<Result<IReadOnlyList<KafkaConsumerGroupSummary>>> ListTopicConsumerGroupsAsync(
        string clusterId,
        string topicName,
        CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.View, cancellationToken,
            () => consumerGroupService.ListTopicConsumerGroupsAsync(clusterId, topicName, cancellationToken),
            "Failed to load Kafka topic consumer groups");
    }

    /// <summary>
    /// Gets live member identities and assignments for one consumer group.
    /// </summary>
    /// <param name="clusterId">Target cluster identifier.</param>
    /// <param name="groupId">Consumer group identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A result containing live member identities and assignments.</returns>
    public Task<Result<IReadOnlyList<KafkaConsumerGroupMemberAssignment>>> GetConsumerGroupMembersAsync(
        string clusterId,
        string groupId,
        CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.View, cancellationToken,
            () => consumerGroupService.GetConsumerGroupMembersAsync(clusterId, groupId, cancellationToken),
            "Failed to load Kafka consumer group members");
    }

    /// <summary>
    /// Captures topic/group/member/partition consumer metrics.
    /// </summary>
    /// <param name="clusterId">Target cluster identifier.</param>
    /// <param name="topicName">Optional topic filter.</param>
    /// <param name="groupId">Optional consumer-group filter.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A result containing the detailed consumer metrics snapshot.</returns>
    public Task<Result<KafkaConsumerMetricsSnapshot>> CaptureConsumerMetricsAsync(
        string clusterId,
        string? topicName = null,
        string? groupId = null,
        CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.View, cancellationToken,
            () => consumerGroupService.CaptureMetricsAsync(clusterId, topicName, groupId, cancellationToken),
            "Failed to capture Kafka consumer metrics");
    }

    /// <summary>
    /// Gets the latest performance snapshot for a cluster.
    /// </summary>
    public Task<Result<KafkaPerformanceSnapshot?>> GetLatestPerformanceAsync(
        string clusterId,
        CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.View, cancellationToken, () => performanceService.GetLatestAsync(clusterId, cancellationToken), "Failed to load the latest Kafka performance snapshot");
    }

    /// <summary>
    /// Captures a fresh performance snapshot.
    /// </summary>
    public Task<Result<KafkaPerformanceSnapshot>> CapturePerformanceAsync(string clusterId, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(KafkaPermissions.View, cancellationToken, () => performanceService.CaptureAsync(clusterId, cancellationToken), "Failed to capture Kafka performance snapshot");
    }

    private async Task<Result<T>> ExecuteAsync<T>(string permission, CancellationToken cancellationToken, Func<Task<T>> action, string failurePrefix)
    {
        var decision = await authorizer.AuthorizeAsync(permission, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<T>();

        try
        {
            return Result.Success(await action());
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException) { return Result.Failure<T>(failurePrefix, ResultStatus.Forbidden); }
        catch (Exception ex)
        {
            logger.LogError(ex, "{Operation}", failurePrefix);
            return Result.Failure<T>(failurePrefix);
        }
    }

    private async Task<Result> ExecuteAsync(string permission, CancellationToken cancellationToken, Func<Task> action, string successMessage, string failurePrefix)
    {
        var decision = await authorizer.AuthorizeAsync(permission, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure();

        try
        {
            await action();
            return Result.Success().WithMessage(successMessage);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "{Operation}", failurePrefix);
            return Result.Failure(failurePrefix);
        }
    }
}
