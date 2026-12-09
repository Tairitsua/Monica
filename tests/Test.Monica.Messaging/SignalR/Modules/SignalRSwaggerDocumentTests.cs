using System.Reflection;
using global::ApplicationModel.Domain;
using global::ApplicationModel.Role;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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
using Swashbuckle.AspNetCore.Swagger;
using Swashbuckle.AspNetCore.SwaggerGen;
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
        var swagger = host.Services.GetRequiredService<IAsyncSwaggerProvider>();
        var realtime = await swagger.GetSwaggerAsync(REALTIME);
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
            var other = await swagger.GetSwaggerAsync(document);
            Assert.DoesNotContain(ECHO, other.Paths.Keys);
            Assert.DoesNotContain("/hubs/realtime/InheritedEcho", other.Paths.Keys);
            Assert.DoesNotContain(UPDATE, other.Paths.Keys);
            AssertNoSchema<RealtimePlan>(other);
            AssertNoSchema<RealtimeFilter>(other);
            Assert.DoesNotContain(other.Tags ?? new HashSet<OpenApiTag>(), tag => tag.Name == nameof(RealtimeHub));
        }
        Assert.Contains("/swagger-test/http", (await swagger.GetSwaggerAsync("v1")).Paths.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Swagger_WhenScannedRoleIsRemote_ShouldExcludeItsHubsEvenWithExplicitDocuments(bool available)
    {
        await using var host = await new SwaggerFactory(active: false, available: available)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var documents = host.Services.GetRequiredService<IOptions<SwaggerGenOptions>>().Value.SwaggerGeneratorOptions.SwaggerDocs;
        Assert.DoesNotContain(REALTIME, documents.Keys);
        var provider = host.Services.GetRequiredService<IAsyncSwaggerProvider>();
        foreach (var document in new[] { WORKER, "v1", "monica", "explicit", "grouped" })
        {
            var swagger = await provider.GetSwaggerAsync(document);
            var paths = swagger.Paths.Keys;
            Assert.DoesNotContain(ECHO, paths);
            Assert.DoesNotContain("/hubs/explicit/Echo", paths);
            Assert.DoesNotContain("/hubs/grouped/Echo", paths);
            Assert.DoesNotContain("/hubs/all/Echo", paths);
            AssertNoSchema<RealtimePlan>(swagger);
            AssertNoSchema<RealtimeFilter>(swagger);
        }
    }

    [Fact]
    public async Task Swagger_WhenOptionsNarrowCandidateDocuments_ShouldStillApplyNativeRoleOwnership()
    {
        await using var host = await new SwaggerFactory(scan: options => options.DisplayInDocuments(REALTIME.ToUpperInvariant(), WORKER))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = host.Services.GetRequiredService<IAsyncSwaggerProvider>();
        Assert.Contains(ECHO, (await provider.GetSwaggerAsync(REALTIME)).Paths.Keys);
        Assert.DoesNotContain(ECHO, (await provider.GetSwaggerAsync(WORKER)).Paths.Keys);
        Assert.DoesNotContain(ECHO, (await provider.GetSwaggerAsync("v1")).Paths.Keys);
    }

    [Fact]
    public async Task Swagger_WhenHubHasExplicitTargetsOrRecognizedGroup_ShouldHonorOverridesAndHostExclusions()
    {
        await using var host = await new SwaggerFactory(configure: options =>
            options.ExtendSwaggerGenAction = swagger => swagger.DocInclusionPredicate((_, description) =>
                description.RelativePath != "/hubs/explicit/Hidden"))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = host.Services.GetRequiredService<IAsyncSwaggerProvider>();
        var explicitDocument = await provider.GetSwaggerAsync("explicit");
        Assert.Contains("/hubs/explicit/Echo", explicitDocument.Paths.Keys);
        Assert.DoesNotContain("/hubs/explicit/Hidden", explicitDocument.Paths.Keys);
        AssertNoSchema<HostExcludedPayload>(explicitDocument);
        Assert.Contains("/hubs/grouped/Echo", (await provider.GetSwaggerAsync("grouped")).Paths.Keys);
        var realtime = await provider.GetSwaggerAsync(REALTIME);
        Assert.DoesNotContain("/hubs/explicit/Echo", realtime.Paths.Keys);
        Assert.DoesNotContain("/hubs/grouped/Echo", realtime.Paths.Keys);
    }

    [Fact]
    public async Task Swagger_WhenHubExplicitlySelectsAllDocuments_ShouldOverrideGlobalSelection()
    {
        await using var host = await new SwaggerFactory(scan: options => options.DisplayInDocument(REALTIME))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = host.Services.GetRequiredService<IAsyncSwaggerProvider>();
        foreach (var document in new[] { REALTIME, WORKER, "v1", "monica", "explicit", "grouped" })
            Assert.Contains("/hubs/all/Echo", (await provider.GetSwaggerAsync(document)).Paths.Keys);
        Assert.DoesNotContain(ECHO, (await provider.GetSwaggerAsync(WORKER)).Paths.Keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Swagger_WhenResolverOrHostDocumentOverridesRouting_ShouldHonorFinalOptionsRegardlessOfRegistrationOrder(bool signalRFirst)
    {
        await using var host = await new SwaggerFactory(configure: options =>
        {
            options.DocumentNameResolver = description => description.RelativePath == ECHO ? "GROUPED" : null;
            options.ExtendSwaggerGenAction = swagger =>
            {
                // Deliberately duplicate titles: document identity comes from SchemaRepository, not Info.Title.
                swagger.SwaggerDoc("external", new OpenApiInfo { Title = "ordering.realtime", Version = "v1" });
                swagger.DocInclusionPredicate((_, description) => description.RelativePath != UPDATE);
            };
        }, signalRFirst: signalRFirst).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = host.Services.GetRequiredService<IAsyncSwaggerProvider>();
        Assert.Contains(ECHO, (await provider.GetSwaggerAsync("grouped")).Paths.Keys);
        Assert.DoesNotContain(ECHO, (await provider.GetSwaggerAsync(REALTIME)).Paths.Keys);
        Assert.Contains(ECHO, (await provider.GetSwaggerAsync("external")).Paths.Keys);
        foreach (var document in new[] { REALTIME, "grouped", "external" })
        {
            var swagger = await provider.GetSwaggerAsync(document);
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
        var provider = host.Services.GetRequiredService<IAsyncSwaggerProvider>();
        Assert.Contains(ECHO, (await provider.GetSwaggerAsync("v1")).Paths.Keys);
        Assert.Equal(!restrict, (await provider.GetSwaggerAsync("monica")).Paths.ContainsKey(ECHO));
    }

    [Fact]
    public async Task Swagger_WhenDescriptionIsAnnotatedInterface_ShouldPreserveExplicitSelection()
    {
        await using var host = await new SwaggerFactory(active: false)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var provider = host.Services.GetRequiredService<IAsyncSwaggerProvider>();
        Assert.Contains("/contract/Notify", (await provider.GetSwaggerAsync("explicit")).Paths.Keys);
        Assert.DoesNotContain("/contract/Notify", (await provider.GetSwaggerAsync("v1")).Paths.Keys);
    }

    [Fact]
    public async Task Swagger_WhenMethodHasMultipleArguments_ShouldDocumentVisibleParametersAndResponse()
    {
        await using var host = await new SwaggerFactory(scan: options => options.ScanAssemblies(typeof(RealtimeHub).Assembly, typeof(RealtimeHub).Assembly))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var document = await host.Services.GetRequiredService<IAsyncSwaggerProvider>().GetSwaggerAsync(REALTIME);
        var operation = document.Paths[UPDATE].Operations![HttpMethod.Post];
        Assert.Equal("Update plan", operation.Summary);
        Assert.Equal("Updates a realtime plan.", operation.Description);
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
        AssertSchemaReference<RealtimeFilter>(document, wrapper.Properties["filter"]);
        AssertSchemaReference<RealtimeResult>(document, operation.Responses!["200"].Content!["application/json"].Schema!);
        AssertNoSchema<HiddenParameter>(document);
        AssertNoSchema<HiddenMethodPayload>(document);
    }

    [Fact]
    public async Task Swagger_WhenAutoDiscoveryIsOmitted_ShouldIncludeOnlyExplicitlyAnnotatedMethodsAndTheirArguments()
    {
        await using var host = await new SwaggerFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var document = await host.Services.GetRequiredService<IAsyncSwaggerProvider>().GetSwaggerAsync(REALTIME);
        var operation = document.Paths["/AnnotatedOnlyHub/Marked"].Operations![HttpMethod.Post];
        var wrapper = operation.RequestBody!.Content!["application/json"].Schema!;
        Assert.Equal(new[] { "name", "version" }, wrapper.Properties!.Keys.Order());
        Assert.Equal("version", Assert.Single(wrapper.Required!));
        AssertSchemaReference<RealtimeResult>(document, operation.Responses!["200"].Content!["application/json"].Schema!);
        var stream = document.Paths["/AnnotatedOnlyHub/Stream"].Operations![HttpMethod.Post]
            .Responses!["200"].Content!["application/json"].Schema!;
        Assert.Equal(JsonSchemaType.Array, stream.Type);
        Assert.Equal(JsonSchemaType.Integer, stream.Items!.Type);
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
        var document = await host.Services.GetRequiredService<IAsyncSwaggerProvider>().GetSwaggerAsync(REALTIME);
        Assert.Contains(HttpMethod.Get, document.Paths[ECHO].Operations!.Keys);
        Assert.Contains(HttpMethod.Post, document.Paths[ECHO].Operations!.Keys);
    }

    [Fact]
    public async Task Swagger_WhenHttpPostSharesHubPath_ShouldReportConflictWithSource()
    {
        await using var host = await new SwaggerFactory(sharedPathVerb: HttpMethods.Post)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Services.GetRequiredService<IAsyncSwaggerProvider>().GetSwaggerAsync(REALTIME));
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
            host.Services.GetRequiredService<IAsyncSwaggerProvider>().GetSwaggerAsync("v1"));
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
