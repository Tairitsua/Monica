using System.Net;
using System.Text.Json;
using Domains.Ordering.Configurations;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.ApplicationModel.Abstractions;
using Monica.BuildingBlocks.Abstractions;
using Monica.BuildingBlocks.Models;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Core.Results;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.EventBus.Abstractions;
using Monica.EventBus.Models;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Facades;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Models.Operations;
using Monica.JobScheduler.Providers;
using Monica.Reference.Api.Configurations;
using Monica.WebApi.Swagger.Abstractions;
using Platform.Protocol.Application;
using Platform.Protocol.Domains.Ordering;
using Platform.Protocol.Domains.Ordering.Events;
using Platform.Protocol.Domains.Ordering.Models;
using Roles.Ordering.EventHandlers;
using Roles.Ordering.Reporting.Jobs;
using Xunit;

namespace Test.Monica.Reference.Api.Composition;

public sealed class ReferenceApplicationTests
{
    [Fact]
    public async Task StartupDiagnostics_ShouldExposeActualRoleDocumentsInTheProductionHost()
    {
        using var factory = new ReferenceApiTestApplicationFactory();
        var token = TestContext.Current.CancellationToken;
        await using var app = await factory.CreateAsync(cancellationToken: token);
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        var documents = app.Services.GetRequiredService<ISwaggerDocumentProvider>().DocumentNames;
        Assert.Contains("role.ordering", documents);
        Assert.Contains("role.ordering.reporting", documents);
        foreach (var name in documents)
        {
            var json = await client.GetStringAsync($"/swagger/{name}/swagger.json", token);
            Assert.DoesNotContain("_monica/internal", json);
            Assert.DoesNotContain(nameof(OrderBacklogDto), json);
            Assert.DoesNotContain(nameof(IOrderingQueryApi.GetOrderBacklogAsync), json);
            using var document = JsonDocument.Parse(json);
            var paths = document.RootElement.GetProperty("paths");
            Assert.Equal(name == "role.ordering", paths.TryGetProperty("/api/v1/Ordering/commands/CreateOrder", out _));
            Assert.Equal(name == "role.ordering.reporting", paths.TryGetProperty("/api/v1/Ordering/queries/GetOrderSummary", out _));
        }
    }

