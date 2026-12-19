using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Diagnostics.Facades;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Results;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Core.Modularity;

public sealed class ModuleDiagnosticsSnapshotLifecycleTests
{
    [Fact]
    public async Task GetSnapshot_WhenWebCompositionFinishes_ShouldFreezeCompletedWorkerTimingsAndCacheTheFinalRevision()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddAuthorization(auth => auth.For(ModuleSystemPermissions.View).AllowAnonymous());
            monica.AddModuleSystem();
            monica.AddModule<StartupWorkProbeModuleOne, StartupWorkProbeModuleOneOption>(options =>
                options.AddConfigureServicesWork("registration-work", static () => { }));
        });

        await using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var facade = scope.ServiceProvider.GetRequiredService<ModuleDiagnosticsFacade>();

        var firstResult = await facade.GetSnapshotAsync();
        var secondResult = await facade.GetSnapshotAsync();

        firstResult.Status.Should().Be(ResultStatus.Ok);
        secondResult.Status.Should().Be(ResultStatus.Ok);
        firstResult.Data.Should().NotBeNull();
        secondResult.Data.Should().NotBeNull();
        var first = firstResult.Data!;
        var second = secondResult.Data!;
        first.IsFinal.Should().BeFalse();
        second.IsFinal.Should().BeFalse();
        second.Revision.Should().BeGreaterThan(first.Revision);
        second.Should().NotBeSameAs(first);
        var work = second.TraceSpans.Should().ContainSingle(span =>
            span.Kind == ModuleDiagnosticsTraceSpanKind.StartupWork && span.Name == "registration-work").Which;
        work.IsComplete.Should().BeTrue();
        second.Summary.ActiveStartupWorkCount.Should().Be(0);

        host.UseMonica();
        host.MapMonica();

        var terminalResult = await facade.GetSnapshotAsync();
        var repeatedResult = await facade.GetSnapshotAsync();

        terminalResult.Status.Should().Be(ResultStatus.Ok);
        repeatedResult.Status.Should().Be(ResultStatus.Ok);
        terminalResult.Data.Should().NotBeNull();
        var terminal = terminalResult.Data!;
        terminal.IsFinal.Should().BeTrue();
        terminal.Outcome.Should().Be(ModuleCompositionOutcome.Succeeded);
        terminal.Revision.Should().BeGreaterThan(second.Revision);
        repeatedResult.Data.Should().BeSameAs(terminal);
        repeatedResult.Data!.Revision.Should().Be(terminal.Revision);
        terminal.TraceSpans.Single(span => span.Kind == ModuleDiagnosticsTraceSpanKind.StartupWork)
            .DurationMs.Should().Be(work.DurationMs);
    }
}
