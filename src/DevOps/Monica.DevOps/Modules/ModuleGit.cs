using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Monica.Core;
using Monica.Core.Modularity;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Models;
using Monica.DevOps.Git.Abstractions;
using Monica.DevOps.Git.Facades;
using Monica.DevOps.Git.Models;
using Monica.DevOps.Git.Providers;
using Monica.DevOps.Git.Services;
using Monica.DevOps.Git.Services.Support;

// ReSharper disable once CheckNamespace
namespace Monica.Modules;

/// <summary>
/// Builder extensions for the Git synchronization module.
/// </summary>
public static class ModuleGitBuilderExtensions
{
    extension(IMonicaBuilder builder)
    {
        /// <summary>
        /// Configures the Git synchronization module.
        /// </summary>
        public ModuleRegistration<ModuleGit, ModuleGitOption> AddGit(Action<ModuleGitOption>? action = null)
        {
            return builder.AddModule<ModuleGit, ModuleGitOption>(action);
        }
    }
}

/// <summary>
/// Git synchronization module.
/// </summary>
public class ModuleGit : MonicaModule<ModuleGitOption>, IWebModule
{
    /// <inheritdoc />
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<ModuleAuthorization, ModuleAuthorizationOption>(static auth =>
            auth.AddPermissions(GitPermissions.Group, PermissionScope.Operational, permissions =>
            {
                permissions.Read(GitPermissions.View);
                permissions.Execute(GitPermissions.Sync, PermissionTraits.HostControl);
                permissions.Write(GitPermissions.Delete, PermissionTraits.Destructive | PermissionTraits.HostControl);
                permissions.Write(GitPermissions.ManageCredentials, PermissionTraits.Sensitive | PermissionTraits.HostControl);
            }, typeof(ModuleGit)));
        module.Require<ModuleEventBus>();
        module.Require<ModuleHostedService>();
    }

    /// <inheritdoc />
    public override void ValidateOptions(ModuleGitOption options, string? profileName)
    {
        if (options.MaxWebhookPayloadBytes <= 0)
        {
            throw new InvalidOperationException($"{nameof(ModuleGitOption.MaxWebhookPayloadBytes)} must be greater than zero.");
        }

        if (options.GitHubWebhook is null)
        {
            throw new InvalidOperationException($"{nameof(ModuleGitOption.GitHubWebhook)} must not be null.");
        }

        if (options.GitLabWebhook is null)
        {
            throw new InvalidOperationException($"{nameof(ModuleGitOption.GitLabWebhook)} must not be null.");
        }
    }

    /// <inheritdoc />
    public override void ConfigureServices(ModuleContext<ModuleGitOption> context)
    {
        var services = context.Services;
        services.TryAddSingleton<GitCredentialManager>();
        services.TryAddSingleton<IGitRepositoryService, GitRepositoryService>();
        services.TryAddSingleton<GitWebhookEndpointService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IGitCredentialResolver, GitOptionsCredentialResolver>());
        services.AddScoped<GitFacade>();

        var state = context.Composition.GetOrAdd(static () => new GitWebhookRegistrationState());
        var options = context.Options;
        context.Composition.OnServicesFinalized(
            services => services.AddSingleton(state.Complete(options)),
            GitWebhookRegistrationState.ValidateServices);

        if (Option.IsSyncTriggerEnabled(GitSyncTrigger.Startup))
        {
            services.AddHostedService<GitStartupSyncHostedService>();
        }
    }

    /// <inheritdoc />
    public override void ConfigureEndpoints(WebModuleContext<ModuleGitOption> context)
    {
        if (context.ApplicationBuilder.ApplicationServices.GetRequiredService<GitWebhookRouteTable>().Routes.Count == 0)
        {
            return;
        }

        UseEndpoints(context, endpoints =>
        {
            var tagName = Application.ModuleSystem.DefaultApiGroupName ?? nameof(ModuleGit);

            // The registered webhook provider authenticates its signature or secret before any sync.
            endpoints.MapPost("/git/webhooks/{provider}", async (
                    [FromRoute] string provider,
                    HttpRequest request,
                    [FromServices] GitWebhookEndpointService service,
                    CancellationToken cancellationToken) =>
                {
                    return await service.HandleAsync(provider, request, cancellationToken);
                })
                .AllowAnonymous()
                .WithName("HandleGitWebhook")
                .WithTags(tagName)
                .WithSummary("Handle inbound Git webhooks")
                .WithDescription("Accepts normalized Git update events from configured webhook providers.");
        });
    }
}

