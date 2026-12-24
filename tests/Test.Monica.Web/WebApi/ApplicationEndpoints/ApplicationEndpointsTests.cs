using System.Collections.Concurrent;
using System.Diagnostics;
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
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.OpenApi;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Core.ApplicationRoles;
using Monica.Core.Execution;
using Monica.Core.JsonSerialization.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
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

    [Theory]
    [InlineData("observedAt")]
    [InlineData("when")]
    public async Task Get_WhenRouteAndQueryDtoHaveTheSameKey_ShouldBindThemIndependently(string dateField)
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        var query = new OperationRequestWriter(DateTimeWireFormat.SpaceSeparatedWallClock, JsonSerializerOptions.Web);
        query.Literal("endpoint-probe/query");
        query.Path(7);
        query.Query("tenant", 23);
        query.Query(dateField, new DateTime(2026, 9, 15, 14, 30, 0));
        query.QueryValues("tags", new[] { "one", "two" });
        query.Query("optional", 3);
        query.QueryField("filter", new EndpointQueryFilter("nested"));
        using var response = await client.GetAsync(query.ToString(), Token);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        var data = result.GetProperty("data");
        Assert.Equal(7, data.GetProperty("tenant").GetInt32());
        Assert.Equal(23, data.GetProperty("queryTenant").GetInt32());
        Assert.Equal(3, data.GetProperty("optional").GetInt32());
        Assert.Equal("2026-09-15T14:30:00", data.GetProperty("when").GetString());
        Assert.Equal(["one", "two"], data.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()));
        Assert.Equal("nested", data.GetProperty("filter").GetProperty("code").GetString());

        using var otherVerb = await client.PostAsJsonAsync("/endpoint-probe/query/7", new { }, Token);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, otherVerb.StatusCode);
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
        var uri = new OperationRequestWriter(dateTimeFormat, JsonSerializerOptions.Web);
        uri.Literal("endpoint-probe/time");
        uri.Query("when", when);
        uri.Query("offset", offset);
        var envelope = await client.GetFromJsonAsync<JsonElement>(uri.ToString(), Token);
        var data = envelope.GetProperty("data").Deserialize<EndpointTimeProbe>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(new EndpointTimeProbe(when.Ticks, DateTimeKind.Unspecified, offset.Offset, offset.UtcDateTime.Ticks), data);
    }

    [Theory]
    [InlineData("converted", "{\"label\":\"json\"}", "json")]
    [InlineData("uri", "\"https://example.test/source\"", "https://example.test/source")]
    [InlineData("duration", "\"01:02:03.0000004\"", "01:02:03.0000004")]
    public async Task Post_WhenBodyTypeCanConvertFromText_ShouldStillDeserializeJson(string path, string body, string expected)
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        using var response = await client.PostAsync($"/endpoint-probe/{path}", new StringContent(body, Encoding.UTF8, "application/json"), Token);
        response.EnsureSuccessStatusCode();
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("data");
        Assert.Equal(expected, data.GetString());
    }

    [Theory]
    [InlineData("{\"tenant\":17,\"wire-key\":\"json\"}")]
    [InlineData("{\"tenant\":17,\"WIRE-KEY\":\"json\"}")]
    public async Task Put_WhenRouteAndBodyHaveTheSameMemberNames_ShouldBindEachSource(string body)
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        using var response = await client.PutAsync("/endpoint-probe/body/9/from-route",
            new StringContent(body, Encoding.UTF8, "application/json"), Token);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.Equal("9:from-route:17:json", result.GetProperty("data").GetString());
    }

    [Theory]
    [InlineData("", 5)]
    [InlineData("&limit=", null)]
    [InlineData("&limit=17", 17)]
    public async Task Post_WhenBindingSelectsQueryScalars_ShouldUseQueryValuesAndDefaults(string limit, int? expectedLimit)
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        using var response = await client.PostAsync($"/endpoint-probe/search?term=planes&mode=History{limit}",
            new StringContent("body is not parsed", Encoding.UTF8, "text/plain"), Token);
        response.EnsureSuccessStatusCode();
        var data = (await response.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("data");
        Assert.Equal(new EndpointScalarProbe("planes", expectedLimit, EndpointProbeMode.History),
            data.Deserialize<EndpointScalarProbe>(JsonSerializerOptions.Web));
    }

    [Fact]
    public async Task Get_WhenRouteUsesNativePatterns_ShouldBindOptionalAndCatchAllValues()
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        using var client = Client(host);

        var fallback = await client.GetFromJsonAsync<JsonElement>("/endpoint-probe/optional", Token);
        Assert.Equal(42, fallback.GetProperty("data").GetInt32());
        var specified = await client.GetFromJsonAsync<JsonElement>("/endpoint-probe/optional/17", Token);
        Assert.Equal(17, specified.GetProperty("data").GetInt32());
        using var invalid = await client.GetAsync("/endpoint-probe/optional/invalid", Token);
        Assert.Equal(HttpStatusCode.NotFound, invalid.StatusCode);
        using var unconstrained = await client.GetAsync("/endpoint-probe/query/invalid", Token);
        Assert.Equal(HttpStatusCode.BadRequest, unconstrained.StatusCode);
        var error = (await unconstrained.Content.ReadFromJsonAsync<JsonElement>(Token))
            .GetProperty("metadata").GetProperty("error");
        var field = Assert.Single(error.GetProperty("fields").EnumerateArray());
        Assert.Equal("tenant", field.GetProperty("path").GetString());

        var captured = await client.GetFromJsonAsync<JsonElement>("/endpoint-probe/catch/team/2026/fall%20schedule", Token);
        Assert.Equal("team/2026/fall schedule", captured.GetProperty("data").GetString());
    }

    [Theory]
    [InlineData("""{"region":"north"}""")]
    [InlineData("""{"region":"north","input":null}""")]
    [InlineData("""{"input":{},"region":null}""")]
    [InlineData("""{"input":{},"Region":"north"}""")]
    [InlineData("""["north",{}]""")]
    public async Task InternalRpc_WhenNamedArgumentsAreMissingOrInvalid_ShouldRejectBeforeExecution(string body)
    {
        await using var host = await new EndpointFactory(admitPeer: true).CreateAsync(cancellationToken: Token);
        using var client = Client(host);
        using var response = await client.PostAsync("/_monica/internal/v1/Ordering.Query.QueryRemote?region=north",
            new StringContent(body, Encoding.UTF8, "application/json"), Token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, host.Services.GetRequiredService<EndpointProbeState>().Operations);
    }

    [Fact]
    public async Task Execution_WhenOneOperationUsesThreeTransports_ShouldKeepOneIdentityAndDistinctSpans()
    {
        const string operationId = "Ordering.Query.QueryRemote";
        var transports = new ConcurrentQueue<OperationHttpBinding?>();
        await using var host = await new EndpointFactory(admitPeer: true, transports: transports).CreateAsync(cancellationToken: Token);
        await using var caller = await new EndpointFactory(active: false, peer: (TestServer)host.Services.GetRequiredService<IServer>())
            .CreateAsync(cancellationToken: Token);
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ApplicationExecutionPoints.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span => { if (span.OperationName == operationId) spans.Enqueue(span); }
        };
        ActivitySource.AddActivityListener(listener);
        await using var local = host.CreateScope(Token);
        await using var remote = caller.CreateScope(Token);
        using var client = Client(host);
        Assert.True((await local.Resolve<IInvocationQueryApi>().QueryRemoteAsync("local", new(), Token)).IsSuccess());
        using var response = await client.GetAsync("/endpoint-probe/remote/region", Token);
        response.EnsureSuccessStatusCode();
        Assert.True((await remote.Resolve<IInvocationQueryApi>().QueryRemoteAsync("rpc", new(), Token)).IsSuccess());

        var operation = local.Resolve<IApplicationModel>().GetOperation(operationId);
        Assert.Collection(transports,
            binding => Assert.Null(binding),
            binding => Assert.Same(operation.PublicHttpBinding, binding),
            binding => Assert.Same(operation.InternalRpcBinding, binding));

        Assert.All(spans, span =>
        {
            Assert.Equal(operationId, span.GetTagItem("monica.operation.id"));
            Assert.Equal(EndpointTransportProbeManifest.RoleId, span.GetTagItem("monica.role.id"));
            Assert.Equal(ActivityStatusCode.Ok, span.Status);
        });
        var outbound = Assert.Single(spans, span => span.Kind == ActivityKind.Client);
        Assert.Equal("local", outbound.GetTagItem("monica.target.app.id"));
        var executions = spans.Where(span => span.Kind == ActivityKind.Internal)
            .ToDictionary(span => Assert.IsType<string>(span.GetTagItem("monica.transport")));
        Assert.Equal(3, executions.Count);
        Assert.All(executions.Values, span => Assert.Equal("local", span.GetTagItem("monica.app.id")));
        Assert.Equal(3, executions.Values.Select(span => Guid.Parse(Assert.IsType<string>(span.GetTagItem("monica.invocation.id"))))
            .Distinct().Count());
        Assert.Null(executions["local"].GetTagItem("monica.transport.binding.id"));
        Assert.Equal(operationId + ".PublicHttp", executions["public_http"].GetTagItem("monica.transport.binding.id"));
        Assert.Equal(operationId + ".InternalRpc", executions["internal_rpc"].GetTagItem("monica.transport.binding.id"));
    }

    [Fact]
    public async Task Invoke_WhenActiveOwnerIsRemote_ShouldRoundTripNamedArgumentsIndependentlyOfPublicGet()
    {
        await using var receiver = await new EndpointFactory(admitPeer: true).CreateAsync(cancellationToken: Token);
        var receiverServer = (TestServer)receiver.Services.GetRequiredService<IServer>();
        await using var caller = await new EndpointFactory(active: false, peer: receiverServer)
            .CreateAsync(cancellationToken: Token);
        await using var scope = caller.CreateScope(Token);
        var queries = scope.Resolve<IInvocationQueryApi>();
        var query = new EndpointRemoteQuery
        {
            Region = "query region",
            When = new DateTime(2026, 9, 15, 14, 30, 0).AddTicks(1_234_567),
            Instant = new DateTimeOffset(2026, 9, 15, 14, 30, 0, TimeSpan.FromHours(8)).AddTicks(1_234_567),
            Mode = EndpointProbeMode.History,
            Source = new Uri("https://example.test/airports?region=north&state=active"),
            Window = TimeSpan.FromMinutes(73),
            Versions = [new Version(1, 23), new Version(4, 5, 6)],
            Tags = ["one & two", "three + four"],
            Filter = new EndpointQueryFilter("A & B"),
            Priority = 0,
            LocalNote = "caller data"
        };

        var result = await queries.QueryRemoteAsync("route region", query, scope.CancellationToken);
        Assert.True(result.IsSuccess(), result.Message);
        var received = Assert.IsType<EndpointRemoteQueryObservation>(result.Data);
        Assert.Equal("route region", received.RouteRegion);
        Assert.Equal(query.Region, received.Query.Region);
        Assert.Equal(query.When, received.Query.When);
        Assert.Equal(query.Instant, received.Query.Instant);
        Assert.Equal(query.Instant.Offset, received.Query.Instant.Offset);
        Assert.Equal(query.Mode, received.Query.Mode);
        Assert.Equal(query.Source, received.Query.Source);
        Assert.Equal(query.Window, received.Query.Window);
        Assert.Equal(query.Versions, received.Query.Versions);
        Assert.Equal(query.Tags, received.Query.Tags);
        Assert.Equal(query.Filter, received.Query.Filter);
        Assert.Equal(42, received.ReceivedPriority);
        Assert.Equal("receiver default", received.ReceivedLocalNote);
        Assert.Equal(1, receiver.Services.GetRequiredService<EndpointProbeState>().Operations);
        Assert.Equal(0, caller.Services.GetRequiredService<EndpointProbeState>().Operations);
    }

    [Theory]
    [InlineData("POST", "/endpoint-probe/converted", "null", "application/json", 400)]
    [InlineData("PUT", "/endpoint-probe/body/9/route", "{\"tenant\":8}", "application/json", 400)]
    [InlineData("POST", "/endpoint-probe/duration", "\"secret-invalid-span\"", "application/json", 400)]
    [InlineData("POST", "/endpoint-probe/converted", "{}", "text/plain", 415)]
    [InlineData("GET", "/endpoint-probe/query/secret-invalid-number", null, null, 400)]
    [InlineData("GET", "/endpoint-probe/query/8?observedAt=secret-invalid-date", null, null, 400)]
    [InlineData("GET", "/endpoint-probe/query/8?optional=secret-invalid-number", null, null, 400)]
    [InlineData("POST", "/endpoint-probe/search?term=planes&mode=secret-invalid-mode", null, null, 400)]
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
        using var message = new HttpRequestMessage(HttpMethod.Post, "/endpoint-probe/form/37")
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
        Assert.Equal("37:5:label:probe.bin:3", form.GetProperty("data").GetString());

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
    public async Task Swagger_WhenBindingsAreCompiled_ShouldDocumentEachParameterSourceAndResponse()
    {
        await using var host = await new EndpointFactory().CreateAsync(cancellationToken: Token);
        var document = await host.Services.GetRequiredService<ISwaggerDocumentProvider>()
            .GetDocumentAsync("role.ordering.invocation", Token);
        var queryPath = document.Paths["/endpoint-probe/query/{tenant}"].Operations!;
        Assert.Single(queryPath);
        var query = queryPath[HttpMethod.Get];
        Assert.Null(query.RequestBody);
        var pathTenant = Assert.Single(query.Parameters!, parameter =>
            parameter.Name == "tenant" && parameter.In == ParameterLocation.Path && parameter.Required);
        Assert.Equal("The tenant in the route.", pathTenant.Description);
        var queryTenant = Assert.Single(query.Parameters!, parameter =>
            parameter.Name == "tenant" && parameter.In == ParameterLocation.Query);
        Assert.Equal("The tenant in the query.", queryTenant.Description);
        Assert.Contains(query.Parameters!, parameter => parameter.Name == "observedAt" && parameter.In == ParameterLocation.Query);
        Assert.Contains(query.Parameters!, parameter => parameter.Name == "tags" && parameter.In == ParameterLocation.Query);
        var model = host.Services.GetRequiredService<IApplicationModel>();
        var queryBinding = model.Operations.Values.Single(operation => operation.MethodName == "QueryAsync").PublicHttpBinding!;
        Assert.Equal(queryBinding.TransportBindingId, query.OperationId);
        Assert.Equal([OperationParameterSource.Route, OperationParameterSource.QueryObject], queryBinding.ParameterSources);

        var postQuery = document.Paths["/endpoint-probe/search"].Operations![HttpMethod.Post];
        Assert.Null(postQuery.RequestBody);
        Assert.Equal(["term", "limit", "mode"], postQuery.Parameters!.Select(parameter => parameter.Name));
        Assert.All(postQuery.Parameters!, parameter => Assert.Equal(ParameterLocation.Query, parameter.In));
        Assert.Equal("term", Assert.Single(postQuery.Parameters!, parameter => parameter.Required).Name);

        var body = document.Paths["/endpoint-probe/body/{tenant}/{key}"].Operations![HttpMethod.Put];
        Assert.Equal(["tenant", "key"], body.Parameters!.Select(parameter => parameter.Name));
        Assert.All(body.Parameters!, parameter =>
        {
            Assert.Equal(ParameterLocation.Path, parameter.In);
            Assert.True(parameter.Required);
        });
        Assert.True(body.RequestBody!.Required);
        var bodyFields = body.RequestBody.Content!["application/json"].Schema!.Properties!;
        Assert.Contains("tenant", bodyFields.Keys);
        Assert.Contains("wire-key", bodyFields.Keys);

        var download = document.Paths["/endpoint-probe/download"].Operations!.Values.Single();
        Assert.Equal("binary", download.Responses!["200"].Content!["application/octet-stream"].Schema!.Format);
        Assert.Contains("503", download.Responses.Keys);
        var form = document.Paths["/endpoint-probe/form/{id}"].Operations!.Values.Single();
        Assert.Single(form.Parameters!, parameter => parameter.Name == "id" && parameter.In == ParameterLocation.Path);
        var formFields = form.RequestBody!.Content!["multipart/form-data"].Schema!.Properties!;
        Assert.Contains("id", formFields.Keys);
        Assert.Equal("binary", formFields["file"].Format);
        Assert.Contains(document.Components!.Schemas!.Values,
            schema => schema.Properties?.ContainsKey("metadata") == true && schema.Properties.ContainsKey("code"));
        var collection = document.Paths["/endpoint-probe/collection"].Operations!.Values.Single();
        Assert.NotNull(collection.RequestBody!.Content!["application/json"].Schema!.Items);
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
        var query = document.Paths["/endpoint-probe/query/{tenant}"].Operations![HttpMethod.Get];
        var expectedSummary = resolveInheritDoc ? "Returns documented endpoint inputs." : null;
        Assert.Equal(expectedSummary, query.Summary);
        var tags = Assert.Single(query.Parameters!, parameter => parameter.Name == "tags");
        Assert.Equal("The tags used to select endpoint values.", tags.Description);

        var nested = document.Paths["/endpoint-probe/converted"].Operations![HttpMethod.Post];
        Assert.Equal(expectedSummary, nested.Summary);
        var local = document.Paths["/endpoint-probe/body/{tenant}/{key}"].Operations!.Values.Single();
        Assert.Equal("Uses a local operation summary.", local.Summary);
        Assert.Equal("Uses local operation remarks.", local.Description);
        Assert.Equal("The request body.", local.RequestBody!.Description);
        Assert.Equal("The local operation rejected the request.", local.Responses!["400"].Description);
        if (resolveInheritDoc)
            Assert.Equal("The requested probe was not found.", local.Responses["404"].Description);
        Assert.Null(document.Paths["/endpoint-probe/form/{id}"].Operations![HttpMethod.Post].Summary);
    }

    private sealed class ObserveTransport(ConcurrentQueue<OperationHttpBinding?> transports)
        : IExecutionBehavior<(string Region, EndpointRemoteQuery Input), Result<EndpointRemoteQueryObservation>>
    {
        public Task<Result<EndpointRemoteQueryObservation>> ExecuteAsync(
            ExecutionContext<(string Region, EndpointRemoteQuery Input)> context,
            ExecutionDelegate<Result<EndpointRemoteQueryObservation>> next)
        {
            context.Features.TryGet<OperationHttpBinding>(out var binding);
            transports.Enqueue(binding);
            return next();
        }
    }

    private sealed class EndpointFactory(bool active = true, bool interruptForm = false, bool observeForm = false,
        bool resolveInheritDoc = true, TestServer? peer = null, bool admitPeer = false,
        ConcurrentQueue<OperationHttpBinding?>? transports = null)
        : MonicaTestApplicationFactory<ApplicationEndpointsTests>
    {
        protected override IEnumerable<Assembly> TypeDiscoveryAssemblies =>
            [typeof(ApplicationEndpointsTests).Assembly, typeof(DomainDeclaration).Assembly, typeof(EndpointProbeState).Assembly];

        protected override void ConfigureApplication(WebApplication app)
        {
            app.UseMonica(pipeline =>
            {
                if (observeForm) pipeline.AfterRouting(ObserveFormRead);
            });
            app.MapMonica();
        }

        private static void ObserveFormRead(IApplicationBuilder app) => app.Use((http, next) =>
        {
            http.RequestServices.GetRequiredService<EndpointProbeState>().RecordMiddlewareRead();
            return next(http);
        });

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureApplication(options => options.AppId = peer is null ? "local" : "remote");
            builder.AddApplicationModel(options =>
            {
                options.ManifestType = typeof(EndpointTransportProbeManifest);
                options.Applications = new Dictionary<string, ApplicationPlacement>
                {
                    ["local"] = new() { Roles = active || peer is not null ? [EndpointTransportProbeManifest.RoleId] : [] },
                    ["remote"] = new() { Roles = active || peer is not null ? [] : [EndpointTransportProbeManifest.RoleId] }
                };
            });
            builder.AddApplicationInvocation();
            if (transports is not null) builder.AddExecutionPipeline().AddBehavior<ObserveTransport>();
            var clients = builder.AddApiClient().ConfigHttpClientRegisterProvider<EndpointPeerProvider>();
            if (peer is { } receiver)
                clients.ConfigHttpClientBuilder(client => client.ConfigurePrimaryHttpMessageHandler(() => receiver.CreateHandler()));
            builder.AddApplicationEndpoints().ConfigureApplicationBuilder(context =>
            {
                if (observeForm) ObserveFormRead(context.ApplicationBuilder);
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
            if (peer is not null)
            {
                services.RemoveAll<IHttpClientFactory>();
                services.AddHttpClient();
            }
            if (transports is not null) services.AddSingleton(transports);
            services.AddSingleton<EndpointProbeState>();
            services.AddOptions<AuthorizationOptions>().Configure<EndpointProbeState>((options, state) =>
                options.AddPolicy("probe-once", policy =>
                    policy.RequireAssertion(authorization => authorization.Resource is not HttpContext and not null &&
                        state.AuthorizeOnce())));
            services.AddScoped<EndpointProbeScope>();
            if (interruptForm || admitPeer)
                services.AddScoped<IApplicationOperationAdmissionPolicy, RejectFormPolicy>();
        }
    }

    private sealed class EndpointPeerProvider : IApiHttpClientRegisterProvider
    {
        public void ConfigureHttpClientFactoryOptions(HttpClientFactoryOptions options, string appId) =>
            options.HttpClientActions.Add(client => client.BaseAddress = new Uri($"http://{appId}.test/"));
    }

    private sealed class RejectFormPolicy : IApplicationOperationAdmissionPolicy
    {
        public ValueTask<int?> GetRejectionStatusAsync(HttpContext context, ApplicationOperationDefinition operation,
            OperationHttpBinding binding, CancellationToken cancellationToken) =>
            ValueTask.FromResult<int?>(operation.MethodName == "FormAsync" ? StatusCodes.Status403Forbidden : null);
    }
}
