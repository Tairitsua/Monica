using System.Reflection;
using System.Text.Json;
using global::ApplicationModel.Domain;
using global::ApplicationModel.Role;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.ApplicationModel.Models;
using Monica.Authority.Identity.Abstractions;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Modules;
using Monica.SignalR.Abstractions;
using Monica.SignalR.Annotations;
using Monica.SignalR.Metrics;
using Monica.SignalR.Models;
using Monica.Testing.Hosting;
using Monica.WebApi.Swagger.Models;
using Monica.WebApi.Swagger.Abstractions;
using Xunit;

namespace Test.Monica.SignalR.Modules;

public sealed class SignalRSwaggerDocumentTests
{
    private const string REALTIME = "role.ordering.realtime";
    private const string WORKER = "role.ordering.worker";
    private const string ECHO = "/hubs/realtime/Echo";
    private const string UPDATE = "/hubs/realtime/Update";

    [Fact]
    public async Task Swagger_WhenApplicationModelOwnsHub_ShouldRouteDeclaredAndInheritedMethodsToItsRole()
    {
        await using var host = await new SwaggerFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var swagger = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        var realtime = await swagger.GetDocumentAsync(REALTIME, TestContext.Current.CancellationToken);
        Assert.Contains(ECHO, realtime.Paths.Keys);
        Assert.Contains("/hubs/realtime/InheritedEcho", realtime.Paths.Keys);
        Assert.Equal(typeof(RealtimeHubBase), typeof(RealtimeHub).GetMethod(nameof(RealtimeHubBase.InheritedEcho))!.DeclaringType);
        Assert.DoesNotContain("/hubs/realtime/OnConnectedAsync", realtime.Paths.Keys);
        Assert.DoesNotContain("/hubs/realtime/OnDisconnectedAsync", realtime.Paths.Keys);
        Assert.DoesNotContain("/hubs/realtime/Dispose", realtime.Paths.Keys);
        Assert.DoesNotContain("/hubs/realtime/ToString", realtime.Paths.Keys);
        Assert.DoesNotContain("/hubs/realtime/Ignore", realtime.Paths.Keys);
        foreach (var document in new[] { WORKER, "v1", "monica" })
        {
            var other = await swagger.GetDocumentAsync(document, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(ECHO, other.Paths.Keys);
            Assert.DoesNotContain("/hubs/realtime/InheritedEcho", other.Paths.Keys);
            Assert.DoesNotContain(UPDATE, other.Paths.Keys);
            AssertNoSchema<RealtimePlan>(other);
            AssertNoSchema<RealtimePlanDetail>(other);
            AssertNoSchema<RealtimeFilter>(other);
            Assert.DoesNotContain(other.Tags ?? new HashSet<OpenApiTag>(), tag => tag.Name == nameof(RealtimeHub));
        }
        Assert.Contains("/swagger-test/http", (await swagger.GetDocumentAsync("v1", TestContext.Current.CancellationToken)).Paths.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Swagger_WhenScannedRoleIsRemote_ShouldExcludeItsHubsEvenWithExplicitDocuments(bool available)
    {
        await using var host = await new SwaggerFactory(active: false, available: available)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var documents = host.Services.GetRequiredService<ISwaggerDocumentProvider>().DocumentNames;
        Assert.DoesNotContain(REALTIME, documents);
        var provider = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        foreach (var document in new[] { WORKER, "v1", "monica", "explicit", "grouped" })
        {
            var swagger = await provider.GetDocumentAsync(document, TestContext.Current.CancellationToken);
            var paths = swagger.Paths.Keys;
            Assert.DoesNotContain(ECHO, paths);
            Assert.DoesNotContain("/hubs/explicit/Echo", paths);
            Assert.DoesNotContain("/hubs/grouped/Echo", paths);
            Assert.DoesNotContain("/hubs/all/Echo", paths);
            AssertNoSchema<RealtimePlan>(swagger);
            AssertNoSchema<RealtimePlanDetail>(swagger);
            AssertNoSchema<RealtimeFilter>(swagger);
        }
    }

    [Fact]
    public async Task Swagger_WhenOptionsNarrowCandidateDocuments_ShouldStillApplyNativeRoleOwnership()
    {
        await using var host = await new SwaggerFactory(scan: options => options.DisplayInDocuments(REALTIME.ToUpperInvariant(), WORKER))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        Assert.Contains(ECHO, (await provider.GetDocumentAsync(REALTIME, TestContext.Current.CancellationToken)).Paths.Keys);
        Assert.DoesNotContain(ECHO, (await provider.GetDocumentAsync(WORKER, TestContext.Current.CancellationToken)).Paths.Keys);
        Assert.DoesNotContain(ECHO, (await provider.GetDocumentAsync("v1", TestContext.Current.CancellationToken)).Paths.Keys);
    }

    [Fact]
    public async Task Swagger_WhenHubHasExplicitTargetsOrRecognizedGroup_ShouldHonorOverridesAndHostExclusions()
    {
        await using var host = await new SwaggerFactory(configure: options =>
            options.ExtendOpenApiAction = swagger => swagger.DocInclusionPredicate((_, description) =>
                description.RelativePath != "/hubs/explicit/Hidden"))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        var explicitDocument = await provider.GetDocumentAsync("explicit", TestContext.Current.CancellationToken);
        Assert.Contains("/hubs/explicit/Echo", explicitDocument.Paths.Keys);
        Assert.DoesNotContain("/hubs/explicit/Hidden", explicitDocument.Paths.Keys);
        AssertNoSchema<HostExcludedPayload>(explicitDocument);
        Assert.Contains("/hubs/grouped/Echo", (await provider.GetDocumentAsync("grouped", TestContext.Current.CancellationToken)).Paths.Keys);
        var realtime = await provider.GetDocumentAsync(REALTIME, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("/hubs/explicit/Echo", realtime.Paths.Keys);
        Assert.DoesNotContain("/hubs/grouped/Echo", realtime.Paths.Keys);
    }

    [Fact]
    public async Task Swagger_WhenHubExplicitlySelectsAllDocuments_ShouldOverrideGlobalSelection()
    {
        await using var host = await new SwaggerFactory(scan: options => options.DisplayInDocument(REALTIME))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        foreach (var document in new[] { REALTIME, WORKER, "v1", "monica", "explicit", "grouped" })
            Assert.Contains("/hubs/all/Echo", (await provider.GetDocumentAsync(document, TestContext.Current.CancellationToken)).Paths.Keys);
        Assert.DoesNotContain(ECHO, (await provider.GetDocumentAsync(WORKER, TestContext.Current.CancellationToken)).Paths.Keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Swagger_WhenResolverOrHostDocumentOverridesRouting_ShouldHonorFinalOptionsRegardlessOfRegistrationOrder(bool signalRFirst)
    {
        await using var host = await new SwaggerFactory(configure: options =>
        {
            options.DocumentNameResolver = description => description.RelativePath == ECHO ? "GROUPED" : null;
            options.ExtendOpenApiAction = swagger =>
            {
                // Deliberately duplicate titles: document identity comes from the registered name, not Info.Title.
                swagger.AddDocument("external", new OpenApiInfo { Title = "ordering.realtime", Version = "v1" });
                swagger.DocInclusionPredicate((_, description) => description.RelativePath != UPDATE);
            };
        }, signalRFirst: signalRFirst).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        Assert.Contains(ECHO, (await provider.GetDocumentAsync("grouped", TestContext.Current.CancellationToken)).Paths.Keys);
        Assert.DoesNotContain(ECHO, (await provider.GetDocumentAsync(REALTIME, TestContext.Current.CancellationToken)).Paths.Keys);
        Assert.Contains(ECHO, (await provider.GetDocumentAsync("external", TestContext.Current.CancellationToken)).Paths.Keys);
        foreach (var document in new[] { REALTIME, "grouped", "external" })
        {
            var swagger = await provider.GetDocumentAsync(document, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(UPDATE, swagger.Paths.Keys);
            AssertNoSchema<RealtimePlan>(swagger);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Swagger_WhenStandalone_ShouldHonorCandidateDocumentSelection(bool restrict)
    {
        await using var host = await new SwaggerFactory(model: false, scan: options =>
        {
            if (restrict) options.DisplayInDocument("v1");
        }).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        Assert.Contains(ECHO, (await provider.GetDocumentAsync("v1", TestContext.Current.CancellationToken)).Paths.Keys);
        Assert.Equal(!restrict, (await provider.GetDocumentAsync("monica", TestContext.Current.CancellationToken)).Paths.ContainsKey(ECHO));
    }

    [Fact]
    public async Task Swagger_WhenDescriptionIsAnnotatedInterface_ShouldPreserveExplicitSelection()
    {
        await using var host = await new SwaggerFactory(active: false)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = host.Services.GetRequiredService<ISwaggerDocumentProvider>();
        Assert.Contains("/contract/Notify", (await provider.GetDocumentAsync("explicit", TestContext.Current.CancellationToken)).Paths.Keys);
        Assert.DoesNotContain("/contract/Notify", (await provider.GetDocumentAsync("v1", TestContext.Current.CancellationToken)).Paths.Keys);
    }

    [Fact]
    public async Task Swagger_WhenMethodHasMultipleArguments_ShouldDocumentVisibleParametersAndResponse()
    {
        await using var host = await new SwaggerFactory(scan: options => options.ScanAssemblies(typeof(RealtimeHub).Assembly, typeof(RealtimeHub).Assembly))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var document = await host.Services.GetRequiredService<ISwaggerDocumentProvider>().GetDocumentAsync(REALTIME, TestContext.Current.CancellationToken);
        var operation = document.Paths[UPDATE].Operations![HttpMethod.Post];
        Assert.Equal("Update plan", operation.Summary);
        Assert.Equal("Updates a realtime plan.", operation.Description);
        Assert.True(Assert.IsType<JsonNodeExtension>(operation.Extensions!["x-monica-documentation-only"]).Node!.GetValue<bool>());
        Assert.Equal("signalr", Assert.IsType<JsonNodeExtension>(operation.Extensions["x-monica-transport"]).Node!.GetValue<string>());
        Assert.Equal("Realtime operations", Assert.Single(document.Tags!, tag => tag.Name == nameof(RealtimeHub)).Description);
        Assert.Equal(nameof(RealtimeHub), Assert.Single(operation.Tags!).Reference.Id);
        var body = operation.RequestBody!;
        Assert.Contains("positionally", body.Description);
        Assert.Contains("'arguments' array", body.Description);
        var wrapper = body.Content!["application/json"].Schema!;
        Assert.Equal(JsonSchemaType.Object, wrapper.Type);
        Assert.Equal(new[] { "filter", "isNew", "note", "plan", "version" }, wrapper.Properties!.Keys.Order());
        Assert.Equal(new[] { "filter", "isNew", "plan", "version" }, wrapper.Required!.Order());
        AssertSchemaReference<RealtimePlan>(document, wrapper.Properties["plan"]);
        var plan = Assert.IsType<OpenApiSchemaReference>(wrapper.Properties["plan"]).Target!;
        var detail = plan.Properties!["detail"];
        Assert.Contains(detail.OneOf!, schema => schema.Type == JsonSchemaType.Null);
        AssertSchemaReference<RealtimePlanDetail>(document, Assert.Single(detail.OneOf!.OfType<OpenApiSchemaReference>()));
        AssertSchemaReference<RealtimeFilter>(document, wrapper.Properties["filter"]);
        AssertSchemaReference<RealtimeResult>(document, operation.Responses!["200"].Content!["application/json"].Schema!);
        AssertNoSchema<HiddenParameter>(document);
        AssertNoSchema<HiddenMethodPayload>(document);

        using var client = ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();
        using var http = await client.GetAsync($"/swagger/{REALTIME}/swagger.json", TestContext.Current.CancellationToken);
        http.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await http.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = json.RootElement;
        var post = root.GetProperty("paths").GetProperty(UPDATE).GetProperty("post");
        Assert.True(post.GetProperty("x-monica-documentation-only").GetBoolean());
        Assert.Equal("signalr", post.GetProperty("x-monica-transport").GetString());
        var components = root.GetProperty("components").GetProperty("schemas");
        var planJson = components.GetProperty(typeof(RealtimePlan).FullName!);
        Assert.True(planJson.GetProperty("properties").GetProperty("detail").GetProperty("nullable").GetBoolean());
        Assert.True(components.TryGetProperty(typeof(RealtimePlanDetail).FullName!, out _));
    }

    [Fact]
    public async Task Swagger_WhenAutoDiscoveryIsOmitted_ShouldIncludeOnlyExplicitlyAnnotatedMethodsAndTheirArguments()
    {
        await using var host = await new SwaggerFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var document = await host.Services.GetRequiredService<ISwaggerDocumentProvider>().GetDocumentAsync(REALTIME, TestContext.Current.CancellationToken);
        var operation = document.Paths["/AnnotatedOnlyHub/Marked"].Operations![HttpMethod.Post];
        var wrapper = operation.RequestBody!.Content!["application/json"].Schema!;
        Assert.Equal(new[] { "name", "version" }, wrapper.Properties!.Keys.Order());
        Assert.Equal("version", Assert.Single(wrapper.Required!));
        AssertSchemaReference<RealtimeResult>(document, operation.Responses!["200"].Content!["application/json"].Schema!);
        var stream = document.Paths["/AnnotatedOnlyHub/Stream"].Operations![HttpMethod.Post]
            .Responses!["200"].Content!["application/json"].Schema!;
        Assert.Equal(JsonSchemaType.Array, stream.Type);
        Assert.Equal(JsonSchemaType.Integer | JsonSchemaType.String, stream.Items!.Type);
        var noBody = document.Paths["/AnnotatedOnlyHub/NoBody"].Operations![HttpMethod.Post];
        Assert.Null(noBody.RequestBody);
        Assert.True(noBody.Responses!["200"].Content is null or { Count: 0 });
        Assert.DoesNotContain("/AnnotatedOnlyHub/Unmarked", document.Paths.Keys);
        Assert.DoesNotContain("/AnnotatedOnlyHub/InheritedEcho", document.Paths.Keys);
        AssertNoSchema<UnmarkedPayload>(document);
    }

    [Fact]
    public async Task Swagger_WhenHttpGetSharesHubPath_ShouldPreserveBothOperations()
    {
        await using var host = await new SwaggerFactory(sharedPathVerb: HttpMethods.Get)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var document = await host.Services.GetRequiredService<ISwaggerDocumentProvider>().GetDocumentAsync(REALTIME, TestContext.Current.CancellationToken);
        Assert.Contains(HttpMethod.Get, document.Paths[ECHO].Operations!.Keys);
        Assert.Contains(HttpMethod.Post, document.Paths[ECHO].Operations!.Keys);
    }

    [Fact]
    public async Task Swagger_WhenHttpPostSharesHubPath_ShouldReportConflictWithSource()
    {
        await using var host = await new SwaggerFactory(sharedPathVerb: HttpMethods.Post)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Services.GetRequiredService<ISwaggerDocumentProvider>().GetDocumentAsync(REALTIME, TestContext.Current.CancellationToken));
        Assert.Contains(ECHO, error.Message);
        Assert.Contains(typeof(RealtimeHub).FullName + ".Echo", error.Message);
        Assert.Contains("ExistingHttpOperation", error.Message);
    }

    [Fact]
    public async Task Swagger_WhenTwoSignalRMethodsHaveSamePath_ShouldReportBothSources()
    {
        await using var host = await new SwaggerFactory(model: false,
            scan: options => options.ScanAssembly(typeof(CollisionHub).Assembly))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Services.GetRequiredService<ISwaggerDocumentProvider>().GetDocumentAsync("v1", TestContext.Current.CancellationToken));
        Assert.Contains("/collision/Duplicate", error.Message);
        Assert.Contains(typeof(CollisionHub).FullName!, error.Message);
    }

    [SignalRHub("/collision")]
    public sealed class CollisionHub : Hub
    {
        [SignalRMethod("Duplicate")]
        public void First() { }
        [SignalRMethod("Duplicate")]
        public void Second() { }
    }

    private static void AssertSchemaReference<T>(OpenApiDocument document, IOpenApiSchema schema)
    {
        var reference = Assert.IsType<OpenApiSchemaReference>(schema);
        Assert.Equal(typeof(T).FullName, reference.Reference.Id);
        Assert.Contains(reference.Reference.Id!, document.Components!.Schemas!.Keys);
    }

    private static void AssertNoSchema<T>(OpenApiDocument document) =>
        Assert.DoesNotContain(typeof(T).FullName!, document.Components?.Schemas?.Keys ?? []);

    private sealed class SwaggerFactory(bool model = true, bool active = true, bool available = true,
        Action<SignalRSwaggerOptions>? scan = null, Action<ModuleSwaggerOption>? configure = null,
        bool signalRFirst = false, string? sharedPathVerb = null)
        : MonicaTestApplicationFactory<SignalRSwaggerDocumentTests>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies => model
            ? available
                ? [typeof(RealtimeHub).Assembly, typeof(DomainDeclaration).Assembly, typeof(OrdinaryHandler).Assembly]
                : [typeof(DomainDeclaration).Assembly, typeof(OrdinaryHandler).Assembly]
            : [typeof(RealtimeHub).Assembly];

        protected override void ConfigureHost(WebApplicationBuilder builder) => builder.Services.AddEndpointsApiExplorer();

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureApplication(options => { options.AppId = "local"; options.AutonomousWork = false; });
            if (model)
            {
                builder.AddApplicationModel(options =>
                {
                    options.ManifestType = available ? typeof(SwaggerManifest) : typeof(PartialSwaggerManifest);
                    options.Applications = new Dictionary<string, ApplicationPlacement>
                    {
                        ["local"] = new() { Roles = active ? ["ordering.worker", "ordering.realtime"] : ["ordering.worker"] },
                        ["remote"] = new() { Roles = active ? [] : ["ordering.realtime"] }
                    };
                });
            }
            builder.AddAuthorization(a => a.For(SwaggerPermissions.View).AllowAnonymous());
            void RegisterSwagger() => builder.AddSwagger(options =>
            {
                options.DisableXmlDocumentation = true;
                options.AdditionalDocuments.Add(new SwaggerDocumentDescriptor { Name = "explicit" });
                options.AdditionalDocuments.Add(new SwaggerDocumentDescriptor { Name = "grouped" });
                options.DocumentNameResolver = description => description.RelativePath == "swagger-test/http" ? "v1" : null;
                configure?.Invoke(options);
            });
            if (!signalRFirst) RegisterSwagger();
            var signalR = builder.AddSignalR()
                .AddSignalR<ISignalRHubOperator<IClient, ICurrentUser>, TestHubOperator, IClient, ICurrentUser>()
                .AddSignalRSwagger(options =>
                {
                    options.ScanAssembly(typeof(RealtimeHub).Assembly);
                    scan?.Invoke(options);
                });
            if (signalRFirst) RegisterSwagger();
            if (active) signalR.MapSignalRHub<RealtimeHub>("/hubs/realtime");
            if (sharedPathVerb is not null)
                signalR.ConfigureEndpoints(context => context.ApplicationBuilder.UseEndpoints(endpoints =>
                    endpoints.MapMethods(ECHO, [sharedPathVerb], () => "http")
                        .WithGroupName(REALTIME).WithName("ExistingHttpOperation")));
            builder.AddModule<HttpEndpointModule, HttpEndpointOptions>();
        }
    }

    public class SwaggerManifest : IApplicationManifest
    {
        public IReadOnlyList<ApplicationDomainDefinition> Domains => [new("Ordering", typeof(DomainDeclaration).Assembly.GetName().Name!)];
        public IReadOnlyList<ApplicationRoleDefinition> Roles =>
        [
            new("ordering.worker", "Ordering", typeof(OrdinaryHandler).Assembly.GetName().Name!),
            new("ordering.realtime", "Ordering", typeof(RealtimeHub).Assembly.GetName().Name!)
        ];
        public virtual IReadOnlyList<string> LocalAssemblies => [.. Domains.Select(domain => domain.AssemblyName), .. Roles.Select(role => role.AssemblyName)];
        public IReadOnlyList<ApplicationOperationDefinition> Operations =>
        [
            new(typeof(OrdinaryQuery), typeof(OrdinaryHandler).FullName!, typeof(OrdinaryHandler).Assembly.GetName().Name!, "Ordering", "ordering.worker", null),
            new(typeof(RoleQuery), typeof(RequiredHandler).FullName!, typeof(RequiredHandler).Assembly.GetName().Name!, "Ordering", "ordering.worker", "ordering.worker")
        ];
        public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => [];
    }

    public sealed class PartialSwaggerManifest : SwaggerManifest
    {
        public override IReadOnlyList<string> LocalAssemblies => [typeof(DomainDeclaration).Assembly.GetName().Name!, typeof(OrdinaryHandler).Assembly.GetName().Name!];
    }
}
