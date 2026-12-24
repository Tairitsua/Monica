using System.Diagnostics;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core.Modularity.Extensions;
using Monica.Core.ObservableInstance.Facades;
using Monica.Core.ObservableInstance.Models;
using Monica.Core.ObservableInstance.Services;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Testing.Authorization;
using Xunit;

namespace Test.Monica.Core.ObservableInstance;

public sealed class ObservableSnapshotTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Storm_RetainsLastTenAndPreservesCountersAndHealthAcrossClear()
    {
        using var monitor = CreateMonitor();
        var source = new Source();
        var facade = CreateFacade(source, monitor);
        var logger = monitor.CreateLogger("pipeline");
        var error = new InvalidOperationException("parser");
        for (var i = 0; i < 5194; i++) Log(logger, source.Current, error);

        var snapshot = (await facade.CaptureAsync(Token)).Data!.Single();
        System.Text.Json.JsonSerializer.Serialize(snapshot).Should().Contain(snapshot.Resource.ResourceType.Name);
        var summary = snapshot.Window!;
        summary.Total.Should().Be(5194);
        summary.Retained.Should().Be(10);
        summary.Evicted.Should().Be(5184);
        summary.Partial.Should().BePositive();
        summary.Entries.Should().BeEmpty();
        var details = (await facade.InspectAsync(snapshot.Identity, Token)).Data!.Window!.Entries;
        details.Select(e => e.Sequence).Should().Equal(Enumerable.Range(5185, 10).Select(i => (long)i));
        (await facade.ClearInstanceHistoryAsync(snapshot.Identity, Token)).IsSuccess().Should().BeTrue();
        var cleared = (await facade.InspectAsync(snapshot.Identity, Token)).Data!;
        cleared.Resource.Should().Be(snapshot.Resource);
        cleared.Window!.Total.Should().Be(5194);
        cleared.Window.Cleared.Should().Be(10);
        cleared.Window.Retained.Should().Be(0);
        cleared.Window.Evicted.Should().Be(5184);
        details.Should().HaveCount(10);
        Log(logger, source.Current, error);
        (await facade.InspectAsync(snapshot.Identity, Token)).Data!.Window!.Entries.Single().Sequence.Should().Be(5195);
    }

    [Fact]
    public async Task Replacement_RejectsOldInspectionAndClearAndIgnoresLateWrites()
    {
        using var monitor = CreateMonitor();
        var source = new Source();
        var facade = CreateFacade(source, monitor);
        var old = source.Current;
        var identity = (await facade.CaptureAsync(Token)).Data!.Single().Identity;
        source.Current = old with { RegistrationId = Guid.NewGuid().ToString("N") };
        var logger = monitor.CreateLogger("same");
        Log(logger, source.Current, new Exception("current"));
        Log(logger, old, new Exception("late"));
        (await facade.InspectAsync(identity, Token)).IsFailure().Should().BeTrue();
        (await facade.ClearInstanceHistoryAsync(identity, Token)).IsFailure().Should().BeTrue();
        var current = (await facade.CaptureAsync(Token, true)).Data!.Single();
        current.Window!.Entries.Single().Message.Should().Be("current");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => facade.ClearInstanceHistoryAsync(current.Identity, canceled.Token));
        monitor.Read(current.Resource.InstanceId, current.Resource.RegistrationId).Retained.Should().Be(1);
    }

    [Fact]
    public async Task SameCategoryAndNestedScopes_CannotMoveEvidenceBetweenConcurrentRegistrations()
    {
        using var monitor = CreateMonitor();
        var logger = monitor.CreateLogger("same");
        var a = new Source().Current;
        var b = new Source().Current with { InstanceId = "orders:I1" };
        using var scope = logger.BeginScope("outer {ChannelId} {ChannelInstanceId}", a.InstanceId, a.RegistrationId);
        await Task.WhenAll(new[] { a, b }.Select(resource => Task.Run(() =>
        {
            for (var i = 0; i < 50; i++) Log(logger, resource, new Exception(resource.InstanceId));
        }, Token)));
        foreach (var resource in new[] { a, b })
        {
            var window = monitor.Read(resource.InstanceId, resource.RegistrationId, true);
            window.Total.Should().Be(50);
            window.Entries.Should().OnlyContain(e => e.CaptureError != null || e.Message == resource.InstanceId);
        }
    }

    [Fact]
    public void Evidence_BoundsAndRedactsDetailsWithoutCallingFormatterOrReusingAnotherStack()
    {
        using var monitor = CreateMonitor();
        var logger = monitor.CreateLogger("worker");
        var id = Guid.NewGuid().ToString("N");
        using var activity = new Activity("operation").SetIdFormat(ActivityIdFormat.W3C).Start();
        var state = new Dictionary<string, object?> { ["InstanceId"] = id, ["InvocationId"] = "42" };
        void Record(Exception exception) => logger.Log(LogLevel.Warning, new EventId(7), state, exception,
            static (_, _) => throw new InvalidOperationException("formatter"));
        Record(new StackError("first", "frame A(CancellationToken cancellationToken)"));
        Record(new StackError("password=hidden", "frame B"));
        Record(new Exception(new string('x', 5000), new IOException("inner")));
        Record(new BadError());
        var events = monitor.Read(id, id, true).Entries;
        events[0].Details.Should().Contain("frame A");
        events[1].Details.Should().Contain("frame B").And.NotContain("frame A").And.NotContain("hidden");
        events[1].InvocationId.Should().Be("42");
        events[1].TraceId.Should().Be(activity.TraceId.ToHexString());
        events[2].CaptureError.Should().NotBeNull();
        events[2].Details.Should().Contain("inner");
        events[2].Message.Length.Should().BeLessThanOrEqualTo(1024);
        events[3].CaptureError.Should().NotBeNull();
        events[3].Details.Should().BeEmpty();
    }

    [Fact]
    public async Task MissingAndConflictingIds_RequireSeparatePermissionAndDoNotAllocateResources()
    {
        using var monitor = CreateMonitor();
        var source = new Source();
        var logger = monitor.CreateLogger("same");
        var resource = source.Current;
        var exception = new Exception("unassigned");
        logger.LogError(exception, "no id");
        logger.LogError(exception, "ambiguous {InstanceId} {ChannelId} {ChannelInstanceId}",
            resource.RegistrationId, resource.InstanceId, resource.RegistrationId);
        logger.LogError(exception, "missing generation {ChannelId}", resource.InstanceId);
        logger.LogInformation(exception, "ignored");
        logger.LogCritical("no exception");
        var facade = new ObservableInstanceFacade(TestPermissions.Create(p => p == ObservableInstancePermissions.View),
            [source], NullLogger<ObservableInstanceFacade>.Instance, monitor);
        var snapshot = (await facade.CaptureAsync(Token)).Data!.Single();
        snapshot.Window!.Total.Should().Be(0);
        (await facade.GetUnassignedExceptionsAsync(Token)).IsFailure().Should().BeTrue();
        (await facade.ClearInstanceHistoryAsync(snapshot.Identity, Token)).IsFailure().Should().BeTrue();
        (await CreateFacade(source, monitor).GetUnassignedExceptionsAsync(Token)).Data!.Total.Should().Be(3);
        var denied = new ObservableInstanceFacade(TestPermissions.Create(_ => false), [source],
            NullLogger<ObservableInstanceFacade>.Instance, monitor);
        (await denied.InspectAsync(snapshot.Identity, Token)).IsFailure().Should().BeTrue();
    }

    [Fact]
    public void HostLimit_MarksMissingCoverageAndPreservesKnownCounts()
    {
        using var monitor = new ExceptionMonitor(Options.Create(new ModuleExceptionMonitorOption { MaxInstances = 1 }));
        var a = new Source().Current;
        var b = new Source().Current;
        var logger = monitor.CreateLogger("same");
        Log(logger, a, new Exception());
        Log(logger, b, new Exception());
        monitor.Read(a.InstanceId, a.RegistrationId).Total.Should().Be(1);
        monitor.Read(b.InstanceId, b.RegistrationId).Incomplete.Should().BeTrue();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ComposedHost_ObservesOnlyLogsAdmittedByTheProviderFilter(bool enabled, bool filtered)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        if (filtered) builder.Logging.AddFilter<ExceptionMonitor>("pipeline", LogLevel.None);
        var resource = new Source();
        builder.Services.AddSingleton<IRuntimeResourceSource>(resource);
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(d => d.ExcludeDefault());
            monica.AddAuthorization(auth => auth.For(ObservableInstancePermissions.View).AllowAnonymous());
            monica.AddObservableInstance();
            if (enabled) monica.AddExceptionMonitor(o => o.MaxRetainedPerInstance = 2);
        });
        using var host = builder.Build();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("pipeline");
        for (var i = 0; i < 4; i++) Log(logger, resource.Current, new Exception());
        using var scope = host.Services.CreateScope();
        var facade = scope.ServiceProvider.GetRequiredService<ObservableInstanceFacade>();
        var snapshot = (await facade.CaptureAsync(Token)).Data!.Single();
        snapshot.Resource.Health.Should().Be(RuntimeResourceHealth.Healthy);
        if (!enabled) snapshot.Window.Should().BeNull();
        else
        {
            snapshot.Window!.Total.Should().Be(filtered ? 0 : 4);
            snapshot.Window.Retained.Should().Be(filtered ? 0 : 2);
        }
    }

    private static ExceptionMonitor CreateMonitor() => new(Options.Create(new ModuleExceptionMonitorOption()));

    private static ObservableInstanceFacade CreateFacade(Source source, ExceptionMonitor monitor) =>
        new(TestPermissions.AllowAll(), [source], NullLogger<ObservableInstanceFacade>.Instance, monitor);

    private static void Log(ILogger logger, RuntimeResource resource, Exception exception) =>
        logger.LogError(exception, "Delivery failed for {ChannelId} ({ChannelInstanceId})",
            resource.InstanceId, resource.RegistrationId);

    private sealed class Source : IRuntimeResourceSource
    {
        internal RuntimeResource Current = new("orders", Guid.NewGuid().ToString("N"), "Orders", typeof(Source),
            "radar", "worker", "Running", RuntimeResourceHealth.Healthy, DateTime.UtcNow, DateTime.UtcNow);
        public IEnumerable<RuntimeResource> GetResources() => [Current];
    }

    private sealed class StackError(string message, string frame) : Exception(message)
    {
        public override string StackTrace => frame;
    }

    private sealed class BadError : Exception
    {
        public override string Message => throw new InvalidOperationException();
    }
}
