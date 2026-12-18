using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Models;
using Monica.Logging.UI.UILogging.Models;
using Monica.Logging.UI.UILogging.State;
using Monica.Logging.UI.UILogging.Support;
using Monica.Testing.Hosting;
using Test.Monica.UI.Logging.Support;
using Xunit;

namespace Test.Monica.UI.Logging.Modules;

/// <summary>
/// Verifies the UI download contract through the real module graph and in-memory HTTP server.
/// </summary>
public sealed class ModuleLoggingUITests
{
    private const string DOWNLOAD_NAME = "日志 %20 #.log";
    private const string RELATIVE_LOG_PATH = "archive/" + DOWNLOAD_NAME;
    private static readonly byte[] FileBytes = Encoding.UTF8.GetBytes("\uFEFF日志文件\r\n100% complete\nlast line");

    [Fact]
    public async Task Download_WhenUiIsRegistered_ShouldExposeOnlyTheRawFileEndpoint()
    {
        using var factory = new LoggingUITestApplicationFactory();
        await WriteLogFileAsync(factory.LogDirectory);
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);

        using var fileResponse = await client.GetAsync(
            DownloadPath(), TestContext.Current.CancellationToken);
        fileResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        fileResponse.Content.Headers.ContentType?.MediaType.Should().Be("text/plain");
        var fileDisposition = fileResponse.Content.Headers.ContentDisposition;
        fileDisposition.Should().NotBeNull();
        fileDisposition!.DispositionType.Should().Be("attachment");
        fileDisposition.FileNameStar.Should().Be(DOWNLOAD_NAME);
        (await fileResponse.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken))
            .Should().Equal(FileBytes);

        var endpoint = GetLoggingEndpoints(application).Should().ContainSingle().Which;
        endpoint.RoutePattern.RawText.Should().Be("/logging-ui/files/{*filePath}");
        endpoint.Metadata.GetMetadata<MonicaEndpointMetadata>()?.Kind.Should().Be(MonicaEndpointKind.Ui);
        endpoint.Metadata.GetMetadata<MonicaMinimalApiMetadata>().Should().BeNull();

        using var exportResponse = await client.GetAsync("/logging-ui/current/export", TestContext.Current.CancellationToken);
        exportResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        exportResponse.Content.Headers.ContentDisposition.Should().BeNull();
        using var listResponse = await client.GetAsync("/logging-ui/files", TestContext.Current.CancellationToken);
        listResponse.IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task Download_WhenRequestArrivesOnAnotherPort_ShouldReturnNotFound()
    {
        using var factory = new LoggingUITestApplicationFactory(endpointPort: 31447);
        await WriteLogFileAsync(factory.LogDirectory);
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);

        // TestServer uses local port zero, so this request cannot pass the configured Monica port guard.
        using var response = await client.GetAsync(
            DownloadPath(),
            TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentDisposition.Should().BeNull();
        (await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Fact]
    public async Task Download_WhenFileDoesNotExist_ShouldReturnJsonFailureWithoutAnAttachment()
    {
        using var factory = new LoggingUITestApplicationFactory();
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        using var client = CreateClient(application);

        using var response = await client.GetAsync(
            "/logging-ui/files/missing.log", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        response.Content.Headers.ContentDisposition.Should().BeNull();
        using var body = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.RootElement.ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public async Task AddLoggingUI_WhenResolvingHostServices_ShouldKeepMutableReaderStateOutOfTheContainer()
    {
        using var factory = new LoggingUITestApplicationFactory();
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        application.Services.GetService<ScreenLogBuffer>().Should().BeNull();
        application.Services.GetService<LogTailService>().Should().BeNull();
        application.Services.GetService<LogReadingSession>().Should().BeNull();
        await using var reader = application.Services.GetRequiredService<LogReadingSessionFactory>().Create();
        reader.GetSnapshot().RetainedLines.Should().BeEmpty();
    }

    private static HttpClient CreateClient(MonicaTestApplication application) =>
        ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();

    private static RouteEndpoint[] GetLoggingEndpoints(MonicaTestApplication application) =>
        application.Services.GetServices<EndpointDataSource>()
            .SelectMany(static source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(static endpoint => endpoint.RoutePattern.RawText?.StartsWith("/logging-ui/", StringComparison.Ordinal) == true)
            .ToArray();

    private static string DownloadPath() =>
        "/logging-ui/files/" + string.Join('/', RELATIVE_LOG_PATH.Split('/').Select(Uri.EscapeDataString));

    private static Task WriteLogFileAsync(string logDirectory)
    {
        var path = Path.Combine(logDirectory, RELATIVE_LOG_PATH);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return File.WriteAllBytesAsync(path, FileBytes, TestContext.Current.CancellationToken);
    }
}