    [Fact]
    public async Task Publishing_ShouldSeparateLocalAndHttpOnlyOperationsFromInternalReceivers()
    {
        using var factory = new ReferenceApiTestApplicationFactory();
        var token = TestContext.Current.CancellationToken;
        await using var app = await factory.CreateAsync(cancellationToken: token);
        await using var scope = app.CreateScope(token);
        var limit = await scope.Resolve<IOrderingQueryApi>().GetOrderLimitAsync(token);
        Assert.Equal(ResultStatus.Ok, limit.Status);
        Assert.Equal(scope.Resolve<IOptions<OptionsOrdering>>().Value.MaximumOrdersReturned, limit.Data);
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        var recent = await client.GetStringAsync("/api/v1/Ordering/reports/recent-orders", token);
        using var report = JsonDocument.Parse(recent);
        Assert.Equal(2, report.RootElement.GetProperty("data").GetArrayLength());
        var statuses = await client.GetStringAsync("/api/v1/Ordering/statuses", token);
        using var dictionary = JsonDocument.Parse(statuses);
        Assert.Equal(Enum.GetNames<OrderStatus>(), dictionary.RootElement.GetProperty("data").Deserialize<string[]>());
        var operations = scope.Resolve<IApplicationModel>().Operations.Values;
        var routes = scope.Resolve<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();
        foreach (var method in new[] { "GetRecentOrdersAsync", "GetOrderLimitAsync", "ListAsync" })
        {
            var operation = Assert.Single(operations, item => item.MethodName == method);
            Assert.Null(operation.InternalRpcBinding);
            var path = "_monica/internal/v1/" + operation.OperationId;
            Assert.DoesNotContain(routes, route => route.RoutePattern.RawText?.TrimStart('/') == path);
            using var rejected = await client.PostAsync("/" + path, null, token);
            // The product UI also maps a catch-all GET route, so a missing POST may produce 405.
            Assert.True(rejected.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
        }
        using var unauthorized = await client.PostAsync("/_monica/internal/v1/Ordering.Query.GetOrders", null, token);
        Assert.Equal(HttpStatusCode.Forbidden, unauthorized.StatusCode);
    }

    [Fact]
    public async Task ManualHost_ShouldKeepRealApiAndLocalEventBehaviorWithoutPublishingConfiguration()
    {
        using var factory = new ReferenceApiTestApplicationFactory();
        var token = TestContext.Current.CancellationToken;
        await using var app = await factory.CreateAsync(cancellationToken: token);
        var model = app.Services.GetRequiredService<IApplicationModel>();
        Assert.Equal("monica-ordering-reference", model.AppId);
        Assert.Equal("Monica Ordering Reference", app.Application.Application.ResolveAppName());
        Assert.True(model.IsRoleActive(ReferenceRoles.Ordering));
        Assert.True(model.IsRoleActive(ReferenceRoles.OrderingReporting));
        Assert.Equal(8, model.Operations.Count);
        Assert.False(app.Application.Application.AutonomousWork);

        await using var scope = app.CreateScope(token);
        var commands = scope.Resolve<IOrderingCommandApi>();
        var queries = scope.Resolve<IOrderingQueryApi>();
        var created = await commands.CreateOrderAsync(new InputCreateOrder("MANUAL-1003", "Manual customer", 125m), token);
        Assert.Equal(ResultStatus.Ok, created.Status);
        Assert.NotNull(created.Data);
        var approved = await commands.ApproveOrderAsync(new InputApproveOrder(created.Data.Id), token);
        Assert.Equal(ResultStatus.Ok, approved.Status);
        Assert.Equal(OrderStatus.Approved, approved.Data!.Status);
        var listed = await queries.GetOrdersAsync(token);
        Assert.Equal(ResultStatus.Ok, listed.Status);
        Assert.Contains(listed.Data!, order => order.Id == created.Data.Id && order.Status == OrderStatus.Approved);
        var summary = await queries.GetOrderSummaryAsync(token);
        Assert.Equal(ResultStatus.Ok, summary.Status);
        Assert.Equal(3, summary.Data!.TotalOrders);
        Assert.Equal(2, summary.Data.DraftOrders);
        var handlerType = typeof(LocalEventHandlerOrderApproved);
        Assert.Contains(factory.Logs.Entries, entry => entry.Category == handlerType.FullName
            && entry.Message.Contains("MANUAL-1003", StringComparison.Ordinal));
        Assert.All(app.Services.GetRequiredService<IEventSubscriptionRegistry>().GetByEventType(typeof(EventOrderApproved)),
            subscription => Assert.Equal(EventSubscriptionState.Active, subscription.State));

        var catalog = app.Services.GetRequiredService<IBuildingBlockCatalog>();
        var handler = catalog.FindByFullName<LocalEventHandlerBuildingBlock>(handlerType.FullName);
        Assert.NotNull(handler);
        Assert.Equal("Record Order Approval", handler.MetadataTitle);
        Assert.Equal(typeof(EventOrderApproved), handler.EventType);

        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        using var response = await client.PostAsync("/api/v1/Ordering/queries/GetOrders", null, token);
        response.EnsureSuccessStatusCode();
        Assert.Contains("MANUAL-1003", await response.Content.ReadAsStringAsync(token));
        Assert.False(Directory.Exists(factory.StoreDirectory));
    }

    [Fact]
    public async Task ManualHost_ShouldExecuteProductionBacklogJobOnlyAfterNativeRunNow()
    {
        using var factory = new ReferenceApiTestApplicationFactory();
        var token = TestContext.Current.CancellationToken;
        await using var app = await factory.CreateAsync(cancellationToken: token);
        var store = Assert.IsType<InMemoryJobSchedulerStore>(app.Services.GetRequiredService<IJobSchedulerStore>());
        var scope = app.Application.Application.DeploymentScope!;
        Assert.Equal("monica-reference-ordering", scope);
        Assert.Equal(0, (await store.QueryExecutionsAsync(new JobExecutionQuery { SchedulerScopeKey = scope }, token)).TotalCount);
        Assert.Contains(app.Application.ActivationResources, resource => resource.ImplementationType == typeof(WorkerOrderBacklogReport)
            && resource.Mode == ActivationMode.Manual);

        await using var request = app.CreateScope(token);
        var facade = request.Resolve<JobSchedulerFacade>();
        var admitted = await facade.RunRecurringNowAsync(new JobRecurringRunNowRequest
        {
            OwnerKey = ReferenceRoles.OrderingReporting,
            JobKey = typeof(WorkerOrderBacklogReport).FullName!,
            InstanceId = "reference-explicit-report"
        }, token);
        Assert.Equal(ResultStatus.Ok, admitted.Status);
        Assert.NotNull(admitted.Data);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        JobExecutionInstance? execution;
        do
        {
            execution = await store.GetExecutionAsync(scope, admitted.Data.InstanceId, timeout.Token);
            if (execution?.IsTerminal != true) await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        } while (execution?.IsTerminal != true);

        Assert.NotNull(execution);
        Assert.Equal(JobExecutionState.Succeeded, execution.State);
        Assert.Equal(JobExecutionOrigin.RecurringRunNow, execution.Origin);
        Assert.Contains(execution.History, entry => entry.Kind == JobExecutionHistoryKind.ExecutionLog
            && entry.Message.Contains("2 draft order(s) out of 2", StringComparison.Ordinal));
        Assert.Equal(1, (await store.QueryExecutionsAsync(new JobExecutionQuery { SchedulerScopeKey = scope }, token)).TotalCount);
        Assert.False(Directory.Exists(factory.StoreDirectory));
    }

    [Fact]
    public async Task RenamedOptions_ShouldRetainManagedIdentityAndKeepStartupReadOnly()
    {
        using var factory = new ReferenceApiTestApplicationFactory();
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var scope = app.CreateScope(TestContext.Current.CancellationToken);
        var facade = scope.Resolve<ConfigurationFacade>();
        var catalog = await facade.GetDefinitionsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ResultStatus.Ok, catalog.Status);
        var managed = Assert.Single(catalog.Data!, definition => definition.DefinitionKey == "reference.ordering");
        Assert.Equal("Ordering", managed.SectionPath);
        Assert.Equal(ConfigurationKind.Managed, managed.Kind);
        Assert.Equal(100, scope.Resolve<IOptions<OptionsOrdering>>().Value.MaximumOrdersReturned);
        var state = await facade.GetDefinitionStateAsync(managed.DefinitionKey, TestContext.Current.CancellationToken);
        Assert.Equal(ResultStatus.Ok, state.Status);
        Assert.True(state.Data!.IsUnpersisted);
        Assert.Null(state.Data.EffectiveValueVersion);
        var startup = Assert.Single(catalog.Data!, definition => definition.SectionPath == "ReferenceUI");
        Assert.Equal(ConfigurationKind.Startup, startup.Kind);
        Assert.False(startup.CanMutate);
        Assert.True(scope.Resolve<IOptions<OptionsReferenceUI>>().Value.EnableDiagnostics);
        Assert.False(Directory.Exists(factory.StoreDirectory));
    }
}
