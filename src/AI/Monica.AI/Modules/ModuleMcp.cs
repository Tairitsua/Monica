using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;
using Monica.AI.Mcp.Abstractions;
using Monica.AI.Mcp.Facades;
using Monica.AI.Mcp.Internal;
using Monica.AI.Mcp.Models;
using Monica.AI.Mcp.Services;
using Monica.AI.AgentCapabilities.Abstractions;
using Monica.AI.Abstractions;
using Monica.AI.Services.Support.ModuleCatalog;
using Monica.Core;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Modularity.Models;
using Monica.Core.Skills;
using Monica.Core.TypeDiscovery.Models;
using McpServer = Monica.AI.Mcp.Abstractions.McpServer;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Extension methods for configuring Monica's MCP module.
/// </summary>
public static class ModuleMcpBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Enables Monica MCP server discovery, MCP hosting, and external MCP client cataloging.
        /// </summary>
        /// <param name="action">Optional MCP module configuration action.</param>
        /// <returns>The host-bound MCP module registration.</returns>
        public ModuleRegistration<ModuleMcp, ModuleMcpOption> AddMcp(Action<ModuleMcpOption>? action = null)
        {
            return builder.AddModule<ModuleMcp, ModuleMcpOption>(action);
        }
    }
}

/// <summary>
/// Discovers Monica-defined MCP servers and exposes them through configured MCP transports.
/// </summary>
public sealed class ModuleMcp : MonicaModule<ModuleMcpOption>, IWebModule
{
    private bool _isWebHost;

    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleXmlDocumentation>();
        module.Require<ModuleAI>();
    }

    /// <inheritdoc />
    public override void ValidateOptions(ModuleMcpOption options, string? profileName)
    {
        if (!Enum.IsDefined(options.HttpAuthorizationMode))
        {
            throw new ArgumentException("Unknown HTTP MCP authorization mode.", nameof(options.HttpAuthorizationMode));
        }

        if (options.McpHttpAuthorizationPolicy is { } policy)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(policy, nameof(options.McpHttpAuthorizationPolicy));
            if (options.HttpAuthorizationMode == McpHttpAuthorizationMode.AllowAnonymous)
            {
                throw new InvalidOperationException("Anonymous HTTP MCP access cannot also require an authorization policy.");
            }

            options.McpHttpAuthorizationPolicy = policy.Trim();
            options.HttpAuthorizationMode = McpHttpAuthorizationMode.RequireAuthorization;
        }
    }

    /// <inheritdoc />
    public override void ConfigureBuilder(ModuleBuilderContext<ModuleMcpOption> context)
    {
        _isWebHost = context.HostApplicationBuilder is WebApplicationBuilder;
    }

    /// <inheritdoc />
    public override void DeclareTypeDiscovery(TypeDiscoveryPlan<ModuleMcpOption> discovery)
    {
        discovery.Match(
            TypeQuery.ConcreteClass.AssignableTo<McpServer>(),
            (context, matches) =>
            {
                foreach (var match in matches)
                {
                    var mcpType = match.Type;
                    context.Registrations.TryAdd(ServiceDescriptor.Singleton(mcpType, mcpType));
                    context.Registrations.Add(
                        ServiceDescriptor.Singleton(
                            typeof(McpServer),
                            serviceProvider => (McpServer)serviceProvider.GetRequiredService(mcpType)));
                }
            });
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleMcpOption> context)
    {
        var services = context.Services;
        services.TryAddSingleton<ILoadedModuleCatalog, ModuleRegistryLoadedModuleCatalog>();
        services.TryAddSingleton<LocalMcpServerCatalog>();
        services.TryAddSingleton<ExternalMcpProfileCatalog>();
        services.TryAddSingleton<McpConnectivityService>();
        services.TryAddSingleton<MonicaMcpCatalog>();
        services.TryAddSingleton<McpSkillPackExporter>();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IAgentCapabilitySource, McpAgentCapabilitySource>());
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IAIChatAgentContributor, McpChatAgentContributor>());
        services.AddScoped(sp => new McpFacade(
            sp.GetRequiredService<IExternalMcpClientProfileStore>(),
            sp.GetRequiredService<MonicaMcpCatalog>(),
            sp.GetRequiredService<IAgentCapabilityService>(),
            sp.GetRequiredService<McpSkillPackExporter>(),
            sp.GetRequiredService<ILogger<McpFacade>>()));
        var exposureState = new McpHostExposureState();
        services.AddSingleton(exposureState);
        // Discovery and other module registrations must finish before deciding whether this host needs server infrastructure.
        context.Composition.OnServicesFinalized(finalServices =>
        {
            if (!finalServices.Any(descriptor => !descriptor.IsKeyedService
                    && (descriptor.ServiceType == typeof(McpServer) || descriptor.ServiceType == typeof(Skill))))
            {
                exposureState.Publish(McpHostExposureSnapshot.Empty);
                return;
            }

            finalServices.TryAddEnumerable(
                ServiceDescriptor.Singleton<IConfigureOptions<McpServerOptions>, McpServerOptionsConfigurator>());
            var mcpBuilder = finalServices.AddMcpServer();
            if (_isWebHost)
            {
                finalServices.TryAddEnumerable(
                    ServiceDescriptor.Singleton<MatcherPolicy, MonicaMcpEndpointSelectorPolicy>());
                mcpBuilder.WithHttpTransport(transportOptions =>
                {
                    transportOptions.Stateless = Option.McpHttpStateless;
                    transportOptions.ConfigureSessionOptions = (httpContext, serverOptions, _) =>
                    {
                        var serverName = (string)httpContext.Request.RouteValues[ModuleMcpOption.HTTP_SERVER_ROUTE_VALUE]!;
                        var entry = exposureState.GetRequiredSnapshot().HttpServers[serverName];
                        McpTransportOptions.Apply(serverOptions, entry.Definition, entry.Definition.Instructions,
                            entry.Tools.Select(tool => tool.SdkTool));
                        return Task.CompletedTask;
                    };
                });
            }

            finalServices.AddHostedService<McpHostExposureLifecycle>();
            context.Composition.AdmitHostedLifecycle(
                finalServices.Single(descriptor => !descriptor.IsKeyedService
                    && descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType == typeof(McpHostExposureLifecycle)),
                typeof(McpHostExposureLifecycle));
            finalServices.AddHostedService<MonicaStdioMcpHostedService>();
            context.Composition.AdmitHostedLifecycle(
                finalServices.Single(descriptor => !descriptor.IsKeyedService
                    && descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType == typeof(MonicaStdioMcpHostedService)),
                typeof(MonicaStdioMcpHostedService));
        });

        services.TryAddSingleton<IExternalMcpClientProfileStore, FileExternalMcpClientProfileStore>();
        services.TryAddSingleton<ExternalMcpClientFactory>();

        foreach (var profile in Option.ExternalMcpClientProfiles)
        {
            services.AddSingleton(profile);
        }
    }

    /// <inheritdoc />
    public override void ConfigureEndpoints(WebModuleContext<ModuleMcpOption> context)
    {
        var app = context.ApplicationBuilder;
        var catalog = app.ApplicationServices.GetRequiredService<LocalMcpServerCatalog>();
        if (!catalog.HasHttpCandidates)
        {
            return;
        }

        UseEndpoints(context, endpoints =>
        {
            var endpoint = endpoints.MapMcp(Option.CreateHttpEndpointRoutePattern())
                .WithMonicaEndpoint()
                .WithMetadata(new MonicaMcpEndpointMetadata());

            switch (Option.HttpAuthorizationMode)
            {
                case McpHttpAuthorizationMode.RequireAuthorization:
                    if (Option.McpHttpAuthorizationPolicy is { } policy)
                    {
                        endpoint.RequireAuthorization(policy);
                    }
                    else
                    {
                        endpoint.RequireAuthorization();
                    }

                    break;
                case McpHttpAuthorizationMode.AllowAnonymous:
                    endpoint.AllowAnonymous();
                    break;
            }

            app.ApplicationServices.GetRequiredService<McpHostExposureState>().MarkHttpEndpointsMapped();
        });
    }
}

