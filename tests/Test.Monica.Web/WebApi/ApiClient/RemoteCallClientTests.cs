using Microsoft.AspNetCore.Http;
using Monica.Core.Identity;
using System.Security.Claims;
using System.Diagnostics;
using System.Dynamic;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Core.ExceptionHandling.Services;
using Monica.Core.JsonSerialization.Abstractions;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Results;
using Monica.Core.Results.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.Core.Execution.Abstractions;
using Monica.Core.Execution;
using Monica.ChainTracing.Abstractions;
using Monica.ChainTracing.Extensions;
using Monica.ChainTracing.Models;
using Monica.Application.Invocation.Abstractions;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Models;
using Monica.Application.Invocation.Models;
using Xunit;

namespace Test.Monica.Application.Invocation;

public sealed class RemoteCallClientTests
{
    private static readonly RemoteCallContext Call = new(
        new ApiServiceDescriptor("Orders", "private-app"), "CreateOrder", "orders/{id}");

    [Theory]
    [InlineData(200)]
    [InlineData(400)]
    [InlineData(0)]
    public async Task Invoke_WhenCallerDiscardsResult_ShouldKeepOneAttemptAndOnlyReceivedDiagnostics(int status)
    {
        await using var host = await new RpcFactory(exposeDiagnostics: true, tracing: true)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var tracing = host.Services.GetRequiredService<IChainTracing>();
        using var scope = tracing.BeginScope("Translate", "Caller");
        var parent = tracing.GetCurrentNode();
        using var client = Client((_, _) => status == 0
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException("unreachable"))
            : Task.FromResult(Response(status, $$$"""
                {"code":{{{status}}},"message":"handled","metadata":{"traceId":"remote-id","chain":{"operation":"server"} } }
                """)));
        _ = await Invoke<Result>(host, client);

