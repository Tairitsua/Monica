using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Diagnostics.Facades;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Diagnostics.Services;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Results;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Core.Modularity;

[Collection(BlockingConcurrencyCollection.Name)]
public sealed class ModuleDiagnosticsSnapshotConcurrencyTests
{
    private static readonly TimeSpan HANG_GUARD = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task GetSnapshot_WhenFirstTerminalProjectionIsConcurrent_ShouldPublishOneCachedInstance()
    {
        using var projectionGate = new SnapshotProjectionGate();
        using var host = CreateHost();
        using var diagnosticsScope = host.Services.CreateScope();
        var facade = diagnosticsScope.ServiceProvider.GetRequiredService<ModuleDiagnosticsFacade>();
        var diagnostics = host.Services.GetRequiredService<ModuleDiagnosticsService>();
        diagnostics.SetSnapshotProjectionObserver(projectionGate.WaitForRelease);
        try
        {
            var firstProjection = Task.Factory.StartNew(
                facade.GetSnapshotAsync,
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).Unwrap();
            projectionGate.WaitUntilEntered(HANG_GUARD, TestContext.Current.CancellationToken);
            var competingProjection = await facade.GetSnapshotAsync();
            projectionGate.Release();
            var firstResult = await firstProjection.WaitAsync(
                HANG_GUARD,
                TestContext.Current.CancellationToken);
            var results = new[] { firstResult, competingProjection, await facade.GetSnapshotAsync() };

            results.Should().OnlyContain(result => result.Status == ResultStatus.Ok && result.Data != null);
            var snapshots = results.Select(static result => result.Data!).ToArray();
            snapshots.Should().OnlyContain(static snapshot =>
                snapshot.IsFinal && snapshot.Outcome == ModuleCompositionOutcome.Succeeded);
            snapshots.Should().OnlyContain(snapshot => ReferenceEquals(snapshot, snapshots[0]));
            snapshots.Select(static snapshot => snapshot.Revision).Should().OnlyContain(revision =>
                revision == snapshots[0].Revision);
        }
        finally
        {
            projectionGate.Release();
            diagnostics.SetSnapshotProjectionObserver(null);
        }
    }

    [Fact]
    public async Task GetSnapshot_WhenLiveProjectionCompletesAfterTerminalPublication_ShouldReturnTerminalInstance()
    {
        using var projectionGate = new SnapshotProjectionGate();
        var builder = WebApplication.CreateBuilder();
        builder.AddMonica(ConfigureModules);
        await using var host = builder.Build();
        using var diagnosticsScope = host.Services.CreateScope();
        var facade = diagnosticsScope.ServiceProvider.GetRequiredService<ModuleDiagnosticsFacade>();
        var diagnostics = host.Services.GetRequiredService<ModuleDiagnosticsService>();
        try
        {
            var initial = (await facade.GetSnapshotAsync()).Data!;
            diagnostics.SetSnapshotProjectionObserver(projectionGate.WaitForRelease);
            var inFlightLiveProjection = Task.Factory.StartNew(
                async () => (await facade.GetSnapshotAsync()).Data!,
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).Unwrap();
            projectionGate.WaitUntilEntered(HANG_GUARD, TestContext.Current.CancellationToken);

            host.UseMonica();
            host.MapMonica();
            var terminal = (await facade.GetSnapshotAsync()).Data!;
            projectionGate.Release();
            var lateProjectionResult = await inFlightLiveProjection.WaitAsync(
                HANG_GUARD,
                TestContext.Current.CancellationToken);
            var repeated = (await facade.GetSnapshotAsync()).Data!;

            initial.IsFinal.Should().BeFalse();
            initial.Outcome.Should().BeNull();
            terminal.IsFinal.Should().BeTrue();
            terminal.Outcome.Should().Be(ModuleCompositionOutcome.Succeeded);
            terminal.Revision.Should().BeGreaterThan(initial.Revision);
            terminal.CompositionId.Should().Be(initial.CompositionId);
            terminal.CapturedAtUtc.Should().BeOnOrAfter(initial.CapturedAtUtc);
            lateProjectionResult.Should().BeSameAs(terminal);
            repeated.Should().BeSameAs(terminal);
        }
        finally
        {
            projectionGate.Release();
            diagnostics.SetSnapshotProjectionObserver(null);
        }
    }

    private static IHost CreateHost()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(ConfigureModules);
        return builder.Build();
    }

    private static void ConfigureModules(IMonicaBuilder monica)
    {
        monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
        monica.AddAuthorization(auth => auth.For(ModuleSystemPermissions.View).AllowAnonymous());
        monica.AddModuleSystem();
    }
}

internal sealed class SnapshotProjectionGate : IDisposable
{
    private readonly ManualResetEventSlim _entered = new(initialState: false);
    private readonly ManualResetEventSlim _release = new(initialState: false);
    private int _claimed;

    internal void WaitUntilEntered(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!_entered.Wait(timeout, cancellationToken))
        {
            throw new TimeoutException("The controlled diagnostics projection did not start.");
        }
    }

    internal void WaitForRelease()
    {
        if (Interlocked.Exchange(ref _claimed, 1) != 0)
        {
            return;
        }

        _entered.Set();
        _release.Wait();
    }

    internal void Release() => _release.Set();

    public void Dispose()
    {
        _entered.Dispose();
        _release.Dispose();
    }
}
