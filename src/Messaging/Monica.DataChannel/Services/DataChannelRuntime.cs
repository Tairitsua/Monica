using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.ApplicationRoles;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Core.TypeDiscovery.Models;
using Monica.DataChannel.Abstractions;
using Monica.DataChannel.Models;
using Monica.DataChannel.Pipeline;
using Monica.Modules;

namespace Monica.DataChannel.Services;

/// <summary>Owns setup admission, channel identity and endpoint lifetimes for one host.</summary>
internal sealed class DataChannelRuntime : IDataChannelRegistrar, IDataChannelManager, IDataChannelLifecycle, IRuntimeResourceSource
{
    private readonly object _syncRoot = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly IServiceProvider _services;
    private readonly MonicaApplication _application;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<DataChannelRuntime> _logger;
    private readonly int _initThreadCount;
    private readonly Dictionary<string, SetupEntry> _setups;
    private readonly Dictionary<string, SetupEntry> _channelOwners = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DataChannel> _channels = new(StringComparer.Ordinal);
    private bool _configured;
    private bool _stopping;
    private Task? _shutdown;
    private readonly CancellationTokenSource _shutdownCancellation;
    private readonly CancellationToken _shutdownToken;

    public DataChannelRuntime(IServiceProvider services, MonicaApplication application,
        IEnumerable<DataChannelSetupRegistration> registrations, IHostApplicationLifetime lifetime,
        IOptions<ModuleDataChannelOption> options, ILogger<DataChannelRuntime> logger)
    {
        _services = services;
        _application = application;
        _lifetime = lifetime;
        _logger = logger;
        _initThreadCount = options.Value.InitThreadCount;
        _shutdownCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        _shutdownToken = _shutdownCancellation.Token;
        var placement = services.GetService<IRolePlacement>();
        _setups = registrations.Select(registration => new SetupEntry(registration,
            placement?.GetRoleId(registration.ImplementationType, registration.RegistrationOwner))).ToDictionary(entry => entry.Id, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public void Add(string id, Action<ChannelPipelineBuilder> configure, string? groupId = null) =>
        throw new InvalidOperationException("Data-channel registration is confined to the selected setup callback.");

    internal async Task PrepareAutomaticAsync(IApplicationBuilder? webHost = null)
    {
        if (_configured) return;
        var automatic = _setups.Values.Where(entry => entry.Registration.Mode == ActivationMode.Automatic).ToArray();
        try
        {
            // Detect duplicate identities across every automatic declaration before building any endpoint.
            foreach (var entry in automatic) Declare(entry);
            foreach (var entry in automatic) await MaterializeAsync(entry, atStartup: true);
            // These callbacks can mutate the host and cannot be rolled back. Only committed setups reach them.
            foreach (var component in ApplicationComponents())
            {
                if (webHost is null)
                    throw new InvalidOperationException($"Data-channel component '{component.GetType().Name}' requires an ASP.NET Core host.");
                component.ConfigApplicationBuilder(webHost);
            }
            _configured = true;
        }
        catch (Exception original)
        {
            try { await ShutdownAsync(); }
            catch (Exception cleanup) { throw new AggregateException(original, cleanup); }
            throw;
        }
    }

    internal void ConfigureEndpoints(IApplicationBuilder app)
    {
        foreach (var component in ApplicationComponents()) component.ConfigEndpoints(app);
    }

    private IEnumerable<IApplicationBuilderConfigurable> ApplicationComponents() =>
        FetchAll().SelectMany(channel => channel.Pipe.GetComponents()).OfType<IApplicationBuilderConfigurable>();

    private Action<int>? _reportAutomaticFailures;

    internal async Task InitializeAutomaticAsync(Action<int> reportFailures, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdownToken);
        cancellationToken = linked.Token;
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            foreach (var entry in _setups.Values.Where(entry => entry.Registration.Mode == ActivationMode.Automatic))
            {
                try { await StartCoreAsync(entry, cancellationToken); }
                catch (ChannelStartupException failure)
                {
                    // The failed endpoint attempts have already logged their exceptions with channel identities.
                    _logger.LogWarning("Data-channel setup {SetupId} needs attention. {Summary}", entry.Id, failure.Summary);
                }
            }
            _reportAutomaticFailures = reportFailures;
            ReportAutomaticHealth();
        }
        finally { _lifecycle.Release(); }
    }

