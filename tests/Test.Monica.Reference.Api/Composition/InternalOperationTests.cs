using Monica.Core.Identity;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.Application.Abstractions;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.Authority.Authentication.Abstractions;
using Monica.Authority.Identity.Abstractions;
using Monica.BuildingBlocks.Facades;
using Monica.BuildingBlocks.Models;
using Monica.Core.ApplicationRoles;
using Monica.Core.Results;
using Monica.Repository.UnitOfWork.Abstractions;
using Monica.Repository.UnitOfWork.Models;
using Monica.Testing.Hosting;
using Platform.Protocol.Application;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Contracts;
using Platform.Protocol.PublishedLanguages.DomainOrdering.Requests;
using Roles.Ordering.DomainServices;
using Roles.Ordering.Reporting.HandlersQuery;
using Xunit;

namespace Test.Monica.Reference.Api.Composition;

public sealed class InternalOperationTests
{
    private const string ROUTE = "/_monica/internal/operations/v1/Ordering/Query/GetOrderBacklog";
    private static TestServer Server(MonicaTestApplication app) => (TestServer)app.Services.GetRequiredService<IServer>();

    [Fact]
    public async Task Colocated_BacklogUsesCallerAndNeverPublishesAnApiDescription()
    {
        var token = TestContext.Current.CancellationToken;
        using var factory = new ReferenceApiTestApplicationFactory();
        await using var host = await factory.CreateAsync(cancellationToken: token);
        await using var scope = host.CreateScope(token);
        Assert.Null(scope.Resolve<IHttpContextAccessor>().HttpContext);
        var caller = await scope.Resolve<ICallerPrincipalResolver>().GetPrincipalAsync(token);
        Assert.False(caller.Identity!.IsAuthenticated);
        using var identity = scope.Resolve<CallerPrincipalScope>().Use(scope.Resolve<ISystemUserManager>().GetCurSystemUserPrinciple());
        var result = await scope.Resolve<DomainOrderBacklog>().NeedsAttentionAsync(token);
        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.False(result.Data);
        Assert.Empty(factory.Calls);
        var descriptions = scope.Resolve<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items.SelectMany(group => group.Items);
        Assert.DoesNotContain(descriptions, description => description.RelativePath?.Contains("_monica/internal") == true);
        var receiver = Assert.Single(scope.Resolve<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(),
            endpoint => endpoint.RoutePattern.RawText?.TrimStart('/') == ROUTE.TrimStart('/'));
        Assert.Equal(typeof(QueryGetOrderBacklog), receiver.Metadata.GetMetadata<ApplicationApiReceiverAttribute>()?.RequestType);
        var model = scope.Resolve<IApplicationModel>();
        Assert.Contains(model.Dependencies, edge => edge.SourceTypeName == typeof(DomainOrderBacklog).FullName &&
            edge.RequestType == typeof(QueryGetOrderBacklog));
        var blocks = (await scope.Resolve<BuildingBlocksFacade>().GetAllAsync()).Data!;
        Assert.Contains(blocks, block => block.Key == typeof(QueryHandlerGetOrderBacklog).FullName &&
            block.Exposure == ApplicationOperationExposure.PublishedInternal);
        Assert.Contains(blocks, block => block.Key == typeof(QueryGetOrders).FullName &&
            block.Exposure == ApplicationOperationExposure.PublishedHttp);
        Assert.DoesNotContain(blocks, block => block.Kind == BuildingBlockKind.HttpApi && block.Key.Contains("ApplicationOperationQuery"));
        using var client = Server(host).CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Peer", "orders");
        using var denied = await client.PostAsJsonAsync(ROUTE, new QueryGetOrderBacklog(), token);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task Split_BackgroundCallUsesTheReportingServerAndRejectsSharedTransactionsBeforeSending()
    {
        var token = TestContext.Current.CancellationToken;
        using var reporting = new ReferenceApiTestApplicationFactory { SplitAppId = "reports", AdmitPeer = true };
        await using var target = await reporting.CreateAsync(cancellationToken: token);
        using var ordering = new ReferenceApiTestApplicationFactory { SplitAppId = "orders", Peer = Server(target), UseServiceCredential = true };
        await using var source = await ordering.CreateAsync(cancellationToken: token);
        await using var scope = source.CreateScope(token);
        Assert.Null(scope.Resolve<IHttpContextAccessor>().HttpContext);
        using var client = Server(source).CreateClient();
        using var inactive = await client.PostAsJsonAsync(ROUTE, new QueryGetOrderBacklog(), token);
        Assert.True(inactive.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed);
        Assert.DoesNotContain(scope.Resolve<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>(),
            endpoint => endpoint.RoutePattern.RawText?.TrimStart('/') == ROUTE.TrimStart('/'));
        var api = scope.Resolve<IOrderingQueryApi>();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => scope.Resolve<IUnitOfWorkManager>().RunAsync(async () =>
        {
            await api.GetOrderBacklog(new QueryGetOrderBacklog(), token);
        }, new UnitOfWorkScopeOptions([typeof(ReferenceApiTestApplicationFactory.BacklogContext)]), token));
        Assert.Contains("Independent", failure.Message);
        Assert.Empty(ordering.Calls);
        await using var background = source.CreateScope(token);
        var result = await background.Resolve<IOrderingQueryApi>().GetOrderBacklog(new QueryGetOrderBacklog(), token);
        Assert.True(result.IsSuccess(), result.Message);
        Assert.Equal(2, result.Data!.DraftOrders);
        var call = Assert.Single(ordering.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal(ROUTE, call.Path);
        Assert.Equal("Bearer " + scope.Resolve<ISystemUserManager>().GetTokenOfCurSystemUser(), call.Authorization);
        Assert.Single(reporting.Logs.Entries, entry => entry.Message.StartsWith("Read the reporting backlog"));
        Assert.DoesNotContain(ordering.Logs.Entries, entry => entry.Message.StartsWith("Read the reporting backlog"));
    }

    [Fact]
    public async Task Admission_DoesNotReplaceBusinessAuthorizationOrQuarantine()
    {
        var token = TestContext.Current.CancellationToken;
        using var factory = new ReferenceApiTestApplicationFactory { AdmitPeer = true };
        await using var host = await factory.CreateAsync(cancellationToken: token);
        using var client = Server(host).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            host.Services.GetRequiredService<ISystemUserManager>().GetTokenOfCurSystemUser());
        using var untrusted = await client.PostAsJsonAsync(ROUTE, new QueryGetOrderBacklog(), token);
        Assert.Equal(HttpStatusCode.Forbidden, untrusted.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Peer", "orders");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            host.Services.GetRequiredService<IAccessTokenIssuer>().GenerateTokens("reader", [new Claim(ClaimTypes.Name, "reader")]));
        using var forbidden = await client.PostAsJsonAsync(ROUTE, new QueryGetOrderBacklog(), token);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var coordinator = host.Services.GetRequiredService<IRoleFaultCoordinator>();
        var fault = RoleFaultRecord.ForResource(RoleFaultStage.RuntimeResource, typeof(QueryHandlerGetOrderBacklog));
        await coordinator.ReportRuntimeResourceFaultAsync(ReferenceRoles.OrderingReporting, true, fault, token);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            host.Services.GetRequiredService<ISystemUserManager>().GetTokenOfCurSystemUser());
        using var unavailable = await client.PostAsJsonAsync(ROUTE, new QueryGetOrderBacklog(), token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.DoesNotContain(factory.Logs.Entries, entry => entry.Message.StartsWith("Read the reporting backlog"));
    }
}
