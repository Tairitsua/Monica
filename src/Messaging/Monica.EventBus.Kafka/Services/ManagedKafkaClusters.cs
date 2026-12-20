using Microsoft.Extensions.Options;
using Monica.Core.Configuration;
using Monica.EventBus.Kafka.Configurations;
using Monica.EventBus.Kafka.Models;
using Monica.Kafka;

namespace Monica.EventBus.Kafka.Services;

/// <summary>Connects the selected options type to the workbench while keeping runtime lookups on the monitor.</summary>
internal interface IManagedKafkaClusters
{
    IEnumerable<KafkaClusterConfig> GetConnections();
    Task<KafkaClusterDraft> OpenAsync(string? id, CancellationToken ct);
    Task<OptionsWriteResult> SaveAsync(KafkaClusterUpsertRequest request, CancellationToken ct);
    Task<OptionsWriteResult> DeleteAsync(string id, OptionsRevision revision, CancellationToken ct);
}

internal sealed class ManagedKafkaClusters<T>(IOptionsMonitor<T> options, IOptionsEditor<T> editor,
    KafkaPerformanceCache samples)
    : IManagedKafkaClusters where T : OptionsKafkaClusters
{
    public IEnumerable<KafkaClusterConfig> GetConnections() =>
        options.CurrentValue.KafkaClusterConfigs.Select(settings => settings.ToConnection());

    public async Task<KafkaClusterDraft> OpenAsync(string? id, CancellationToken ct)
    {
        var document = await editor.ReadAsync(ct);
        if (id is null) return new(null, document.Revision);
        var config = document.Value.KafkaClusterConfigs.Single(item => item.ClusterId == id).ToConnection();
        config.SaslUsername = null;
        config.SaslPassword = null;
        return new(config, document.Revision);
    }

    public Task<OptionsWriteResult> SaveAsync(KafkaClusterUpsertRequest request, CancellationToken ct)
    {
        var cluster = request.Cluster;
        return editor.UpdateAsync(request.Revision, edit =>
        {
            if (request.OriginalClusterId is null)
            {
                if (!edit.AddIfMissing(x => x.KafkaClusterConfigs, KafkaClusterSettings.FromConnection(cluster)))
                    throw new ArgumentException("That Kafka cluster ID is already in use.");
                return;
            }

            if (request.OriginalClusterId != cluster.ClusterId)
                throw new ArgumentException("A Kafka cluster ID cannot be renamed.");
            edit.UpdateItem(x => x.KafkaClusterConfigs, cluster.ClusterId, item =>
            {
                var before = item.Value.ToConnection();
                if (cluster.DisplayName != before.DisplayName) item.Set(x => x.DisplayName, cluster.DisplayName);
                if (cluster.BootstrapServers != before.BootstrapServers) item.Set(x => x.BootstrapServers, cluster.BootstrapServers);
                if (cluster.ClientId != before.ClientId) item.Set(x => x.ClientId, cluster.ClientId);
                if (cluster.SecurityProtocol != before.SecurityProtocol) item.Set(x => x.SecurityProtocol, cluster.SecurityProtocol);
                if (cluster.SaslMechanism != before.SaslMechanism) item.Set(x => x.SaslMechanism, cluster.SaslMechanism);
                if (cluster.SaslUsername is not null) item.Set(x => x.SaslUsername, cluster.SaslUsername);
                if (cluster.SaslPassword is not null) item.Set(x => x.SaslPassword, cluster.SaslPassword);
                if (cluster.SslCaLocation != before.SslCaLocation) item.Set(x => x.SslCaLocation, cluster.SslCaLocation);
                if (cluster.JmxEndpoint != before.JmxEndpoint) item.Set(x => x.JmxEndpoint, cluster.JmxEndpoint);
                if (cluster.CredentialsManagedExternally != before.CredentialsManagedExternally)
                    item.Set(x => x.CredentialsManagedExternally, cluster.CredentialsManagedExternally);
            });
        }, $"Save Kafka console cluster {cluster.ClusterId}", ct);
    }

    public async Task<OptionsWriteResult> DeleteAsync(string id, OptionsRevision revision, CancellationToken ct)
    {
        var result = await editor.UpdateAsync(revision, edit => edit.RemoveItem(x => x.KafkaClusterConfigs, id),
            $"Remove Kafka console cluster {id}", ct);
        if (result.IsSuccess) samples.Forget(id);
        return result;
    }
}
