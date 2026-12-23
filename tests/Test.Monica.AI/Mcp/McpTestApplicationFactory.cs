using System.Reflection;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using Monica.AI.Abstractions;
using Monica.AI.Mcp.Abstractions;
using Monica.AI.Mcp.Models;
using Monica.Configuration.Bootstrap;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Annotations;
using Monica.Core.Skills;
using Monica.Core.Skills.Annotations;
using Monica.Core.Skills.Models;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.AI.Chat.Providers;

namespace Test.Monica.AI.Mcp;

internal sealed class McpTestApplicationFactory(
    FileChatStorageFixture files,
    McpServer[]? servers = null,
    bool skills = false,
    bool aiEndpoints = true,
    Action<ModuleRegistration<ModuleMcp, ModuleMcpOption>>? configureMcp = null,
    Action<WebApplicationBuilder>? configureHost = null,
    Action<IServiceCollection>? configureServices = null,
    Action<ModuleAuthorizationOption>? authorize = null,
    Action<ModuleAuthorizationOption>? management = null,
    bool managed = true)
    : MonicaTestApplicationFactory<McpTestApplicationFactory>
{
    protected override IEnumerable<Assembly> TypeDiscoveryAssemblies => skills
        ? [typeof(ModuleMcp).Assembly, typeof(ProviderCountSkill).Assembly]
        : [typeof(ModuleMcp).Assembly];

    protected override Func<Type, bool>? FilterDiscoveredType => skills ? IsTestSkill : null;

    internal static bool IsTestSkill(Type type) => type == typeof(ProviderCountSkill) || type == typeof(EndpointRouteSkill);

    protected override void ConfigureHost(WebApplicationBuilder builder) => configureHost?.Invoke(builder);

    protected override void ConfigureMonica(IMonicaBuilder builder)
    {
        ConfigureModules(builder, files, servers, skills, configureMcp, management, managed);
        if (aiEndpoints) builder.AddAIEndpoints();
        if (authorize is not null) builder.AddAuthorization(authorize);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(
            Path.Combine(files.Options.Value.StorageRootPath, "key-ring"))).SetApplicationName("McpTests");
        configureServices?.Invoke(services);
    }

    internal static void ConfigureModules(
        IMonicaBuilder builder,
        FileChatStorageFixture files,
        McpServer[]? servers = null,
        bool skills = false,
        Action<ModuleRegistration<ModuleMcp, ModuleMcpOption>>? configureMcp = null,
        Action<ModuleAuthorizationOption>? management = null,
        bool managed = true)
    {
        var root = files.Options.Value.StorageRootPath;
        builder.AddAuthorization(management ?? (auth => auth.For(AIPermissions.View, AIPermissions.Manage,
            McpPermissions.View, McpPermissions.Manage).AllowAnonymous()));
        if (managed)
        {
            builder.AddAuthorization(auth => auth.For(ConfigurationPermissions.View, ConfigurationPermissions.Edit).AllowAnonymous());
            builder.AddConfiguration(MonicaConfigurationInputPlan.Create(plan => plan.UseFileConfigurationStore(options =>
                options.RootDirectory = Path.Combine(root, "managed"))));
        }
        builder.AddAI(options =>
        {
            options.StorageRootPath = root;
            options.EnableCapabilityEditing = managed;
            options.EnableProviderEditing = managed;
        });
        if (skills) builder.AddAISkillSystem();

        var mcp = builder.AddMcp(options => options.EnableProfileEditing = managed);
        if (servers is not null)
        {
            mcp.ConfigureServices(context =>
            {
                foreach (var server in servers)
                    context.Services.AddSingleton<McpServer>(server);
            });
        }

        configureMcp?.Invoke(mcp);
    }

    internal static HttpClient CreateHttpClient(MonicaTestApplication application) =>
        ((TestServer)application.Services.GetRequiredService<IServer>()).CreateClient();

    internal static async Task<HttpResponseMessage> InitializeAsync(
        HttpClient http, string serverName, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/mcp/{serverName}")
        {
            Content = JsonContent.Create(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "initialize",
                @params = new
                {
                    protocolVersion = "2025-03-26",
                    capabilities = new { },
                    clientInfo = new { name = "monica-tests", version = "1.0.0" }
                }
            })
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    internal static HttpClientTransport CreateTransport(HttpClient http, string serverName) =>
        new(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, $"/mcp/{serverName}"),
            TransportMode = HttpTransportMode.StreamableHttp
        }, http);
}

internal sealed class ProviderCountSkill : Skill<ProviderCountSkill>
{
    internal const string NAME = "test-providers";
    internal const string TOOL = "count-providers";

    public override SkillDefinition Definition { get; } = new(NAME, "Inspect AI providers.", "Count the configured providers.");
    public override IReadOnlySet<Type> RequiredModules { get; } = new HashSet<Type> { typeof(ModuleAI) };
    public override SkillMcpServerDefinition McpServerDefinition { get; } = new(NAME, "Inspect AI providers.")
    {
        Instructions = "Count the configured providers."
    };

    [SkillTool(Name = TOOL, Description = "Return the number of configured providers.")]
    public int Count(IServiceProvider services, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return services.GetRequiredService<IAIProviderFactory>().GetAllProviderInfos().Count;
    }
}

internal sealed class EndpointRouteSkill : Skill<EndpointRouteSkill>
{
    internal const string NAME = "test-endpoints";
    internal const string TOOL = "get-route";

    public override SkillDefinition Definition { get; } = new(NAME, "Inspect AI endpoints.", "Resolve an AI endpoint path.");
    public override IReadOnlySet<Type> RequiredModules { get; } = new HashSet<Type> { typeof(ModuleAIEndpoints) };
    public override SkillMcpServerDefinition McpServerDefinition { get; } = new(NAME, "Inspect AI endpoints.")
    {
        Instructions = "Resolve an AI endpoint path."
    };

    [SkillTool(Name = TOOL, Description = "Return an AI endpoint path under the configured prefix.")]
    public string GetRoute(string path, IServiceProvider services, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return $"{services.GetRequiredService<IOptions<ModuleAIEndpointsOption>>().Value.RoutePrefix}/{path}";
    }
}

[ExcludeFromBusinessTypeDiscovery]
internal sealed class TestMcpServer(string name, McpServerTransportKind transport = McpServerTransportKind.Http)
    : McpServer<TestMcpServer>
{
    public override McpServerDefinition Definition { get; } = new(name, "Test MCP server.")
    {
        Instructions = $"Instructions for {name}."
    };

    public override McpServerTransportKind TransportKind => transport;

    [SkillTool(Name = "ping", Description = "Returns the owning server name.")]
    public string Ping() => Definition.Name;

    [SkillTool(Name = "private-error", Description = "Returns an unexpected internal failure.")]
    public string PrivateError() => throw new InvalidOperationException("private failure detail");

    [SkillTool(Name = "explicit-error", Description = "Returns a tool error for the caller.")]
    public string ExplicitError() => throw new McpException("explicit tool failure");

    [SkillTool(Name = "protocol-error", Description = "Returns an explicit protocol error.")]
    public string ProtocolError() => throw new McpProtocolException("explicit protocol failure", McpErrorCode.InvalidParams);
}
