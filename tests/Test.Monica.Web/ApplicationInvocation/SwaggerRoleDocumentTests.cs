using System.Reflection;
using System.Text.Json;
using global::ApplicationInvocation.Fixtures;
using global::ApplicationModel.Domain;
using global::ApplicationModel.Role;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Monica.ApplicationModel.Models;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.WebApi.Swagger.Models;
using Monica.WebApi.ApplicationEndpoints;
using Monica.WebApi.Swagger.Abstractions;
using Xunit;

namespace Test.Monica.ApplicationInvocation;

public sealed class SwaggerRoleDocumentTests
{
    private const string WORKER_DOCUMENT = "role.ordering.worker";
    private const string INVOCATION_DOCUMENT = "role.ordering.invocation";

    [Fact]
    public async Task Swagger_WhenHostMapsApplicationOperations_ShouldUseEachOperationOwner()
    {
        await using var host = await new SwaggerFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var swagger = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        var worker = await swagger.GetDocumentAsync(WORKER_DOCUMENT, TestContext.Current.CancellationToken);
        var invocation = await swagger.GetDocumentAsync(INVOCATION_DOCUMENT, TestContext.Current.CancellationToken);
        var business = await swagger.GetDocumentAsync("v1", TestContext.Current.CancellationToken);
        var framework = await swagger.GetDocumentAsync("monica", TestContext.Current.CancellationToken);

        Assert.Empty(worker.Paths);
        Assert.DoesNotContain("/api/v1/Ordering/invocation/ordinary", worker.Paths.Keys);
        Assert.Contains("/api/v1/Ordering/invocation/ordinary", invocation.Paths.Keys);
        Assert.Contains("/api/v1/Ordering/invocation/constrained", invocation.Paths.Keys);
        Assert.Contains("/api/v1/Ordering/ledger", invocation.Paths.Keys);
        Assert.Contains("/api/v1/Ordering/inherited-ledger", invocation.Paths.Keys);
        Assert.Contains("/role-swagger/default", business.Paths.Keys);
        Assert.Contains("/role-swagger/framework", framework.Paths.Keys);
        Assert.DoesNotContain("/role-swagger/framework", business.Paths.Keys);
        Assert.Equal("ordering.worker", worker.Info.Title);
        Assert.Equal("ordering.invocation", invocation.Info.Title);

        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        using var http = await client.GetAsync($"/swagger/{INVOCATION_DOCUMENT.ToUpperInvariant()}/swagger.json",
            TestContext.Current.CancellationToken);
        http.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await http.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.StartsWith("3.0", json.RootElement.GetProperty("openapi").GetString());
        Assert.True(json.RootElement.GetProperty("paths").TryGetProperty("/api/v1/Ordering/invocation/ordinary", out _));
        if (json.RootElement.TryGetProperty("components", out var components) && components.TryGetProperty("schemas", out var schemas))
            Assert.All(schemas.EnumerateObject(), schema => Assert.Matches("^[A-Za-z0-9._-]+$", schema.Name));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => swagger.GetDocumentAsync("missing", TestContext.Current.CancellationToken));

