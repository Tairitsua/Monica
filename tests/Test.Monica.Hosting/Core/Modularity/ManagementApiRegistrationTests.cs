using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Exceptions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Modularity.Models;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Core.Modularity;

public sealed class ManagementApiRegistrationTests
{
    [Theory]
    [InlineData(false, true, null, HttpStatusCode.NotFound)]
    [InlineData(true, false, null, HttpStatusCode.Unauthorized)]
    [InlineData(true, true, null, HttpStatusCode.OK)]
    [InlineData(true, true, 31447, HttpStatusCode.NotFound)]
    public async Task UseManagementApi_WhenComposed_ShouldMapOnceAndRespectAccessAndPort(
        bool enabled, bool grant, int? port, HttpStatusCode expected)
    {
        var token = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static discovery => discovery.ExcludeDefault());
            monica.ConfigureModuleSystem(options =>
            {
                options.AutoAddMonicaHttpListener = false;
                options.MonicaEndpointPort = port;
                options.DefaultApiGroupName = "Warehouse";
            });
            monica.AddAuthorization(auth =>
            {
                if (grant) auth.For(WarehouseModule.View).AllowAnonymous();
            });
            var warehouse = monica.AddModule<WarehouseModule, WarehouseOptions>();
            if (enabled)
            {
                warehouse.UseManagementApi();
                monica.AddModule<WarehouseModule, WarehouseOptions>().UseManagementApi();
            }
        });

        await using var app = builder.Build();
        app.UseMonica();
        app.MapMonica();
        await app.StartAsync(token);
        using var client = app.GetTestClient();
        using var response = await client.GetAsync("/warehouse/status", token);
        Assert.Equal(expected, response.StatusCode);
        var routes = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(route => route.RoutePattern.RawText == "/warehouse/status");
        if (enabled)
        {
            var metadata = Assert.Single(routes).Metadata;
            Assert.NotNull(metadata.GetMetadata<OperationalAccessContract>());
            Assert.Equal(MonicaEndpointKind.MinimalApi, metadata.GetMetadata<MonicaEndpointMetadata>()?.Kind);
            Assert.Equal("Warehouse", Assert.Single(metadata.GetMetadata<ITagsMetadata>()!.Tags));
        }
        else
        {
            Assert.Empty(routes);
        }
    }

    [Fact]
    public void UseManagementApi_WhenSelectedOnGenericHost_ShouldFailBeforeRegistration()
    {
        var builder = Host.CreateApplicationBuilder();
        var original = builder.Services.ToArray();
        var exception = Assert.Throws<ModuleRegistrationException>(() => builder.AddMonica(monica =>
            monica.AddModule<WarehouseModule, WarehouseOptions>().UseManagementApi()));
        Assert.Contains("UseManagementApi()", exception.Message);
        Assert.Equal(original, builder.Services);
    }

    private sealed class WarehouseOptions : ModuleOptions<WarehouseModule>;

    private sealed class WarehouseModule : MonicaModule<WarehouseOptions>, IManagementApiModule
    {
        public const string View = "Warehouse.View";

        public override void Describe(ModuleDescriptor module) =>
            module.Require<ModuleAuthorization, ModuleAuthorizationOption>(auth =>
                auth.AddPermissions("Warehouse", PermissionScope.Operational,
                    permissions => permissions.Read(View), typeof(WarehouseModule)));

        public void MapManagementApi(IEndpointRouteBuilder endpoints) =>
            endpoints.MapGet("/warehouse/status", () => "Ready").RequirePermission(View);
    }
}
