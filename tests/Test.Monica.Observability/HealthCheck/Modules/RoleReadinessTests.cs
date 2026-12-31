using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Monica.Core.ApplicationRoles;
using Monica.Core.Modularity.Extensions;
using Monica.HealthCheck.Extensions;
using Monica.HealthCheck.Facades;
using Monica.Modules;
using Xunit;

namespace Test.Monica.HealthCheck.Modules;

public sealed class RoleReadinessTests
{
    [Fact]
    public async Task RoleSnapshot_OnlyRetainsActualReadinessResults_AndNeverRunsChecks()
    {
        var state = new ProbeFixture();
        await using var app = await StartAsync(state);
        using var scope = app.Services.CreateScope();
        var facade = scope.ServiceProvider.GetRequiredService<RoleHealthFacade>();
        using var client = app.GetTestClient();
        var token = TestContext.Current.CancellationToken;
        var initial = (await facade.GetSnapshotAsync()).Data!;
        Assert.Null(initial.LastReadinessProbe);
        Assert.Equal(0, state.Created);

        var report = await app.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(
            r => r.Tags.Contains("ready"), token);
        Assert.Equal(HealthStatus.Unhealthy, report.Entries["test.worker"].Status);
        Assert.DoesNotContain("monica.application.roles", report.Entries.Keys);
        using var live = await client.GetAsync("/alive", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, live.StatusCode);
        Assert.Null((await facade.GetSnapshotAsync()).Data!.LastReadinessProbe);

        using var ready = await client.GetAsync("/health", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        var checks = state.Created;
        var snapshot = (await facade.GetSnapshotAsync()).Data!;
        var probe = Assert.IsType<ReadinessProbeSnapshot>(snapshot.LastReadinessProbe);
        Assert.Equal(HealthStatus.Unhealthy, probe.Status);
        var source = app.Services.GetRequiredService<IReadinessProbeSource>();
        Assert.True(source.IsMapped);
        Assert.Same(probe, source.Last);
        Assert.Equal((int)ready.StatusCode, probe.StatusCode);
        Assert.Equal("worker", Assert.Single(probe.Entries, item => item.Name == "test.worker").RoleId);
        Assert.Equal(RoleHealthStatus.Unobserved, Assert.Single(snapshot.Host.Roles).Status);
        Assert.Equal(checks, state.Created);
        Assert.Equal(state.Created, state.Disposed);

        state.Healthy = true;
        using var recovered = await client.GetAsync("/health", token);
        Assert.Equal("Healthy", await recovered.Content.ReadAsStringAsync(token));
        Assert.Equal(HealthStatus.Healthy, (await facade.GetSnapshotAsync()).Data!.LastReadinessProbe!.Status);
        state.InfrastructureHealthy = false;
        using var blocked = await client.GetAsync("/health", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
        using var responsive = await client.GetAsync("/alive", token);
        Assert.Equal(HttpStatusCode.OK, responsive.StatusCode);
    }

    [Fact]
    public async Task InactiveRole_IsFilteredBeforeConstructingTheCheck()
    {
        var state = new ProbeFixture { Active = false };
        await using var app = await StartAsync(state);
        var report = await app.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(
            r => r.Tags.Contains("ready"), TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Healthy, report.Status);
        Assert.DoesNotContain("test.worker", report.Entries.Keys);
        Assert.Equal(0, state.Created);
    }

    [Fact]
    public async Task Timeout_ReportsUnhealthy_AndCallerCancellationPropagates()
    {
        var state = new ProbeFixture { Wait = true };
        await using var app = await StartAsync(state);
        var checks = app.Services.GetRequiredService<HealthCheckService>();
        var report = await checks.CheckHealthAsync(r => r.Name == "test.worker", TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Unhealthy, report.Status);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        state.OnCheck = cancel.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => checks.CheckHealthAsync(r => r.Name == "test.worker", cancel.Token));
    }

    private static async Task<WebApplication> StartAsync(ProbeFixture state)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(state);
        builder.Services.AddSingleton<IRoleHealthStateProvider>(state);
        builder.Services.AddSingleton<IRolePlacement>(state);
        builder.Services.AddScoped<OwnedCheck>();
        builder.Services.AddHealthChecks()
            .AddMonicaReadinessCheck<OwnedCheck>("test.worker", tags: ["live"], timeout: TimeSpan.FromMilliseconds(75))
            .AddCheck("test.infrastructure", () => state.InfrastructureHealthy ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy(), tags: ["ready"]);
        builder.AddMonica(m =>
        {
            m.ConfigureTypeDiscovery(d => d.ExcludeDefault().Add(typeof(ModuleHealthCheck).Assembly));
            m.AddAuthorization(auth => auth.For(HealthCheckPermissions.View).AllowAnonymous());
            m.AddHealthCheck();
        });
        var app = builder.Build();
        app.UseMonica();
        app.MapMonica();
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    private sealed class OwnedCheck : IHealthCheck, IAsyncDisposable
    {
        private readonly ProbeFixture _state;

        public OwnedCheck(ProbeFixture state)
        {
            _state = state;
            Interlocked.Increment(ref _state.Created);
        }

        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            _state.OnCheck?.Invoke();
            if (_state.Wait) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return _state.Healthy ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _state.Disposed);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ProbeFixture : IRoleHealthStateProvider, IRolePlacement
    {
        public Action? OnCheck;
        public int Created, Disposed;
        public bool Active = true, InfrastructureHealthy = true, Healthy, Wait;
        public string? GetRoleId(Type implementationType, Type? registrationOwner = null) =>
            implementationType == typeof(OwnedCheck) ? "worker" : null;
        public bool IsRoleActive(string roleId) => roleId == "worker" && Active;
        public IReadOnlyList<string> GetAssignedRoles(IReadOnlyList<string> requiredByRoles) =>
            requiredByRoles.Where(IsRoleActive).ToArray();

        public RoleHealthSnapshot GetSnapshot() => new("app", "Application", "test",
            [new("worker", "domain", "worker", Active ? "app" : "peer",
                Active ? RoleHealthStatus.Unobserved : RoleHealthStatus.Inactive, 0, 0)]);
    }
}
