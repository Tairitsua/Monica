using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Modules;
using Monica.ServiceDiscovery.Models;

namespace Monica.ServiceDiscovery.Services.Support;

/// <summary>One identity per host. Only successful registration writes can schedule a snapshot.</summary>
internal sealed class ReplicaRun(IMonicaApplicationOptions application, IOptions<ModuleServiceDiscoveryOption> options,
    TimeProvider clock)
{
    internal static readonly TimeSpan Retention = TimeSpan.FromMinutes(30);
    private volatile ReplicaPublication _publication = new(Guid.CreateVersion7(clock.GetUtcNow()), clock.GetUtcNow(), options.Value.EnableReplicaDiagnostics);
    private readonly Channel<InstanceState>? _pending = options.Value.EnableReplicaDiagnostics
        ? Channel.CreateBounded<InstanceState>(new BoundedChannelOptions(1)
        {
            SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest
        }) : null;

    internal string? Scope => application.DeploymentScope;
    internal ReplicaPublication Publication => _publication;
    internal void Published(DateTimeOffset at) => _publication = _publication with { PublishedAt = at, Failed = false };
    internal void Failed() => _publication = _publication with { Failed = true };

    internal void Stamp(InstanceState instance)
    {
        var election = options.Value.Election;
        var diagnostics = instance.Diagnostics ?? new ServiceInstanceDiagnostics(null, election.HeartbeatPeriod,
            election.RegistrationTTL, null, null);
        instance.Diagnostics = diagnostics with { Publication = _publication };
    }

    internal void Schedule(InstanceState instance) => _pending?.Writer.TryWrite(instance);
    internal IAsyncEnumerable<InstanceState> Pending(CancellationToken token) => _pending!.Reader.ReadAllAsync(token);

    // Delimiters and glob metacharacters in a scope or application ID must never widen a scan.
    internal string Prefix(string appId) => $"run:{Encode(Scope ?? string.Empty)}:{Encode(appId)}:";
    private static string Encode(string value) => Convert.ToHexString(Encoding.UTF8.GetBytes(value));
}