    private void ReportAutomaticHealth() =>
        _reportAutomaticFailures?.Invoke(_setups.Values.Count(entry => entry.Registration.Mode == ActivationMode.Automatic &&
            entry.State is DataChannelSetupState.PartiallyRunning or DataChannelSetupState.Failed));

    /// <inheritdoc />
    public IReadOnlyList<DataChannelSetupSnapshot> GetSetups()
    {
        lock (_syncRoot)
            return _setups.Values.Select(entry => new DataChannelSetupSnapshot
            {
                Id = entry.Id,
                ImplementationType = entry.Registration.ImplementationType.FullName!,
                Owner = _application.TypeActivation?.GetWorkloadOwner(entry.Registration.ImplementationType, entry.Registration.RegistrationOwner)
                    ?? entry.Registration.RegistrationOwner?.FullName,
                Mode = entry.Registration.Mode,
                State = entry.State,
                ChannelIds = entry.Definitions?.Select(builder => builder.Id).ToArray() ?? [],
                Error = entry.Error
            }).ToArray();
    }

    /// <inheritdoc />
    public Task StartSetupAsync(string setupId, CancellationToken cancellationToken = default) =>
        ExecuteAsync(setupId, StartCoreAsync, cancellationToken);

    /// <inheritdoc />
    public Task StopSetupAsync(string setupId, CancellationToken cancellationToken = default) =>
        ExecuteAsync(setupId, (entry, _) => StopCoreAsync(entry), cancellationToken);

    /// <inheritdoc />
    public Task RestartSetupAsync(string setupId, CancellationToken cancellationToken = default) =>
        ExecuteAsync(setupId, async (entry, token) =>
        {
            await StopCoreAsync(entry);
            await StartCoreAsync(entry, token);
        }, cancellationToken);

    private async Task ExecuteAsync(string setupId, Func<SetupEntry, CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(setupId);
        lock (_syncRoot) ObjectDisposedException.ThrowIf(_stopping, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.ApplicationStopping, _shutdownToken);
        var token = linked.Token;
        token.ThrowIfCancellationRequested();
        if (!await _lifecycle.WaitAsync(0, token))
            throw new InvalidOperationException("A data-channel lifecycle operation is already in progress in this host.");
        try
        {
            token.ThrowIfCancellationRequested();
            SetupEntry entry;
            lock (_syncRoot)
            {
                if (_stopping) throw new InvalidOperationException("The data-channel host is stopping.");
                if (!_configured) throw new InvalidOperationException("The data-channel host has not completed composition.");
                entry = _setups.GetValueOrDefault(setupId) ?? throw new KeyNotFoundException($"Data-channel setup '{setupId}' was not found.");
                if (entry.Registration.Mode == ActivationMode.Disabled)
                    throw new InvalidOperationException($"Data-channel setup '{setupId}' belongs to an owner that is disabled in this host.");
            }
            if (entry.RollbackFailed)
                throw new InvalidOperationException(entry.Error);
            try { await action(entry, token); }
            finally
            {
                if (entry.Registration.Mode == ActivationMode.Automatic) ReportAutomaticHealth();
            }
        }
        catch (ChannelIdentityConflictException duplicate)
        {
            throw new InvalidOperationException(duplicate.Message, duplicate);
        }
        finally { _lifecycle.Release(); }
    }

    private void Declare(SetupEntry entry)
    {
        if (entry.Definitions is not null) return;
        var registrar = new SetupRegistrar();
        try
        {
            var setup = (IDataChannelSetup)_services.GetRequiredService(entry.Registration.ImplementationType);
            setup.Setup(registrar);
        }
        finally { registrar.Close(); }
        foreach (var builder in registrar.Builders) builder.ValidateTypedServices(_services);
        lock (_syncRoot)
        {
            foreach (var builder in registrar.Builders)
                if (_channelOwners.ContainsKey(builder.Id))
                    throw new ChannelIdentityConflictException(builder.Id);
            entry.Definitions = registrar.Builders.ToArray();
            foreach (var builder in entry.Definitions) _channelOwners.Add(builder.Id, entry);
        }
    }

