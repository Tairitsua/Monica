using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Profiling.MemoryDiagnostics.Facades;
using Monica.Profiling.UI.Pages;
using Monica.Profiling.UI.UIMemoryAnalysis.State;
using Monica.Testing.Hosting;
using Monica.UI.Shell.Models;
using Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.Profiling.Modules;

public sealed class ModuleMemoryAnalysisUITests
{
    [Fact]
    public async Task AddMemoryAnalysisUI_WhenHostStarts_ShouldRegisterOneSnapshotPageAndReadCurrentProcess()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var application = await new SnapshotHost().CreateAsync(cancellationToken: cancellation);
        var catalog = application.Services.GetRequiredService<IPageCatalog>();
        var route = UIMemoryAnalysisPage.PAGE_URL.TrimStart('/');

        var page = catalog.GetRegisteredPages().Should().ContainSingle(item =>
            item.RouteTemplates.Any(template => template == route || template.StartsWith(route + "/", StringComparison.Ordinal))).Subject;
        page.ComponentType.Should().Be<UIMemoryAnalysisPage>();
        page.RouteTemplates.Should().Equal(route);
        catalog.GetNavItems().Should().ContainSingle(item =>
            item.Href == UIMemoryAnalysisPage.PAGE_URL && item.CategoryId == BuiltInNavigationCategoryIds.Monitor);

        await using var scope = application.CreateScope(cancellation);
        var before = DateTimeOffset.UtcNow;
        var read = await scope.Resolve<MemoryDiagnosticsFacade>().GetCurrentSnapshotAsync();

        read.Status.Should().Be(ResultStatus.Ok);
        read.Message.Should().BeNullOrEmpty();
        read.Data.Should().NotBeNull();
        var snapshot = read.Data!;
        snapshot.CapturedAt.Should().BeOnOrAfter(before).And.BeOnOrBefore(DateTimeOffset.UtcNow);
        snapshot.WorkingSetBytes.Should().BePositive();
        snapshot.ProcessId.Should().Be(Environment.ProcessId);
        if (GC.GetConfigurationVariables().TryGetValue("LOHThreshold", out var threshold) && threshold is long bytes && bytes > 0)
            snapshot.LargeObjectThresholdBytes.Should().Be(bytes);
        else
            snapshot.LargeObjectThresholdBytes.Should().BeNull();

        if (snapshot.LastCollection is { } collection)
        {
            collection.GCIndex.Should().BePositive();
            collection.GenerationDetails.Select(details => details.Generation).Should().OnlyHaveUniqueItems();
        }

        var state = scope.Resolve<MemoryAnalysisPageState>();
        await state.RefreshAsync();
        state.Failure.Should().BeNull();
        state.Snapshot.Should().NotBeNull();
    }

    private sealed class SnapshotHost : MonicaTestApplicationFactory<SnapshotHost>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.Profiling");

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            builder.Environment.ApplicationName = typeof(ModuleMemoryAnalysisUI).Assembly.GetName().Name!;
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(MemoryAnalysisPermissions.Group).AllowAnonymous());
            builder.AddMemoryAnalysisUI();
        }
    }
}
