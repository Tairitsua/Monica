namespace Monica.UI.Routing;

/// <summary>
/// Canonical, slash-prefixed route templates of the built-in Console workbenches.
/// These constants do not register pages or grant access. For optional links, check the exact template
/// with <see cref="Monica.UI.Authorization.IPageAccess"/> and resolve links relative to the application base URI.
/// </summary>
public static class WorkbenchRoutes
{
    /// <summary>Current host and process information. A candidate for Shell home with priority zero.</summary>
    public const string Runtime = "/runtime";
    /// <summary>Current host readiness and liveness diagnostics.</summary>
    public const string RuntimeHealth = Runtime + "/health";
    /// <summary>Health of the application roles.</summary>
    public const string RuntimeRoles = Runtime + "/roles";
    /// <summary>Runtime resources and their registration history.</summary>
    public const string RuntimeInstances = Runtime + "/instances";
    /// <summary>Retained exceptions, including entries without an instance.</summary>
    public const string RuntimeExceptions = Runtime + "/exceptions";

    /// <summary>Scheduled jobs overview.</summary>
    public const string Jobs = "/jobs";
    /// <summary>Registered job definitions.</summary>
    public const string JobCatalog = Jobs + "/catalog";
    /// <summary>Job details. Encode each owner and job key as a separate path segment.</summary>
    public const string JobDetail = JobCatalog + "/{OwnerKey}/{JobKey}";
    /// <summary>Job execution history.</summary>
    public const string JobExecutions = Jobs + "/executions";
    /// <summary>Scheduler statistics.</summary>
    public const string JobStatistics = Jobs + "/statistics";
    /// <summary>Scheduler runtime and workers.</summary>
    public const string JobRuntime = Jobs + "/runtime";
    /// <summary>Retired job definitions and cleanup actions.</summary>
    public const string JobCleanup = Jobs + "/cleanup";

    /// <summary>Service registry. Select the placement map with <c>?view=atlas</c>.</summary>
    public const string Discovery = "/discovery";
    /// <summary>Dependencies between registered services and roles.</summary>
    public const string DiscoveryDependencies = Discovery + "/dependencies";
    /// <summary>Registered subdomains.</summary>
    public const string DiscoveryDomains = Discovery + "/domains";
    /// <summary>Local discovery registration.</summary>
    public const string DiscoveryHost = Discovery + "/host";
    /// <summary>Discovered service endpoints.</summary>
    public const string DiscoveryEndpoints = Discovery + "/endpoints";

    /// <summary>Live application logs.</summary>
    public const string Logs = "/logs";
    /// <summary>Retained log files.</summary>
    public const string LogFiles = Logs + "/files";

    /// <summary>OpenTelemetry metrics overview.</summary>
    public const string Telemetry = "/telemetry";
    /// <summary>Metric time series.</summary>
    public const string TelemetrySeries = Telemetry + "/series";

    /// <summary>Process memory diagnostics.</summary>
    public const string Memory = "/memory";

    private const string Execution = "/execution";
    /// <summary>Execution timings.</summary>
    public const string ExecutionTiming = Execution + "/timing";
    /// <summary>Execution pipeline diagnostics.</summary>
    public const string ExecutionPipeline = Execution + "/pipeline";

    /// <summary>Module overview.</summary>
    public const string Modules = "/modules";
    /// <summary>Registered module catalog.</summary>
    public const string ModuleCatalog = Modules + "/catalog";
    /// <summary>Module startup performance.</summary>
    public const string ModulePerformance = Modules + "/performance";
    /// <summary>Module dependency graph.</summary>
    public const string ModuleDependencies = Modules + "/dependencies";
    /// <summary>Module discovery results.</summary>
    public const string ModuleDiscovery = Modules + "/discovery";

    /// <summary>Read-only service permission catalog, separate from the module dashboard.</summary>
    public const string Permissions = "/permissions";

    /// <summary>Application building blocks.</summary>
    public const string BuildingBlocks = "/building-blocks";
    /// <summary>Building block catalog.</summary>
    public const string BuildingBlockCatalog = BuildingBlocks + "/catalog";
    /// <summary>Building block graph.</summary>
    public const string BuildingBlockGraph = BuildingBlocks + "/graph";
    /// <summary>Enumeration reference.</summary>
    public const string BuildingBlockEnums = BuildingBlocks + "/enums";

    /// <summary>Dependency injection overview.</summary>
    public const string DependencyInjection = "/di";
    /// <summary>Registered services in the dependency injection container.</summary>
    public const string Services = DependencyInjection + "/services";