    private async Task MaterializeAsync(SetupEntry entry, bool atStartup = false)
    {
        if (entry.Materialized) return;
        var channels = new List<DataChannel>();
        try
        {
            foreach (var builder in entry.Definitions!)
            {
                var pipeline = await builder.BuildAsync(_services, _shutdownToken);
                var channel = new DataChannel(pipeline) { Reinitializer = token => ReinitializeAsync(entry, pipeline, token) };
                channels.Add(channel);
                if (!atStartup && pipeline.GetComponents().OfType<IApplicationBuilderConfigurable>().Any())
                    throw new InvalidOperationException($"Data-channel setup '{entry.Id}' requires startup-time HTTP configuration and cannot be first materialized at runtime. Use Automatic startup for this setup.");
            }
            lock (_syncRoot)
            {
                entry.Channels = channels.ToArray();
                entry.Materialized = true;
                foreach (var channel in channels)
                {
                    _channels.Add(channel.Id, channel);
                    RecordActivation(entry, $"DataChannel:channel:{channel.Id}", "Materialized by its selected setup; readiness is reported by the channel.", ResourceActivationReasonCode.DataChannelMaterialized);
                }
            }
        }
        catch (Exception original)
        {
            var failures = new List<Exception> { original };
            foreach (var channel in channels.AsEnumerable().Reverse())
            {
                try { await channel.Pipe.DisposeAsync(); }
                catch (Exception exception) { failures.Add(exception); }
            }
            if (failures.Count > 1) throw new PipelineRollbackException(failures);
            throw;
        }
    }

