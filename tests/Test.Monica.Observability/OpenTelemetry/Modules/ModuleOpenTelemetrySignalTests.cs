using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Services;
using Monica.Core.TypeDiscovery.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Xunit;

namespace Test.Monica.OpenTelemetry.Modules;

public sealed class ModuleOpenTelemetrySignalTests
{
    [Fact]
    public async Task ManualHost_KeepsLocalTelemetryWithoutOtlpAndDefaultsDeploymentEnvironment()
    {
        await using var app = await new SignalFactory(useEnvironmentOtlp: true, manual: true)
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var options = app.Services.GetRequiredService<IOptions<ModuleOpenTelemetryOption>>().Value;
        Assert.False(options.UseOtlpExporter);
        Assert.Equal("shared-uat", options.DeploymentEnvironment);
        var meter = app.Services.GetRequiredService<MeterProvider>();
        Assert.Contains(meter.GetResource().Attributes,
            item => item.Key == "deployment.environment" && Equals(item.Value, "shared-uat"));
        Assert.Contains(app.Services.GetRequiredService<MonicaApplication>().ActivationResources,
            resource => resource.Key == "OpenTelemetry:otlp-export" && resource.Mode == ActivationMode.Manual);
    }

    [Fact]
    public async Task AddOpenTelemetry_WhenSignalsAreNotSelected_ShouldKeepTheMetricsOnlyDefault()
    {
        var factory = new SignalFactory();
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        app.Services.GetRequiredService<MeterProvider>().Should().NotBeNull();
        app.Services.GetService<TracerProvider>().Should().BeNull();
        app.Services.GetServices<ILoggerProvider>().OfType<OpenTelemetryLoggerProvider>().Should().BeEmpty();
    }

    [Fact]
    public async Task AddOpenTelemetry_WhenRuntimeInstrumentationEnabled_ShouldSubscribeBuiltInSystemRuntimeMeter()
    {
        var exporter = new MetricExporter();
        var factory = new SignalFactory(configure: registration =>
        {
            registration.Configure(options => options.IncludeRuntimeInstrumentation = true);
            registration.ConfigureServices(context => context.Services.ConfigureOpenTelemetryMeterProvider(
                metrics => metrics.AddReader(new BaseExportingMetricReader(exporter))));
        });
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        var options = app.Services.GetRequiredService<IOptions<ModuleOpenTelemetryOption>>().Value;
        options.GetInProcessCollectorMeterPatterns().Should().Contain("System.Runtime")
            .And.NotContain("OpenTelemetry.Instrumentation.Runtime");

        var meterProvider = app.Services.GetRequiredService<MeterProvider>();
        meterProvider.ForceFlush().Should().BeTrue();
        exporter.MeterNames.Should().Contain("System.Runtime");

        var otelRefs = typeof(ModuleOpenTelemetry).Assembly.GetReferencedAssemblies().Select(name => name.Name);
        otelRefs.Should().NotContain("OpenTelemetry.Instrumentation.Runtime");
    }

    [Fact]
    public async Task Tracing_ShouldSubscribeToDataChannelIndependentlyOfMetrics()
    {
        var factory = new SignalFactory(enableSignals: true, configure: registration =>
            registration.Configure(options => options.EnableMetrics = false));
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var source = new ActivitySource("Monica.DataChannel");
        using (source.StartActivity("channel.deliver.test")) { }
        factory.Activities.Names.Should().Contain("channel.deliver.test");
        app.Services.GetService<MeterProvider>().Should().BeNull();
    }