        var inherited = Descriptions(host).Single(description => description.RelativePath == "api/v1/Ordering/inherited-ledger");
        var operation = Assert.Single(inherited.ActionDescriptor.EndpointMetadata.OfType<ApplicationOperationEndpointMetadata>());
        Assert.Equal("ordering.invocation", operation.Operation.RoleId);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().OrdinaryCalls);
        Assert.Equal(0, host.Services.GetRequiredService<InvocationLedger>().ConstrainedCalls);
    }

    [Fact]
    public async Task Swagger_WhenAvailableRoleIsPlacedRemotely_ShouldNotRegisterItsDocumentOrRestoreItsReceivers()
    {
        await using var host = await new SwaggerFactory(colocated: false).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var documents = host.Services.GetRequiredService<ISwaggerDocumentProvider>().DocumentNames;
        Assert.Contains(WORKER_DOCUMENT, documents);
        Assert.DoesNotContain(INVOCATION_DOCUMENT, documents);
        var worker = await host.Services.GetRequiredService<ISwaggerDocumentProvider>().GetDocumentAsync(WORKER_DOCUMENT, TestContext.Current.CancellationToken);
        Assert.Empty(worker.Paths);
        Assert.DoesNotContain(Descriptions(host), description => description.RelativePath == "api/v1/Ordering/invocation/ordinary"
            || description.RelativePath == "api/v1/Ordering/ledger");
    }

    [Fact]
    public async Task Swagger_WhenSelectedRolesHaveNoMappedOperations_ShouldKeepPredictableEmptyDocuments()
    {
        await using var host = await new SwaggerFactory(receivers: false).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var swagger = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        Assert.Empty((await swagger.GetDocumentAsync(WORKER_DOCUMENT, TestContext.Current.CancellationToken)).Paths);
        Assert.Empty((await swagger.GetDocumentAsync(INVOCATION_DOCUMENT, TestContext.Current.CancellationToken)).Paths);
        Assert.Contains("/role-swagger/default", (await swagger.GetDocumentAsync("v1", TestContext.Current.CancellationToken)).Paths.Keys);
    }

    [Fact]
    public async Task Swagger_WhenResolverAndRecognizedGroupOverrideOwnership_ShouldHonorExistingExplicitRouting()
    {
        await using var host = await new SwaggerFactory(groupConstrained: true, configure: options =>
        {
            options.AdditionalDocuments.Add(new SwaggerDocumentDescriptor { Name = "selected" });
            options.AdditionalDocuments.Add(new SwaggerDocumentDescriptor { Name = "grouped" });
            options.DocumentNameResolver = description => description.RelativePath == "api/v1/Ordering/invocation/ordinary"
                ? "SELECTED" : description.RelativePath == "api/v1/Ordering/invocation/constrained" ? "unknown-document" : null;
        }).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var swagger = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        Assert.Contains("/api/v1/Ordering/invocation/ordinary", (await swagger.GetDocumentAsync("selected", TestContext.Current.CancellationToken)).Paths.Keys);
        Assert.Contains("/role-swagger/grouped", (await swagger.GetDocumentAsync("grouped", TestContext.Current.CancellationToken)).Paths.Keys);
        var invocation = await swagger.GetDocumentAsync(INVOCATION_DOCUMENT, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("/api/v1/Ordering/invocation/ordinary", invocation.Paths.Keys);
        Assert.Contains("/api/v1/Ordering/invocation/constrained", invocation.Paths.Keys);
        Assert.Empty((await swagger.GetDocumentAsync(WORKER_DOCUMENT, TestContext.Current.CancellationToken)).Paths);
    }

    [Fact]
    public async Task Swagger_WhenHostPredicateExcludesOneOperation_ShouldRetainNativeRoutingAndOwnExternalDocuments()
    {
        await using var host = await new SwaggerFactory(configure: options => options.ExtendOpenApiAction = swagger =>
        {
            swagger.AddDocument("external", new OpenApiInfo { Title = "Host-owned", Version = "v1" });
            swagger.DocInclusionPredicate((_, description) => description.RelativePath != "api/v1/Ordering/invocation/constrained");
        }).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        var worker = await provider.GetDocumentAsync(WORKER_DOCUMENT, TestContext.Current.CancellationToken);
        var invocation = await provider.GetDocumentAsync(INVOCATION_DOCUMENT, TestContext.Current.CancellationToken);
        var external = await provider.GetDocumentAsync("external", TestContext.Current.CancellationToken);
        Assert.DoesNotContain("/api/v1/Ordering/invocation/ordinary", worker.Paths.Keys);
        Assert.Contains("/api/v1/Ordering/invocation/ordinary", invocation.Paths.Keys);
        Assert.DoesNotContain("/api/v1/Ordering/invocation/constrained", invocation.Paths.Keys);
        Assert.DoesNotContain(external.Paths.Keys, path => path.StartsWith("/_monica/internal", StringComparison.Ordinal));
        Assert.Contains("/api/v1/Ordering/invocation/ordinary", external.Paths.Keys);
        Assert.DoesNotContain("/api/v1/Ordering/invocation/constrained", external.Paths.Keys);
    }

    [Theory]
    [InlineData("role.ordering.worker")]
    [InlineData("ROLE.ORDERING.WORKER")]
    public async Task Swagger_WhenConfiguredDocumentCollidesWithRoleDocument_ShouldRejectAmbiguousNames(string name)
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(() => new SwaggerFactory(configure: options =>
            options.AdditionalDocuments.Add(new SwaggerDocumentDescriptor { Name = name }))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("Swagger document names must be unique", error.ToString());
    }

    [Fact]
    public async Task Swagger_WhenExtensionAddsCaseCollidingDocument_ShouldRejectAmbiguousNames()
    {
        var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var host = await new SwaggerFactory(configure: options => options.ExtendOpenApiAction = swagger =>
                swagger.AddDocument("ROLE.ORDERING.WORKER", new OpenApiInfo { Title = "Conflicting", Version = "v1" }))
                .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
            await host.Services.GetRequiredService<ISwaggerDocumentProvider>().GetDocumentAsync(WORKER_DOCUMENT, TestContext.Current.CancellationToken);
        });
        Assert.Contains("Swagger document names must be unique", error.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Swagger_WhenNoApplicationModelIsRegistered_ShouldRetainExistingBusinessAndFrameworkDefaults(bool frameworkEnabled)
    {
        await using var host = await new SwaggerFactory(model: false, receivers: false,
            configure: options => options.Monica.Enabled = frameworkEnabled)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var documents = host.Services.GetRequiredService<ISwaggerDocumentProvider>().DocumentNames;
        Assert.DoesNotContain(documents, name => name.StartsWith("role.", StringComparison.Ordinal));
        Assert.Equal(frameworkEnabled ? 2 : 1, documents.Count);
        var provider = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        var business = await provider.GetDocumentAsync("v1", TestContext.Current.CancellationToken);
        Assert.Contains("/role-swagger/default", business.Paths.Keys);
        var framework = frameworkEnabled ? await provider.GetDocumentAsync("monica", TestContext.Current.CancellationToken) : business;
        Assert.Contains("/role-swagger/framework", framework.Paths.Keys);
    }

    private static IEnumerable<ApiDescription> Descriptions(MonicaTestApplication host)
        => host.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items
            .SelectMany(group => group.Items);

    private sealed class SwaggerFactory(bool model = true, bool colocated = true, bool receivers = true,
        bool groupConstrained = false, Action<ModuleSwaggerOption>? configure = null)
        : MonicaTestApplicationFactory<SwaggerRoleDocumentTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.ApplicationInvocation");

        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies => model
            ? [typeof(SwaggerRoleDocumentTests).Assembly, typeof(DomainDeclaration).Assembly,
                typeof(IContractWorker).Assembly, typeof(IContractInvocation).Assembly]
            : [typeof(SwaggerRoleDocumentTests).Assembly];

        protected override void ConfigureHost(WebApplicationBuilder builder) => builder.Services.AddEndpointsApiExplorer();

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureApplication(options => { options.AppId = "local"; options.AutonomousWork = false; });
            if (model)
            {
                builder.AddApplicationModel(options =>
                {
                    options.ManifestType = typeof(InvocationScenarioManifest);
                    options.Applications = new Dictionary<string, ApplicationPlacement>
                    {
                        ["local"] = new() { Roles = colocated ? ["ordering.worker", "ordering.invocation"] : ["ordering.worker"] },
                        ["remote"] = new() { Roles = colocated ? [] : ["ordering.invocation"] }
                    };
                });
                builder.AddAuthentication(options => options.Secret = "test-only-jwt-signing-secret");
                builder.AddApplication().ConfigureServices(context => context.Services.AddSingleton<InvocationLedger>());
            }
            if (receivers) builder.AddApplicationEndpoints();
            builder.AddAuthorization(a => a.For(SwaggerPermissions.View).AllowAnonymous());
            builder.AddSwagger(options => { options.DisableXmlDocumentation = true; configure?.Invoke(options); });
            builder.AddModule<SwaggerTestEndpoints, SwaggerTestEndpointsOptions>(options => options.MapGrouped = groupConstrained);
        }
    }

    private sealed class SwaggerTestEndpoints : MonicaModule<SwaggerTestEndpointsOptions>, IWebHostRequiredModule
    {
        public override void ConfigureEndpoints(WebModuleContext<SwaggerTestEndpointsOptions> context)
            => context.ApplicationBuilder.UseEndpoints(endpoints =>
            {
                endpoints.MapGet("/role-swagger/default", () => "default");
                if (Option.MapGrouped)
                    endpoints.MapGet("/role-swagger/grouped", () => "grouped").WithGroupName("grouped");
                endpoints.MapGet("/role-swagger/framework", () => "framework")
                    .WithMetadata(new MonicaEndpointMetadata(MonicaEndpointKind.MinimalApi));
            });
    }

    private sealed class SwaggerTestEndpointsOptions : ModuleOptions<SwaggerTestEndpoints>
    {
        public bool MapGrouped { get; set; }
    }
}