/// <summary>
/// Registration extensions for the Git synchronization module.
/// </summary>
public static class ModuleGitRegistrationExtensions
{
    /// <summary>
    /// Sets which synchronization triggers are enabled.
    /// </summary>
    public static ModuleRegistration<ModuleGit, ModuleGitOption> UseSyncTriggers(this ModuleRegistration<ModuleGit, ModuleGitOption> module, params GitSyncTrigger[] triggers)
    {
        module.Configure(options => options.SetEnabledSyncTriggers(triggers));
        return module;
    }

    /// <summary>
    /// Adds a Git repository.
    /// </summary>
    public static ModuleRegistration<ModuleGit, ModuleGitOption> AddRepository(this ModuleRegistration<ModuleGit, ModuleGitOption> module,
        string id,
        string remoteUrl,
        string localPath,
        string? credentialId = null,
        string? provider = null,
        string? branch = null)
    {
        module.Configure(options =>
        {
            options.RepositoryRegistrations.Add(new GitRepositoryRegistration
            {
                Id = id,
                RemoteUrl = remoteUrl,
                LocalPath = localPath,
                CredentialId = credentialId,
                Provider = provider,
                Branch = branch
            });
        });

        return module;
    }

    /// <summary>
    /// Adds a token credential.
    /// </summary>
    public static ModuleRegistration<ModuleGit, ModuleGitOption> AddTokenCredential(this ModuleRegistration<ModuleGit, ModuleGitOption> module, string id, string token, string? userName = null)
    {
        module.Configure(options =>
        {
            options.CredentialRegistrations.Add(new GitCredentialRegistration
            {
                Id = id,
                AuthenticationType = GitAuthenticationType.Token,
                Token = token,
                UserName = userName
            });
        });

        return module;
    }

    /// <summary>
    /// Adds a user name and password credential.
    /// </summary>
    public static ModuleRegistration<ModuleGit, ModuleGitOption> AddUserPasswordCredential(this ModuleRegistration<ModuleGit, ModuleGitOption> module, string id, string userName, string password)
    {
        module.Configure(options =>
        {
            options.CredentialRegistrations.Add(new GitCredentialRegistration
            {
                Id = id,
                AuthenticationType = GitAuthenticationType.UserPassword,
                UserName = userName,
                Password = password
            });
        });

        return module;
    }

    /// <summary>
    /// Adds a custom credential resolver.
    /// </summary>
    public static ModuleRegistration<ModuleGit, ModuleGitOption> AddCredentialResolver<TResolver>(this ModuleRegistration<ModuleGit, ModuleGitOption> module) where TResolver : class, IGitCredentialResolver
    {
        module.ConfigureServices(context =>
        {
            context.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IGitCredentialResolver, TResolver>());
        });

