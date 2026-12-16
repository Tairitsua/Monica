using System.Collections.Concurrent;
using System.Diagnostics;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Logging.Debug;
using Microsoft.Extensions.Logging.EventSource;
using Microsoft.Extensions.Options;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Monica.Testing.Hosting;
using OpenTelemetry.Logs;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Xunit;

namespace Test.Monica.Logging.Modules;

public sealed class ModuleLoggingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Logging_WhenConsoleSinkIsToggled_ShouldPreserveOtherProvidersAndDisposeOnce(bool console)
    {
        var sink = new RecordingSink();
        var provider = new DisposalProbeProvider();
        var factory = new LoggingFactory(options =>
        {
            options.EnableFileSink = false;
            options.EnableConsoleSink = console;
            options.ConfigureLogger = logger => logger.WriteTo.Sink(sink);
        }, builder => builder.Services.AddSingleton<ILoggerProvider>(_ => provider));

        await using (var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken))
        {
            var providers = app.Services.GetServices<ILoggerProvider>().ToArray();
            Assert.Single(providers.OfType<SerilogLoggerProvider>());
            Assert.Empty(providers.OfType<OpenTelemetryLoggerProvider>());
            Assert.Single(providers.OfType<DebugLoggerProvider>());
            Assert.Single(providers.OfType<EventSourceLoggerProvider>());
            Assert.Equal(!console, providers.OfType<ConsoleLoggerProvider>().Any());
            Assert.Contains(provider, providers);
            Assert.Equal(0, provider.DisposeCount);
            Assert.Equal(0, sink.DisposeCount);
        }
        Assert.Equal(1, provider.DisposeCount);
        Assert.Equal(1, sink.DisposeCount);
    }

    [Fact]
    public void AddMonica_WhenCompositionFailsAfterLogging_ShouldDisposeUntransferredSinkOnce()
    {
        var sink = new RecordingSink();
        var builder = WebApplication.CreateBuilder();
        var failure = Assert.ThrowsAny<Exception>(() => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(options => options.ExcludeDefault());
            monica.AddLogging(options =>
            {
                options.EnableConsoleSink = options.EnableFileSink = false;
                options.ConfigureLogger = logger => logger.WriteTo.Sink(sink);
            }).ConfigureServices(_ => throw new InvalidOperationException("composition-aborted"));
        }));
        Assert.Contains("composition-aborted", failure.ToString());
        Assert.Equal(1, sink.DisposeCount);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Warning", false)]
    public async Task Logging_WhenHostAllowsTrace_ShouldHonorHostCategoriesAndExplicitSerilogLevel(
        string? serilogLevel, bool allowTrace)
    {
        var sink = new RecordingSink();
        var factory = new LoggingFactory(options =>
        {
            options.EnableFileSink = false;
            options.ConfigureLogger = logger => logger.WriteTo.Sink(sink);
        }, builder =>
        {
            builder.Configuration["Logging:LogLevel:Category"] = "Trace";
            builder.Configuration["Logging:LogLevel:Category.Quiet"] = "Warning";
            if (serilogLevel is not null) builder.Configuration["Serilog:MinimumLevel"] = serilogLevel;
        });
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var loggers = app.Services.GetRequiredService<ILoggerFactory>();
        loggers.CreateLogger("Category.Verbose").LogTrace("trace-marker");
        loggers.CreateLogger("Category.Verbose").LogDebug("debug-marker");
        loggers.CreateLogger("Category.Quiet").LogInformation("blocked-marker");
        Assert.Equal(allowTrace, sink.Events.Any(item => item.RenderMessage() == "trace-marker"));
        Assert.Equal(allowTrace, sink.Events.Any(item => item.RenderMessage() == "debug-marker"));
        Assert.DoesNotContain(sink.Events, item => item.RenderMessage() == "blocked-marker");
    }

    [Theory]
    [InlineData("Trace", LogLevel.Warning)]
    [InlineData("Information", LogLevel.Warning)]
    [InlineData("Error", LogLevel.Error)]
    [InlineData("Critical", LogLevel.Critical)]
    [InlineData("None", LogLevel.None)]
    public async Task Logging_WhenHostingLevelIsConfigured_ShouldEnforceTheFloorAndPreserveStricterLevels(
        string configured, LogLevel minimum)
    {
        const string category = "Microsoft.AspNetCore.Hosting.Diagnostics";
        var sink = new RecordingSink();
        var factory = new LoggingFactory(options =>
        {
            options.EnableFileSink = false;
            options.ConfigureLogger = logger => logger.WriteTo.Sink(sink);
        }, builder =>
        {
            builder.Configuration["Logging:LogLevel:" + category] = configured;
            builder.Configuration["Logging:Serilog:LogLevel:Default"] = "Trace";
        });
        await using var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(category);
        for (var level = LogLevel.Trace; level <= LogLevel.Critical; level++)
            logger.Log(level, "hosting {ProbeLevel}", level);

        var probes = sink.Events.Where(item => item.Properties.ContainsKey("ProbeLevel")).ToArray();
        Assert.Equal((int)LogLevel.None - (int)minimum, probes.Length);
        Assert.All(probes, item => Assert.True((int)item.Level >= (int)minimum));
    }

    [Fact]
    public async Task AddHttpLogging_WhenCaptureIsExplicit_ShouldHonorHeaderAllowListsAndBodyLimits()
    {
        var token = TestContext.Current.CancellationToken;
        var sink = new RecordingSink();
        var factory = new LoggingFactory(options =>
        {
            options.EnableFileSink = false;
            options.ConfigureLogger = logger => logger.WriteTo.Sink(sink);
        }, http: registration => registration.AddHttpLogging(options =>
        {
            options.LoggingFields |= HttpLoggingFields.RequestHeaders | HttpLoggingFields.ResponseHeaders |
                HttpLoggingFields.RequestBody | HttpLoggingFields.ResponseBody;
            options.RequestHeaders.Add("X-Public");
            options.ResponseHeaders.Add("X-Result");
            options.RequestBodyLogLimit = 5;
            options.ResponseBodyLogLimit = 6;
        }).ConfigureEndpoints(context => context.ApplicationBuilder.UseEndpoints(endpoints =>
            endpoints.MapPost("/bounded", async http =>
            {
                await http.Request.Body.CopyToAsync(Stream.Null, http.RequestAborted);
                http.Response.Headers["X-Result"] = "public-result";
                http.Response.Headers["X-Private"] = "private-result";
                http.Response.ContentType = "text/plain";
                await http.Response.WriteAsync("output-private", http.RequestAborted);
            }))));
        await using var app = await factory.CreateAsync(cancellationToken: token);
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        client.DefaultRequestHeaders.Add("X-Public", "public-header");
        client.DefaultRequestHeaders.Add("X-Private", "private-header");
        using var content = new StringContent("input-private");
        using var response = await client.PostAsync("/bounded", content, token);

        Assert.Equal("output-private", await response.Content.ReadAsStringAsync(token));
        var summary = Assert.Single(sink.Events, item => item.RenderMessage().Contains("/bounded") &&
            item.Properties.TryGetValue("SourceContext", out var source) &&
            source is ScalarValue { Value: "Microsoft.AspNetCore.HttpLogging.HttpLoggingMiddleware" }).RenderMessage();
        Assert.Contains("public-header", summary);
        Assert.Contains("public-result", summary);
        Assert.Contains("input", summary);
        Assert.Contains("output", summary);
        Assert.DoesNotContain("private", summary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("text/event-stream")]
    [InlineData("application/octet-stream")]
    [InlineData("application/x-ndjson")]
    public async Task AddHttpLogging_WhenStreaming_ShouldDeliverFlushedBytesBeforeTheResponseCompletes(string contentType)
    {
        var token = TestContext.Current.CancellationToken;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new LoggingFactory(options => options.EnableFileSink = false, http: registration =>
            registration.AddHttpLogging().ConfigureEndpoints(context => context.ApplicationBuilder.UseEndpoints(endpoints =>
                endpoints.MapGet("/stream", async http =>
                {
                    http.Response.ContentType = contentType;
                    if (contentType == "application/octet-stream")
                        http.Response.Headers.ContentDisposition = "attachment; filename=items.bin";
                    await http.Response.WriteAsync("first", http.RequestAborted);
                    await http.Response.Body.FlushAsync(http.RequestAborted);
                    await release.Task.WaitAsync(http.RequestAborted);
                    await http.Response.WriteAsync("last", http.RequestAborted);
                }))));
        await using var app = await factory.CreateAsync(cancellationToken: token);
        var settings = app.Services.GetRequiredService<IOptions<HttpLoggingOptions>>().Value;
        Assert.True(settings.CombineLogs);
        Assert.Equal(HttpLoggingFields.RequestMethod | HttpLoggingFields.RequestPath |
            HttpLoggingFields.ResponseStatusCode | HttpLoggingFields.Duration, settings.LoggingFields);
        Assert.Empty(settings.RequestHeaders);
        Assert.Empty(settings.ResponseHeaders);
        using var client = ((TestServer)app.Services.GetRequiredService<IServer>()).CreateClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var response = await client.GetAsync("/stream", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
            var bytes = new byte[5];
            await body.ReadExactlyAsync(bytes, timeout.Token);
            Assert.Equal("first"u8.ToArray(), bytes);
            release.SetResult();
            using var reader = new StreamReader(body);
            Assert.Equal("last", await reader.ReadToEndAsync(timeout.Token));
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task Logging_WhenCustomized_ShouldRetainTheNativeFileSinkAndApplyTheHook()
    {
        var directory = CreateDirectory();
        try
        {
            var path = Path.Combine(directory, "native.log");
            var sink = new RecordingSink();
            var factory = new LoggingFactory(options =>
            {
                options.LogFilePath = path;
                options.ConfigureLogger = logger => logger.Enrich.WithProperty("Scenario", "customized")
                    .WriteTo.Sink(sink);
            });
            using var activity = new Activity("file-sink").Start();
            await using (var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken))
            {
                app.Services.GetRequiredService<ILogger<ModuleLoggingTests>>().LogWarning("native-hook-marker");
            }

            (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).Should().Contain("native-hook-marker")
                .And.Contain(typeof(ModuleLoggingTests).FullName!)
                .And.Contain($"[{activity.TraceId}/{activity.SpanId}]");
            sink.Events.Should().Contain(item => item.RenderMessage() == "native-hook-marker"
                && item.Properties["Scenario"].ToString() == "\"customized\"");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Logging_WhenSizeRollingIsEnabled_ShouldKeepOnlyTheConfiguredNumberOfFiles()
    {
        var directory = CreateDirectory();
        try
        {
            var factory = new LoggingFactory(options =>
            {
                options.LogFilePath = Path.Combine(directory, "rolling.log");
                options.OutputTemplate = "{Message:lj}{NewLine}";
                options.FileSizeLimitBytes = 256;
                options.RetainedFileCountLimit = 2;
                options.ConfigureLogger = logger => logger.MinimumLevel.Warning();
            });
            await using (var app = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken))
            {
                var logger = app.Services.GetRequiredService<ILogger<ModuleLoggingTests>>();
                for (var index = 0; index < 20; index++)
                    logger.LogWarning("rolling-{Index:D2} {Padding}", index, new string('x', 220));
            }

            var files = Directory.GetFiles(directory, "rolling*.log");
            files.Should().HaveCount(2);
            var contents = string.Join("\n", files.Select(File.ReadAllText));
            contents.Should().Contain("rolling-19").And.NotContain("rolling-00");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "monica-logging-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class DisposalProbeProvider : ILoggerProvider
    {
        public int DisposeCount { get; private set; }
        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => NullLogger.Instance;
        public void Dispose() => DisposeCount++;
    }

    private sealed class RecordingSink : ILogEventSink, IDisposable
    {
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
        public ConcurrentQueue<LogEvent> Events { get; } = new();
        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
    }

    private sealed class LoggingFactory(Action<ModuleLoggingOption> configure,
        Action<WebApplicationBuilder>? host = null,
        Action<ModuleRegistration<ModuleLogging, ModuleLoggingOption>>? http = null)
        : MonicaTestApplicationFactory<LoggingFactory>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder) => host?.Invoke(builder);

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.ConfigureTypeDiscovery(options => options.ExcludeDefault());
            builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
            var registration = builder.AddLogging(options =>
            {
                options.EnableConsoleSink = false;
                configure(options);
            });
            http?.Invoke(registration);
        }
    }
}
