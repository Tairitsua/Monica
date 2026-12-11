using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;

namespace Monica.Configuration.Abstractions;

/// <summary>Owns Managed documents, published definitions, and configuration audit history.</summary>
/// <remarks>CommitAsync must persist document changes, value histories and their mutation group atomically.</remarks>
public interface IConfigurationStore
{
    /// <summary>
    /// Gets the store descriptor.
    /// </summary>
    ConfigurationStoreDescriptor Descriptor { get; }

    /// <summary>
    /// Reconciles the complete definition-publication snapshot from one logical service.
    /// </summary>
    /// <param name="batch">The publisher identity, definitions, and service-local reload-behavior observations.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task PublishAsync(ConfigurationDefinitionPublicationBatch batch, CancellationToken cancellationToken);

    /// <summary>
    /// Retires every persisted observation owned by a logical publisher and recomputes affected aggregates.
    /// </summary>
    /// <remarks>
    /// Call this only when a logical service is intentionally decommissioned. Stores must not infer retirement from
    /// elapsed time because a temporary outage must not remove a restart requirement.
    /// </remarks>
    /// <param name="publisher">The logical publisher to retire and process identity performing the retirement.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task RetirePublisherAsync(ConfigurationPublisherIdentity publisher, CancellationToken cancellationToken);

