using NSubstitute;
using Microsoft.AspNetCore.DataProtection;
using System.Reflection;
using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Monica.AI.Mcp.Abstractions;
using Monica.AI.Mcp.Internal;
using Monica.AI.Mcp.Models;
using Monica.AI.Mcp.Services;
using Monica.Core.Skills.Annotations;
using Monica.Core.XmlDocumentation.Abstractions;
using Monica.Core.XmlDocumentation.Models;
using Monica.Modules;
using Monica.AI.Skills.Internal.ModuleCatalog;

namespace Test.Monica.AI.Services;

public sealed class McpSkillPackExporterTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose()
    {
        _temp.Dispose();
    }

    [Fact]
    public void DeriveNames_ShouldUseStableServerIdentity()
    {
        McpSkillPackExporter.DeriveSkillName("monica-workflow").Should().Be("monica-workflow-operations");
        McpSkillPackExporter.DeriveEndpointEnvironmentVariable("monica-workflow")
            .Should().Be("MONICA_WORKFLOW_MCP_URL");
    }

    [Fact]
    public void Render_ShouldProduceDeterministicPackWithAllSurfaces()
    {
        var exporter = CreateExporter(new TestWorkflowServer());
        var endpoint = new Uri("http://localhost:61345/mcp/monica-workflow");

        var first = exporter.Render("monica-workflow", endpoint);
        var second = exporter.Render("monica-workflow", endpoint);

        first.SkillName.Should().Be("monica-workflow-operations");
        first.ServerVersion.Should().Be("9.9.9");
        first.EndpointUrl.Should().Be("http://localhost:61345/mcp/monica-workflow");
        first.EndpointEnvironmentVariable.Should().Be("MONICA_WORKFLOW_MCP_URL");
        first.ToolCount.Should().Be(2);
        first.ToolSchemaDigest.Should().StartWith("sha256:");
        second.Files.Should().BeEquivalentTo(first.Files);
        first.Files.Select(static file => file.RelativePath)
            .Should().BeEquivalentTo(
            [
                "SKILL.md",
                "references/tools.json",
                "references/tools/echo-message.md",
                "references/tools/list-things.md",
                "scripts/mcp-call.sh",
                "scripts/mcp-call.ps1",
            ]);

        var skill = Content(first, "SKILL.md");
        skill.Should().Contain("name: monica-workflow-operations");
        skill.Should().Contain("http://localhost:61345/mcp/monica-workflow");
        skill.Should().Contain("MONICA_WORKFLOW_MCP_URL");
        skill.Should().Contain("`list-things`");
        skill.Should().Contain("references/tools/<tool-name>.md");
        skill.Should().NotContain("\r");

        var echoTool = Content(first, "references/tools/echo-message.md");
        echoTool.Should().Contain("# echo-message").And.Contain("```json").And.NotContain("\r");
        Content(first, "scripts/mcp-call.sh").Should().Contain("MONICA_WORKFLOW_MCP_URL")
            .And.Contain("--payload-file").And.NotContain("\r");
        Content(first, "scripts/mcp-call.ps1").Should().Contain("$env:MONICA_WORKFLOW_MCP_URL")
            .And.Contain("-PayloadFile").And.NotContain("\r");
        skill.Should().Contain("## Invocation discipline").And.Contain("single hop");
    }

    [Fact]
    public void Render_ShouldRejectUnknownAndNonHttpServers()
    {
        var exporter = CreateExporter(new TestWorkflowServer(), new TestStdioServer());

        var act = () => exporter.Render("missing", new Uri("http://localhost:1/mcp/missing"));
        act.Should().Throw<KeyNotFoundException>();

        var stdio = () => exporter.Render("test-stdio", new Uri("http://localhost:1/mcp/test-stdio"));
        stdio.Should().Throw<InvalidOperationException>().WithMessage("*HTTP transport*");

        var badEndpoint = () => exporter.Render("monica-workflow", new Uri("ftp://localhost/mcp"));
        badEndpoint.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Render_WhenEndpointContainsBashSyntax_ShouldEmbedItAsASingleQuotedLiteral()
    {
        var exporter = CreateExporter(new TestWorkflowServer());

        var pack = exporter.Render("monica-workflow", new Uri("http://localhost:1/mcp/monica-workflow?label=a'$b"));
        var script = Content(pack, "scripts/mcp-call.sh");

        pack.EndpointUrl.Should().Be("http://localhost:1/mcp/monica-workflow?label=a'$b");
        Content(pack, "SKILL.md").Should().Contain("- Endpoint: `http://localhost:1/mcp/monica-workflow?label=a'$b`.");
        script.Should().Contain("""
            endpoint="${MONICA_WORKFLOW_MCP_URL:-}"
            if [ -z "$endpoint" ]; then
              endpoint='http://localhost:1/mcp/monica-workflow?label=a'\''$b'
            fi
            """);
    }

    [Fact]
    public void Render_WhenEndpointContainsPowerShellSyntax_ShouldEmbedItAsASingleQuotedLiteral()
    {
        var exporter = CreateExporter(new TestWorkflowServer());

        var pack = exporter.Render("monica-workflow", new Uri("http://localhost:1/mcp/monica-workflow?label=a'$b"));
        var script = Content(pack, "scripts/mcp-call.ps1");

        pack.EndpointUrl.Should().Be("http://localhost:1/mcp/monica-workflow?label=a'$b");
        Content(pack, "SKILL.md").Should().Contain("- Endpoint: `http://localhost:1/mcp/monica-workflow?label=a'$b`.");
        script.Should().Contain(
            "$endpoint = if ($env:MONICA_WORKFLOW_MCP_URL) { $env:MONICA_WORKFLOW_MCP_URL } "
            + "else { 'http://localhost:1/mcp/monica-workflow?label=a''$b' }");
    }

    [Theory]
    [InlineData("http://a\u2019b.example:8080/mcp?label=a'$b", "http://xn--ab-n2t.example:8080/mcp?label=a'$b")]
    [InlineData("https://user:@例え.jp:8443/mcp//v1?q=[1]&k=a'$b#frag", "https://user:@xn--r8jz45g.jp:8443/mcp//v1?q=[1]&k=a'$b#frag")]
    [InlineData("https://:pass@例え.jp/mcp", "https://:pass@xn--r8jz45g.jp/mcp")]
    [InlineData("https://user:pass@例え.jp/a%2Fb?query=%E6%97%A5#%E7%89%87", "https://user:pass@xn--r8jz45g.jp/a%2Fb?query=%E6%97%A5#%E7%89%87")]
    [InlineData("http://例え.jp:80/mcp", "http://xn--r8jz45g.jp/mcp")]
    [InlineData("https://例え.jp:443/mcp", "https://xn--r8jz45g.jp/mcp")]
    [InlineData("http://[::1]:5000/mcp", "http://[::1]:5000/mcp")]
    [InlineData("http://127.0.0.1:5000/mcp", "http://127.0.0.1:5000/mcp")]
    [InlineData("https://xn--r8jz45g.jp/mcp", "https://xn--r8jz45g.jp/mcp")]
    public void Render_WhenEndpointHasIdnOrIpHost_ShouldUseSameAsciiEndpointOnEverySurface(string endpoint, string expectedEndpoint)
    {
        var exporter = CreateExporter(new TestWorkflowServer());

        var pack = exporter.Render("monica-workflow", new Uri(endpoint));

        pack.EndpointUrl.Should().Be(expectedEndpoint);
        Ascii.IsValid(pack.EndpointUrl).Should().BeTrue();
        Content(pack, "SKILL.md").Should().Contain($"- Endpoint: `{expectedEndpoint}`.");

        var expectedBashLiteral = "'" + expectedEndpoint.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        Content(pack, "scripts/mcp-call.sh").Should().Contain($"  endpoint={expectedBashLiteral}\n");

        var expectedPowerShellLiteral = "'" + expectedEndpoint.Replace("'", "''", StringComparison.Ordinal) + "'";
        Content(pack, "scripts/mcp-call.ps1").Should().Contain(
            "$endpoint = if ($env:MONICA_WORKFLOW_MCP_URL) { $env:MONICA_WORKFLOW_MCP_URL } "
            + $"else {{ {expectedPowerShellLiteral} }}");
    }

    [Theory]
    [InlineData('\'')]
    [InlineData('\u2018')]
    [InlineData('\u2019')]
    [InlineData('\u201A')]
    [InlineData('\u201B')]
    public void ToPowerShellSingleQuotedLiteral_WhenValueContainsSingleQuote_ShouldDoubleIt(char quote)
    {
        McpSkillPackExporter.ToPowerShellSingleQuotedLiteral($"a{quote}$b")
            .Should().Be($"'a{quote}{quote}$b'");
    }

    [Fact]
    public void ToPowerShellSingleQuotedLiteral_WhenValueContainsMixedQuotes_ShouldPreserveOtherCharacters()
    {
        McpSkillPackExporter.ToPowerShellSingleQuotedLiteral("'\u2018\u2019\u201A\u201B$`\\")
            .Should().Be("'''\u2018\u2018\u2019\u2019\u201A\u201A\u201B\u201B$`\\'");
    }

    [Fact]
    public void Render_WhenEndpointContainsCurlGlobbingCharacters_ShouldPassUrlAfterAllCurlOptions()
    {
        var exporter = CreateExporter(new TestWorkflowServer());
        var pack = exporter.Render("monica-workflow", new Uri("http://localhost:1/mcp?q=[1]&label={name}"));

        Content(pack, "scripts/mcp-call.sh").Should().Contain("""
            raw="$(curl -sS --globoff -X POST \
              -H 'Content-Type: application/json' \
              -H 'Accept: application/json, text/event-stream' \
              -H 'User-Agent: monica-mcp-skill/1.0' \
              --data-binary "@$payload_file" \
              -w '\n%{http_code}' \
              -- "$endpoint")"
            """);
    }

    [Fact]
    public void Render_WhenEndpointNeedsNoEscaping_ShouldKeepThePlainLiteralInBothScripts()
    {
        var exporter = CreateExporter(new TestWorkflowServer());

        var pack = exporter.Render("monica-workflow", new Uri("http://localhost:1/mcp/monica-workflow"));

        Content(pack, "scripts/mcp-call.sh").Should().Contain("""
            endpoint="${MONICA_WORKFLOW_MCP_URL:-}"
            if [ -z "$endpoint" ]; then
              endpoint='http://localhost:1/mcp/monica-workflow'
            fi
            """);
        Content(pack, "scripts/mcp-call.ps1").Should().Contain(
            "$endpoint = if ($env:MONICA_WORKFLOW_MCP_URL) { $env:MONICA_WORKFLOW_MCP_URL } "
            + "else { 'http://localhost:1/mcp/monica-workflow' }");
    }

    [Fact]
    public void WriteToDirectory_ShouldWritePackOnceAndRefuseExistingDirectory()
    {
        var exporter = CreateExporter(new TestWorkflowServer());
        var pack = exporter.Render("monica-workflow", new Uri("http://localhost:61345/mcp/monica-workflow"));

        var result = exporter.WriteToDirectory(pack, _temp.Root);

        result.SkillDirectoryPath.Should().Be(Path.Combine(_temp.Root, "monica-workflow-operations"));
        result.WrittenFiles.Should().HaveCount(pack.Files.Count);
        foreach (var file in pack.Files)
        {
            var path = Path.Combine(result.SkillDirectoryPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            File.Exists(path).Should().BeTrue();
            File.ReadAllText(path).Should().Be(file.Content);
        }

        var second = () => exporter.WriteToDirectory(pack, _temp.Root);
        second.Should().Throw<InvalidOperationException>().WithMessage("*already exists*");
    }

    [Fact]
    public void ComputeDigest_ShouldNormalizeToolOrderAndPropertyOrder()
    {
        var unordered = ParseTools("""
            [
              {"name":"zeta","description":"last","inputSchema":{"type":"object","properties":{"b":{"type":"string"},"a":{"type":"number"}}}},
              {"name":"alpha","description":"first","inputSchema":{"type":"object"}}
            ]
            """);
        var reordered = ParseTools("""
            [
              {"inputSchema":{"type":"object"},"description":"first","name":"alpha"},
              {"name":"zeta","inputSchema":{"type":"object","properties":{"b":{"type":"string"},"a":{"type":"number"}}},"description":"last"}
            ]
            """);

        McpToolSchemaDigest.Compute(unordered).Should().Be(McpToolSchemaDigest.Compute(reordered));

        var changed = ParseTools("""
            [
              {"name":"alpha","description":"changed","inputSchema":{"type":"object"}},
              {"name":"zeta","description":"last","inputSchema":{"type":"object","properties":{"b":{"type":"string"},"a":{"type":"number"}}}}
            ]
            """);
        McpToolSchemaDigest.Compute(changed).Should().NotBe(McpToolSchemaDigest.Compute(unordered));

        var duplicate = ParseTools("""
            [
              {"name":"alpha","description":"first"},
              {"name":"alpha","description":"first"}
            ]
            """);
        var act = () => McpToolSchemaDigest.Compute(duplicate);
        act.Should().Throw<InvalidDataException>();
    }

    private static string Content(McpSkillPack pack, string relativePath)
    {
        return pack.Files.Single(file => file.RelativePath == relativePath).Content;
    }

    private static List<System.Text.Json.JsonElement> ParseTools(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray().Select(static element => element.Clone()).ToList();
    }

    private static McpSkillPackExporter CreateExporter(params McpServer[] servers)
    {
        var options = Options.Create(new ModuleMcpOption());
        var loggerFactory = NullLoggerFactory.Instance;
        var provider = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var tools = new global::Monica.AI.Skills.ToolCatalog(provider, new([]), new EmptyLoadedModuleCatalog(),
            NSubstitute.Substitute.For<global::Monica.Core.Authorization.IPermissionCatalog>(), new NoXmlDocumentation(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IOptionsMonitor<global::Monica.AI.Skills.AgentCapabilities.Models.AgentCapabilityState>>(),
            NullLogger<global::Monica.AI.Skills.ToolCatalog>.Instance);
        var localCatalog = new LocalMcpServerCatalog(
            servers,
            tools,
            new EmptyLoadedModuleCatalog(),
            new NoXmlDocumentation(),
            options,
            provider,
            NullLogger<LocalMcpServerCatalog>.Instance);
        var exposureState = new McpHostExposureState();
        var profiles = Substitute.For<IOptionsMonitor<OptionsMcpClients>>();
        profiles.CurrentValue.Returns(new OptionsMcpClients());
        var externalProfiles = new ExternalMcpProfileCatalog(localCatalog, [], profiles, new EphemeralDataProtectionProvider());
        var clientFactory = new ExternalMcpClientFactory(loggerFactory);
        var catalog = new MonicaMcpCatalog(
            localCatalog,
            exposureState,
            externalProfiles,
            new McpConnectivityService(localCatalog, exposureState, externalProfiles, clientFactory),
            clientFactory,
            loggerFactory);
        return new McpSkillPackExporter(catalog);
    }

    private sealed class TestWorkflowServer : McpServer<TestWorkflowServer>
    {
        public override McpServerDefinition Definition { get; } =
            new("monica-workflow", "Test workflow server for pack export") { Version = "9.9.9" };

        [SkillTool(Name = "list-things", Description = "Lists governed things.")]
        public IReadOnlyList<string> ListThings(string projectPath)
        {
            return [projectPath];
        }

        [SkillTool(Name = "echo-message", Description = "Echoes one message back.")]
        public string EchoMessage(string message)
        {
            return message;
        }
    }

    private sealed class TestStdioServer : McpServer<TestStdioServer>
    {
        public override McpServerDefinition Definition { get; } = new("test-stdio", "Stdio test server");

        public override McpServerTransportKind TransportKind => McpServerTransportKind.Stdio;

        [SkillTool(Name = "stdio-tool", Description = "Stdio only.")]
        public string StdioTool()
        {
            return "ok";
        }
    }

    private sealed class EmptyLoadedModuleCatalog : ILoadedModuleCatalog
    {
        public IReadOnlySet<Type> GetLoadedModuleTypes()
        {
            return FrozenEmptySet();
        }

        private static IReadOnlySet<Type> FrozenEmptySet()
        {
            return System.Collections.Frozen.FrozenSet<Type>.Empty;
        }
    }

    private sealed class NoXmlDocumentation : IXmlDocumentationService
    {
        public XmlMethodDocumentation? GetMethodDocumentation(MethodInfo method)
        {
            return null;
        }

        public string? GetTypeDocumentation(Type type)
        {
            return null;
        }

        public void ClearCache()
        {
        }

        public IReadOnlyList<XmlDocumentCacheInfo> GetCachedDocuments()
        {
            return [];
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Root = Path.Combine(Path.GetTempPath(), "monica-skill-pack-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // Temp cleanup is best effort.
            }
            catch (UnauthorizedAccessException)
            {
                // Temp cleanup is best effort.
            }
        }
    }
}