    private const string Configuration = "/configuration";
    /// <summary>Active configuration.</summary>
    public const string ConfigurationState = Configuration + "/state";
    /// <summary>Configuration changes.</summary>
    public const string ConfigurationHistory = Configuration + "/history";
    /// <summary>Configuration diagnostics.</summary>
    public const string ConfigurationDebug = Configuration + "/debug";
    /// <summary>Configuration sources.</summary>
    public const string ConfigurationSources = Configuration + "/sources";
    /// <summary>Configuration storage.</summary>
    public const string ConfigurationStorage = Configuration + "/storage";

    /// <summary>Event bus overview.</summary>
    public const string Events = "/events";
    /// <summary>Event bus providers.</summary>
    public const string EventProviders = Events + "/providers";
    /// <summary>Event subscriptions.</summary>
    public const string EventSubscriptions = Events + "/subscriptions";
    /// <summary>Subscription changes.</summary>
    public const string EventChanges = Events + "/changes";
    /// <summary>Event bus test tools.</summary>
    public const string EventTools = Events + "/tools";

    private const string Channels = "/channels";
    /// <summary>Channel status. The root <c>/channels</c> belongs to the management API.</summary>
    public const string ChannelStatus = Channels + "/status";
    /// <summary>Retained data channel exceptions.</summary>
    public const string ChannelExceptions = Channels + "/exceptions";

    /// <summary>Kafka cluster overview.</summary>
    public const string Kafka = "/kafka";
    /// <summary>Kafka clusters.</summary>
    public const string KafkaClusters = Kafka + "/clusters";
    /// <summary>Kafka consumer groups.</summary>
    public const string KafkaGroups = Kafka + "/groups";
    /// <summary>Kafka topics.</summary>
    public const string KafkaTopics = Kafka + "/topics";
    /// <summary>Kafka performance.</summary>
    public const string KafkaPerformance = Kafka + "/performance";

    /// <summary>SignalR connection debugger.</summary>
    public const string SignalR = "/signalr";
    /// <summary>SignalRSends.</summary>
    public const string SignalRSends = SignalR + "/sends";
    /// <summary>SignalRConnections.</summary>
    public const string SignalRConnections = SignalR + "/connections";

    /// <summary>Repository overview. Select options with <c>?section=options</c>.</summary>
    public const string Repository = "/repository";
    /// <summary>Repository activity.</summary>
    public const string RepositoryActivity = Repository + "/activity";
    /// <summary>Database migrations.</summary>
    public const string RepositoryMigrations = Repository + "/migrations";

    /// <summary>Data seeding runs.</summary>
    public const string Seeders = "/seeders";

    /// <summary>State store browser.</summary>
    public const string State = "/state";
    /// <summary>State store providers.</summary>
    public const string StateProviders = State + "/providers";

    /// <summary>Leases and lock providers. Select locks with <c>?section=locker</c>.</summary>
    public const string Leases = "/leases";

    /// <summary>File browser.</summary>
    public const string Files = "/files";
    /// <summary>File access policy.</summary>
    public const string FilePolicy = Files + "/policy";

    private const string Git = "/git";
    /// <summary>Git repositories.</summary>
    public const string GitRepositories = Git + "/repositories";
    /// <summary>Git synchronization history.</summary>
    public const string GitHistory = Git + "/history";
    /// <summary>Git credentials.</summary>
    public const string GitCredentials = Git + "/credentials";

    /// <summary>Kubernetes resource inventory.</summary>
    public const string Kubernetes = "/k8s";
    /// <summary>Kubernetes pods.</summary>
    public const string KubernetesPods = Kubernetes + "/pods";
    /// <summary>Kubernetes runtime configuration.</summary>
    public const string KubernetesConfig = Kubernetes + "/config";

    /// <summary>Interactive terminal.</summary>
    public const string Terminal = "/terminal";

    private const string AI = "/ai";
    /// <summary>AI conversations.</summary>
    public const string AIChat = AI + "/chat";
    /// <summary>Model and provider administration. The default <c>/ai/providers</c> endpoint serves JSON.</summary>
    public const string AIModels = AI + "/models";
    /// <summary>Agent capabilities.</summary>
    public const string AICapabilities = AI + "/capabilities";
    /// <summary>MCP clients.</summary>
    public const string AIMcp = AI + "/mcp";
    /// <summary>Assistant tools and published host contracts.</summary>
    public const string AITools = AI + "/tools";

    /// <summary>Markdown document viewer.</summary>
    public const string Markdown = "/markdown";

    /// <summary>OpenAPI workbench. Select a document with the document query parameter.</summary>
    public const string Swagger = "/swagger";
}
