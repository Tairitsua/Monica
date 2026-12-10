using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.OpenApi;
using Monica.WebApi.Swagger.Extensions;
using Xunit;

namespace Test.Monica.Generators.AutoController;

public sealed class SwaggerGeneratedControllerDocumentationTests
{
    [Fact]
    public async Task GetSwagger_WhenGeneratedActionsUseInheritDoc_ShouldMergeCrossAssemblyDocumentation()
    {
        using var documentation = TemporaryXmlDocumentation.Create();
        await using var application = await CreateApplicationAsync(documentation.Paths);
        using var client = application.GetTestClient();
        using var response = await client.GetAsync(
            "/swagger/v1/swagger.json",
            TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await using var contentStream = await response.Content.ReadAsStreamAsync(
            TestContext.Current.CancellationToken);
        using var swaggerDocument = await JsonDocument.ParseAsync(
            contentStream,
            cancellationToken: TestContext.Current.CancellationToken);

        var root = swaggerDocument.RootElement;
        var inheritedOperation = GetOperation(root, "/api/v1/Flight/get-alarm-flight-list");
        inheritedOperation.GetProperty("summary").GetString()
            .Should().Be("Gets the flights matching a temporary alarm type.");
        inheritedOperation.GetProperty("parameters")
            .EnumerateArray()
            .Single(parameter => string.Equals(
                parameter.GetProperty("name").GetString(),
                nameof(SwaggerAlarmFlightRequest.Condition),
                StringComparison.OrdinalIgnoreCase))
            .GetProperty("description")
            .GetString()
            .Should().Be("The alarm condition used to filter flights.");

        var nestedOperation = GetOperation(root, "/api/v1/Flight/nested-inheritdoc");
        nestedOperation.GetProperty("summary").GetString()
            .Should().Be("Summary inherited through a nested inheritdoc element.");

        var localOverrideOperation = GetOperation(root, "/api/v1/Flight/local-override");
        localOverrideOperation.GetProperty("summary").GetString()
            .Should().Be("Local action summary.");
        localOverrideOperation.GetProperty("description").GetString()
            .Should().Be("Local action remarks.");
        localOverrideOperation.GetProperty("responses").GetProperty("400").GetProperty("description").GetString()
            .Should().Be("Local validation failure.");
        localOverrideOperation.GetProperty("responses").GetProperty("404").GetProperty("description").GetString()
            .Should().Be("Inherited missing-flight response.");

        GetOperation(root, "/api/v1/Flight/missing-reference")
            .ValueKind.Should().Be(JsonValueKind.Object);

        var tag = root.GetProperty("tags").EnumerateArray().Single(item => item.GetProperty("name").GetString() == "SwaggerDocumentation");
        tag.GetProperty("description").GetString().Should().Be("Flight controller documentation.");
        var create = root.GetProperty("paths").GetProperty("/api/v1/Flight/create").GetProperty("post");
        create.GetProperty("summary").GetString().Should().Be("Creates a documented request.");
        create.GetProperty("requestBody").GetProperty("description").GetString().Should().Be("The request body.");
        var schema = root.GetProperty("components").GetProperty("schemas").GetProperty("SwaggerAlarmFlightRequest");
        schema.GetProperty("description").GetString().Should().Be("Gets the flights matching a temporary alarm type.");
        schema.GetProperty("properties").GetProperty("condition").GetProperty("description").GetString()
            .Should().Be("The alarm condition used to filter flights.");
    }

    [Fact]
    public async Task GetSwagger_WhenInheritDocIsDisabled_ShouldKeepOnlyLocalXmlDocumentation()
    {
        using var documentation = TemporaryXmlDocumentation.Create();
        await using var application = await CreateApplicationAsync(documentation.Paths, resolveInheritDoc: false);
        using var client = application.GetTestClient();
        using var response = await client.GetAsync("/swagger/v1/swagger.json", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = json.RootElement;
        GetOperation(root, "/api/v1/Flight/get-alarm-flight-list").TryGetProperty("summary", out _).Should().BeFalse();
        GetOperation(root, "/api/v1/Flight/local-override").GetProperty("summary").GetString().Should().Be("Local action summary.");
    }

    private static async Task<WebApplication> CreateApplicationAsync(IEnumerable<string> xmlDocumentationPaths,
        bool resolveInheritDoc = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(SwaggerDocumentationController).Assembly);
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddOpenApi("v1", options =>
        {
            options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_0;
            options.IncludeXmlCommentsWithInheritDoc(
                xmlDocumentationPaths,
                includeControllerXmlComments: true,
                resolveInheritDoc: resolveInheritDoc);
        });

        var application = builder.Build();
        application.MapOpenApi("/swagger/{documentName}/swagger.json");
        application.MapControllers();
        await application.StartAsync(TestContext.Current.CancellationToken);
        return application;
    }

    private static JsonElement GetOperation(JsonElement document, string path)
    {
        return document.GetProperty("paths").GetProperty(path).GetProperty("get");
    }

    private sealed class TemporaryXmlDocumentation : IDisposable
    {
        private TemporaryXmlDocumentation(string directoryPath, IReadOnlyList<string> paths)
        {
            DirectoryPath = directoryPath;
            Paths = paths;
        }

        private string DirectoryPath { get; }

        public IReadOnlyList<string> Paths { get; }

        public static TemporaryXmlDocumentation Create()
        {
            var directoryPath = Path.Combine(
                Path.GetTempPath(),
                $"monica-swagger-inheritdoc-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directoryPath);

            var controllerPath = Path.Combine(directoryPath, "GeneratedControllers.xml");
            var protocolPath = Path.Combine(directoryPath, "Platform.Protocol.xml");
            CreateControllerDocumentation().Save(controllerPath);
            CreateProtocolDocumentation().Save(protocolPath);
            return new TemporaryXmlDocumentation(directoryPath, [controllerPath, protocolPath]);
        }

        public void Dispose()
        {
            Directory.Delete(DirectoryPath, recursive: true);
        }

        private static XDocument CreateControllerDocumentation()
        {
            return CreateDocument(
                CreateMember(
                    "M:Test.Monica.Generators.AutoController.SwaggerDocumentationController.GetAlarmFlightList(Test.Monica.Generators.AutoController.SwaggerAlarmFlightRequest)",
                    new XElement("inheritdoc", new XAttribute("cref", "T:Test.Monica.Generators.AutoController.SwaggerAlarmFlightRequest"))),
                CreateMember(
                    "M:Test.Monica.Generators.AutoController.SwaggerDocumentationController.GetNestedSummary",
                    new XElement(
                        "summary",
                        new XElement("inheritdoc", new XAttribute("cref", "T:Test.Monica.Generators.AutoController.SwaggerNestedDocumentationRequest")))),
                CreateMember(
                    "M:Test.Monica.Generators.AutoController.SwaggerDocumentationController.GetLocalOverride",
                    new XElement("inheritdoc", new XAttribute("cref", "T:Test.Monica.Generators.AutoController.SwaggerLocalDocumentationRequest")),
                    new XElement("summary", "Local action summary."),
                    new XElement("remarks", "Local action remarks."),
                    new XElement("response", new XAttribute("code", "400"), "Local validation failure.")),
                CreateMember(
                    "M:Test.Monica.Generators.AutoController.SwaggerDocumentationController.GetMissingReference",
                    new XElement("inheritdoc", new XAttribute("cref", "T:Missing.Protocol.Request"))),
                CreateMember(
                    "T:Test.Monica.Generators.AutoController.SwaggerDocumentationController",
                    new XElement("summary", "Flight controller documentation.")),
                CreateMember(
                    "M:Test.Monica.Generators.AutoController.SwaggerDocumentationController.Create(Test.Monica.Generators.AutoController.SwaggerAlarmFlightRequest)",
                    new XElement("summary", "Creates a documented request."),
                    new XElement("param", new XAttribute("name", "request"), "The request body.")));
        }

        private static XDocument CreateProtocolDocumentation()
        {
            return CreateDocument(
                CreateMember(
                    "T:Test.Monica.Generators.AutoController.SwaggerAlarmFlightRequest",
                    new XElement("summary", "Gets the flights matching a temporary alarm type.")),
                CreateMember(
                    "P:Test.Monica.Generators.AutoController.SwaggerAlarmFlightRequest.Condition",
                    new XElement("summary", "The alarm condition used to filter flights.")),
                CreateMember(
                    "T:Test.Monica.Generators.AutoController.SwaggerNestedDocumentationRequest",
                    new XElement("summary", "Summary inherited through a nested inheritdoc element.")),
                CreateMember(
                    "T:Test.Monica.Generators.AutoController.SwaggerLocalDocumentationRequest",
                    new XElement("summary", "Inherited request summary."),
                    new XElement("remarks", "Inherited request remarks."),
                    new XElement("response", new XAttribute("code", "400"), "Inherited validation failure."),
                    new XElement("response", new XAttribute("code", "404"), "Inherited missing-flight response.")));
        }

        private static XDocument CreateDocument(params XElement[] members)
        {
            return new XDocument(new XElement("doc", new XElement("members", members)));
        }

        private static XElement CreateMember(string name, params object[] documentation)
        {
            return new XElement("member", new XAttribute("name", name), documentation);
        }
    }
}

[ApiController]
[Route("api/v1/Flight")]
public sealed class SwaggerDocumentationController : ControllerBase
{
    [HttpGet("get-alarm-flight-list")]
    public string GetAlarmFlightList([FromQuery] SwaggerAlarmFlightRequest request)
    {
        return request.Condition ?? string.Empty;
    }

    [HttpGet("nested-inheritdoc")]
    public string GetNestedSummary()
    {
        return string.Empty;
    }

    [HttpGet("local-override")]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public string GetLocalOverride()
    {
        return string.Empty;
    }

    [HttpGet("missing-reference")]
    public string GetMissingReference()
    {
        return string.Empty;
    }

    [HttpPost("create")]
    public SwaggerAlarmFlightRequest Create([FromBody] SwaggerAlarmFlightRequest request) => request;
}

public sealed class SwaggerAlarmFlightRequest
{
    public string? Condition { get; init; }
}

public sealed class SwaggerNestedDocumentationRequest;

public sealed class SwaggerLocalDocumentationRequest;
