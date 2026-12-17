using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using global::ApplicationInvocation.Fixtures;
using global::ApplicationModel.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Monica.Application.Invocation.Extensions;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Core.ApplicationRoles;
using Monica.Core.JsonSerialization.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.WebApi.ApplicationEndpoints;
using Monica.WebApi.Swagger.Abstractions;
using Xunit;

namespace Test.Monica.Web.ApplicationEndpoints;

public sealed class ApplicationEndpointsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static HttpClient Client(MonicaTestApplication host) =>
        ((TestServer)host.Services.GetRequiredService<IServer>()).CreateClient();

    [Fact]
    public async Task Get_WhenQueryCombinesRouteDtoAndOptionalScalar_ShouldBindEveryInput()
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        using var response = await client.GetAsync(
            "/endpoint-probe/query/7?when=2026-09-15%2014%3A30%3A00&tags=one&tags=two&optional=3", Token);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        var data = result.GetProperty("data");
        Assert.Equal(7, data.GetProperty("tenant").GetInt32());
        Assert.Equal(3, data.GetProperty("optional").GetInt32());
        Assert.Equal("2026-09-15T14:30:00", data.GetProperty("when").GetString());
        Assert.Equal(["one", "two"], data.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Get_WhenQueryUsesCanonicalDateFormats_ShouldRetainWallClockAndInstant(bool spaceSeparated)
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        var when = new DateTime(2026, 7, 28, 14, 30, 0, DateTimeKind.Local).AddTicks(1_234_567);
        var offset = new DateTimeOffset(2026, 7, 28, 14, 30, 0, TimeSpan.FromHours(8)).AddTicks(1_234_567);
        var dateTimeFormat = spaceSeparated ? DateTimeWireFormat.SpaceSeparatedWallClock : DateTimeWireFormat.Iso8601WallClock;
        var uri = new { When = when, Offset = offset }
            .BuildApiRequestUri("endpoint-probe/time", includeQueryString: true, dateTimeFormat);
        var envelope = await client.GetFromJsonAsync<JsonElement>(uri, Token);
        var data = envelope.GetProperty("data").Deserialize<EndpointTimeProbe>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(new EndpointTimeProbe(when.Ticks, DateTimeKind.Unspecified, offset.Offset, offset.UtcDateTime.Ticks), data);
    }

    [Theory]
    [InlineData("GET", "/endpoint-probe/composite/17?id=-5&label=query", null, null, "query")]
    [InlineData("POST", "/endpoint-probe/composite/17", "{\"id\":-5,\"label\":\"json\"}", "application/json", "json")]
    [InlineData("POST", "/endpoint-probe/composite-form/17", "id=-5&label=form", "application/x-www-form-urlencoded", "form")]
    public async Task Request_WhenTwoSourcesSupplyAnImmutableDto_ShouldApplyRouteBeforeValidation(
        string method, string path, string? body, string? mediaType, string label)
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, mediaType!);
        using var response = await client.SendAsync(request, Token);
        response.EnsureSuccessStatusCode();
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("data");
        Assert.Equal(17, data.GetProperty("id").GetInt32());
        Assert.Equal(label, data.GetProperty("label").GetString());
    }

    [Theory]
    [InlineData("{\"tenant\":17}")]
    [InlineData("{\"tenant\":17,\"WIRE-KEY\":\"untrusted\"}")]
    public async Task Put_WhenDtoHasRouteOwnedAndBodyOwnedMembers_ShouldApplyEachSource(string body)
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        using var response = await client.PutAsync("/endpoint-probe/body/9/from-route",
            new StringContent(body, Encoding.UTF8, "application/json"), Token);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.Equal("9:17:from-route", result.GetProperty("data").GetString());
    }

    [Theory]
    [InlineData("POST", "/endpoint-probe/query/8", "null", "application/json", 400)]
    [InlineData("POST", "/endpoint-probe/query/8", "{\"when\":\"secret-invalid-date\"}", "application/json", 400)]
    [InlineData("POST", "/endpoint-probe/query/8", "{}", "text/plain", 415)]
    [InlineData("GET", "/endpoint-probe/query/secret-invalid-number", null, null, 400)]
    [InlineData("GET", "/endpoint-probe/query/8?optional=secret-invalid-number", null, null, 400)]
    public async Task Request_WhenBindingRejects_ShouldReturnSafeEnvelopeAndSkipOperation(string method, string route,
        string? body, string? mediaType, int expectedStatus)
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        using var request = new HttpRequestMessage(new HttpMethod(method), route);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, mediaType!);
        using var response = await client.SendAsync(request, Token);
        Assert.Equal(expectedStatus, (int)response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.DoesNotContain("secret", text);
        using var json = JsonDocument.Parse(text);
        Assert.Equal(expectedStatus, json.RootElement.GetProperty("code").GetInt32());
        var error = json.RootElement.GetProperty("metadata").GetProperty("error");
        Assert.Equal("request.invalid", error.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("traceId").GetString()));
        Assert.Equal(0, host.Services.GetRequiredService<EndpointProbeState>().Operations);
    }

    [Theory]
    [InlineData(false, false, HttpStatusCode.NotFound)]
    [InlineData(true, false, HttpStatusCode.Forbidden)]
    [InlineData(true, true, HttpStatusCode.ServiceUnavailable)]
    public async Task Post_WhenAdmissionRejects_ShouldSkipDownstreamFormReading(bool active, bool faulted,
        HttpStatusCode status)
    {
        await using var host = await new EndpointFactory(active, interruptForm: !faulted, observeForm: true)
            .CreateAsync(cancellationToken: Token);
        var operation = host.Services.GetRequiredService<IApplicationModel>().Operations.Values
            .Single(candidate => candidate.MethodName == "FormAsync");
        if (faulted)
        {
            var coordinator = host.Services.GetRequiredService<IRoleFaultCoordinator>();
            await coordinator.ReportRuntimeResourceFaultAsync(EndpointTransportProbeManifest.RoleId, true,
                RoleFaultRecord.ForResource(RoleFaultStage.RuntimeResource, operation.Binding!.ImplementationType), Token);
        }

        using var client = Client(host);
        using var message = new HttpRequestMessage(HttpMethod.Post, "/endpoint-probe/form")
        {
            Content = new StringContent("broken", Encoding.UTF8, "multipart/form-data")
        };
        using var response = await client.SendAsync(message, Token);
        Assert.Equal(status, response.StatusCode);
        var state = host.Services.GetRequiredService<EndpointProbeState>();
        Assert.Equal(0, state.MiddlewareReads);
        Assert.Equal(0, state.Operations);
    }

    [Fact]
    public async Task Post_WhenFormAndCollectionInputsAreValid_ShouldBindFilesAndRawJsonArrays()
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent("label"), "label");
        multipart.Add(new StringContent("5"), "id");
        multipart.Add(new ByteArrayContent([1, 2, 3]), "file", "probe.bin");
        using var upload = await client.PostAsync("/endpoint-probe/form/37", multipart, Token);
        upload.EnsureSuccessStatusCode();
        var form = await upload.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.Equal("37:label:probe.bin:3", form.GetProperty("data").GetString());

        using var array = await client.PostAsJsonAsync("/endpoint-probe/collection", new[] { 4, 5 }, Token);
        array.EnsureSuccessStatusCode();
        var result = await array.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.Equal([4, 5], result.GetProperty("data").EnumerateArray().Select(item => item.GetProperty("tenant").GetInt32()));
    }

    [Fact]
    public async Task Get_WhenFileDownloadReturnsSuccessOrFailure_ShouldApplyItsHttpProjection()
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        using var success = await client.GetAsync("/endpoint-probe/download", Token);
        success.EnsureSuccessStatusCode();
        Assert.Equal("text/plain", success.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", success.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("probe.txt", success.Content.Headers.ContentDisposition?.FileNameStar);
        Assert.Equal("probe", await success.Content.ReadAsStringAsync(Token));
        Assert.Equal(1, host.Services.GetRequiredService<EndpointProbeState>().DownloadsDisposed);

        using var failure = await client.GetAsync("/endpoint-probe/download?fail=true", Token);
        Assert.Equal(HttpStatusCode.NotFound, failure.StatusCode);
        var result = await failure.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.Equal(404, result.GetProperty("code").GetInt32());
        Assert.Equal("The export is unavailable.", result.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Post_WhenStreaming_ShouldValidateBeforeEnumerationAndKeepTheRequestScope()
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        using var rejected = await client.PostAsJsonAsync("/endpoint-probe/stream", new { count = 0 }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var error = (await rejected.Content.ReadFromJsonAsync<JsonElement>(Token))
            .GetProperty("metadata").GetProperty("error");
        Assert.Equal("validation.failed", error.GetProperty("code").GetString());
        var state = host.Services.GetRequiredService<EndpointProbeState>();
        Assert.Equal(0, state.Operations);

        using var stream = await client.PostAsJsonAsync("/endpoint-probe/stream", new { count = 3 }, Token);
        stream.EnsureSuccessStatusCode();
        var items = await stream.Content.ReadFromJsonAsync<int[]>(Token);
        Assert.Equal(new[] { 0, 1, 2 }, items);
        Assert.Equal(1, state.Operations);
    }

    [Fact]
    public async Task Get_WhenOperationDeclaresPermissionPolicy_ShouldEvaluateItExactlyOnce()
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        using var response = await client.GetAsync("/endpoint-probe/authorized", Token);
        response.EnsureSuccessStatusCode();
        var state = host.Services.GetRequiredService<EndpointProbeState>();
        Assert.Equal(1, state.AuthorizationChecks);
        Assert.Equal(1, state.Operations);
    }

    [Fact]
    public async Task Swagger_WhenOperationHasMultipleBindingsAndSpecialResponses_ShouldDocumentTheWireContracts()
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        var document = await host.Services.GetRequiredService<ISwaggerDocumentProvider>()
            .GetDocumentAsync("role.ordering.invocation", Token);
        var query = document.Paths["/endpoint-probe/query/{tenant}"].Operations!.Values.ToArray();
        Assert.Equal(2, query.Length);
        Assert.Equal(2, query.Select(operation => operation.OperationId).Distinct().Count());
        Assert.Contains(query, operation => operation.RequestBody is null &&
            operation.Parameters?.Any(parameter => parameter.Name == "tags" && parameter.In == ParameterLocation.Query) == true);
        Assert.Contains(query, operation => operation.RequestBody?.Content?.ContainsKey("application/json") == true);

        var composite = document.Paths["/endpoint-probe/composite/{id}"].Operations!.Values.ToArray();
        Assert.All(composite, operation => Assert.Single(operation.Parameters!, parameter =>
            parameter.Name == "id" && parameter.In == ParameterLocation.Path && parameter.Required));
        var compositeBody = composite.Single(operation => operation.RequestBody is not null);
        Assert.False(compositeBody.RequestBody!.Content!["application/json"].Schema!.Properties!.ContainsKey("id"));

        var download = document.Paths["/endpoint-probe/download"].Operations!.Values.Single();
        Assert.Equal("binary", download.Responses!["200"].Content!["application/octet-stream"].Schema!.Format);
        Assert.Contains("503", download.Responses.Keys);
        var form = document.Paths["/endpoint-probe/form"].Operations!.Values.Single();
        Assert.Equal("binary", form.RequestBody!.Content!["multipart/form-data"].Schema!.Properties!["file"].Format);
        Assert.Contains(document.Components!.Schemas!.Values,
            schema => schema.Properties?.ContainsKey("metadata") == true && schema.Properties.ContainsKey("code"));
        var collection = document.Paths["/endpoint-probe/collection"].Operations!.Values.Single();
        var collectionSchema = collection.Responses!["200"].Content!["application/json"].Schema!;
        Assert.NotNull(collectionSchema.Properties!["data"].Items!.Properties!["tenant"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Swagger_WhenOperationXmlUsesInheritDoc_ShouldApplyConfiguredDocumentationPolicy(bool resolveInheritDoc)
    {
        await using var host = await new EndpointFactory(resolveInheritDoc: resolveInheritDoc).CreateAsync(cancellationToken: Token);
        var document = await host.Services.GetRequiredService<ISwaggerDocumentProvider>()
            .GetDocumentAsync("role.ordering.invocation", Token);
        var inherited = document.Paths["/endpoint-probe/query/{tenant}"].Operations!.Values.ToArray();
        var expectedSummary = resolveInheritDoc ? "Returns documented endpoint inputs." : null;
        Assert.All(inherited, operation => Assert.Equal(expectedSummary, operation.Summary));
        var query = inherited.Single(operation => operation.RequestBody is null);
        var tags = Assert.Single(query.Parameters!, parameter => parameter.Name == "tags");
        Assert.Equal("The tags used to select endpoint values.", tags.Description);

        var nested = document.Paths["/endpoint-probe/composite/{id}"].Operations!.Values;
        Assert.All(nested, operation => Assert.Equal(expectedSummary, operation.Summary));
        var local = document.Paths["/endpoint-probe/body/{tenant}/{key}"].Operations!.Values.Single();
        Assert.Equal("Uses a local operation summary.", local.Summary);
        Assert.Equal("Uses local operation remarks.", local.Description);
        Assert.Equal("The request body.", local.RequestBody!.Description);
        Assert.Equal("The local operation rejected the request.", local.Responses!["400"].Description);
        if (resolveInheritDoc)
            Assert.Equal("The requested probe was not found.", local.Responses["404"].Description);
        Assert.Null(document.Paths["/endpoint-probe/form"].Operations!.Values.Single().Summary);
    }

    private sealed class EndpointFactory(bool active = true, bool interruptForm = false, bool observeForm = false,
        bool resolveInheritDoc = true)
        : MonicaTestApplicationFactory<ApplicationEndpointsTests>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies =>
            [typeof(ApplicationEndpointsTests).Assembly, typeof(DomainDeclaration).Assembly, typeof(EndpointProbeState).Assembly];

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureApplication(options => options.AppId = "local");
            builder.AddApplicationModel(options =>
            {
                options.ManifestType = typeof(EndpointTransportProbeManifest);
                options.Applications = new Dictionary<string, ApplicationPlacement>
                {
                    ["local"] = new() { Roles = active ? [EndpointTransportProbeManifest.RoleId] : [] },
                    ["remote"] = new() { Roles = active ? [] : [EndpointTransportProbeManifest.RoleId] }
                };
            });
            builder.AddApplicationEndpoints().ConfigureApplicationBuilder(context =>
            {
                if (!observeForm) return;
                context.ApplicationBuilder.Use((http, next) =>
                {
                    http.RequestServices.GetRequiredService<EndpointProbeState>().RecordMiddlewareRead();
                    return next(http);
                });
            }, ModuleWebStage.AfterRouting);
            builder.AddSwagger(options =>
            {
                options.DisableInheritDocFilter = !resolveInheritDoc;
                options.DisableAutoIncludeModuleSystemRelatedAsDocumentAssembly = true;
                options.DocumentAssemblies =
                    [typeof(DomainDeclaration).Assembly.GetName().Name!, typeof(EndpointProbeState).Assembly.GetName().Name!];
            });
            builder.AddResultEnvelope().UseResultFieldNames(names => names.Status = "code");
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            services.AddSingleton<EndpointProbeState>();
            services.AddOptions<AuthorizationOptions>().Configure<EndpointProbeState>((options, state) =>
                options.AddPolicy("probe-once", policy =>
                    policy.RequireAssertion(authorization => authorization.Resource is not HttpContext and not null &&
                        state.AuthorizeOnce())));
            services.AddScoped<EndpointProbeScope>();
            if (interruptForm)
                services.AddScoped<IApplicationOperationAdmissionPolicy, RejectFormPolicy>();
        }
    }

    private sealed class RejectFormPolicy : IApplicationOperationAdmissionPolicy
    {
        public ValueTask<int?> GetRejectionStatusAsync(HttpContext context, ApplicationOperationDefinition operation,
            OperationHttpBinding binding, CancellationToken cancellationToken) =>
            ValueTask.FromResult<int?>(operation.MethodName == "FormAsync" ? StatusCodes.Status403Forbidden : null);
    }
}
