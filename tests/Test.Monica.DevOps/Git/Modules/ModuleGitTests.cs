using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Diagnostics.Facades;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Models;
using Monica.Core.Results;
using Monica.DevOps.Git.Abstractions;
using Monica.DevOps.Git.Models;
using Monica.DevOps.Git.Providers;
using Monica.DevOps.Git.Services.Support;
using Monica.Modules;
using Monica.Testing.Hosting;
using Test.Monica.DevOps.Git.Support;
using Xunit;

namespace Test.Monica.DevOps.Git.Modules;

public sealed class ModuleGitTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task AddGit_WhenGitHubWebhookProviderIsRegisteredWithoutASecret_ShouldFailComposition(string? secret)
    {
        var factory = CreateFactory(git => git.UseGitHubWebhookProvider(options => options.Secret = secret));

        await AssertCompositionFailureAsync(factory, "GitHubWebhook.Secret", "non-blank", "UseGitHubWebhookProvider");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    [InlineData(" token")]
    [InlineData("token ")]
    [InlineData("bad\r\ntoken")]
    [InlineData("bad\ttoken")]
    [InlineData("token\u007f")]
    [InlineData("tok\u00e9n")]
    public async Task AddGit_WhenGitLabWebhookProviderIsRegisteredWithAnInvalidToken_ShouldFailComposition(string? token)
    {
        var factory = CreateFactory(git => git.UseGitLabWebhookProvider(options => options.Token = token));

        await AssertCompositionFailureAsync(factory, "GitLabWebhook.Token", "printable US-ASCII", "UseGitLabWebhookProvider");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddGit_WhenOnlyOneBuiltInWebhookProviderIsRegistered_ShouldRequireOnlyItsCredential(bool gitHub)
    {
        var factory = CreateFactory(git =>
        {
            if (gitHub)
            {
                git.UseGitHubWebhookProvider(options => options.Secret = GitWebhookTestRequests.GitHubSecret);
            }
            else
            {
                git.UseGitLabWebhookProvider(options => options.Token = "gitlab token with internal spaces");
            }
        });

        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        var route = Assert.Single(GetRoutes(application).Values);
        Assert.Equal(gitHub ? "github" : "gitlab", route.RouteSegment);
        var provider = application.Services.GetRequiredKeyedService<IGitWebhookProvider>(route.ServiceKey);
        Assert.IsType(gitHub ? typeof(GitHubWebhookProvider) : typeof(GitLabWebhookProvider), provider);
        Assert.Empty(application.Services.GetServices<IGitWebhookProvider>());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AddGit_WhenDerivedProviderIsRegisteredWithoutItsCredential_ShouldFailComposition(
        bool gitHub, bool explicitRoute)
    {
        var factory = CreateFactory(git => RegisterDerivedProvider(git, gitHub, explicitRoute));

        await AssertCompositionFailureAsync(factory, gitHub ? "GitHubWebhook.Secret" : "GitLabWebhook.Token");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AddGit_WhenDerivedProviderUsesReplacementOptions_ShouldRegisterTheFinalRouteAndCredential(
        bool gitHub, bool explicitRoute)
    {
        var factory = CreateFactory(git =>
        {
            RegisterDerivedProvider(git, gitHub, explicitRoute);
            git.Configure(options =>
            {
                if (gitHub)
                {
                    options.GitHubWebhook = new GitHubWebhookOption
                    {
                        RouteSegment = "final-options",
                        Secret = GitWebhookTestRequests.GitHubSecret
                    };
                }
                else
                {
                    options.GitLabWebhook = new GitLabWebhookOption
                    {
                        RouteSegment = "final-options",
                        Token = GitWebhookTestRequests.GitLabToken
                    };
                }
            });
        });

        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        var route = Assert.Single(GetRoutes(application).Values);
        Assert.Equal(explicitRoute ? "explicit" : "final-options", route.RouteSegment);
        var provider = application.Services.GetRequiredKeyedService<IGitWebhookProvider>(route.ServiceKey);
        Assert.IsType(gitHub ? typeof(DerivedGitHubWebhookProvider) : typeof(DerivedGitLabWebhookProvider), provider);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddGit_WhenOptionReplacementRemovesARequiredCredential_ShouldFailComposition(bool gitHub)
    {
        var factory = CreateFactory(git =>
        {
            if (gitHub)
            {
                git.UseGitHubWebhookProvider(options => options.Secret = GitWebhookTestRequests.GitHubSecret)
                    .Configure(options => options.GitHubWebhook = new GitHubWebhookOption());
            }
            else
            {
                git.UseGitLabWebhookProvider(options => options.Token = GitWebhookTestRequests.GitLabToken)
                    .Configure(options => options.GitLabWebhook = new GitLabWebhookOption());
            }
        });

        await AssertCompositionFailureAsync(factory, gitHub ? "GitHubWebhook.Secret" : "GitLabWebhook.Token");
    }

    [Fact]
    public async Task AddGit_WhenNoWebhookProviderIsRegistered_ShouldStartWithoutCredentials()
    {
        await using var application = await CreateFactory(_ => { }).CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(GetRoutes(application));
        var options = application.Services.GetRequiredService<IOptions<ModuleGitOption>>().Value;
        Assert.Equal(1024 * 1024, options.MaxWebhookPayloadBytes);
        Assert.Null(options.GitHubWebhook.Secret);
        Assert.Null(options.GitLabWebhook.Token);
    }

    [Fact]
    public async Task AddGit_WhenCustomProviderIsRegistered_ShouldStartWithoutBuiltInCredentials()
    {
        var factory = CreateFactory(git => git.AddWebhookProvider<RecordingWebhookProvider>("Custom_1.v2-Webhook"));

        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        var route = Assert.Single(GetRoutes(application).Values);
        Assert.Equal("Custom_1.v2-Webhook", route.RouteSegment);
        Assert.IsType<RecordingWebhookProvider>(application.Services.GetRequiredKeyedService<IGitWebhookProvider>(route.ServiceKey));
    }

    [Fact]
    public async Task AddGit_WhenDifferentProvidersShareACaseInsensitiveRoute_ShouldFailComposition()
    {
        var factory = CreateFactory(git => git
            .AddWebhookProvider<RecordingWebhookProvider>("custom")
            .AddWebhookProvider<UnexpectedWebhookProvider>("CUSTOM"));

        await AssertCompositionFailureAsync(factory, "route 'CUSTOM'", nameof(RecordingWebhookProvider), nameof(UnexpectedWebhookProvider));
    }

    [Fact]
    public async Task AddGit_WhenSameRouteAndProviderTypeAreRegisteredRepeatedly_ShouldBeIdempotent()
    {
        var factory = CreateFactory(git => git
            .AddWebhookProvider<RecordingWebhookProvider>("custom")
            .AddWebhookProvider<RecordingWebhookProvider>("CUSTOM")
            .AddWebhookProvider<RecordingWebhookProvider>("alternate"));

        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        var routes = GetRoutes(application);
        Assert.Equal(2, routes.Count);
        Assert.Equal("custom", routes["CUSTOM"].RouteSegment);
        var provider = Assert.Single(application.Services.GetKeyedServices<IGitWebhookProvider>(routes["custom"].ServiceKey));
        Assert.Same(provider, application.Services.GetRequiredKeyedService<IGitWebhookProvider>(routes["alternate"].ServiceKey));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" leading")]
    [InlineData("trailing ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a?b")]
    [InlineData("a#b")]
    [InlineData("a%20b")]
    [InlineData("a b")]
    [InlineData("a\u00e9b")]
    [InlineData(null)]
    public async Task AddGit_WhenExplicitRouteSegmentIsInvalid_ShouldFailComposition(string? routeSegment)
    {
        var factory = CreateFactory(git => git.AddWebhookProvider<RecordingWebhookProvider>(routeSegment!));

        await AssertCompositionFailureAsync(factory, "Git webhook route segment", "ASCII");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddGit_WhenBuiltInProviderRouteIsInvalid_ShouldFailComposition(bool gitHub)
    {
        var factory = CreateFactory(git =>
        {
            if (gitHub)
            {
                git.UseGitHubWebhookProvider(options =>
                {
                    options.Secret = GitWebhookTestRequests.GitHubSecret;
                    options.RouteSegment = "bad/route";
                });
            }
            else
            {
                git.UseGitLabWebhookProvider(options =>
                {
                    options.Token = GitWebhookTestRequests.GitLabToken;
                    options.RouteSegment = "bad/route";
                });
            }
        });

        await AssertCompositionFailureAsync(factory, "Git webhook route segment");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddGit_WhenUnkeyedProviderIsRegisteredDuringComposition_ShouldRejectIt(bool beforeMonica)
    {
        var factory = beforeMonica
            ? CreateFactory(_ => { }, builder => builder.Services.AddSingleton<IGitWebhookProvider, UnexpectedWebhookProvider>())
            : CreateFactory(git => git.PostConfigureServices(context =>
                context.Composition.OnServicesFinalized(services =>
                    services.AddSingleton<IGitWebhookProvider, UnexpectedWebhookProvider>())));

        await AssertCompositionFailureAsync(factory, "Unkeyed IGitWebhookProvider", "ModuleGit", "AddWebhookProvider");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task AddGit_WhenMaximumPayloadBytesIsNotPositive_ShouldFailOptionValidation(int maxBytes)
    {
        var factory = CreateFactory(git => git.Configure(options => options.MaxWebhookPayloadBytes = maxBytes));

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => StartApplicationAsync(factory));
        Assert.Contains("MaxWebhookPayloadBytes", Assert.IsType<InvalidOperationException>(failure.InnerException).Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddGit_WhenWebhookOptionIsNull_ShouldFailOptionValidation(bool gitHub)
    {
        var factory = CreateFactory(git => git.Configure(options =>
        {
            if (gitHub) options.GitHubWebhook = null!;
            else options.GitLabWebhook = null!;
        }));

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => StartApplicationAsync(factory));
        Assert.Contains(gitHub ? "GitHubWebhook" : "GitLabWebhook",
            Assert.IsType<InvalidOperationException>(failure.InnerException).Message);
    }

    [Fact]
    public async Task GetModuleOptions_WhenWebhookCredentialsAreConfigured_ShouldRedactBoth()
    {
        var factory = CreateFactory(git => git
            .UseGitHubWebhookProvider(options => options.Secret = GitWebhookTestRequests.GitHubSecret)
            .UseGitLabWebhookProvider(options => options.Token = GitWebhookTestRequests.GitLabToken));
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        using var diagnosticsScope = application.Services.CreateScope();
        var result = await diagnosticsScope.ServiceProvider.GetRequiredService<ModuleDiagnosticsFacade>().GetModuleOptionsAsync(ModuleKey.FromModuleType(typeof(ModuleGit)));

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.NotNull(result.Data);
        var github = Assert.Single(result.Data.Entries, entry => entry.Name == "GitHubWebhook");
        var gitlab = Assert.Single(result.Data.Entries, entry => entry.Name == "GitLabWebhook");
        var secret = Assert.Single(github.Children, entry => entry.Name == "Secret");
        var token = Assert.Single(gitlab.Children, entry => entry.Name == "Token");
        Assert.All(new[] { secret, token }, entry =>
        {
            Assert.True(entry.IsSensitive);
            Assert.True(entry.IsPresent);
            Assert.Equal(ModuleOptionDiagnosticValueKind.Presence, entry.Kind);
            Assert.Null(entry.Value);
        });
        var json = JsonSerializer.Serialize(result.Data);
        Assert.DoesNotContain(GitWebhookTestRequests.GitHubSecret, json);
        Assert.DoesNotContain(GitWebhookTestRequests.GitLabToken, json);
    }

    [Fact]
    public async Task AddGit_WhenTwoHostsRegisterDifferentRoutes_ShouldKeepRouteTablesAndSingletonsSeparate()
    {
        await using var first = await CreateFactory(git => git.AddWebhookProvider<RecordingWebhookProvider>("first"))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
        await using var second = await CreateFactory(git => git.AddWebhookProvider<RecordingWebhookProvider>("second"))
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        var firstRoute = Assert.Single(GetRoutes(first).Values);
        var secondRoute = Assert.Single(GetRoutes(second).Values);
        Assert.Equal("first", firstRoute.RouteSegment);
        Assert.Equal("second", secondRoute.RouteSegment);
        Assert.NotSame(first.Services.GetRequiredKeyedService<IGitWebhookProvider>(firstRoute.ServiceKey),
            second.Services.GetRequiredKeyedService<IGitWebhookProvider>(secondRoute.ServiceKey));
    }

    private static void RegisterDerivedProvider(ModuleRegistration<ModuleGit, ModuleGitOption> git, bool gitHub, bool explicitRoute)
    {
        if (gitHub)
        {
            if (explicitRoute) git.AddWebhookProvider<DerivedGitHubWebhookProvider>("explicit");
            else git.UseGitHubWebhookProvider<DerivedGitHubWebhookProvider>();
        }
        else
        {
            if (explicitRoute) git.AddWebhookProvider<DerivedGitLabWebhookProvider>("explicit");
            else git.UseGitLabWebhookProvider<DerivedGitLabWebhookProvider>();
        }
    }

    private static IReadOnlyDictionary<string, RegisteredWebhookRoute> GetRoutes(MonicaTestApplication application) =>
        application.Services.GetRequiredService<GitWebhookRouteTable>().Routes;

    private static async Task AssertCompositionFailureAsync(GitApplicationFactory factory, params string[] messageFragments)
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => StartApplicationAsync(factory));
        foreach (var fragment in messageFragments)
        {
            Assert.Contains(fragment, failure.Message);
        }
    }

    private static async Task StartApplicationAsync(GitApplicationFactory factory)
    {
        await using var application = await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);
    }

    private static GitApplicationFactory CreateFactory(
        Action<ModuleRegistration<ModuleGit, ModuleGitOption>> configure, Action<WebApplicationBuilder>? configureHost = null) =>
        new(configure, configureHost);

    private sealed class GitApplicationFactory(
        Action<ModuleRegistration<ModuleGit, ModuleGitOption>> configure,
        Action<WebApplicationBuilder>? configureHost) : MonicaTestApplicationFactory<ModuleGitTests>
    {
        protected override void ConfigureHost(WebApplicationBuilder builder) => configureHost?.Invoke(builder);

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.For(ModuleSystemPermissions.View).AllowAnonymous());
            builder.AddModuleSystem();
            configure(builder.AddGit().UseSyncTriggers(GitSyncTrigger.Manual));
        }
    }
}