/// <summary>
/// Configuration options for Monica's MCP module.
/// </summary>
public sealed class ModuleMcpOption : ModuleOptions<ModuleMcp>
{
    internal const string HTTP_SERVER_ROUTE_VALUE = "serverName";

    internal List<ExternalMcpClientProfile> ExternalMcpClientProfiles { get; } = [];

    /// <summary>
    /// Base route pattern used when Monica-defined MCP servers choose HTTP transport.
    /// Monica appends a <c>{serverName}</c> route segment so each logical HTTP MCP server owns an isolated tool namespace.
    /// The ASP.NET Core host remains responsible for binding addresses, ports, and TLS.
    /// </summary>
    public string McpHttpEndpointPath { get; set; } = "/mcp";

    /// <summary>
    /// Optional display URL shown in MCP management UIs when the externally reachable URL differs
    /// from the local route pattern.
    /// </summary>
    public string? McpHttpDisplayUrl { get; set; }

    /// <summary>
    /// Enables stateless Streamable HTTP transport for Monica's MCP endpoint. Stateless mode avoids
    /// server-side MCP session storage and maps only the HTTP POST endpoint. Defaults to <c>true</c>;
    /// multiple exposed HTTP MCP servers require this mode because MCP SDK 1.2.0 does not isolate
    /// stateful sessions by server name.
    /// </summary>
    public bool McpHttpStateless { get; set; } = true;

