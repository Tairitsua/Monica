using Monica.Configuration.Exceptions;
using Monica.Configuration.Models;

namespace Monica.Configuration.Abstractions;

/// <summary>Owns Managed documents and configuration audit history.</summary>
/// <remarks>CommitAsync must persist document changes, value histories and their mutation group atomically.</remarks>
public interface IConfigurationStore
{
    /// <summary>
    /// Gets the store descriptor.
    /// </summary>
    ConfigurationStoreDescriptor Descriptor { get; }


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

    /// <summary>Returns persisted keys and revisions for explicit maintenance, without exposing values.</summary>
    Task<IReadOnlyDictionary<string, long>> GetVersionsAsync(CancellationToken cancellationToken);

    /// <summary>Removes a retired document if it still has the reviewed revision. History is retained.</summary>
    Task PurgeDefinitionAsync(ConfigurationDefinitionPurgeRequest request, CancellationToken cancellationToken);
}