    private async Task StartCoreAsync(SetupEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (entry.State == DataChannelSetupState.Running) return;
        if (entry.State != DataChannelSetupState.PartiallyRunning)
            SetState(entry, DataChannelSetupState.Starting);
        try
        {
            Declare(entry);
            await MaterializeAsync(entry);
        }
        catch (Exception exception)
        {
            // Provisional endpoints are not owned by the setup after a failed build rollback.
            entry.RollbackFailed = exception is PipelineRollbackException;
            SetState(entry, DataChannelSetupState.Failed, entry.RollbackFailed
                ? "Pipeline rollback failed. Restart the host before rebuilding this setup."
                : $"Data-channel composition failed ({exception.GetType().Name}).");
            throw;
        }

        var targets = entry.Channels.Where(channel => !channel.Pipe.IsInitialized).ToArray();
        var failures = new ConcurrentQueue<Exception>();
        try
        {
            await Parallel.ForEachAsync(targets, new ParallelOptions
            {
                MaxDegreeOfParallelism = _initThreadCount,
                CancellationToken = cancellationToken
            }, async (channel, token) =>
            {
                try { await channel.Pipe.InitAsync(token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    // Each pipeline owns its failed attempt. Let the remaining queued channels start.
                    failures.Enqueue(exception);
                }
            });
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var cleanup = await StopChannelsAsync(targets.Where(channel => channel.Pipe.IsInitialized));
            if (cleanup.Count > 0)
                _logger.LogWarning("Rollback of cancelled setup {SetupId} failed on {Count} channels.", entry.Id, cleanup.Count);
            UpdateInitializationState(entry, "Startup was cancelled.");
            throw;
        }

        UpdateInitializationState(entry);
        if (!failures.IsEmpty) throw new ChannelStartupException(entry.Error!, failures);
    }

    private void UpdateInitializationState(SetupEntry entry, string? reason = null)
    {
        var missing = entry.Channels.Where(channel => !channel.Pipe.IsInitialized).ToArray();
        if (missing.Length == 0 && reason is null)
        {
            SetState(entry, DataChannelSetupState.Running);
            return;
        }

        var running = entry.Channels.Length - missing.Length;
        var summary = $"{running} of {entry.Channels.Length} channels initialized.";
        if (missing.Length > 0)
            summary += $" Check {string.Join(", ", missing.Take(5).Select(channel => channel.Id))}.";
        SetState(entry, running > 0 ? DataChannelSetupState.PartiallyRunning : DataChannelSetupState.Failed,
            reason is null ? summary : $"{reason} {summary}");
    }

    private async Task StopCoreAsync(SetupEntry entry)
    {
        if (entry.State is DataChannelSetupState.Held or DataChannelSetupState.Stopped) return;
        SetState(entry, DataChannelSetupState.Stopping);
        var failures = await StopChannelsAsync(entry.Channels);
        if (failures.Count > 0)
        {
            var exception = new AggregateException(failures);
            SetState(entry, DataChannelSetupState.Failed, $"Channel cleanup failed for {failures.Count} channel(s). Inspect the failed registrations.");
            throw exception;
        }
        SetState(entry, DataChannelSetupState.Stopped);
    }

    private static async Task<List<Exception>> StopChannelsAsync(IEnumerable<DataChannel> channels)
    {
        var failures = new List<Exception>();
        foreach (var channel in channels.Reverse())
        {
            try { await channel.Pipe.StopAsync(); }
            catch (Exception exception) { failures.Add(exception); }
        }
        return failures;
    }

    private Task ReinitializeAsync(SetupEntry entry, ChannelPipeline pipeline, CancellationToken cancellationToken) =>
        ExecuteAsync(entry.Id, async (_, token) =>
        {
            if (entry.State is not (DataChannelSetupState.Running or DataChannelSetupState.PartiallyRunning or DataChannelSetupState.Failed))
                throw new InvalidOperationException($"Data-channel setup '{entry.Id}' is stopped. Start the setup before reinitializing a channel.");
            try { await pipeline.InitAsync(token); }
            finally { UpdateInitializationState(entry); }
        }, cancellationToken);

    private void SetState(SetupEntry entry, DataChannelSetupState state, string? error = null)
    {
        lock (_syncRoot)
        {
            entry.UpdatedAt = DateTime.UtcNow;
            entry.State = state;
            entry.Error = error;
            RecordActivation(entry, $"DataChannel:setup:{entry.Registration.ImplementationType.FullName}",
                $"Setup lifecycle: {state}. Inspect DataChannel for channel readiness and operation errors.",
                state switch
                {
                    DataChannelSetupState.Held => ResourceActivationReasonCode.DataChannelHeld,
                    DataChannelSetupState.Disabled => ResourceActivationReasonCode.DataChannelDisabled,
                    DataChannelSetupState.Stopped => ResourceActivationReasonCode.DataChannelStopped,
                    DataChannelSetupState.Starting => ResourceActivationReasonCode.DataChannelStarting,
                    DataChannelSetupState.Running => ResourceActivationReasonCode.DataChannelRunning,
                    DataChannelSetupState.PartiallyRunning => ResourceActivationReasonCode.DataChannelPartiallyRunning,
                    DataChannelSetupState.Stopping => ResourceActivationReasonCode.DataChannelStopping,
                    _ => ResourceActivationReasonCode.DataChannelFailed
                },
                state == DataChannelSetupState.Disabled ? ActivationMode.Disabled : entry.Registration.Mode);
        }
    }

    private void RecordActivation(SetupEntry entry, string key, string reason, ResourceActivationReasonCode code, ActivationMode? mode = null) => _application.RecordActivation(new ResourceActivation
    {
        Key = key,
        ImplementationType = entry.Registration.ImplementationType,
        RegistrationOwner = entry.Registration.RegistrationOwner,
        Kind = TypeActivationKind.DataChannel,
        Mode = mode ?? entry.Registration.Mode,
        ModuleType = typeof(ModuleDataChannel),
        Reason = reason,
        ReasonCode = code
    });

    /// <inheritdoc />
    public DataChannel? Fetch(string id) { lock (_syncRoot) return _channels.GetValueOrDefault(id); }
    /// <inheritdoc />
    public IReadOnlyList<DataChannel> FetchGroup(string groupId) => FetchAll().Where(channel => channel.Pipe.GroupId == groupId).ToArray();
    /// <inheritdoc />
    public IReadOnlyList<DataChannel> FetchAll() { lock (_syncRoot) return _channels.Values.ToArray(); }

    /// <inheritdoc />
    public IEnumerable<RuntimeResource> GetResources()
    {
        lock (_syncRoot)
        {
            return _channels.Values.Select(channel =>
            {
                var pipe = channel.Pipe;
                var owner = _channelOwners[channel.Id];
                var state = pipe.CaptureInitializationState();
                var inbound = pipe.Inbound.Capture();
                var outbound = pipe.Outbound.Capture();
                var latest = inbound.LastCompletedAt is null || outbound.LastCompletedAt > inbound.LastCompletedAt
                    ? outbound.LastCompletedAt : inbound.LastCompletedAt;
                var health = state switch
                {
                    { IsInitializing: true } => RuntimeResourceHealth.Initializing,
                    { IsInitialized: true, IsNotAvailable: false } => RuntimeResourceHealth.Healthy,
                    _ when owner.State is DataChannelSetupState.Stopped or DataChannelSetupState.Stopping => RuntimeResourceHealth.Unknown,
                    { IsNotAvailable: true } => RuntimeResourceHealth.Unhealthy,
                    _ => RuntimeResourceHealth.Initializing
                };
                var status = state.IsInitializing ? "Initializing"
                    : state.IsInitialized ? state.IsNotAvailable ? "Unavailable" : "Running"
                    : state.Error is not null ? "Failed" : owner.State.ToString();
                return new RuntimeResource(pipe.Id, pipe.InstanceId, pipe.Id, owner.Registration.ImplementationType,
                    pipe.GroupId, owner.RoleId, status, health, pipe.RegisteredAt,
                    state.UpdatedAt > owner.UpdatedAt ? state.UpdatedAt : owner.UpdatedAt, state.Error,
                    LastProgressAt: latest, Completed: inbound.Completed + outbound.Completed) { Kind = "DataChannel" };
            }).ToArray();
        }
    }

    internal Task ShutdownAsync()
    {
        lock (_syncRoot)
        {
            _stopping = true;
            return _shutdown ??= ShutdownCoreAsync();
        }
    }

    private async Task ShutdownCoreAsync()
    {
        // Cancellation callbacks and endpoint cleanup must run outside the snapshot lock.
        await Task.Yield();
        var failures = new List<Exception>();
        try { await _shutdownCancellation.CancelAsync(); }
        catch (Exception exception) { failures.Add(exception); }
        await _lifecycle.WaitAsync();
        try
        {
            _reportAutomaticFailures = null;
            foreach (var entry in _setups.Values.Where(entry => entry.Materialized))
            {
                SetState(entry, DataChannelSetupState.Stopping);
                var entryFailures = new List<Exception>();
                foreach (var channel in entry.Channels.Reverse())
                {
                    try { await channel.Pipe.DisposeAsync(); }
                    catch (Exception exception) { entryFailures.Add(exception); }
                }
                failures.AddRange(entryFailures);
                SetState(entry, entryFailures.Count == 0 ? DataChannelSetupState.Stopped : DataChannelSetupState.Failed,
                    entryFailures.Count == 0 ? null : $"Channel cleanup failed for {entryFailures.Count} channel(s) during shutdown.");
            }
        }
        finally { _lifecycle.Release(); _shutdownCancellation.Dispose(); }
        if (failures.Count > 0) throw new AggregateException(failures).Flatten();
    }

    private sealed class ChannelIdentityConflictException(string id) : InvalidOperationException($"Data channel '{id}' is already registered in the current host.");

    private sealed class SetupEntry(DataChannelSetupRegistration registration, string? roleId)
    {
        public string Id { get; } = $"{registration.ImplementationType.Assembly.GetName().Name}:{registration.ImplementationType.FullName}";
        public DataChannelSetupRegistration Registration { get; } = registration;
        public string? RoleId { get; } = roleId;
        public DataChannelSetupState State { get; set; } = registration.Mode == ActivationMode.Disabled
            ? DataChannelSetupState.Disabled : registration.Mode == ActivationMode.Manual ? DataChannelSetupState.Held : DataChannelSetupState.Stopped;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public string? Error { get; set; }
        public ChannelPipelineBuilder[]? Definitions { get; set; }
        public DataChannel[] Channels { get; set; } = [];
        public bool Materialized { get; set; }
        public bool RollbackFailed { get; set; }
    }

    private sealed class SetupRegistrar : IDataChannelRegistrar
    {
        private readonly Dictionary<string, ChannelPipelineBuilder> _builders = new(StringComparer.Ordinal);
        private bool _closed;
        public IEnumerable<ChannelPipelineBuilder> Builders => _builders.Values;
        public void Close() => _closed = true;
        public void Add(string id, Action<ChannelPipelineBuilder> configure, string? groupId = null)
        {
            if (_closed) throw new InvalidOperationException("The data-channel setup callback has completed; registration is closed.");
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            ArgumentNullException.ThrowIfNull(configure);
            var builder = new ChannelPipelineBuilder();
            configure(builder);
            builder.Prepare(id, groupId);
            if (!_builders.TryAdd(id, builder))
                throw new ChannelIdentityConflictException(id);
        }
    }
}

internal sealed class ChannelStartupException(string summary, IEnumerable<Exception> failures)
    : AggregateException(summary, failures)
{
    internal string Summary { get; } = summary;
}
