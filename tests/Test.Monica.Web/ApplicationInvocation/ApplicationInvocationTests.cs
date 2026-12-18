using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Reflection;
using System.Text;
using System.Text.Json;
using global::ApplicationModel.Domain;
using global::ApplicationModel.Role;
using global::ApplicationInvocation.Fixtures;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.Core.ApplicationRoles;
using Monica.Core.Execution;
using Monica.Core.Identity;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Application.Invocation.Abstractions;
using Monica.Application.Invocation.Models;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Monica.Testing.Hosting;
using Monica.WebApi.ApplicationEndpoints;
using Xunit;

namespace Test.Monica.ApplicationInvocation;

public sealed class ApplicationInvocationTests
{
    private const string ORDINARY_ROUTE = "/api/v1/Ordering/invocation/ordinary";
    private const string CONSTRAINED_ROUTE = "/api/v1/Ordering/invocation/constrained";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Query_WhenAuthorityRoutesRemotelyWithActiveTransaction_ShouldRequireIndependent(bool independent)
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new InvocationApplicationFactory(authority: true, transactions: true)
            .CreateAsync(cancellationToken: token);
        PrepareCaller(host);
        host.Services.GetRequiredService<AuthorityChoice>().Destination = new ApplicationInvocationDestination("remote", "primary");
        await using var scope = host.CreateScope(token);
        var operation = () => scope.Resolve<IUnitOfWorkManager>().RunAsync(async () =>
        {
            var result = await scope.Resolve<IInvocationQueryApi>()
                .WithTransaction(independent ? ApiTransaction.Independent : ApiTransaction.Shared)
                .OrdinaryAsync(new QueryOrdinary("query"), token);
            Assert.Equal(ResultStatus.Ok, result.Status);
        }, new UnitOfWorkScopeOptions([typeof(OrderingContext)]), token);
        if (independent) await operation();
        else Assert.Contains("Independent", (await Assert.ThrowsAsync<InvalidOperationException>(operation)).Message);
        Assert.Equal(independent ? 1 : 0, host.Services.GetRequiredService<RecordingTransport>().Calls.Count);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().OrdinaryCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_WhenRoleOrAuthorityRoutesRemotely_ShouldRejectBeforeSendingEvenWhenCaught(bool authority)
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new InvocationApplicationFactory(appId: authority ? "remote" : "local", authority: authority,
            transactions: true).CreateAsync(cancellationToken: token);
        PrepareCaller(host);
        if (authority)
            host.Services.GetRequiredService<AuthorityChoice>().Destination = new ApplicationInvocationDestination("remote", "primary");
        await using var scope = host.CreateScope(token);
        var manager = scope.Resolve<IUnitOfWorkManager>();
        await manager.RunAsync(async () =>
        {
            scope.Resolve<OrderingContext>().Orders.Add(new StoredOrder { Name = "handled routing rejection" });
            var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.Resolve<IInvocationCommandApi>()
                .ConstrainedAsync(new CommandConstrained(9), token));
            Assert.Contains("Independent", rejected.Message);
            Assert.Null(manager.Current!.FirstFailure);
        }, new UnitOfWorkScopeOptions([typeof(OrderingContext)]), token);
        Assert.Empty(host.Services.GetRequiredService<RecordingTransport>().Calls);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().ConstrainedCalls);
        await host.VerifyAsync<OrderingContext>(async (db, ct) => Assert.Single(await db.Orders.ToListAsync(ct)), token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_WhenRoleCanExecuteLocally_ShouldJoinCallerWhileIndependentCanDispatchRemotely(bool independent)
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new InvocationApplicationFactory(colocated: !independent, transactions: true)
            .CreateAsync(cancellationToken: token);
        PrepareCaller(host);
        await using var scope = host.CreateScope(token);
        await scope.Resolve<IUnitOfWorkManager>().RunAsync(async () =>
        {
            var result = await scope.Resolve<IInvocationCommandApi>()
                .WithTransaction(independent ? ApiTransaction.Independent : ApiTransaction.Shared)
                .ConstrainedAsync(new CommandConstrained(9), token);
            Assert.Equal(ResultStatus.Ok, result.Status);
            Assert.Equal(independent ? 501 : 42, result.Data);
        }, new UnitOfWorkScopeOptions([typeof(OrderingContext)]), token);
        Assert.Equal(independent ? 1 : 0, host.Services.GetRequiredService<RecordingTransport>().Calls.Count);
        Assert.Equal(independent ? 0 : 1, host.Services.GetRequiredService<InvocationLedger>().ConstrainedCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invoke_WhenSeveralFeaturesCustomizeHttpClients_ShouldKeepEveryHandlerInDeclarationOrder(bool authority)
    {
        await using var host = await new InvocationApplicationFactory(authority: authority, multipleHttpContributions: true)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        PrepareCaller(host);
        if (authority)
            host.Services.GetRequiredService<AuthorityChoice>().Destination = new ApplicationInvocationDestination("remote", "primary");
        await using var scope = host.CreateScope(TestContext.Current.CancellationToken);

        var result = await scope.Resolve<IInvocationCommandApi>()
            .ConstrainedAsync(new CommandConstrained(88), scope.CancellationToken);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(501, result.Data);
        var transport = host.Services.GetRequiredService<RecordingTransport>();
        Assert.Equal(["first:request", "second:request", "second:response", "first:response"], transport.HandlerSteps.ToArray());
        var sent = Assert.Single(transport.Calls);
        Assert.StartsWith(authority ? "https://primary.test/remote/" : "https://invocation.test/remote/", sent.Uri);
        Assert.Equal("Bearer scenario-token", sent.Authorization);
    }

    [Fact]
    public async Task Invoke_WhenAnOrdinaryImplementationIsOmitted_ShouldReachItsOwnerWithoutLoadingTheHandler()
    {
        await using var host = await new InvocationApplicationFactory(remoteOnly: true, authority: true)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        PrepareCaller(host);
        await using var scope = host.CreateScope(TestContext.Current.CancellationToken);

        var result = await scope.Resolve<IApplicationApiInvoker>().InvokeAsync<Result<int>>(
            RemoteOnlyInvocationManifest.OperationId, [new QueryRemoteOnly(17)], scope.CancellationToken);

        Assert.Equal(501, result.Data);
        var sent = Assert.Single(host.Services.GetRequiredService<RecordingTransport>().Calls);
        Assert.Equal("https://invocation.test/external/_monica/internal/v1/Ordering.Query.External", sent.Uri);
        Assert.Equal("Bearer scenario-token", sent.Authorization);
        var policy = Assert.IsType<ApplicationInvocationAuthorityContext>(host.Services.GetRequiredService<AuthorityChoice>().Context);
        Assert.Null(policy.Operation.Binding);
        Assert.Equal("ordering.external", policy.Operation.RoleId);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().OrdinaryCalls);
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), assembly => assembly.GetName().Name == "ApplicationInvocation.UnavailableRole");
    }

    [Fact]
    public async Task Invoke_WhenRemoteOnlyOperationFails_ShouldNotFallBackToLocalExecution()
    {
        await using var host = await new InvocationApplicationFactory(remoteOnly: true)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        host.Services.GetRequiredService<RecordingTransport>().Fail = true;
        await using var scope = host.CreateScope(TestContext.Current.CancellationToken);

        var result = await scope.Resolve<IApplicationApiInvoker>().InvokeAsync<Result<int>>(
            RemoteOnlyInvocationManifest.OperationId, [new QueryRemoteOnly(17)], scope.CancellationToken);

        Assert.Equal(ResultStatus.ServiceUnavailable, result.Status);
        Assert.Single(host.Services.GetRequiredService<RecordingTransport>().Calls);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().OrdinaryCalls);
    }

    [Fact]
    public async Task Compose_WhenOnlyAnOrdinaryOperationIsRemoteWithoutProvider_ShouldFailBeforeStarting()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => new InvocationApplicationFactory(colocated: true, httpProvider: false, remoteOnly: true)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("HTTP provider", error.ToString());
    }

    [Fact]
    public async Task Invoke_WhenOrdinaryOwnerIsInactive_ShouldStayLocalWhileRequiredOperationUsesItsActualAppId()
    {
        await using var host = await new InvocationApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        PrepareCaller(host);
        await using var scope = host.CreateScope(TestContext.Current.CancellationToken);
        var invoker = scope.Resolve<IInvocationQueryApi>();

        var ordinary = await invoker.OrdinaryAsync(new QueryOrdinary("local"), scope.CancellationToken);
        var constrained = await scope.Resolve<IInvocationCommandApi>().ConstrainedAsync(new CommandConstrained(88), scope.CancellationToken);

        Assert.Equal(41, ordinary.Data);
        Assert.Equal(501, constrained.Data);
        var ledger = host.Services.GetRequiredService<InvocationLedger>();
        Assert.Equal(1, ledger.OrdinaryCalls);
        Assert.Equal(0, ledger.ConstrainedCalls);
        var sent = Assert.Single(host.Services.GetRequiredService<RecordingTransport>().Calls);
        Assert.Equal("https://invocation.test/remote/_monica/internal/v1/Ordering.Command.Constrained", sent.Uri);
        Assert.Equal("Bearer scenario-token", sent.Authorization);
        using var body = JsonDocument.Parse(sent.Body);
        Assert.Equal(88, body.RootElement.GetProperty("request").GetProperty("value").GetInt32());
    }

    [Fact]
    public async Task Invoke_WhenEverythingIsColocated_ShouldUseApplicationScopesWithoutAnHttpProvider()
    {
        await using var host = await new InvocationApplicationFactory(colocated: true, httpProvider: false)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = host.CreateScope(TestContext.Current.CancellationToken);
        var invoker = scope.Resolve<IInvocationQueryApi>();

        Assert.Equal(41, (await invoker.OrdinaryAsync(new QueryOrdinary("one"), scope.CancellationToken)).Data);
        Assert.Equal(42, (await scope.Resolve<IInvocationCommandApi>().ConstrainedAsync(new CommandConstrained(3), scope.CancellationToken)).Data);
        Assert.Empty(host.Services.GetRequiredService<RecordingTransport>().Calls);
    }

    [Fact]
    public async Task Invoke_WhenRemoteExecutionFails_ShouldReturnFailureWithoutLocalFallback()
    {
        await using var host = await new InvocationApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        PrepareCaller(host);
        host.Services.GetRequiredService<RecordingTransport>().Fail = true;
        await using var scope = host.CreateScope(TestContext.Current.CancellationToken);

        var result = await scope.Resolve<IInvocationCommandApi>()
            .ConstrainedAsync(new CommandConstrained(9), scope.CancellationToken);

        Assert.Equal(ResultStatus.ServiceUnavailable, result.Status);
        Assert.Single(host.Services.GetRequiredService<RecordingTransport>().Calls);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().ConstrainedCalls);
    }

    [Fact]
    public async Task Invoke_WhenCallerCancelsRemoteExchange_ShouldPropagateCancellationWithoutLocalExecution()
    {
        await using var host = await new InvocationApplicationFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        PrepareCaller(host);
        var transport = host.Services.GetRequiredService<RecordingTransport>();
        transport.WaitForCancellation = true;
        await using var scope = host.CreateScope(TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(scope.CancellationToken);
        var pending = scope.Resolve<IInvocationCommandApi>().ConstrainedAsync(new CommandConstrained(9), cancellation.Token);
        await transport.Entered.Task.WaitAsync(scope.CancellationToken);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().ConstrainedCalls);
    }

    [Fact]
    public async Task Invoke_WhenAuthorityDefersToPlacement_ShouldScopeOnlyLocalWorkAndStampOnlyRemoteMessages()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new InvocationApplicationFactory(authority: true).CreateAsync(cancellationToken: token);
        PrepareCaller(host);
        await using var scope = host.CreateScope(token);
        var invoker = scope.Resolve<IInvocationQueryApi>();
        var steps = new List<string>();
        var choice = host.Services.GetRequiredService<AuthorityChoice>();
        choice.Configure = context =>
        {
            context.EnterLocalScope = _ => new RoutingLease(steps);
            context.ConfigureRemoteRequest = message => steps.Add(message.RequestUri!.OriginalString);
        };

        var local = await invoker.OrdinaryAsync(new QueryOrdinary("local"), token);
        Assert.Equal(41, local.Data);
        Assert.Equal(["enter", "dispose"], steps);
        var remote = await scope.Resolve<IInvocationCommandApi>().ConstrainedAsync(new CommandConstrained(88), token);
        Assert.Equal(501, remote.Data);
        Assert.Equal(["enter", "dispose", "_monica/internal/v1/Ordering.Command.Constrained"], steps);
    }

    [Fact]
    public async Task Invoke_WhenAuthorityChoosesAnotherScopeWithSameAppId_ShouldForceRemoteAndSupplyHandlerPolicyContext()
    {
        await using var host = await new InvocationApplicationFactory(appId: "remote", authority: true)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        PrepareCaller(host);
        var choice = host.Services.GetRequiredService<AuthorityChoice>();
        choice.Destination = new ApplicationInvocationDestination("remote", "primary");
        var request = new QueryOrdinary("authority");
        await using var scope = host.CreateScope(TestContext.Current.CancellationToken);

        var result = await scope.Resolve<IInvocationQueryApi>().OrdinaryAsync(request, scope.CancellationToken);

        Assert.Equal(501, result.Data);
        Assert.Same(request, Assert.Single(choice.Context!.Arguments));
        Assert.Equal("QueryHandlerOrdinary", choice.Context!.Operation.Binding?.ImplementationType?.Name);
        Assert.Equal("ordering.invocation", choice.Context.Operation.RoleId);
        Assert.StartsWith("https://primary.test/remote/", Assert.Single(host.Services.GetRequiredService<RecordingTransport>().Calls).Uri);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().OrdinaryCalls);
    }

    [Theory]
    [InlineData("local", "primary", true)]
    [InlineData("unknown", "primary", false)]
    [InlineData("remote", "unknown", false)]
    public async Task Invoke_WhenAuthorityDestinationIsInvalid_ShouldRejectBeforeSending(string appId, string providerKey, bool constrained)
    {
        await using var host = await new InvocationApplicationFactory(authority: true)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        host.Services.GetRequiredService<AuthorityChoice>().Destination = new ApplicationInvocationDestination(appId, providerKey);
        await using var scope = host.CreateScope(TestContext.Current.CancellationToken);
        var invoker = scope.Resolve<IInvocationQueryApi>();

        if (constrained)
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.Resolve<IInvocationCommandApi>().ConstrainedAsync(new CommandConstrained(1), scope.CancellationToken));
        else
            await Assert.ThrowsAsync<InvalidOperationException>(() => invoker.OrdinaryAsync(new QueryOrdinary("invalid"), scope.CancellationToken));
        Assert.Empty(host.Services.GetRequiredService<RecordingTransport>().Calls);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().OrdinaryCalls);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().ConstrainedCalls);
    }

    [Fact]
    public async Task Compose_WhenRequiredRoleIsRemoteWithoutProvider_ShouldFailBeforeHostStarts()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => new InvocationApplicationFactory(httpProvider: false)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("HTTP provider", error.ToString());
    }

    [Theory]
    [InlineData("local", true)]
    [InlineData("remote", false)]
    public async Task Map_WhenTransportExposesOperationsOwnedByDifferentRoles_ShouldAdmitByRole(string appId, bool workerActive)
    {
        await using var host = await new InvocationApplicationFactory(appId: appId, receivers: true)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();

        var token = TestContext.Current.CancellationToken;
        using var worker = await client.PostAsJsonAsync(WorkerRoute(host), new { request = new OrdinaryQuery() }, token);
        using var ordinary = await client.PostAsJsonAsync(ORDINARY_ROUTE, new QueryOrdinary("http"), token);
        using var constrained = await client.PostAsJsonAsync(CONSTRAINED_ROUTE, new CommandConstrained(1), token);

        Assert.Equal(workerActive ? HttpStatusCode.OK : HttpStatusCode.NotFound, worker.StatusCode);
        Assert.Equal(workerActive ? HttpStatusCode.NotFound : HttpStatusCode.OK, ordinary.StatusCode);
        Assert.Equal(workerActive ? HttpStatusCode.NotFound : HttpStatusCode.OK, constrained.StatusCode);
    }

    [Theory]
    [InlineData("local", HttpStatusCode.NotFound)]
    [InlineData("remote", HttpStatusCode.OK)]
    public async Task Map_WhenPublicOperationBelongsToARole_ShouldAdmitOnlyOnTheOwningApplication(string appId, HttpStatusCode expected)
    {
        await using var host = await new InvocationApplicationFactory(appId: appId, receivers: true)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();

        using var response = await client.GetAsync("/api/v1/Ordering/ledger", TestContext.Current.CancellationToken);
        using var wrongDomain = await client.GetAsync("/api/v1/Other/ledger", TestContext.Current.CancellationToken);
        using var inherited = await client.GetAsync("/api/v1/Ordering/inherited-ledger", TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expected, inherited.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, wrongDomain.StatusCode);
        if (expected == HttpStatusCode.OK)
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal(43, body.RootElement.GetProperty("data").GetInt32());
        }
    }

    [Fact]
    public async Task QuarantinedRole_RejectsLocalCallsAndOwnedHttpActionsWhileOtherRolesContinueServing()
    {
        var token = TestContext.Current.CancellationToken;
        await using var host = await new InvocationApplicationFactory(colocated: true, receivers: true, authority: true, remoteOnly: true,
            faultInvocation: true).CreateAsync(cancellationToken: token);
        var meterFactory = host.Services.GetRequiredService<IMeterFactory>();
        var rejected = new ConcurrentQueue<(string Role, string Transport, long Value)>();
        var states = new List<(string Role, string Criticality, string Stage, int Value)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, observer) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, meterFactory) && instrument.Meter.Name == "Monica.ApplicationModel")
                    observer.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            Assert.Equal("monica.application.role.quarantined_requests", instrument.Name);
            var labels = tags.ToArray().ToDictionary(pair => pair.Key, pair => (string)pair.Value!);
            Assert.Equal(2, labels.Count);
            rejected.Enqueue((labels["role_id"], labels["transport"], value));
        });
        listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) =>
        {
            Assert.Equal("monica.application.role.state", instrument.Name);
            var labels = tags.ToArray().ToDictionary(pair => pair.Key, pair => (string)pair.Value!);
            Assert.Equal(3, labels.Count);
            states.Add((labels["role_id"], labels["criticality"], labels["fault_stage"], value));
        });
        listener.Start();
        listener.RecordObservableInstruments();
        Assert.Equal(2, states.Count);
        Assert.Contains(("ordering.invocation", "Optional", "StartupConfiguration", 2), states);
        Assert.Contains(("ordering.worker", "Required", "none", 0), states);
        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        foreach (var (method, path) in new[]
        {
            (HttpMethod.Post, ORDINARY_ROUTE), (HttpMethod.Post, CONSTRAINED_ROUTE),
            (HttpMethod.Get, "/api/v1/Ordering/ledger"), (HttpMethod.Get, "/api/v1/Ordering/inherited-ledger"),
            (HttpMethod.Get, "/role-owned/minimal")
        })
        {
            using var request = new HttpRequestMessage(method, path);
            if (method == HttpMethod.Post)
                request.Content = new StringContent("malformed", Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            Assert.Equal(503, body.RootElement.GetProperty("code").GetInt32());
        }
        using var healthy = await client.PostAsJsonAsync(WorkerRoute(host), new { request = new OrdinaryQuery() }, token);
        Assert.Equal(HttpStatusCode.OK, healthy.StatusCode);
        await using var scope = host.CreateScope(token);
        var invoker = scope.Resolve<IInvocationQueryApi>();
        var ordinary = await invoker.OrdinaryAsync(new QueryOrdinary("local"), token);
        var constrained = await scope.Resolve<IInvocationCommandApi>().ConstrainedAsync(new CommandConstrained(1), token);
        Assert.Equal(ResultStatus.ServiceUnavailable, ordinary.Status);
        Assert.Equal(ResultStatus.ServiceUnavailable, constrained.Status);
        Assert.Empty(host.Services.GetRequiredService<RecordingTransport>().Calls);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().OrdinaryCalls);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().ConstrainedCalls);

        host.Services.GetRequiredService<AuthorityChoice>().Destination = new ApplicationInvocationDestination("external", "primary");
        var remote = await invoker.WithTransaction(ApiTransaction.Independent).OrdinaryAsync(new QueryOrdinary("authority"), token);
        Assert.Equal(501, remote.Data);
        Assert.StartsWith("https://primary.test/external/", Assert.Single(host.Services.GetRequiredService<RecordingTransport>().Calls).Uri);

        var coordinator = host.Services.GetRequiredService<IRoleFaultCoordinator>();
        var fault = RoleFaultRecord.ForResource(RoleFaultStage.RuntimeResource, typeof(IWorkerQueryApi));
        await coordinator.ReportRuntimeResourceFaultAsync("ordering.worker", false, fault, token);
        states.Clear();
        listener.RecordObservableInstruments();
        Assert.Contains(("ordering.worker", "Required", "RuntimeResource", 1), states);
        await coordinator.ReportRuntimeResourceFaultAsync("ordering.worker", true, fault, token);
        states.Clear();
        listener.RecordObservableInstruments();
        Assert.Contains(("ordering.worker", "Required", "RuntimeResource", 2), states);
        Assert.Equal(7, rejected.Count);
        Assert.All(rejected, point => Assert.Equal(("ordering.invocation", 1L), (point.Role, point.Value)));
        Assert.Equal(5, rejected.Count(point => point.Transport == "http"));
        Assert.Equal(2, rejected.Count(point => point.Transport == "local"));
    }

    private static string WorkerRoute(MonicaTestApplication host) =>
        host.Services.GetRequiredService<IApplicationModel>().Operations.Values
            .Single(operation => operation.ContractMethod?.DeclaringType == typeof(IWorkerQueryApi) &&
                operation.MethodName == nameof(IWorkerQueryApi.ReadWorkerAsync)).InternalRpcBinding!.Route;

    private static void PrepareCaller(MonicaTestApplication host)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer scenario-token";
        host.Services.GetRequiredService<IHttpContextAccessor>().HttpContext = context;
    }

    private sealed class InvocationApplicationFactory(string appId = "local", bool colocated = false, bool httpProvider = true,
        bool authority = false, bool receivers = false, bool remoteOnly = false, bool multipleHttpContributions = false,
        bool transactions = false, bool faultInvocation = false)
        : MonicaTestApplicationFactory<ApplicationInvocationTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.ApplicationInvocation");

        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies =>
            [typeof(ApplicationInvocationTests).Assembly, typeof(DomainDeclaration).Assembly, typeof(IWorkerQueryApi).Assembly, typeof(IInvocationQueryApi).Assembly];

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            if (faultInvocation)
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["InvocationStartup:Capacity"] = "0",
                    ["Application:RoleFaultPolicy:RoleCriticalityOverrides:ordering.invocation"] = "Optional"
                });
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthentication(options => options.Secret = "test-only-jwt-signing-secret");
            if (faultInvocation)
            {
                builder.AddConfiguration();
                builder.AddModule<PrivateEndpoints, PrivateEndpointOptions>();
            }
            builder.ConfigureApplication(options => options.AppId = appId);
            builder.AddApplicationModel(options =>
            {
                options.ManifestType = remoteOnly ? typeof(RemoteOnlyInvocationManifest) : typeof(InvocationScenarioManifest);
                options.Applications = new Dictionary<string, ApplicationPlacement>(StringComparer.Ordinal)
                {
                    ["local"] = new() { Roles = colocated ? ["ordering.worker", "ordering.invocation"] : ["ordering.worker"] },
                    ["remote"] = new() { Roles = colocated ? [] : ["ordering.invocation"] }
                };
                if (remoteOnly)
                    ((Dictionary<string, ApplicationPlacement>)options.Applications)["external"] = new() { Roles = ["ordering.external"] };
            });
            builder.AddApplication();
            if (transactions)
            {
                builder.AddRepository().AddRepositoryDbContext<OrderingContext>((_, options) => options.UseSqlite("Data Source=unused"));
                builder.AddUnitOfWork(options => options.ForDomain(DomainId.Ordering, typeof(OrderingContext)));
            }
            builder.AddResultEnvelope().UseResultFieldNames(names => names.Status = "code");
            var applicationInvocation = builder.AddApplicationInvocation();
            if (multipleHttpContributions)
                builder.AddApiClient().ConfigHttpClientBuilder(client =>
                    client.AddHttpMessageHandler(provider => new OrderedHandler("first", provider.GetRequiredService<RecordingTransport>())));
            var apiClients = builder.AddApiClient().ConfigHttpClientBuilder(client =>
            {
                if (multipleHttpContributions)
                    client.AddHttpMessageHandler(provider => new OrderedHandler("second", provider.GetRequiredService<RecordingTransport>()));
                client.ConfigurePrimaryHttpMessageHandler(provider => new RecordingHandler(provider.GetRequiredService<RecordingTransport>()));
            });
            if (httpProvider) apiClients.ConfigHttpClientRegisterProvider<OrdinaryHttpProvider>();
            if (authority)
                applicationInvocation.UseAuthorityPolicy<FixedAuthorityPolicy>().ConfigAuthorityHttpClientProvider<PrimaryHttpProvider>("primary");
            if (receivers) builder.AddApplicationEndpoints();
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            if (transactions) services.UseTestDatabase<OrderingContext>();
            services.RemoveAll<IHttpClientFactory>();
            services.AddHttpClient();
            services.AddSingleton<InvocationLedger>();
            services.AddSingleton<RecordingTransport>();
            services.AddSingleton<AuthorityChoice>();
            if (receivers) services.AddSingleton<IApplicationOperationAdmissionPolicy, ScenarioAdmissionPolicy>();
        }
    }

    [Fact]
    public async Task Invoke_WhenRemoteFromCircuit_ShouldExposeLiveCallerToCredentialProviderAndRestoreScope()
    {
        var ct = TestContext.Current.CancellationToken;
        var circuit = new TestCircuit();
        await using var host = await new InvocationApplicationFactory().CreateAsync(seams =>
        {
            seams.With<ICircuitPrincipalAccessor>(circuit);
            seams.With<IOutboundCredentialProvider>(sp => new CircuitCredentials(sp.GetRequiredService<CallerPrincipalScope>()));
        }, ct);
        await using var scope = host.CreateScope(ct);
        var invoker = scope.Resolve<IInvocationQueryApi>();
        var callers = scope.Resolve<CallerPrincipalScope>();
        var sent = scope.Resolve<RecordingTransport>().Calls;

        await scope.Resolve<IInvocationCommandApi>().ConstrainedAsync(new CommandConstrained(88), ct);
        Assert.Null(callers.Current);
        using (callers.Use(new ClaimsPrincipal(new ClaimsIdentity())))
            await scope.Resolve<IInvocationCommandApi>().ConstrainedAsync(new CommandConstrained(88), ct);
        circuit.User = "second";
        await scope.Resolve<IInvocationCommandApi>().ConstrainedAsync(new CommandConstrained(88), ct);

        Assert.Equal(new string?[] { "Bearer first", null, "Bearer second" }, sent.Select(r => r.Authorization));
        Assert.Null(callers.Current);
    }

    private sealed class ScenarioAdmissionPolicy : IApplicationOperationAdmissionPolicy
    {
        public ValueTask<int?> GetRejectionStatusAsync(HttpContext context, ApplicationOperationDefinition operation,
            OperationHttpBinding binding, CancellationToken cancellationToken) => ValueTask.FromResult<int?>(null);
    }

    private sealed class TestCircuit : ICircuitPrincipalAccessor
    {
        public string User { get; set; } = "first";
        public bool IsInCircuit => true;
        public ClaimsPrincipal? Current => null;
        public ValueTask<ClaimsPrincipal> GetPrincipalAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, User)], "test")));
    }

    private sealed class CircuitCredentials(CallerPrincipalScope callers) : IOutboundCredentialProvider
    {
        public ValueTask<AuthenticationHeaderValue?> GetCredentialAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult(callers.Current?.Identity?.Name is { } user
                ? new AuthenticationHeaderValue("Bearer", user) : null);
    }

    private sealed class OrdinaryHttpProvider : IApiHttpClientRegisterProvider
    {
        public void ConfigureHttpClientFactoryOptions(HttpClientFactoryOptions options, string appId) =>
            options.HttpClientActions.Add(client => client.BaseAddress = new Uri($"https://invocation.test/{appId}/"));
    }

    private sealed class PrivateEndpoints : MonicaModule<PrivateEndpointOptions>, IWebHostRequiredModule
    {
        public override void ConfigureEndpoints(WebModuleContext<PrivateEndpointOptions> context)
            => UseEndpoints(context, RoleOwnedMinimalApi.Map);
    }

    private sealed class PrivateEndpointOptions : ModuleOptions<PrivateEndpoints>;

    private sealed class PrimaryHttpProvider : IApiHttpClientRegisterProvider
    {
        public void ConfigureHttpClientFactoryOptions(HttpClientFactoryOptions options, string appId) =>
            options.HttpClientActions.Add(client => client.BaseAddress = new Uri($"https://primary.test/{appId}/"));
    }

    private sealed class RoutingLease : IDisposable
    {
        private readonly List<string> _steps;

        public RoutingLease(List<string> steps)
        {
            _steps = steps;
            steps.Add("enter");
        }

        public void Dispose() => _steps.Add("dispose");
    }

    private sealed class AuthorityChoice
    {
        public Action<ApplicationInvocationAuthorityContext>? Configure { get; set; }
        public ApplicationInvocationDestination? Destination { get; set; }
        public ApplicationInvocationAuthorityContext? Context { get; set; }
    }

    private sealed class FixedAuthorityPolicy(AuthorityChoice choice) : IApplicationInvocationAuthorityPolicy
    {
        public ValueTask<ApplicationInvocationDestination?> ResolveAsync(ApplicationInvocationAuthorityContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            choice.Context = context;
            choice.Configure?.Invoke(context);
            return ValueTask.FromResult(choice.Destination);
        }
    }

    private sealed record SentRequest(string Uri, string Body, string? Authorization);

    private sealed class RecordingTransport
    {
        public ConcurrentQueue<SentRequest> Calls { get; } = new();
        public ConcurrentQueue<string> HandlerSteps { get; } = new();
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Fail { get; set; }
        public bool WaitForCancellation { get; set; }
    }

    private sealed class OrderedHandler(string name, RecordingTransport transport) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            transport.HandlerSteps.Enqueue($"{name}:request");
            var response = await base.SendAsync(request, cancellationToken);
            transport.HandlerSteps.Enqueue($"{name}:response");
            return response;
        }
    }

    private sealed class RecordingHandler(RecordingTransport transport) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            transport.Calls.Enqueue(new SentRequest(request.RequestUri!.ToString(),
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken), request.Headers.Authorization?.ToString()));
            transport.Entered.TrySetResult();
            if (transport.WaitForCancellation) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            if (transport.Fail) throw new HttpRequestException("The selected role owner is unavailable.");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"code":200,"message":"","data":501}""", Encoding.UTF8, "application/json")
            };
        }
    }
}

public sealed record QueryRemoteOnly(int Value);

public interface IExternalInvocation
{
    Task<Result<int>> OrdinaryAsync(QueryRemoteOnly request, CancellationToken cancellationToken = default);
}

[Configuration("InvocationStartup", Kind = ConfigurationKind.Startup, RequiredByRoles = ["ordering.invocation"])]
public sealed class InvocationStartupOptions
{
    [Range(1, 10)] public int Capacity { get; set; } = 1;
}

public sealed class RemoteOnlyInvocationManifest : IApplicationManifest
{
    internal const string OperationId = "Ordering.Query.External";
    private readonly IApplicationManifest _local = new InvocationScenarioManifest();
    public IReadOnlyList<string> LocalAssemblies => _local.LocalAssemblies;
    public IReadOnlyList<ApplicationDomainDefinition> Domains => _local.Domains;
    public IReadOnlyList<ApplicationRoleDefinition> Roles =>
        [.. _local.Roles, new("ordering.external", "Ordering", "ApplicationInvocation.UnavailableRole")];
    public IReadOnlyList<ApplicationOperationDefinition> Operations =>
    [
        .. _local.Operations,
        new(OperationId, "Ordering", "ordering.external", nameof(IExternalInvocation.OrdinaryAsync),
            OperationIntent.Query, OperationPlacement.LocalWhenAvailable,
            typeof(IExternalInvocation).GetMethod(nameof(IExternalInvocation.OrdinaryAsync)), null,
            new("POST", "_monica/internal/v1/Ordering.Query.External", OperationId + ".InternalRpc", ApiRequestBinding.Body,
                [OperationParameterSource.RpcArgument]))
    ];
    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => _local.ApiClients;
}

public sealed class InvocationScenarioManifest : IApplicationManifest
{
    private readonly OperationCatalog _catalog = OperationCatalog.FromAssemblies(
        [typeof(IWorkerQueryApi).Assembly, typeof(IInvocationQueryApi).Assembly]);
    public IReadOnlyList<ApplicationDomainDefinition> Domains =>
        [new("Ordering", typeof(DomainDeclaration).Assembly.GetName().Name!)];
    public IReadOnlyList<ApplicationRoleDefinition> Roles =>
    [
        new("ordering.worker", "Ordering", typeof(IWorkerQueryApi).Assembly.GetName().Name!),
        new("ordering.invocation", "Ordering", typeof(IInvocationQueryApi).Assembly.GetName().Name!)
    ];
    public IReadOnlyList<ApplicationOperationDefinition> Operations =>
        _catalog.Operations.Where(operation => operation.Binding?.ImplementationType.Name != "ResourceEndpointTransportProbe" &&
            operation.Binding?.ImplementationType.Name != "QueryHandlerQueryRemote").ToArray();
    public IReadOnlyList<ApplicationApiClientDefinition> ApiClients =>
        _catalog.ApiClients;
}
