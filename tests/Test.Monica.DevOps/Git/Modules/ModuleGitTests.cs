using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Modularity.Abstractions;
using Monica.DevOps.Git.Abstractions;
using Monica.DevOps.Git.Models;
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
    public async Task AddGit_WhenGitHubWebhookProviderIsEnabledWithoutASecret_ShouldFailCompositionWithGuidance(
        string? secret)
    {
        var factory = CreateFactory(git => git.UseGitHubWebhookProvider(options => options.Secret = secret!));

        var act = () => factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        var failure = await act.Should().ThrowAsync<Exception>();
        failure.WithInnerException<InvalidOperationException>()
            .WithMessage("*GitHubWebhook.Secret*non-blank*built-in GitHub webhook provider*UseGitHubWebhookProvider*");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task AddGit_WhenGitLabWebhookProviderIsEnabledWithoutAToken_ShouldFailCompositionWithGuidance(
        string? token)
    {
        var factory = CreateFactory(git => git.UseGitLabWebhookProvider(options => options.Token = token!));

        var act = () => factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        var failure = await act.Should().ThrowAsync<Exception>();
        failure.WithInnerException<InvalidOperationException>()
            .WithMessage("*GitLabWebhook.Token*non-blank*built-in GitLab webhook provider*UseGitLabWebhookProvider*");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddGit_WhenOnlyOneBuiltInWebhookProviderIsEnabled_ShouldRequireOnlyItsSecret(bool gitHub)
    {
        var factory = CreateFactory(git =>
        {
            if (gitHub)
            {
                git.UseGitHubWebhookProvider(options => options.Secret = GitWebhookTestRequests.GitHubSecret);
            }
            else
            {
                git.UseGitLabWebhookProvider(options => options.Token = GitWebhookTestRequests.GitLabToken);
            }
        });

        await using var application = await factory.CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        var provider = Assert.Single(application.Services.GetServices<IGitWebhookProvider>());
        Assert.Equal(gitHub ? "github" : "gitlab", provider.RouteSegment);
    }

    [Fact]
    public async Task AddGit_WhenNoWebhookProviderIsEnabled_ShouldStartWithoutSecrets()
    {
        await using var application = await CreateFactory(_ => { }).CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(application.Services.GetServices<IGitWebhookProvider>());
    }

    [Fact]
    public async Task AddGit_WhenSecretIsContributedAfterTheProviderIsEnabled_ShouldStart()
    {
        var factory = CreateFactory(git => git.UseGitHubWebhookProvider()
            .Configure(options => options.GitHubWebhook.Secret = GitWebhookTestRequests.GitHubSecret));

        await using var application = await factory.CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Single(application.Services.GetServices<IGitWebhookProvider>());
    }

    [Fact]
    public async Task AddGit_WhenACustomWebhookProviderIsRegistered_ShouldStartWithoutBuiltInSecrets()
    {
        var factory = CreateFactory(git => git.AddWebhookProvider<RecordingWebhookProvider>());

        await using var application = await factory.CreateAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.IsType<RecordingWebhookProvider>(Assert.Single(application.Services.GetServices<IGitWebhookProvider>()));
    }

    private static GitApplicationFactory CreateFactory(
        Action<ModuleRegistration<ModuleGit, ModuleGitOption>> configure) => new(configure);

    private sealed class GitApplicationFactory(Action<ModuleRegistration<ModuleGit, ModuleGitOption>> configure)
        : MonicaTestApplicationFactory<ModuleGitTests>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder) => configure(builder.AddGit()
            .UseSyncTriggers(GitSyncTrigger.Webhook));
    }
}