    /// <summary>
    /// Lists published definition records while isolating invalid persisted schemas per definition.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// Independently materialized entries. Store-wide access, database-schema, and I/O failures still throw because
    /// the returned catalog would otherwise be indistinguishable from a complete result.
    /// </returns>
    Task<IReadOnlyList<ConfigurationPublishedDefinitionEntry>> ListPublishedDefinitionEntriesAsync(
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets one published definition record without converting a persisted schema problem into not-found.
    /// </summary>
    /// <param name="definitionKey">The definition key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The independently materialized entry, or null when no metadata record exists.</returns>
    Task<ConfigurationPublishedDefinitionEntry?> GetPublishedDefinitionEntryAsync(
        string definitionKey,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets current publisher state and persisted revision history for one definition.
    /// </summary>
    /// <param name="definitionKey">The definition key to inspect.</param>
    /// <param name="limit">Maximum number of newest history entries to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The current publication overview with newest revisions first.</returns>
    /// <exception cref="KeyNotFoundException">No published metadata exists for <paramref name="definitionKey"/>.</exception>
    Task<ConfigurationDefinitionPublicationOverview> GetDefinitionPublicationOverviewAsync(
        string definitionKey,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets current logical-publisher state for a set of definition keys without loading publication history.
    /// </summary>
    /// <param name="definitionKeys">Definition keys whose current publisher state is required.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// Publisher states keyed by definition key. Definitions without current publisher state are returned with an
    /// empty state list. The result contains current state only and never loads definition-publication history.
    /// </returns>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    Task<IReadOnlyDictionary<string, IReadOnlyList<ConfigurationDefinitionPublisherState>>>
        GetDefinitionPublisherStatesAsync(
            IReadOnlyCollection<string> definitionKeys,
            CancellationToken cancellationToken);

    /// <summary>
    /// Gets one effective value document.
    /// </summary>
    /// <param name="definitionKey">The definition key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The document, or null when the definition is not stored.</returns>
    Task<ConfigurationEffectiveValueDocument?> GetAsync(
        string definitionKey,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets effective value documents for several definitions in one store operation.
    /// </summary>
    /// <param name="definitionKeys">Definition keys in the required result order.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// One entry for each requested definition, in the same order as <paramref name="definitionKeys"/>. A null entry
    /// means that the corresponding definition is not stored.
    /// </returns>
    Task<IReadOnlyList<ConfigurationEffectiveValueDocument?>> GetManyAsync(
        IReadOnlyList<string> definitionKeys,
        CancellationToken cancellationToken);

    /// <summary>
    /// Ensures that a definition has an effective value document.
    /// </summary>
    /// <param name="definition">The configuration definition.</param>
    /// <param name="seedJson">The JSON document used when the definition is not present yet.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The existing or newly created effective value document.</returns>
    Task<ConfigurationEffectiveValueDocument> EnsureCreatedAsync(
        ConfigurationDefinition definition,
        string seedJson,
        CancellationToken cancellationToken);

    /// <summary>
    /// Ensures that multiple definitions have effective value documents.
    /// </summary>
    /// <param name="seeds">
    /// Definitions and lazy seed requests. Implementations must materialize a seed only after determining that the
    /// corresponding document is missing, while preserving the input order in the result.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Effective value documents in the same order as the input seeds.</returns>
    Task<IReadOnlyList<ConfigurationEffectiveValueDocument>> EnsureCreatedAsync(
        IReadOnlyList<ConfigurationEffectiveValueSeed> seeds,
        CancellationToken cancellationToken);

    /// <summary>
    /// Saves an updated effective value document.
    /// </summary>
    /// <param name="request">The save request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The saved document.</returns>
    Task<ConfigurationEffectiveValueDocument?> SaveAsync(
        ConfigurationEffectiveValueSaveRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Appends one mutation history row.
    /// </summary>
    /// <param name="history">The history row to append.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task AppendHistoryAsync(ConfigurationValueHistory history, CancellationToken cancellationToken);

    /// <summary>
    /// Queries mutation history.
    /// </summary>
    Task<IReadOnlyList<ConfigurationValueHistory>> QueryHistoryAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? definitionKey,
        LogicalPath? logicalPath,
        string? mutationGroupId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Queries a bounded page of mutation history without splitting matching mutation groups across pages.
    /// </summary>
    /// <param name="request">The filters and mutation-unit pagination bounds.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The matching history page in deterministic newest-first order.</returns>
    Task<ConfigurationHistoryPageResult> QueryHistoryPageAsync(
        ConfigurationHistoryPageRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets one history row by identity.
    /// </summary>
    Task<ConfigurationValueHistory?> GetHistoryByIdAsync(string historyId, CancellationToken cancellationToken);

    /// <summary>
    /// Gets history rows by identity in one logical store operation.
    /// </summary>
    /// <param name="historyIds">The distinct history identities to retrieve.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The rows that exist. Missing identities are omitted and result ordering is unspecified.</returns>
    Task<IReadOnlyList<ConfigurationValueHistory>> GetHistoriesByIdsAsync(
        IReadOnlyCollection<string> historyIds, CancellationToken cancellationToken);

    /// <summary>
    /// Creates or updates one mutation group.
    /// </summary>
    Task UpsertGroupAsync(ConfigurationMutationGroup group, CancellationToken cancellationToken);

    /// <summary>
    /// Lists mutation groups.
    /// </summary>
    Task<IReadOnlyList<ConfigurationMutationGroup>> ListGroupsAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? definitionKey,
        CancellationToken cancellationToken);

    /// <summary>
    /// Queries a bounded page of persisted mutation groups.
    /// </summary>
    /// <param name="request">The filters and pagination bounds.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The matching group page in deterministic newest-first order.</returns>
    Task<ConfigurationMutationGroupPageResult> QueryGroupsPageAsync(
        ConfigurationMutationGroupPageRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets one mutation group by identity.
    /// </summary>
    Task<ConfigurationMutationGroup?> GetGroupAsync(string groupId, CancellationToken cancellationToken);

    /// <summary>
    /// Persists one prepared mutation group.
    /// </summary>
    /// <param name="request">The prepared commit request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The committed group and final definition documents.</returns>
    Task<ConfigurationMutationBatchCommitResult> CommitAsync(
        ConfigurationMutationBatchCommitRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Appends one unified version snapshot and assigns the next global version number.
    /// </summary>
    /// <param name="request">The snapshot creation request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The persisted snapshot.</returns>
    Task<ConfigurationUnifiedVersionSnapshot> AppendVersionAsync(
        ConfigurationUnifiedVersionCreateRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Lists unified version summaries from newest to oldest.
    /// </summary>
    /// <param name="from">Earliest creation time to include.</param>
    /// <param name="to">Latest creation time to include.</param>
    /// <param name="definitionKey">Optional definition key filter.</param>
    /// <param name="limit">Maximum number of versions to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The matching version summaries.</returns>
    Task<IReadOnlyList<ConfigurationUnifiedVersionSummary>> ListVersionsAsync(
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? definitionKey,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets one unified version snapshot.
    /// </summary>
    /// <param name="version">The unified version number.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The snapshot, or null when not found.</returns>
    Task<ConfigurationUnifiedVersionSnapshot?> GetVersionAsync(long version, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the snapshot created for a mutation group.
    /// </summary>
    /// <param name="mutationGroupId">The mutation group identity.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The snapshot, or null when the group has not been captured.</returns>
    Task<ConfigurationUnifiedVersionSnapshot?> GetVersionByMutationGroupAsync(
        string mutationGroupId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Permanently deletes a historical unified configuration version and all of its definition documents.
    /// </summary>
    /// <remarks>
    /// The latest version is the current version marker and cannot be deleted. Implementations must evaluate that
    /// invariant and perform the deletion atomically with respect to concurrent append and delete operations.
    /// Deleted version numbers are never reused.
    /// </remarks>
    /// <param name="version">The historical unified version number to delete.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the version has been deleted.</returns>
    /// <exception cref="KeyNotFoundException">Thrown when the version does not exist.</exception>
    /// <exception cref="InvalidOperationException">Thrown when <paramref name="version"/> is the latest version.</exception>
    Task DeleteVersionAsync(long version, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the records that would be deleted or retained when purging one definition.
    /// </summary>
    /// <param name="definitionKey">The stable definition key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The purge impact preview.</returns>
    /// <exception cref="KeyNotFoundException">No persisted definition exists for the supplied key.</exception>
    Task<ConfigurationDefinitionPurgePreview> PreviewDefinitionPurgeAsync(
        string definitionKey,
        CancellationToken cancellationToken);

    /// <summary>
    /// Permanently removes one retired definition's mutable/current records.
    /// </summary>
    /// <param name="request">The key and reviewed definition revision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="KeyNotFoundException">No persisted definition exists for the supplied key.</exception>
    /// <exception cref="ConfigurationConcurrencyConflictException">
    /// The definition is active or its revision no longer matches the reviewed revision.
    /// </exception>
    Task PurgeDefinitionAsync(
        ConfigurationDefinitionPurgeRequest request,
        CancellationToken cancellationToken);
}
