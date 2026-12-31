using Monica.Core.Identity;
using Roles.Ordering.Reporting;
using Monica.Authority.Authentication.Abstractions;
using System.Net.Http.Headers;
using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Monica.ApplicationModel.Models;
using Monica.Repository.Persistence.Services;
using Monica.Testing.Persistence;
using Monica.WebApi.ApplicationEndpoints;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Monica.ApplicationModel.Abstractions;
using Monica.ApplicationModel.Annotations;
using Monica.Configuration.Bootstrap;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Reference.Api.Composition;
using Monica.Reference.Api.Configurations;
using Monica.Testing.Hosting;
using Platform.Protocol.Application;

namespace Test.Monica.Reference.Api.Composition;

internal sealed class ReferenceApiTestApplicationFactory : MonicaTestApplicationFactory<OptionsReferenceUI>, IDisposable
{
    internal bool PublishTools { get; init; }
    internal string? SplitAppId { get; init; }
    internal TestServer? Peer { get; init; }
    internal bool AdmitPeer { get; init; }
    internal ConcurrentQueue<(HttpMethod Method, string Path, string? Authorization)> Calls { get; } = new();
    internal string StoreDirectory { get; } = Path.Combine(Path.GetTempPath(), "Monica.Reference.Tests", Guid.NewGuid().ToString("N"));
    internal RecordingLogs Logs { get; } = new();

    protected override IEnumerable<Assembly> TypeDiscoveryAssemblies
    {
        get
        {
            var host = typeof(ReferenceApplicationComposition).Assembly;
            var provider = host.GetCustomAttribute<GeneratedApplicationManifestAttribute>()!.ProviderType;
            var manifest = (IApplicationManifest)Activator.CreateInstance(provider)!;
            return manifest.LocalAssemblies.Select(name => Assembly.Load(new AssemblyName(name)))
                .Append(host).Append(typeof(ReferenceRoles).Assembly).Distinct();
        }
    }

