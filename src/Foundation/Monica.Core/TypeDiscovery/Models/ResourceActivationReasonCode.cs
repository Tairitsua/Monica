namespace Monica.Core.TypeDiscovery.Models;

/// <summary>Describes a framework resource admission reason independently of its localized explanation.</summary>
public enum ResourceActivationReasonCode
{
    /// <summary>Module lifecycle or explicit execution infrastructure is admitted.</summary>
    Infrastructure = 1,
    /// <summary>Automatic execution is held by host policy.</summary>
    PolicyHeld,
    /// <summary>The resource owner is ineligible in this host.</summary>
    OwnerIneligible,
    /// <summary>The resource is permitted to run automatically.</summary>
    AutomaticAdmitted,
    /// <summary>The subscription is passive and in-process.</summary>
    PassiveLocal,
    /// <summary>Only explicit local test delivery is admitted.</summary>
    TestDeliveryOnly,
    /// <summary>Explicit jobs use the isolated in-memory store.</summary>
    IsolatedJobStore,
    /// <summary>An automatic seeder dependency is held.</summary>
    SeederDependencyHeld,
    /// <summary>The seeder requires an explicit request.</summary>
    ManualSeeder,
    /// <summary>Managed configuration can read its existing store.</summary>
    ConfigurationReadOnly,
    /// <summary>Managed configuration can publish and initialize its store.</summary>
    ConfigurationWritable,
    /// <summary>Configuration reload notifications are automatically subscribed.</summary>
    ReloadSubscribed,
    /// <summary>Explicit edits can publish invalidations without automatic reload subscriptions.</summary>
    ReloadManual,
    /// <summary>Only in-process telemetry and local console output are admitted.</summary>
    TelemetryLocalOnly,
    /// <summary>The setup may declare and materialize channels.</summary>
    DataChannelSetupAllowed,
    /// <summary>The setup is held before construction.</summary>
    DataChannelSetupHeld,
    /// <summary>A channel has been materialized by its setup.</summary>
    DataChannelMaterialized,
    /// <summary>A channel has been retired because its role was quarantined.</summary>
    DataChannelRetired,
    /// <summary>The channel setup has not been run.</summary>
    DataChannelHeld,
    /// <summary>The channel setup owner is ineligible.</summary>
    DataChannelDisabled,
    /// <summary>The channel setup endpoints are stopped.</summary>
    DataChannelStopped,
    /// <summary>The channel setup is starting.</summary>
    DataChannelStarting,
    /// <summary>The channel setup has initialized its channels.</summary>
    DataChannelRunning,
    /// <summary>The channel setup is stopping.</summary>
    DataChannelStopping,
    /// <summary>The channel setup lifecycle operation failed.</summary>
    DataChannelFailed,
    /// <summary>The registry permits queries and holds writes and background work.</summary>
    DiscoveryRegistryReadOnly,
    /// <summary>Registration, heartbeat, and election are permitted.</summary>
    DiscoveryRegistryWritable,
    /// <summary>Transactional staging remains available while background dispatch is held.</summary>
    OutboxStagingOnly,
    /// <summary>Automatic transactional outbox dispatch is permitted.</summary>
    OutboxDispatch,
    /// <summary>At least one channel initialized and at least one still needs attention.</summary>
    DataChannelPartiallyRunning,
}
