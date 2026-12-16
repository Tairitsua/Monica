using Monica.Testing.Authorization;
using Monica.Core.UI.UISystemInfo.Services;
using System.Collections;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.ApplicationRoles;
using Monica.Core.Configuration;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Testing.Localization;
using Monica.Core.UI.Localization;
using Monica.Core.UI.UISystemInfo.Facades;
using Monica.Core.UI.UISystemInfo.Models;
using Xunit;

namespace Test.Monica.UI.UISystemInfo.Facades;

public sealed class SystemInfoFacadeTests
{
    [Fact]
    public async Task GetSnapshot_WhenAccessIsSensitive_ShouldStillOmitIdentifiersFromTheOrdinarySummary()
    {
        using var host = await StartHostAsync();
        try
        {
            var facade = CreateFacade(host);
            var summary = (await facade.GetSnapshotAsync()).Data!;
            summary.Process.ProcessId.Should().BeNull();
            summary.Process.ProcessPath.Should().BeNull();
            summary.Host.MachineName.Should().BeNull();
            summary.Host.UserName.Should().BeNull();
            summary.Host.UserDomainName.Should().BeNull();
            summary.Host.CurrentDirectory.Should().BeNull();
            summary.Endpoints.Should().BeEmpty();
            var full = (await facade.GetSensitiveSnapshotAsync()).Data!;
            full.Process.ProcessId.Should().Be(Environment.ProcessId);
            full.Host.MachineName.Should().Be(Environment.MachineName);
            full.Host.CurrentDirectory.Should().Be(Environment.CurrentDirectory);
        }
        finally
        {
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task GetSnapshot_WhenStartupTrackingCompletes_ShouldReturnExactOptInTiming()
    {
        var startup = MonicaStartup.Start();
        using var host = await StartHostAsync(startup);

        try
        {
            var application = host.Services.GetRequiredService<MonicaApplication>();
            var result = await CreateFacade(host).GetSnapshotAsync();

            result.Status.Should().Be(ResultStatus.Ok);
            result.Message.Should().BeNull();
            var snapshot = result.Data;
            snapshot.Should().NotBeNull();
            var capturedStartup = snapshot!.Startup;
            capturedStartup.Should().NotBeNull();
            var applicationStartup = application.StartupTiming;
            applicationStartup.Should().NotBeNull();
            capturedStartup!.StartedAtUtc.Should().Be(applicationStartup!.StartedAtUtc);
            capturedStartup.ReadyAtUtc.Should().Be(applicationStartup.ReadyAtUtc!.Value);
            capturedStartup.DurationMs.Should().Be(applicationStartup.DurationMs!.Value);
        }
        finally
        {
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task GetSensitiveSnapshot_WhenHostDidNotOptIn_ShouldOmitStartupTiming()
    {
        using var host = await StartHostAsync();

        try
        {
            var result = await CreateFacade(host).GetSensitiveSnapshotAsync();

            result.Status.Should().Be(ResultStatus.Ok);
            result.Message.Should().BeNull();
            var snapshot = result.Data;
            snapshot.Should().NotBeNull();
            snapshot!.Startup.Should().BeNull();
            snapshot.ApplicationModel.Should().BeNull();
            snapshot.MonicaHost!.ModuleCount.Should().Be(host.Services.GetRequiredService<MonicaApplication>().Modules.RuntimeSnapshots.Count);
        }
        finally
        {
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task GetSnapshot_ShouldNormalizePublishedEndpointsAndExcludeEnvironmentVariableCollections()
    {
        using var host = await StartHostAsync();
        var addresses = new ServerAddressesFeature();
        addresses.Addresses.Add("  https://localhost:7093  ");
        addresses.Addresses.Add("HTTPS://LOCALHOST:7093");
        addresses.Addresses.Add("  named-pipe  ");
        addresses.Addresses.Add("   ");
        var server = new TestServer();
        var facade = CreateFacade(host, server);
        server.Features.Set<IServerAddressesFeature>(addresses);

        var markerName = $"MONICA_SYSTEM_INFO_TEST_{Guid.NewGuid():N}";
        var markerValue = Guid.NewGuid().ToString("N");
        try
        {
            Environment.SetEnvironmentVariable(markerName, markerValue);
            var result = await facade.GetSensitiveSnapshotAsync();

            result.Status.Should().Be(ResultStatus.Ok);
            result.Message.Should().BeNull();
            var snapshot = result.Data;
            snapshot.Should().NotBeNull();
            snapshot!.Endpoints.Should().HaveCount(2);
            snapshot.Endpoints[0].Should().Be(new SystemInfoEndpoint
            {
                Address = "https://localhost:7093",
                Scheme = "https"
            });
            snapshot.Endpoints[1].Should().Be(new SystemInfoEndpoint
            {
                Address = "named-pipe",
                Scheme = string.Empty
            });

            // Additional scalar diagnostics are valid; environment-variable bags and their values are not.
            Type[] contractTypes =
            [
                typeof(SystemInfoSnapshot), typeof(SystemInfoRoleDeployment), typeof(SystemInfoRole),
                typeof(SystemInfoMonicaHost), typeof(SystemInfoApplication), typeof(SystemInfoProcess),
                typeof(SystemInfoHost), typeof(SystemInfoArtifact), typeof(SystemInfoApplicationStartup),
                typeof(SystemInfoEndpoint), typeof(SystemTimeZone), typeof(ApplicationDebugModeState)
            ];
            foreach (var contractType in contractTypes)
            {
                contractType.GetProperties().Should().NotContain(property =>
                    IsDictionary(property.PropertyType)
                    || property.Name.Contains("EnvironmentVariable", StringComparison.OrdinalIgnoreCase));
            }

            var serialized = JsonSerializer.Serialize(snapshot);
            serialized.Should().NotContain(markerName).And.NotContain(markerValue);
        }
        finally
        {
            Environment.SetEnvironmentVariable(markerName, null);
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void RoleDeployment_RequiresVisibleValidCandidatesForEveryStartupFault()
    {
        var now = DateTimeOffset.UtcNow;
        RoleFaultRecord Fault(bool valid) => new(RoleFaultStage.StartupConfiguration, "Validation", now,
            [new("input", "Integration", "Endpoint", "Invalid", valid)]);
        RoleHealthEntrySnapshot Role(string id, params RoleFaultRecord[] faults) => new(id, "Reporting", id, "host",
            RoleCriticality.Optional, null, RoleHealthStatus.Faulted, now, faults);
        var deployment = SystemInfoRoleDeployment.Capture(new RoleHealthSnapshot("host", "Host", null, RoleFaultPolicyMode.Auto, true,
            [Role("ready", Fault(true), Fault(true)), Role("pending", Fault(true), Fault(false)), Role("unknown")]));

        deployment.Roles.Single(role => role.Id == "ready").StartupCandidateValid.Should().BeTrue();
        deployment.Roles.Single(role => role.Id == "pending").StartupCandidateValid.Should().BeFalse();
        deployment.Roles.Single(role => role.Id == "unknown").StartupCandidateValid.Should().BeNull();
        deployment.ServingCount.Should().Be(0);
    }

    private static async Task<IHost> StartHostAsync(MonicaStartup? startup = null)
    {
        var builder = Host.CreateApplicationBuilder();

        if (startup is null)
        {
            builder.AddMonica(static monica =>
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault()));
        }
        else
        {
            builder.AddMonica(startup, static monica =>
                monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault()));
        }

        var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }

    private static SystemInfoFacade CreateFacade(IHost host, IServer? server = null) => new(
        TestPermissions.AllowAll(),
        new SystemInfoSnapshotProvider(server ?? new TestServer(),
        host.Services.GetRequiredService<MonicaApplication>(),
        Options.Create(new ModuleShellUIOption
        {
            AppName = "Flight Service",
            AppId = "DEV-SERVICE-FLIGHT-API",
            AppVersion = "v1.0.3"
        }),
        new global::Monica.UI.Shared.Services.MoTimeFormatter(
            Options.Create(new ModuleShellUIOption()), Options.Create(new ModuleClockOption())),
        host.Services.GetRequiredService<IHostEnvironment>()),
        new SystemInfoRestartCoordinator(host.Services.GetRequiredService<IHostApplicationLifetime>(),
            Options.Create(new ModuleSystemInfoUIOption()), NullLogger<SystemInfoRestartCoordinator>.Instance),
        new EchoStringLocalizer<SystemInfoResource>(),
        NullLogger<SystemInfoFacade>.Instance);

    private static bool IsDictionary(Type type) =>
        typeof(IDictionary).IsAssignableFrom(type)
        || type.GetInterfaces()
            .Prepend(type)
            .Any(static candidate => candidate.IsGenericType
                                     && IsDictionaryDefinition(candidate.GetGenericTypeDefinition()));

    private static bool IsDictionaryDefinition(Type definition) =>
        definition == typeof(IDictionary<,>)
        || definition == typeof(IReadOnlyDictionary<,>);

    private sealed class TestServer : IServer
    {
        public IFeatureCollection Features { get; } = new FeatureCollection();

        public Task StartAsync<TContext>(
            IHttpApplication<TContext> application,
            CancellationToken cancellationToken) where TContext : notnull => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose()
        {
        }
    }
}