    protected override void ConfigureHost(WebApplicationBuilder builder)
    {
        // The real web executable owns the asset manifest copied through its project reference.
        builder.Environment.ApplicationName = typeof(ReferenceApplicationComposition).Assembly.GetName().Name!;
        if (SplitAppId is null)
            builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "reference-appsettings.json"), optional: false);
        else
            builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Application:AppId"] = SplitAppId ?? "monica-ordering-reference",
            ["Deployment:Scope"] = "monica-reference-ordering",
            ["Application:AutonomousWork"] = "false",
            ["ReferenceUI:EnableDiagnostics"] = "true"
        });
        builder.Logging.AddProvider(Logs);
    }

    protected override void ConfigureMonica(IMonicaBuilder builder)
    {
        if (PublishTools)
        {
            builder.AddMcp()
                .Publish("orders", tools =>
                {
                    tools.IncludePublicOperations("reference");
                    tools.IncludeFrameworkTools();
                    tools.Exclude(global::Monica.Core.Authorization.Models.PermissionTraits.Sensitive);
                })
                .Publish("contracts", tools => tools.IncludeApplicationOperations(operation => operation.DomainId == "Ordering"))
                .Publish("reports", tools =>
                {
                    tools.IncludePublicOperations("reference", op => op.Intent == global::Monica.Core.Execution.OperationIntent.Query);
                    tools.Exclude("Ordering.Query.GetOrders");
                });
            builder.AddAuthorization(auth => auth.For(McpPermissions.Invoke, McpPermissions.Manage,
                JobSchedulerPermissions.View).AllowAnonymous());
        }
        builder.AddAuthorization(auth => auth.ForGroup(ConfigurationPermissions.Group).AllowAnonymous());
        builder.AddAuthentication(options => options.Secret = "test-only-jwt-signing-secret");
        builder.AddAuthorization(auth => auth.For(BuildingBlocksPermissions.View).AllowAnonymous());
        builder.ConfigureReferenceApplication(MonicaConfigurationInputPlan.Create(inputs =>
            inputs.UseFileConfigurationStore(options => options.RootDirectory = StoreDirectory)));
        builder.ConfigureModuleSystem(options => options.AutoAddMonicaHttpListener = false);
        if (SplitAppId != "orders")
        {
            builder.AddAuthorization(auth => auth.For(JobSchedulerPermissions.Trigger).AllowAnonymous());
            builder.AddJobScheduler(options => options.WorkerPollInterval = TimeSpan.FromMilliseconds(10));
        }
        if (SplitAppId is not null)
            builder.AddApplicationModel(options => options.Applications = new Dictionary<string, ApplicationPlacement>
            {
                ["orders"] = new() { Roles = [ReferenceRoles.Ordering] },
                ["reports"] = new() { Roles = [ReferenceRoles.OrderingReporting] }
            });
        if (Peer is not null)
            builder.AddRepository().AddDbContext<BacklogContext>(options => options.UseSqlite("Data Source=unused"));
        builder.AddApiClient().ConfigHttpClientRegisterProvider<PeerProvider>()
            .ConfigHttpClientBuilder(client => client.ConfigurePrimaryHttpMessageHandler(() => new PeerHandler(this)));
    }

    internal bool UseServiceCredential { get; init; }

    private sealed class TestServiceCredential(IAccessTokenIssuer issuer) : IOutboundCredentialProvider
    {
        public ValueTask<AuthenticationHeaderValue?> GetCredentialAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult<AuthenticationHeaderValue?>(new("Bearer", issuer.Issue(OrderingGrantHandler.WorkerClaims()).Token));
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        if (UseServiceCredential) services.AddSingleton<IOutboundCredentialProvider, TestServiceCredential>();
        services.RemoveAll<IHttpClientFactory>();
        services.AddHttpClient();
        if (PublishTools)
            services.AddHttpClient("reference", client => client.BaseAddress = new Uri("http://reference.test/"))
                .ConfigurePrimaryHttpMessageHandler(sp =>
                    ((TestServer)sp.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()).CreateHandler());
        if (Peer is not null) services.UseTestDatabase<BacklogContext>();
        if (AdmitPeer)
        {
            services.RemoveAll<IApplicationOperationAdmissionPolicy>();
            services.AddSingleton<IApplicationOperationAdmissionPolicy, PeerAdmission>();
        }
    }

    internal sealed class BacklogContext(DbContextOptions<BacklogContext> options, IServiceProvider services)
        : RepositoryDbContext<BacklogContext>(options, services);

    private sealed class PeerAdmission : IApplicationOperationAdmissionPolicy
    {
        public ValueTask<int?> GetRejectionStatusAsync(HttpContext context, ApplicationOperationDefinition operation,
            OperationHttpBinding binding, CancellationToken cancellationToken) =>
            ValueTask.FromResult<int?>(binding != operation.InternalRpcBinding ||
                context.Request.Headers["X-Test-Peer"] == "orders" ? null : StatusCodes.Status403Forbidden);
    }

    private sealed class PeerProvider : IApiHttpClientRegisterProvider
    {
        public void ConfigureHttpClientFactoryOptions(HttpClientFactoryOptions options, string appId) =>
            options.HttpClientActions.Add(client => client.BaseAddress = new Uri($"https://{appId}.test/"));
    }

    private sealed class PeerHandler(ReferenceApiTestApplicationFactory factory) : DelegatingHandler(
        factory.Peer?.CreateHandler() ?? new RejectNetwork())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            factory.Calls.Enqueue((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString()));
            request.Headers.Add("X-Test-Peer", "orders");
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class RejectNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Unexpected remote operation.");
    }

    public void Dispose()
    {
        if (Directory.Exists(StoreDirectory)) Directory.Delete(StoreDirectory, recursive: true);
    }

    internal sealed class RecordingLogs : ILoggerProvider
    {
        internal ConcurrentQueue<(string Category, string Message)> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Recorder(categoryName, Entries);
        public void Dispose() { }

        private sealed class Recorder(string category, ConcurrentQueue<(string Category, string Message)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => entries.Enqueue((category, formatter(state, exception)));
        }
    }
}