    /// <summary>
    /// Creates the finalized local HTTP endpoint path for one logical MCP server from the current base route.
    /// </summary>
    /// <param name="serverName">Logical MCP server name appended as one escaped route segment.</param>
    /// <returns>The normalized endpoint path used by Monica's HTTP MCP endpoint.</returns>
    public string CreateHttpEndpointPath(string serverName)
    {
        return CreateHttpEndpointPath(McpHttpEndpointPath, serverName);
    }

    /// <summary>
    /// Authorization choice for Monica-hosted HTTP MCP endpoints. Defaults to
    /// <see cref="McpHttpAuthorizationMode.Unconfigured"/>; a host exposing any HTTP MCP server must
    /// explicitly require authorization or allow anonymous access.
    /// </summary>
    public McpHttpAuthorizationMode HttpAuthorizationMode { get; set; }

    /// <summary>
    /// Optional named ASP.NET Core authorization policy for HTTP MCP endpoints. When a policy is specified
    /// directly it selects <see cref="McpHttpAuthorizationMode.RequireAuthorization"/> and must be registered by
    /// the host. When null, that mode requires the host's default policy. Anonymous mode cannot specify a policy.
    /// </summary>
    public string? McpHttpAuthorizationPolicy { get; set; }

    /// <summary>
    /// Exposes unhandled tool failure reasons to MCP clients as JSON-RPC internal errors carrying the exception
    /// type and message chain. Defaults to <c>false</c> to keep internal failures private. Enable only for
    /// trusted clients. Explicit MCP exceptions still surface according to the SDK's protocol behavior.
    /// </summary>
    public bool ExposeToolErrorDetail { get; set; }

    /// <summary>
    /// Relative or absolute file path used to persist runtime-managed external MCP client profiles,
    /// independent of the AI storage root. Defaults to <c>monica_data/ai/external_mcp_clients.json</c>.
    /// Structurally invalid files fail reads and writes; manual edits require explicit cache reload.
    /// </summary>
    public string ExternalMcpClientProfileStoreFilePath { get; set; } = "monica_data/ai/external_mcp_clients.json";

    /// <summary>
    /// Adds a code-defined external MCP client profile to Monica's MCP catalog.
    /// </summary>
    /// <param name="profile">External MCP client profile to add.</param>
    public void AddMcpClient(ExternalMcpClientProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        var normalized = profile.Normalize(ExternalMcpClientProfileOrigin.Code);
        ExternalMcpClientProfiles.Add(normalized);
    }

    internal string CreateHttpEndpointRoutePattern()
    {
        return AppendServerNameSegment(NormalizeHttpEndpointBasePath(McpHttpEndpointPath), rawServerName: false);
    }

    internal static string CreateHttpEndpointPath(string basePath, string serverName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverName);
        return AppendServerNameSegment(NormalizeHttpEndpointBasePath(basePath), serverName);
    }

    internal static string? CreateHttpDisplayUrl(string? displayBaseUrl, string serverName)
    {
        if (string.IsNullOrWhiteSpace(displayBaseUrl))
        {
            return null;
        }

        var normalizedBaseUrl = displayBaseUrl.TrimEnd('/');
        return $"{normalizedBaseUrl}/{Uri.EscapeDataString(serverName.Trim())}";
    }

    private static string NormalizeHttpEndpointBasePath(string endpointPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointPath);

        var path = endpointPath.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        return path.StartsWith('/') ? path : "/" + path;
    }

    private static string AppendServerNameSegment(string basePath, string? serverName = null, bool rawServerName = true)
    {
        var segment = rawServerName
            ? Uri.EscapeDataString(serverName ?? string.Empty)
            : $"{{{HTTP_SERVER_ROUTE_VALUE}}}";

        return string.IsNullOrWhiteSpace(basePath)
            ? "/" + segment
            : basePath + "/" + segment;
    }
}

/// <summary>
/// Registration extensions for Monica's MCP module.
/// </summary>
public static class ModuleMcpRegistrationExtensions
{
    /// <summary>
    /// Configures the HTTP route used by Monica-defined MCP servers that select HTTP transport.
    /// </summary>
    /// <param name="module">The MCP module registration.</param>
    /// <param name="endpointPath">ASP.NET Core base route pattern for HTTP MCP endpoints. Defaults to <c>"/mcp"</c>. Monica appends <c>/{serverName}</c>.</param>
    /// <param name="displayUrl">Optional externally reachable base URL shown in management UIs. Monica appends each MCP server name.</param>
    /// <param name="stateless">Whether Streamable HTTP should use stateless mode. Required when exposing more than one HTTP MCP server.</param>
    /// <returns>The current registration.</returns>
    public static ModuleRegistration<ModuleMcp, ModuleMcpOption> ConfigureMcpHttpEndpoint(this ModuleRegistration<ModuleMcp, ModuleMcpOption> module,
        string endpointPath = "/mcp",
        string? displayUrl = null,
        bool stateless = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointPath);

