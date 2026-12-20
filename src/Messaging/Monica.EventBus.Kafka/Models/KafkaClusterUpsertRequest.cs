using Monica.Core.Configuration;
using Monica.Kafka;

namespace Monica.EventBus.Kafka.Models;

/// <summary>Redacted connection and write precondition at the time an editor or delete confirmation is opened.</summary>
public sealed record KafkaClusterDraft(KafkaClusterConfig? Cluster, OptionsRevision Revision);

/// <summary>
/// Creates a connection when OriginalClusterId is null. For an edit, the ID is immutable and blank
/// credential inputs leave the corresponding stored fields untouched.
/// </summary>
public sealed record KafkaClusterUpsertRequest(KafkaClusterConfig Cluster, OptionsRevision Revision, string? OriginalClusterId);