        Assert.Same(parent, tracing.GetCurrentNode());
        var node = Assert.Single(tracing.GetCurrentChain()!.NodeMap.Values, n => n.Type == EChainTracingType.RemoteService);
        Assert.Equal("CreateOrder", node.Operation);
        Assert.Equal("Orders", node.RemoteService);
        Assert.Equal(status == 200 ? (bool?)null : true, node.IsFailed);
        if (status == 0)
        {
            Assert.Null(node.RemoteTraceId);
            Assert.Null(node.Remote);
        }
        else
        {
            Assert.Equal("remote-id", node.RemoteTraceId);
            Assert.NotNull(node.Remote);
        }
        scope.EndWithSuccess();
    }

    [Fact]
    public async Task Invoke_WhenInstrumented_ShouldParentTheClientSpanAndPreserveTheTrace()
    {
        await using var host = await new RpcFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var parent = new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start();
        Activity? captured = null;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ApplicationExecutionPoints.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span => { if (span.ParentSpanId == parent.SpanId) captured = span; }
        };
        ActivitySource.AddActivityListener(listener);
        using var client = Client((_, _) => Task.FromResult(Response(200, """{"code":200,"message":""}""")));
        _ = await Invoke<Result>(host, client);

        Assert.Same(parent, Activity.Current);
        Assert.NotNull(captured);
        Assert.Equal(ActivityKind.Client, captured.Kind);
        Assert.Equal(parent.TraceId, captured.TraceId);
        Assert.Equal("CreateOrder", captured.GetTagItem("monica.operation.id"));
        Assert.Equal(ActivityStatusCode.Ok, captured.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Send_WhenNoInboundTokenExists_ShouldNeverAttachImplicitSystemCredentials(bool authentication)
    {
        var ct = TestContext.Current.CancellationToken;
        var sent = new List<string?>();
        await using var host = await new RpcFactory(registerClient: true, authentication: authentication, sent: sent)
            .CreateAsync(cancellationToken: ct);
        using var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("Monica.Application.Invocation.private-app");
        using var background = await client.GetAsync("https://orders.invalid/", ct);
        var http = host.Services.GetService<IHttpContextAccessor>();
        if (http is not null) http.HttpContext = new DefaultHttpContext();
        try
        {
            using var anonymous = await client.GetAsync("https://orders.invalid/", ct);
            Assert.Equal(new string?[] { null, null }, sent);
            if (authentication)
            {
                http!.HttpContext!.Request.Headers.Authorization = "Bearer incoming";
                using var forwarded = await client.GetAsync("https://orders.invalid/", ct);
                Assert.Equal("Bearer incoming", sent.Last());
                using var identity = host.Services.GetRequiredService<CallerPrincipalScope>().Use(new ClaimsPrincipal(new ClaimsIdentity()));
                using var suppressed = await client.GetAsync("https://orders.invalid/", ct);
                Assert.Null(sent.Last());
            }
        }
        finally { if (http is not null) http.HttpContext = null; }
    }

    [Theory]
    [InlineData(200, 200)]
    [InlineData(201, 201)]
    [InlineData(400, 400)]
    [InlineData(401, 401)]
    [InlineData(409, 409)]
    [InlineData(500, 500)]
    public async Task Invoke_WhenEnvelopeAgreesWithHttp_ShouldPreserveApplicationResult(int http, int status)
    {
        await using var host = await new RpcFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var json = $$"""{"code":{{status}},"message":"Application message","data":null}""";
        using var client = Client((_, _) => Task.FromResult(Response(http, json)));
        var result = await Invoke<Result<string?>>(host, client);
        Assert.Equal((ResultStatus)status, result.Status);
        Assert.Equal("Application message", result.Message);
        Assert.Null(result.Data);
        Assert.Equal(status is 200 or 201, result.IsSuccess());
    }

    [Theory]
    [InlineData(200, JsonIgnoreCondition.Never)]
    [InlineData(200, JsonIgnoreCondition.WhenWritingNull)]
    [InlineData(200, JsonIgnoreCondition.WhenWritingDefault)]
    [InlineData(201, JsonIgnoreCondition.WhenWritingNull)]
    [InlineData(201, JsonIgnoreCondition.WhenWritingDefault)]
    public async Task Invoke_WhenSuccessfulMessageIsNull_ShouldAcceptHostSerializedEnvelope(
        int status, JsonIgnoreCondition ignoreCondition)
    {
        await using var host = await new RpcFactory(ignoreCondition: ignoreCondition)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var options = host.Services.GetRequiredService<IJsonSerializerOptionsProvider>().SerializerOptions;
        var page = new Page<string>(4, ["payload"], currentPage: 2, pageSize: 1);
        var downstream = status == 201 ? Result.Created(page) : Result.Success(page);
        Assert.Null(downstream.Message);
        var json = JsonSerializer.Serialize(downstream, options);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(ignoreCondition == JsonIgnoreCondition.Never,
            document.RootElement.TryGetProperty("message", out _));
        using var client = Client((_, _) => Task.FromResult(Response(status, json)));

        var result = await Invoke<Result<Page<string>>>(host, client);

        Assert.Equal((ResultStatus)status, result.Status);
        Assert.NotNull(result.Data);
        Assert.Equal(4, result.Data.TotalCount);
        Assert.Equal("payload", Assert.Single(result.Data.Items));
        Assert.True(result.Data.HasNext);
        Assert.True(result.IsSuccess());
        Assert.False(result.TryGetError(options, out _));
    }

    [Theory]
    [InlineData(200, """{"code":200,"message":"","message":null,"data":"payload"}""")]
    [InlineData(200, """{"code":200,"code":200,"data":"payload"}""")]
    [InlineData(200, """{"code":"200","data":"payload"}""")]
    [InlineData(200, """{"code":0,"data":"payload"}""")]
    [InlineData(200, """{"code":999,"data":"payload"}""")]
    [InlineData(200, """{"code":201,"data":"payload"}""")]
    [InlineData(201, """{"code":200,"data":"payload"}""")]
    [InlineData(200, """{"code":500,"data":"payload"}""")]
    [InlineData(200, """{"code":200,"data":{"wrong":"type"}}""")]
    [InlineData(200, """{"code":200,"metadata":{"error":{"stackTrace":"secret"}}}""")]
    public async Task Invoke_WhenSuccessfulMessageIsOptional_ShouldStillRejectInvalidEnvelopes(int http, string json)
    {
        await using var host = await new RpcFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = Client((_, _) => Task.FromResult(Response(http, json)));

        var result = await Invoke<Result<string>>(host, client);

        Assert.Equal(ResultStatus.BadGateway, result.Status);
        Assert.Equal(ResultErrorCodes.DependencyInvalidResponse, Error(host, result).Code);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(result));
    }

    [Theory]
    [InlineData(400, "dependency.rejected")]
    [InlineData(500, "dependency.failed")]
    public async Task Invoke_WhenFailedResponseOmitsMessage_ShouldNotAcceptItAsApplicationEnvelope(int http, string code)
    {
        await using var host = await new RpcFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = Client((_, _) => Task.FromResult(Response(http, $$"""{"code":{{http}}}""")));

        var result = await Invoke<Result>(host, client);

        Assert.Equal(ResultStatus.BadGateway, result.Status);
        Assert.Equal(code, Error(host, result).Code);
    }

    [Theory]
    [InlineData(200, """{"status":200,"message":"alias mismatch"}""", 502, "dependency.invalid_response")]
    [InlineData(200, """{"code":500,"message":"mismatch"}""", 502, "dependency.invalid_response")]
    [InlineData(200, """{"code":200,"code":200,"message":""}""", 502, "dependency.invalid_response")]
    [InlineData(200, """{"code":"200","message":""}""", 502, "dependency.invalid_response")]
    [InlineData(200, """{"code":999,"message":""}""", 502, "dependency.invalid_response")]
    [InlineData(200, """{"code":0,"message":""}""", 502, "dependency.invalid_response")]
    [InlineData(200, """{"code":200,"message":[] }""", 502, "dependency.invalid_response")]
    [InlineData(200, """{"code":200,"message":"","data":{"wrong":"type"}}""", 502, "dependency.invalid_response")]
    [InlineData(200, """{"code":200,"message":"","metadata":{"error":{"stackTrace":"secret"}}}""", 502, "dependency.invalid_response")]
    [InlineData(400, """{"status":400,"title":"ProblemDetails"}""", 502, "dependency.rejected")]
    [InlineData(429, "<html>secret</html>", 503, "dependency.rate_limited")]
    [InlineData(503, "<html>secret</html>", 503, "dependency.unavailable")]
    [InlineData(504, "<html>secret</html>", 504, "dependency.timeout")]
    [InlineData(500, "<html>secret</html>", 502, "dependency.failed")]
    public async Task Invoke_WhenWireContractFails_ShouldClassifyWithoutExposingContent(
        int http, string json, int status, string code)
    {
        await using var host = await new RpcFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = Client((_, _) => Task.FromResult(Response(http, json)));
        var result = await Invoke<Result<string>>(host, client);
        Assert.Equal((ResultStatus)status, result.Status);
        Assert.Equal(code, Error(host, result).Code);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task Invoke_WhenRateLimitedInWorker_ShouldRecordRetryAfterAndSameNonemptyTrace()
    {
        var logs = new RecordingLogs();
        await using var host = await new RpcFactory(logs: logs).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = Client((_, _) =>
        {
            var response = Response(429, "{}");
            response.Headers.TryAddWithoutValidation("Retry-After", "17");
            return Task.FromResult(response);
        });
        Activity.Current = null;
        var result = await Invoke<Result>(host, client);
        var error = Error(host, result);
        Assert.Equal(32, error.TraceId.Length);
        Assert.Equal(error.TraceId, ((IDictionary<string, object?>)result.Metadata!)[ResultMetadataKeys.TraceId]);
        var entry = Assert.Single(logs.Entries);
        Assert.Contains(error.TraceId, entry);
        Assert.Contains("RetryAfter 17", entry);
        Assert.Contains("dependency.rate_limited", entry);
        Assert.DoesNotContain("private-app", entry);
        Assert.DoesNotContain("secret-query", entry);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invoke_WhenDownstreamCarriesExceptionDetails_ShouldFollowTheHostDiagnosticSwitch(bool expose)
    {
        await using var host = await new RpcFactory(exposeDiagnostics: expose)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var jsonOptions = host.Services.GetRequiredService<IJsonSerializerOptionsProvider>().SerializerOptions;
        var downstream = Result.Failure("Safe downstream failure", ResultStatus.InternalError)
            .SetError(new ResultError("domain.failed", "origin-trace"));
        var diagnostics = ExceptionDiagnosticProjection.GetOrCreate(downstream);
        diagnostics.ExceptionId = ExceptionDiagnosticProjection.Capture(diagnostics,
            new InvalidOperationException("downstream-secret"));
        using var client = Client((_, _) => Task.FromResult(Response(500, JsonSerializer.Serialize(downstream, jsonOptions))));
        var result = await Invoke<Result>(host, client);
        var output = JsonSerializer.Serialize(result);

        Assert.Equal(ResultStatus.InternalError, result.Status);
        if (expose) Assert.Contains("downstream-secret", output);
        else Assert.DoesNotContain("downstream-secret", output);
        // A forwarded error that does not identify its origin gains the immediate dependency's identity.
        var error = Error(host, result);
        Assert.Equal("Orders", error.Service);
        Assert.Equal("CreateOrder", error.Operation);
        Assert.Equal("origin-trace", error.TraceId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invoke_WhenDecoded_ShouldStampTargetServiceForChainCorrelation(bool expose)
    {
        await using var host = await new RpcFactory(exposeDiagnostics: expose)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = Client((_, _) => Task.FromResult(Response(200, """{"code":200,"message":"","data":"ok"}""")));
        var result = await Invoke<Result>(host, client);

        var output = JsonSerializer.Serialize(result);
        if (expose) Assert.Contains("\"remoteService\":\"Orders\"", output);
        else Assert.DoesNotContain("remoteService", output);
    }

    [Fact]
    public async Task Invoke_WhenTransportFails_ShouldStampAttemptedTargetService()
    {
        await using var host = await new RpcFactory()
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = Client((_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("unreachable")));
        var result = await Invoke<Result<Page<string>>>(host, client);

        Assert.Equal(ResultStatus.ServiceUnavailable, result.Status);
        Assert.Null(result.Data);
        // The local envelope bypasses remote presentation, so the stamp stays for in-process chain consumers.
        Assert.Contains("\"remoteService\":\"Orders\"", JsonSerializer.Serialize(result));
        Assert.Equal("Orders", Error(host, result).Service);
    }

    [Fact]
    public async Task Invoke_WhenReturningTypedErrorAcrossHop_ShouldPreserveOriginAndRemoveDiagnosticMetadata()
    {
        await using var host = await new RpcFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var jsonOptions = host.Services.GetRequiredService<IJsonSerializerOptionsProvider>().SerializerOptions;
        var downstream = Result.Failure("Safe downstream failure", ResultStatus.InternalError)
            .SetError(new ResultError("domain.failed", "origin-trace", "Inventory", "Reserve"))
            .SetMetadata("request", "secret").SetMetadata("chain", "secret")
            .SetMetadata("actions", new[] { "inspect" });
        using var client = Client((_, _) => Task.FromResult(Response(500, JsonSerializer.Serialize(downstream, jsonOptions))));
        var result = await Invoke<Result>(host, client);
        Assert.Equal("origin-trace", Error(host, result).TraceId);
        Assert.Equal(ResultStatus.InternalError, result.Status);
        var output = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("secret", output);
        Assert.Contains("actions", output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invoke_WhenDecodedBodyExceedsLimit_ShouldRejectEvenCompressedContent(bool compressed)
    {
        await using var host = await new RpcFactory(maxBytes: 64).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { code = 200, message = "", data = new string('a', 1000) });
        if (compressed)
        {
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, CompressionMode.Compress, true)) gzip.Write(bytes);
            bytes = output.ToArray();
        }
        using var client = Client((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            response.Content.Headers.ContentType = new("application/json");
            if (compressed) response.Content.Headers.ContentEncoding.Add("gzip");
            return Task.FromResult(response);
        });
        var result = await Invoke<Result<string>>(host, client);
        Assert.Equal("dependency.invalid_response", Error(host, result).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invoke_WhenBodyStalls_ShouldOwnDeadlineOrPropagateCallerCancellationAndDispose(bool callerCancels)
    {
        var clock = new ManualDeadline();
        await using var host = await new RpcFactory(clock: clock).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var body = new StalledStream();
        using var client = Client((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };
            response.Content.Headers.ContentType = new("application/json");
            return Task.FromResult(response);
        });
        var originalTimeout = client.Timeout;
        var call = Invoke<Result>(host, client, cancellation.Token);
        await body.Entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        if (callerCancels) await cancellation.CancelAsync();
        clock.Fire();
        if (callerCancels) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        else Assert.Equal(ResultStatus.GatewayTimeout, (await call).Status);
        Assert.True(body.Disposed);
        Assert.Equal(originalTimeout, client.Timeout);
    }

    [Fact]
    public async Task Invoke_WhenConfiguredLimitIsLarge_ShouldStillAcceptSmallResponses()
    {
        await using var host = await new RpcFactory(maxBytes: long.MaxValue).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = Client((_, _) => Task.FromResult(Response(200, """{"code":200,"message":""}""")));
        Assert.True((await Invoke<Result>(host, client)).IsSuccess());
    }

    [Fact]
    public async Task Registration_WhenApiClientIsOwned_ShouldLeaveUnrelatedClientsAndProviderTimeoutsIsolated()
    {
        await using var host = await new RpcFactory(registerClient: true).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var owned = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("Monica.Application.Invocation.private-app");
        Assert.Equal(Timeout.InfiniteTimeSpan, owned.Timeout);
        using var unrelated = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("unrelated");
        Assert.Equal(TimeSpan.FromSeconds(100), unrelated.Timeout);
    }

    [Theory]
    [InlineData("http", false, "dependency.failed")]
    [InlineData("test-provider", false, "dependency.unavailable")]
    [InlineData("test-provider", true, "domain.failed")]
    public async Task Invoke_WhenProviderClassifierIsRegistered_ShouldUseOnlySelectedTransportAfterValidEnvelope(
        string transport, bool applicationEnvelope, string expectedCode)
    {
        await using var host = await new RpcFactory(classifier: true).CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var body = applicationEnvelope
            ? """{"code":500,"message":"Domain failed","metadata":{"error":{"code":"domain.failed","traceId":"origin"}}}"""
            : """{"providerError":"unavailable"}""";
        using var client = Client((_, _) => Task.FromResult(Response(500, body)));
        var result = await host.Services.GetRequiredService<IRemoteCallClient>().InvokeAsync<Result>(client,
            _ => ValueTask.FromResult(new HttpRequestMessage(HttpMethod.Get, "http://target/")),
            Call with { Transport = transport }, TestContext.Current.CancellationToken);
        Assert.Equal(expectedCode, Error(host, result).Code);
    }

    [Fact]
    public async Task Invoke_WhenBorrowedClientSendTimesOut_ShouldPreserveItsTimeoutAndDisposeRequest()
    {
        await using var host = await new RpcFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var requestBody = new MemoryStream([1, 2, 3]);
        using var client = Client((_, _) => throw new TaskCanceledException("send timeout", new TimeoutException()));
        var configuredTimeout = client.Timeout;
        var result = await host.Services.GetRequiredService<IRemoteCallClient>().InvokeAsync<Result>(client,
            _ => ValueTask.FromResult(new HttpRequestMessage(HttpMethod.Post, "http://target/") { Content = new StreamContent(requestBody) }),
            Call, TestContext.Current.CancellationToken);
        Assert.Equal("dependency.timeout", Error(host, result).Code);
        Assert.Equal(configuredTimeout, client.Timeout);
        Assert.False(requestBody.CanRead);
    }

    [Fact]
    public async Task Invoke_WhenRequestFactoryHasLocalDefect_ShouldPropagateItAndNeverSend()
    {
        await using var host = await new RpcFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var sends = 0;
        using var client = Client((_, _) => { sends++; throw new Exception("must not send"); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Services.GetRequiredService<IRemoteCallClient>()
            .InvokeAsync<Result>(client, _ => throw new InvalidOperationException("local"), Call, TestContext.Current.CancellationToken));
        Assert.Equal(0, sends);
    }

    [Fact]
    public async Task Invoke_WhenCustomEnvelopeUsesConstructorAndAlias_ShouldDecodeOrUseItsFailureFactory()
    {
        await using var host = await new RpcFactory().CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var good = Client((_, _) => Task.FromResult(Response(200, """{"code":200,"message":"","data":"payload"}""")));
        var result = await Invoke<CustomEnvelope>(host, good);
        Assert.Equal("payload", result.Data);
        using var bad = Client((_, _) => Task.FromResult(Response(502, "bad")));
        var failure = await Invoke<CustomEnvelope>(host, bad);
        Assert.Equal("failure-data", failure.Data);
        Assert.Equal(ResultStatus.BadGateway, failure.Status);
    }

    private static Task<T> Invoke<T>(MonicaTestApplication host, HttpClient client, CancellationToken? token = null)
        where T : class, IRemoteResultEnvelope<T> =>
        host.Services.GetRequiredService<IRemoteCallClient>().InvokeAsync<T>(
            client, _ => ValueTask.FromResult(new HttpRequestMessage(HttpMethod.Post, "http://target/orders?secret-query")),
            Call, token ?? TestContext.Current.CancellationToken);

    private static ResultError Error(MonicaTestApplication host, IResultEnvelope result)
    {
        Assert.True(result.TryGetError(host.Services.GetRequiredService<IJsonSerializerOptionsProvider>().SerializerOptions, out var error));
        return error!;
    }

    private static HttpResponseMessage Response(int status, string json) =>
        new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new Handler(send)) { Timeout = TimeSpan.FromSeconds(29) };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    private sealed record CustomEnvelope(string Data) : IRemoteResultEnvelope<CustomEnvelope>
    {
        public string? Message { get; set; }
        public ResultStatus Status { get; set; }
        public ExpandoObject? Metadata { get; set; }
        public static CustomEnvelope CreateRemoteFailure(ResultStatus status, string message) =>
            new("failure-data") { Status = status, Message = message };
    }

    private sealed class RpcFactory(long maxBytes = 16384, TimeProvider? clock = null, RecordingLogs? logs = null,
        bool registerClient = false, bool classifier = false, bool exposeDiagnostics = false, bool tracing = false,
        JsonIgnoreCondition ignoreCondition = JsonIgnoreCondition.Never, bool authentication = true, List<string?>? sent = null)
        : MonicaTestApplicationFactory<RemoteCallClientTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType =>
            TestTypeDiscovery.InNamespace("Test.Monica.Application.Invocation");

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            if (tracing) builder.AddChainTracing().UseExecutionTracing();
            if (authentication) builder.AddAuthentication(options => options.Secret = "test-only-jwt-signing-secret");
            builder.AddJsonSerialization(options => options.DefaultIgnoreCondition = ignoreCondition);
            builder.ConfigureApplication(options => options.DebugMode = exposeDiagnostics);
            builder.AddResultEnvelope()
                .UseResultFieldNames(names => names.Status = "code");
            var rpc = builder.AddApiClient(options => options.MaxResponseBodyBytes = maxBytes)
                .ConfigHttpClientRegisterProvider<HttpProvider>();
            if (registerClient)
            {
                builder.ConfigureApplication(options => options.AppId = "private-app");
                builder.AddApplicationModel(options =>
                {
                    options.ManifestType = typeof(RemoteClientManifest);
                    options.Applications = new Dictionary<string, ApplicationPlacement> { ["private-app"] = new() { Roles = [] } };
                });
                builder.AddApplicationInvocation();
            }
            if (sent is not null) rpc.ConfigHttpClientBuilder(client => client.ConfigurePrimaryHttpMessageHandler(() =>
                new Handler((request, _) =>
                {
                    sent.Add(request.Headers.Authorization?.ToString());
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
                })));
            if (classifier) rpc.ConfigResponseClassifier<TestProviderClassifier>("test-provider");
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            // The registration scenario inspects the real factory without sending any HTTP requests.
            if (!registerClient) base.ConfigureServices(services);
            if (clock is not null) services.AddSingleton(clock);
            if (logs is not null) services.AddLogging(logging => logging.AddProvider(logs));
        }
    }

    public sealed class RemoteClientManifest : IApplicationManifest
    {
        public IReadOnlyList<ApplicationDomainDefinition> Domains => [];
        public IReadOnlyList<ApplicationRoleDefinition> Roles => [];
        public IReadOnlyList<ApplicationOperationDefinition> Operations => [];
        public IReadOnlyList<ApplicationApiClientDefinition> ApiClients => [];
    }

    private sealed class HttpProvider : IApiHttpClientRegisterProvider
    {
        public void ConfigureHttpClientFactoryOptions(Microsoft.Extensions.Http.HttpClientFactoryOptions options, string appId) =>
            options.HttpClientActions.Add(client => client.Timeout = TimeSpan.FromSeconds(17));
    }
    private sealed class TestProviderClassifier : IRemoteResponseClassifier
    {
        public string Transport => "test-provider";
        public bool TryClassify(RemoteResponseContext response,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out RemoteCallFailure? failure)
        {
            failure = new RemoteCallFailure(ResultStatus.ServiceUnavailable, ResultErrorCodes.DependencyUnavailable, "provider");
            return true;
        }
    }

    private sealed class RecordingLogs : ILoggerProvider
    {
        public List<string> Entries { get; } = [];
        public ILogger CreateLogger(string categoryName) => new RecordingLogger(categoryName, Entries);
        public void Dispose() { }
        private sealed class RecordingLogger(string category, List<string> entries) : ILogger
        {
            public bool IsEnabled(LogLevel level) => true;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (category.EndsWith("RemoteCallFacade", StringComparison.Ordinal)) entries.Add(formatter(state, exception));
            }
        }
    }

    private sealed class ManualDeadline : TimeProvider
    {
        private Action? _fire;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _fire = () => callback(state);
            return new Timer();
        }
        public void Fire() => _fire!();
        private sealed class Timer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class StalledStream : Stream
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