        module.Configure(options =>
        {
            options.McpHttpEndpointPath = endpointPath;
            options.McpHttpDisplayUrl = displayUrl;
            options.McpHttpStateless = stateless;
        });
        return module;
    }

    /// <summary>
    /// Requires the host's default ASP.NET Core authorization policy for every Monica-hosted HTTP MCP endpoint.
    /// The host must register authorization and configure its authentication and authorization middleware.
    /// </summary>
    public static ModuleRegistration<ModuleMcp, ModuleMcpOption> RequireHttpAuthorization(
        this ModuleRegistration<ModuleMcp, ModuleMcpOption> module)
    {
        module.Configure(options =>
        {
            options.HttpAuthorizationMode = McpHttpAuthorizationMode.RequireAuthorization;
            options.McpHttpAuthorizationPolicy = null;
        });
        return module;
    }

    /// <summary>
    /// Requires a named ASP.NET Core authorization policy for every Monica-hosted HTTP MCP endpoint.
    /// </summary>
    /// <param name="module">The MCP module registration.</param>
    /// <param name="policyName">
    /// Name of a policy registered by the host through <c>AddAuthorization</c>. Authentication and authorization
    /// middleware must run before Monica maps its endpoints.
    /// </param>
    /// <returns>The current registration.</returns>
    public static ModuleRegistration<ModuleMcp, ModuleMcpOption> RequireHttpAuthorization(this ModuleRegistration<ModuleMcp, ModuleMcpOption> module, string policyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);

        module.Configure(options =>
        {
            options.HttpAuthorizationMode = McpHttpAuthorizationMode.RequireAuthorization;
            options.McpHttpAuthorizationPolicy = policyName.Trim();
        });
        return module;
    }

    /// <summary>
    /// Explicitly allows anonymous access to Monica-hosted HTTP MCP endpoints, bypassing the ASP.NET Core
    /// fallback authorization policy. Use only when anonymous access is intentional.
    /// </summary>
    public static ModuleRegistration<ModuleMcp, ModuleMcpOption> AllowAnonymousHttp(
        this ModuleRegistration<ModuleMcp, ModuleMcpOption> module)
    {
        module.Configure(options =>
        {
            options.HttpAuthorizationMode = McpHttpAuthorizationMode.AllowAnonymous;
            options.McpHttpAuthorizationPolicy = null;
        });
        return module;
    }

    /// <summary>
    /// Registers an external HTTP MCP client whose tools may be exposed to Monica agents.
    /// </summary>
    /// <param name="module">The MCP module registration.</param>
    /// <param name="name">Stable client name shown to management UIs.</param>
    /// <param name="description">Short description of the remote MCP server or client connection.</param>
    /// <param name="endpoint">Absolute HTTP or HTTPS endpoint for the remote MCP server.</param>
    /// <param name="headers">Optional HTTP headers sent with MCP requests.</param>
    /// <param name="transportMode">HTTP transport mode used by the MCP SDK.</param>
    /// <param name="connectionTimeoutSeconds">Connection timeout in seconds.</param>
    /// <param name="isAgentToolEnabled">Whether listed client tools should be exposed to Monica agents.</param>
    /// <returns>The current registration.</returns>
    public static ModuleRegistration<ModuleMcp, ModuleMcpOption> AddMcpClient(this ModuleRegistration<ModuleMcp, ModuleMcpOption> module,
        string name,
        string description,
        string endpoint,
        IDictionary<string, string>? headers = null,
        HttpTransportMode transportMode = HttpTransportMode.AutoDetect,
        int connectionTimeoutSeconds = 30,
        bool isAgentToolEnabled = true)
    {
        var profile = new ExternalMcpClientProfile
        {
            Name = name,
            Description = description,
            Endpoint = endpoint,
            Headers = new Dictionary<string, string>(headers ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase),
            TransportMode = transportMode,
            ConnectionTimeoutSeconds = connectionTimeoutSeconds,
            IsAgentToolEnabled = isAgentToolEnabled,
            Origin = ExternalMcpClientProfileOrigin.Code
        };

        module.Configure(options => options.AddMcpClient(profile));
        return module;
    }

}
