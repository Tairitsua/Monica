namespace Monica.StateStore.UI.Models;

/// <summary>Registrations resolved on this host and the number that could not be resolved during the capture.</summary>
public sealed record StateStoreProviderSnapshot(
    IReadOnlyList<StateStoreProviderInfo> Providers, int FailedRegistrations, DateTimeOffset CapturedAt);