    [Fact]
    public async Task Signals_WhenExplicitlySelected_ShouldExportOnceWithSharedIdentityAndLiveScopes()
    {
        var factory = new SignalFactory(enableSignals: true);
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var source = new ActivitySource(factory.SourceName);
        using (source.StartActivity("test-operation")) { }
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SignalCase");
        using (logger.BeginScope(new Dictionary<string, object> { ["scope-marker"] = "scope-value" }))
            logger.LogWarning("signal {Marker}", "test-log");

        factory.Activities.Names.Should().ContainSingle().Which.Should().Be("test-operation");
        var record = factory.Logs.Records.Should().ContainSingle(item => item.Category == "SignalCase").Which;
        record.Message.Should().Be("signal test-log");
        record.Scopes.Should().Contain("scope-marker=scope-value");
        app.Services.GetServices<ILoggerProvider>().OfType<OpenTelemetryLoggerProvider>().Should().ContainSingle();
        var resource = app.Services.GetRequiredService<TracerProvider>().GetResource();
        resource.Attributes.Should().Contain(item => item.Key == "service.name" && Equals(item.Value, "signal-test-host"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Logging_WhenProvidersCoexist_ShouldKeepNativeScopesTraceAndIndependentFilters(bool serilogFirst)
    {
        var factory = new SignalFactory(enableSignals: true, serilogFirst: serilogFirst);
        await using (var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken))
        {
            var providers = app.Services.GetServices<ILoggerProvider>().ToArray();
            Assert.Single(providers.OfType<SerilogLoggerProvider>());
            Assert.Single(providers.OfType<OpenTelemetryLoggerProvider>());
            using var activity = new Activity("native-scope").Start();
            var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SignalCase");
            using (logger.BeginScope(new Dictionary<string, object> { ["scope-marker"] = "native" }))
            {
                logger.LogDebug("shared {Marker}", "event");
                logger.LogInformation("otel-only");
            }

            app.Services.GetRequiredService<ILogger<ModuleRegistry>>().LogWarning("runtime module event");
            Assert.Single(factory.Logs.Records, item => item.Message == "runtime module event");
            Assert.Single(factory.Sink.Events, item => item.RenderMessage() == "runtime module event");
            var serilog = Assert.Single(factory.Sink.Events, item => item.Properties.ContainsKey("Marker"));
            Assert.Equal(activity.TraceId, serilog.TraceId);
            Assert.Equal(activity.SpanId, serilog.SpanId);
            Assert.Equal("SignalCase", Assert.IsType<ScalarValue>(serilog.Properties["SourceContext"]).Value);
            Assert.DoesNotContain(factory.Sink.Events, item => item.RenderMessage() == "otel-only");
            var record = Assert.Single(factory.Logs.Records, item => item.Message == "shared event");
            Assert.Equal("SignalCase", record.Category);
            Assert.Equal(activity.TraceId, record.TraceId);
            Assert.Equal(activity.SpanId, record.SpanId);
            Assert.Contains("scope-marker=native", record.Scopes);
            Assert.Single(factory.Logs.Records, item => item.Message == "otel-only");
        }
        Assert.Equal(1, factory.Sink.DisposeCount);
        Assert.Equal(1, factory.Logs.DisposeCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task Logging_WhenRequestContainsSecrets_ShouldOmitThemFromAllHostProviders(bool? serilogFirst)
    {
        var token = TestContext.Current.CancellationToken;
        var factory = new SignalFactory(enableSignals: true, serilogFirst: serilogFirst);
        await using var app = await factory.CreateAsync(cancellationToken: token);
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        client.DefaultRequestHeaders.Add("X-Secret", "header-secret");
        using var content = new StringContent("body-secret");
        using var response = await client.PostAsync("/sample?access_token=query-secret", content, token);
        Assert.Equal("response-secret", await response.Content.ReadAsStringAsync(token));
        using var excluded = await client.GetAsync("/excluded?access_token=query-secret", token);
        excluded.EnsureSuccessStatusCode();

        const string category = "Microsoft.AspNetCore.HttpLogging.HttpLoggingMiddleware";
        var records = factory.Logs.Records.ToArray();
        var events = factory.Sink.Events.ToArray();
        Assert.DoesNotContain(records, record => record.Category == "Microsoft.AspNetCore.Hosting.Diagnostics");
        foreach (var secret in new[] { "access_token", "query-secret", "header-secret", "body-secret", "response-secret" })
        {
            Assert.DoesNotContain(records, record => record.Message.Contains(secret) ||
                record.Attributes.Contains(secret) || record.Scopes.Any(scope => scope.Contains(secret)));
            Assert.DoesNotContain(events, item => item.RenderMessage().Contains(secret) ||
                item.Properties.Any(pair => pair.Value.ToString().Contains(secret)));
        }
        if (serilogFirst is null)
        {
            Assert.Empty(app.Services.GetServices<ILoggerProvider>().OfType<SerilogLoggerProvider>());
            Assert.DoesNotContain(records, record => record.Category == category);
            return;
        }

        var summary = Assert.Single(records, record => record.Category == category);
        var sinkSummary = Assert.Single(events, item => item.Properties.TryGetValue("SourceContext", out var source)
            && source is ScalarValue { Value: category });
        foreach (var field in new[] { "POST", "/sample", "200", "Duration" })
        {
            Assert.Contains(field, summary.Message);
            Assert.Contains(field, sinkSummary.RenderMessage());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Otlp_WhenBothModesAreSelected_ShouldRejectCompositionBeforeStartingExport(bool environmentFirst)
    {
        var factory = new SignalFactory(configure: registration =>
        {
            if (environmentFirst)
                registration.UseOtlpExporterFromEnvironment().UseOtlpExporter();
            else
                registration.UseOtlpExporter().UseOtlpExporterFromEnvironment();
        });

        var create = async () => await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        var error = await create.Should().ThrowAsync<Exception>();
        error.Which.ToString().Should().Contain("Select either explicit OTLP options or SDK environment defaults, not both.");
    }

    [Fact]
    public async Task Otlp_WhenEnvironmentModeIsSelected_ShouldEnableAllSignalsWithoutDuplicateExporters()
    {
        // The SDK exporter is exercised with a scenario-owned HTTP boundary; no collector or network is used.
        var factory = new SignalFactory(useEnvironmentOtlp: true);
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        app.Services.GetRequiredService<MeterProvider>().Should().NotBeNull();
        app.Services.GetRequiredService<TracerProvider>().Should().NotBeNull();
        app.Services.GetServices<ILoggerProvider>().OfType<OpenTelemetryLoggerProvider>().Should().ContainSingle();
        var options = app.Services.GetRequiredService<IOptions<ModuleOpenTelemetryOption>>().Value;
        options.EnableLogging.Should().BeTrue();
        options.EnableTracing.Should().BeTrue();
    }

    private sealed class SignalFactory(bool enableSignals = false, bool? serilogFirst = null,
        bool useEnvironmentOtlp = false,
        Action<ModuleRegistration<ModuleOpenTelemetry, ModuleOpenTelemetryOption>>? configure = null,
        bool manual = false)
        : MonicaTestApplicationFactory<SignalFactory>
    {
        public string SourceName { get; } = "Monica.SignalTests." + Guid.NewGuid().ToString("N");
        public ActivityExporter Activities { get; } = new();
        public LogExporter Logs { get; } = new();
        public RecordingSink Sink { get; } = new();

        protected override void ConfigureHost(WebApplicationBuilder builder)
        {
            base.ConfigureHost(builder);
            builder.Configuration["Logging:LogLevel:SignalCase"] = "Debug";
            builder.Configuration["Logging:LogLevel:Microsoft.AspNetCore"] = "Warning";
            builder.Configuration["Logging:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics"] = "Information";
            builder.Configuration["Application:AutonomousWork"] = manual ? "false" : "true";
            builder.Configuration["Deployment:Scope"] = "shared-uat";
        }

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureTypeDiscovery(options => options.ExcludeDefault());
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            void AddSerilogProvider() => builder.AddLogging(options =>
            {
                options.EnableFileSink = false;
                options.EnableConsoleSink = false;
                options.ConfigureLogger = logger => logger
                    .Filter.ByExcluding(item => item.MessageTemplate.Text == "otel-only")
                    .WriteTo.Sink(Sink);
            }).AddHttpLogging();

            if (serilogFirst == true) AddSerilogProvider();
            var registration = builder.AddOpenTelemetry(options =>
            {
                options.ResourceServiceName = "signal-test-host";
                options.IncludeAspNetCoreInstrumentation = false;
                options.IncludeHttpClientInstrumentation = false;
                options.IncludeRuntimeInstrumentation = false;
                options.MeterPatterns = [SourceName];
            });
            if (serilogFirst == false) AddSerilogProvider();
            if (enableSignals)
            {
                builder.AddModule<HttpProbeModule, HttpProbeOptions>();
                registration.UseTracing(SourceName).UseLogging();
                builder.AddOpenTelemetry().UseTracing(SourceName).UseLogging();
            }
            if (useEnvironmentOtlp)
                registration.UseOtlpExporterFromEnvironment();
            configure?.Invoke(registration);
        }

        protected override void ConfigureServices(IServiceCollection services)
        {
            base.ConfigureServices(services);
            if (enableSignals)
            {
                services.AddOpenTelemetry()
                    .WithTracing(tracing => tracing.AddProcessor(new SimpleActivityExportProcessor(Activities)));
                services.Configure<OpenTelemetryLoggerOptions>(logging =>
                    logging.AddProcessor(new SimpleLogRecordExportProcessor(Logs)));
            }
            if (useEnvironmentOtlp)
                services.ConfigureAll<OtlpExporterOptions>(options =>
                {
                    options.Protocol = OtlpExportProtocol.HttpProtobuf;
                    options.HttpClientFactory = () => new HttpClient(new CollectorBoundary());
                });
        }
    }

    private sealed class HttpProbeOptions : ModuleOptions<HttpProbeModule>;

    private sealed class HttpProbeModule : MonicaModule<HttpProbeOptions>, IWebModule
    {
        public override void ConfigureEndpoints(WebModuleContext<HttpProbeOptions> context)
        {
            context.ApplicationBuilder.UseEndpoints(endpoints =>
            {
                endpoints.MapPost("/sample", async (HttpContext http) =>
                {
                    await http.Request.Body.CopyToAsync(Stream.Null, http.RequestAborted);
                    http.Response.Headers["X-Secret"] = "header-secret";
                    return "response-secret";
                });
                endpoints.MapGet("/excluded", () => "ok").WithHttpLogging(HttpLoggingFields.None);
            });
        }
    }

    private sealed class ActivityExporter : BaseExporter<Activity>
    {
        public ConcurrentQueue<string> Names { get; } = new();
        public override ExportResult Export(in Batch<Activity> batch)
        {
            foreach (var activity in batch)
                Names.Enqueue(activity.OperationName);
            return ExportResult.Success;
        }
    }

    private sealed class MetricExporter : BaseExporter<Metric>
    {
        public ConcurrentQueue<string> MeterNames { get; } = new();
        public override ExportResult Export(in Batch<Metric> batch)
        {
            foreach (var metric in batch)
                MeterNames.Enqueue(metric.MeterName);
            return ExportResult.Success;
        }
    }

    private sealed class RecordingSink : ILogEventSink, IDisposable
    {
        public ConcurrentQueue<LogEvent> Events { get; } = new();
        public int DisposeCount { get; private set; }
        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
        public void Dispose() => DisposeCount++;
    }

    private sealed class LogExporter : BaseExporter<LogRecord>
    {
        public int DisposeCount { get; private set; }
        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposeCount++;
            base.Dispose(disposing);
        }

        public ConcurrentQueue<LogSnapshot> Records { get; } = new();
        public override ExportResult Export(in Batch<LogRecord> batch)
        {
            foreach (var record in batch)
            {
                var scopes = new List<string>();
                record.ForEachScope(static (scope, values) =>
                {
                    foreach (var pair in scope)
                        values.Add(pair.Key + "=" + pair.Value);
                }, scopes);
                Records.Enqueue(new LogSnapshot(record.CategoryName ?? string.Empty,
                    record.FormattedMessage ?? string.Empty, scopes, record.TraceId, record.SpanId,
                    string.Join(" ", record.Attributes ?? [])));
            }
            return ExportResult.Success;
        }
    }

    private sealed record LogSnapshot(string Category, string Message, IReadOnlyList<string> Scopes,
        ActivityTraceId TraceId, ActivitySpanId SpanId, string Attributes);

    private sealed class CollectorBoundary : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) });
    }
}
