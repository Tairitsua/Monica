namespace Monica.Configuration.Abstractions.Internal;

/// <summary>
/// Coordinates reloads of Monica and Microsoft configuration providers.
/// </summary>
internal interface IConfigurationReloadCoordinator
{
    /// <summary>Reloads the latest committed documents in one batch and publishes one consistent projection.</summary>
    Task ReloadDefinitionsAsync(IReadOnlyCollection<string> definitionKeys, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the loaded Monica projection version for one definition.
    /// </summary>
    /// <param name="definitionKey">Definition key.</param>
    /// <returns>The loaded version, or null when unknown.</returns>
    long? GetLoadedMonicaProjectionVersion(string definitionKey);

    /// <summary>
    /// Reloads host runtime configuration providers and then refreshes Monica's projection.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task ReloadRuntimeConfigurationAsync(CancellationToken cancellationToken);
}