        return module;
    }

    /// <summary>
    /// Enables the webhook endpoint and registers the built-in GitHub webhook provider on the finalized GitHub route.
    /// </summary>
    /// <remarks>
    /// Requires a non-blank <see cref="GitHubWebhookOption.Secret"/>. The default route segment is "github".
    /// </remarks>
    public static ModuleRegistration<ModuleGit, ModuleGitOption> UseGitHubWebhookProvider(this ModuleRegistration<ModuleGit, ModuleGitOption> module, Action<GitHubWebhookOption>? configure = null) =>
        module.UseGitHubWebhookProvider<GitHubWebhookProvider>(configure);

    /// <summary>
    /// Registers a derived GitHub webhook provider on the finalized GitHub route.
    /// </summary>
    /// <remarks>
    /// Authentication is enforced by the base class and requires a non-blank <see cref="GitHubWebhookOption.Secret"/>.
    /// </remarks>
    public static ModuleRegistration<ModuleGit, ModuleGitOption> UseGitHubWebhookProvider<TProvider>(this ModuleRegistration<ModuleGit, ModuleGitOption> module, Action<GitHubWebhookOption>? configure = null)
        where TProvider : GitHubWebhookProviderBase
    {
        if (configure is not null)
        {
            module.Configure(options => configure(options.GitHubWebhook));
        }

        return module.RequireWebHost("Git webhooks require an ASP.NET Core host.")
            .ConfigureServices(context => RegisterWebhookProvider<TProvider>(context, context.Options.GitHubWebhook.RouteSegment));
    }

    /// <summary>
    /// Enables the webhook endpoint and registers the built-in GitLab webhook provider on the finalized GitLab route.
    /// </summary>
    /// <remarks>
    /// Requires a valid <see cref="GitLabWebhookOption.Token"/>. The default route segment is "gitlab".
    /// </remarks>
    public static ModuleRegistration<ModuleGit, ModuleGitOption> UseGitLabWebhookProvider(this ModuleRegistration<ModuleGit, ModuleGitOption> module, Action<GitLabWebhookOption>? configure = null) =>
        module.UseGitLabWebhookProvider<GitLabWebhookProvider>(configure);

    /// <summary>
    /// Registers a derived GitLab webhook provider on the finalized GitLab route.
    /// </summary>
    /// <remarks>
    /// Authentication is enforced by the base class and requires a valid <see cref="GitLabWebhookOption.Token"/>.
    /// </remarks>
    public static ModuleRegistration<ModuleGit, ModuleGitOption> UseGitLabWebhookProvider<TProvider>(this ModuleRegistration<ModuleGit, ModuleGitOption> module, Action<GitLabWebhookOption>? configure = null)
        where TProvider : GitLabWebhookProviderBase
    {
        if (configure is not null)
        {
            module.Configure(options => configure(options.GitLabWebhook));
        }

        return module.RequireWebHost("Git webhooks require an ASP.NET Core host.")
            .ConfigureServices(context => RegisterWebhookProvider<TProvider>(context, context.Options.GitLabWebhook.RouteSegment));
    }

    /// <summary>
    /// Enables the webhook endpoint and registers a webhook provider singleton on an explicit route segment.
    /// </summary>
    /// <remarks>
    /// The provider owns the authentication of its requests. A provider derived from
    /// <see cref="GitHubWebhookProviderBase"/> or <see cref="GitLabWebhookProviderBase"/> requires the matching
    /// provider-level credential at composition. The route is case-insensitive and must contain only ASCII letters,
    /// digits, '.', '_' or '-'; it must not be empty, '.' or '..'. Repeating the same route and provider type
    /// is idempotent; registering a different provider type on that route fails composition.
    /// </remarks>
    public static ModuleRegistration<ModuleGit, ModuleGitOption> AddWebhookProvider<TProvider>(this ModuleRegistration<ModuleGit, ModuleGitOption> module, string routeSegment)
        where TProvider : class, IGitWebhookProvider
    {
        return module.RequireWebHost("Git webhooks require an ASP.NET Core host.")
            .ConfigureServices(context => RegisterWebhookProvider<TProvider>(context, routeSegment));
    }

    private static void RegisterWebhookProvider<TProvider>(ModuleContext<ModuleGitOption> context, string routeSegment)
        where TProvider : class, IGitWebhookProvider
    {
        var providerType = typeof(TProvider);
        context.Composition.GetOrAdd(static () => new GitWebhookRegistrationState()).Add(routeSegment, providerType);
        context.Services.TryAddKeyedSingleton<IGitWebhookProvider, TProvider>(new GitWebhookProviderServiceKey(providerType));
    }
}

/// <summary>
/// Options for the Git synchronization module.
/// </summary>
public class ModuleGitOption : ModuleOptions<ModuleGit>
{
    /// <summary>
    /// Gets the synchronization triggers that are allowed to execute.
    /// </summary>
    public HashSet<GitSyncTrigger> EnabledSyncTriggers { get; set; } =
    [
        GitSyncTrigger.Startup,
        GitSyncTrigger.Webhook,
        GitSyncTrigger.Manual
    ];

    /// <summary>
    /// Gets the configured repository registrations.
    /// </summary>
    public List<GitRepositoryRegistration> RepositoryRegistrations { get; set; } = [];

    /// <summary>
    /// Gets the configured credential registrations.
    /// </summary>
    public List<GitCredentialRegistration> CredentialRegistrations { get; set; } = [];

    /// <summary>
    /// Gets or sets the maximum raw request body size for built-in webhook provider bases, in bytes.
    /// Defaults to 1 MiB and must be greater than zero.
    /// </summary>
    public int MaxWebhookPayloadBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Gets or sets the GitHub webhook provider configuration.
    /// </summary>
    public GitHubWebhookOption GitHubWebhook { get; set; } = new();

    /// <summary>
    /// Gets or sets the GitLab webhook provider configuration.
    /// </summary>
    public GitLabWebhookOption GitLabWebhook { get; set; } = new();

    /// <summary>
    /// Replaces the enabled synchronization triggers.
    /// </summary>
    public void SetEnabledSyncTriggers(params GitSyncTrigger[] triggers)
    {
        EnabledSyncTriggers = triggers?
            .Distinct()
            .ToHashSet()
            ?? [];
    }

    /// <summary>
    /// Determines whether the specified synchronization trigger is enabled.
    /// </summary>
    public bool IsSyncTriggerEnabled(GitSyncTrigger trigger)
    {
        return EnabledSyncTriggers.Contains(trigger);
    }
}
