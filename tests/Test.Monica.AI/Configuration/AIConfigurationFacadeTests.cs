using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Abstractions;
using Monica.Core.Configuration;
using Monica.Core.Identity;
using Monica.Modules;
using Monica.AI.Facades;
using Monica.Testing.Authorization;
using System.Text.Json;
using AwesomeAssertions;
using Monica.AI.Abstractions;
using Monica.AI.Configuration.Facades;
using Monica.AI.Configuration.Models;
using Monica.AI.Configuration.Services;
using Monica.AI.Providers;
using Monica.AI.Services;
using Monica.AI.Models;
using NSubstitute;
using Monica.Core.Results;
using Test.Monica.AI.Support;

namespace Test.Monica.AI.Configuration;

public sealed class AIConfigurationFacadeTests
{
    [Fact]
    public async Task GetAsync_WhenManagementIsRevoked_ShouldProjectSafeProviderMetadataWithoutChangingTheCache()
    {
        using var workspace = await ConfigurationTestWorkspace.OpenAsync();
        var ct = TestContext.Current.CancellationToken;
        var configuration = workspace.CreateService();
        const string secret = "private-operator-value";
        var factory = Substitute.For<IAIProviderFactory>();
        factory.GetAllProviderInfos().Returns([new AIProviderInfo
        {
            ProviderId = "one", DisplayName = "Example", ProviderType = "provider",
            Metadata = new Dictionary<string, string> { ["custom"] = secret },
            ConfigurationErrors = [secret], SystemPrompt = secret
        }]);
        var manage = true;
        var authorization = TestPermissions.Create(name => name == AIPermissions.View || manage);
        var facade = new AIConfigurationFacade(authorization, configuration, factory, workspace.Catalog, workspace.Editor);
        var settings = Provider("one") with { SystemPrompt = secret, Organization = secret };
        (await facade.UpsertProviderAsync(settings, "private-api-key", false, workspace.Revision(0), ct)).Status.Should().Be(ResultStatus.Ok);
        manage = false;
        var read = await facade.GetAsync(ct);
        read.Data!.Providers.Single().Configuration.ProviderId.Should().Be("one");
        JsonSerializer.Serialize(read.Data).Should().NotContain(secret).And.NotContain("private-api-key");
        var providers = await new ProviderFacade(authorization, factory).GetProvidersAsync();
        providers.Data!.Single().DisplayName.Should().Be("Example");
        JsonSerializer.Serialize(providers.Data).Should().NotContain(secret);
        (await facade.RemoveProviderAsync("one", workspace.Revision(1), ct)).Status.Should().Be(ResultStatus.Forbidden);
        manage = true;
        (await facade.GetAsync(ct)).Data!.Providers.Single().Configuration.SystemPrompt.Should().Be(secret);
    }

    [Fact]
    public async Task ManagedProvider_WhenModelChanges_ShouldKeepTheProtectedKeyAndAttributeBothEdits()
    {
        using var workspace = await ConfigurationTestWorkspace.OpenAsync();
        var ct = TestContext.Current.CancellationToken;
        var facade = workspace.Services.GetRequiredService<AIConfigurationFacade>();
        var callers = workspace.Services.GetRequiredService<CallerPrincipalScope>();
        var store = workspace.Services.GetRequiredService<IConfigurationStore>();
        var initial = (await facade.GetAsync(ct)).Data!.EditRevision!;
        initial.DefinitionKey.Should().Be("Monica.AI.Providers");
        using (callers.Use(new ClaimsPrincipal(new ClaimsIdentity([new Claim("uid", "alice")], "test"))))
        {
            var saved = await facade.UpsertProviderAsync(Provider("one"), "saved-key", false, initial, ct);
            saved.Status.Should().Be(ResultStatus.Ok);
            (await store.GetAsync(initial.DefinitionKey, ct))!.LastModifierId.Should().Be("alice");
        }
        var protectedKey = workspace.Active.KeyOverrides.Single().ProtectedApiKey;
        protectedKey.Should().NotBeNullOrEmpty().And.NotBe("saved-key");
        var observed = (await facade.GetAsync(ct)).Data!;
        var changed = observed.Providers.Single().Configuration with
        {
            Models = [new AIModelConfiguration { ModelName = "other", ReasoningLevels = [new() { Id = "high", ProviderValue = "high" }] }]
        };
        using (callers.Use(new ClaimsPrincipal(new ClaimsIdentity([new Claim("uid", "bob")], "test"))))
        {
            var saved = await facade.UpsertProviderAsync(changed, null, false, observed.EditRevision!, ct);
            saved.Status.Should().Be(ResultStatus.Ok);
            saved.Data!.Providers.Single().HasApiKey.Should().BeTrue();
            (await store.GetAsync(initial.DefinitionKey, ct))!.LastModifierId.Should().Be("bob");
        }
        workspace.Active.KeyOverrides.Single().ProtectedApiKey.Should().Be(protectedKey);
        await workspace.RestartAsync();
        var provider = workspace.CreateService().Resolve().Providers.Single();
        provider.ApiKey.Should().Be("saved-key");
        provider.Configuration.Models.Single().ReasoningLevels.Single().Id.Should().Be("high");
    }

    [Fact]
    public async Task GetAsync_WithoutEditorOrConfigurationAccess_ShouldKeepTheCatalogReadOnly()
    {
        using var workspace = new ConfigurationTestWorkspace();
        var service = workspace.CreateService();
        var factory = Substitute.For<IAIProviderFactory>();
        var denied = Substitute.For<IOptionsEditor<OptionsAIProviders>>();
        denied.ReadAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<OptionsDocument<OptionsAIProviders>>(new UnauthorizedAccessException()));
        foreach (var editor in new[] { null, denied })
        {
            var facade = new AIConfigurationFacade(TestPermissions.AllowAll(), service, factory, workspace.Catalog, editor);
            var catalog = await facade.GetAsync(TestContext.Current.CancellationToken);
            catalog.Status.Should().Be(ResultStatus.Ok);
            catalog.Data!.EditRevision.Should().BeNull();
        }
    }

    [Fact]
    public async Task ManagedProvider_WhenCanceledBeforeWrite_ShouldNotCreateAnOverride()
    {
        using var workspace = await ConfigurationTestWorkspace.OpenAsync();
        var facade = workspace.Services.GetRequiredService<AIConfigurationFacade>();
        var ct = TestContext.Current.CancellationToken;
        var observed = (await facade.GetAsync(ct)).Data!.EditRevision!;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            facade.UpsertProviderAsync(Provider("one"), "test-key", false, observed, cancel.Token));
        (await workspace.Editor.ReadAsync(ct)).Revision.Should().Be(observed);
        workspace.Active.Providers.Should().BeEmpty();
    }

    [Fact]
    public async Task UpsertProviderAsync_WhenKeyIsSaved_ShouldProtectDiskAndRestoreAfterRestart()
    {
        using var workspace = await ConfigurationTestWorkspace.OpenAsync();
        var configuration = workspace.CreateService();
        using var registry = new AIProviderRegistry([], configuration, workspace.Catalog);
        var facade = new AIConfigurationFacade(TestPermissions.AllowAll(), configuration, registry, workspace.Catalog, workspace.Editor);

        var result = await facade.UpsertProviderAsync(Provider("one") with { OpenAIProtocolProfile = OpenAIProtocolProfile.DeepSeek },
            "test-super-secret", false, workspace.Revision(0), TestContext.Current.CancellationToken);

        result.Status.Should().Be(ResultStatus.Ok);
        result.Message.Should().BeNull();
        result.Data.Should().NotBeNull();
        result.Data!.Revision.Should().Be(1);
        result.Data.Providers.Should().ContainSingle().Which.HasApiKey.Should().BeTrue();
        JsonSerializer.Serialize(result.Data).Should().NotContain("test-super-secret").And.NotContain("ProtectedApiKey");
        foreach (var file in Directory.GetFiles(workspace.RootPath, "*.json", SearchOption.AllDirectories))
            File.ReadAllText(file).Should().NotContain("test-super-secret");
        await workspace.RestartAsync();

        var restarted = workspace.CreateService();
        restarted.Resolve().Providers.Should().ContainSingle().Which.ApiKey.Should().Be("test-super-secret");
        restarted.GetSnapshot().Providers.Single().Configuration.Models.Single().ModelName.Should().Be("custom-model");
        restarted.GetSnapshot().Providers.Single().Configuration.OpenAIProtocolProfile.Should().Be(OpenAIProtocolProfile.DeepSeek);
    }

    [Fact]
    public async Task UpsertProviderAsync_WhenConcurrentRevisionIsStale_ShouldRejectAndPreserveWinner()
    {
        using var workspace = await ConfigurationTestWorkspace.OpenAsync();
        var first = workspace.CreateService();
        var second = workspace.CreateService();
        using var registry = new AIProviderRegistry([], second, workspace.Catalog);
        var facade = new AIConfigurationFacade(TestPermissions.AllowAll(), second, registry, workspace.Catalog, workspace.Editor);
        await first.UpsertAsync(workspace.Editor, Provider("winner"), "key", false, workspace.Revision(0), TestContext.Current.CancellationToken);

        var result = await facade.UpsertProviderAsync(Provider("stale"), "key", false, workspace.Revision(0), TestContext.Current.CancellationToken);

        result.Status.Should().NotBe(ResultStatus.Ok);
        result.Message.Should().Contain("Reload settings");
        result.Data.Should().BeNull();
        workspace.Active.Providers.Single().ProviderId.Should().Be("winner");
        second.GetSnapshot().Revision.Should().Be(1);
    }

    [Fact]
    public async Task ResetProviderAsync_WhenCodeDefaultIsOverridden_ShouldRestoreConfigurationAndCodeKey()
    {
        using var workspace = await ConfigurationTestWorkspace.OpenAsync();
        var definition = new AIProviderDefinition(EAIProviderType.OpenAI, new OpenAIProviderOptions
        {
            ProviderId = "code", ApiKey = "code-key", SupportedModels = ["gpt-4o"], SystemPrompt = "code prompt"
        });
        var configuration = workspace.CreateService(definition);
        using var registry = new AIProviderRegistry([], configuration, workspace.Catalog);
        var facade = new AIConfigurationFacade(TestPermissions.AllowAll(), configuration, registry, workspace.Catalog, workspace.Editor);
        await facade.UpsertProviderAsync(Provider("code") with { Enabled = false }, "override-key", false, workspace.Revision(0), TestContext.Current.CancellationToken);

        var result = await facade.ResetProviderAsync("code", workspace.Revision(1), TestContext.Current.CancellationToken);

        result.Status.Should().Be(ResultStatus.Ok);
        result.Message.Should().BeNull();
        var provider = result.Data!.Providers.Single();
        provider.IsCodeDefined.Should().BeTrue();
        provider.HasOverride.Should().BeFalse();
        provider.Configuration.Enabled.Should().BeTrue();
        provider.Configuration.SystemPrompt.Should().Be("code prompt");
        configuration.Resolve().Providers.Single().ApiKey.Should().Be("code-key");
    }

    [Fact]
    public async Task UpsertProviderAsync_WhenKeyIsExplicitlyCleared_ShouldNotFallBackToCodeKey()
    {
        using var workspace = await ConfigurationTestWorkspace.OpenAsync();
        var configuration = workspace.CreateService(new AIProviderDefinition(EAIProviderType.OpenAI, new OpenAIProviderOptions
        {
            ProviderId = "code", ApiKey = "code-key", SupportedModels = ["gpt-4o"]
        }));
        var result = await configuration.UpsertAsync(workspace.Editor, Provider("code"), null, true, workspace.Revision(0), TestContext.Current.CancellationToken);

        result.Providers.Single().HasApiKey.Should().BeFalse();
        configuration.Resolve().Providers.Single().ApiKey.Should().BeNull();
    }

    [Fact]
    public async Task UpsertProviderAsync_WhenSameModelIdHasDifferentProviders_ShouldKeepMetadataIsolated()
    {
        using var workspace = await ConfigurationTestWorkspace.OpenAsync();
        var configuration = workspace.CreateService();
        await configuration.UpsertAsync(workspace.Editor, Provider("small") with
        {
            Models = [new AIModelConfiguration { ModelName = "same-model", ContextWindow = 32000, SupportsImage = false }]
        }, "key", false, workspace.Revision(0), TestContext.Current.CancellationToken);
        await configuration.UpsertAsync(workspace.Editor, Provider("large") with
        {
            Models = [new AIModelConfiguration { ModelName = "same-model", ContextWindow = 128000, SupportsImage = true }]
        }, "key", false, workspace.Revision(1), TestContext.Current.CancellationToken);
        using var registry = new AIProviderRegistry([], configuration, workspace.Catalog);

        var small = registry.GetProviderInfo("small")!.SupportedModels!.OfType<LLMModelInfo>().Single();
        var large = registry.GetProviderInfo("large")!.SupportedModels!.OfType<LLMModelInfo>().Single();

        small.ContextWindow.Should().Be(32000);
        small.SupportsImage.Should().BeFalse();
        large.ContextWindow.Should().Be(128000);
        large.SupportsImage.Should().BeTrue();
        large.SupportsTools.Should().BeNull();
    }

    [Fact]
    public async Task UpsertProviderAsync_WhenNewDefaultIsSelected_ShouldAtomicallyClearInheritedDefault()
    {
        using var workspace = await ConfigurationTestWorkspace.OpenAsync();
        var configuration = workspace.CreateService(new AIProviderDefinition(EAIProviderType.OpenAI, new OpenAIProviderOptions
        {
            ProviderId = "code", ApiKey = "code-key", SupportedModels = ["gpt-4o"], IsDefault = true
        }));

        var result = await configuration.UpsertAsync(workspace.Editor, Provider("selected") with { IsDefault = true }, "key", false, workspace.Revision(0), TestContext.Current.CancellationToken);

        result.Providers.Count(static provider => provider.Configuration.IsDefault).Should().Be(1);
        result.Providers.Single(static provider => provider.Configuration.ProviderId == "selected").Configuration.IsDefault.Should().BeTrue();
        configuration.Resolve().Providers.Single(static provider => provider.Configuration.ProviderId == "code").ApiKey.Should().Be("code-key");
    }

    [Fact]
    public async Task UpsertProviderAsync_WhenEndpointContainsCredential_ShouldRejectWithoutPersisting()
    {
        using var workspace = await ConfigurationTestWorkspace.OpenAsync();
        var configuration = workspace.CreateService();
        using var registry = new AIProviderRegistry([], configuration, workspace.Catalog);
        var facade = new AIConfigurationFacade(TestPermissions.AllowAll(), configuration, registry, workspace.Catalog, workspace.Editor);

        var result = await facade.UpsertProviderAsync(Provider("unsafe") with
        {
            BaseUrl = "https://user:embedded-secret@example.test/v1"
        }, "key", false, workspace.Revision(0), TestContext.Current.CancellationToken);

        result.Status.Should().NotBe(ResultStatus.Ok);
        result.Message.Should().NotContain("embedded-secret");
        (await workspace.Editor.ReadAsync(TestContext.Current.CancellationToken)).Revision.Should().Be(workspace.Revision(0));
    }

    internal static AIProviderConfiguration Provider(string id) => new()
    {
        ProviderId = id, ProviderType = EAIProviderType.OpenAI, BaseUrl = "https://example.test/v1",
        Models = [new AIModelConfiguration { ModelName = "custom-model" }]
    };

    [Fact]
    public async Task DiscoverModelsAsync_WhenEndpointProvidesEvidence_ShouldFillUnknownsAndRespectOverrides()
    {
        using var workspace = await ConfigurationTestWorkspace.OpenAsync();
        workspace.Catalog.AddModel(new LLMModelInfo { ModelName = "gpt-4o", ContextWindow = 65536, SupportsImage = true });
        var configuration = workspace.CreateService();
        await configuration.UpsertAsync(workspace.Editor, Provider("provider") with
        {
            Models = [new AIModelConfiguration { ModelName = "custom-model", SupportsImage = false, ContextWindow = 64000 }]
        }, "key", false, workspace.Revision(0), TestContext.Current.CancellationToken);
        var remote = Substitute.For<IAIProvider>();
        remote.FetchRemoteModelsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<AIRemoteModelInfo>>([
            new AIRemoteModelInfo
            {
                ModelId = "custom-model",
                Configuration = new AIModelConfiguration
                {
                    ModelName = "custom-model", SupportsImage = true, SupportsDocuments = true,
                    ContextWindow = 200000, MaxOutputTokens = 32000
                }
            },
            new AIRemoteModelInfo { ModelId = "gpt-4o" }
        ]));
        var lease = Substitute.For<IAIProviderLease>();
        lease.Provider.Returns(remote);
        var providers = Substitute.For<IAIProviderFactory>();
        providers.AcquireProvider("provider").Returns(lease);
        var facade = new AIConfigurationFacade(TestPermissions.AllowAll(), configuration, providers, workspace.Catalog, workspace.Editor);

        var result = await facade.DiscoverModelsAsync("provider", TestContext.Current.CancellationToken);

        result.Status.Should().Be(ResultStatus.Ok);
        result.Message.Should().BeNull();
        var configured = result.Data!.Single(static model => model.ModelName == "custom-model");
        configured.SupportsImage.Should().BeFalse();
        configured.SupportsDocuments.Should().BeTrue();
        configured.ContextWindow.Should().Be(64000);
        configured.MaxOutputTokens.Should().Be(32000);
        result.Data!.Single(static model => model.ModelName == "gpt-4o").SupportsImage.Should().BeNull();
        result.Data!.Single(static model => model.ModelName == "gpt-4o").ContextWindow.Should().BeNull();
        (await workspace.Editor.ReadAsync(TestContext.Current.CancellationToken)).Revision.Should().Be(workspace.Revision(1));
        lease.Received(1).Dispose();
    }

    [Fact]
    public async Task UpsertProviderAsync_WhenOpenAIFixedBudgetIsConfigured_ShouldRejectUnsupportedMapping()
    {
        using var workspace = await ConfigurationTestWorkspace.OpenAsync();
        var configuration = workspace.CreateService();
        using var registry = new AIProviderRegistry([], configuration, workspace.Catalog);
        var facade = new AIConfigurationFacade(TestPermissions.AllowAll(), configuration, registry, workspace.Catalog, workspace.Editor);
        var provider = Provider("provider") with
        {
            Models = [new AIModelConfiguration
            {
                ModelName = "custom-model",
                ReasoningLevels = [new AIReasoningLevel { Id = "high", BudgetTokens = 8192 }]
            }]
        };

        var result = await facade.UpsertProviderAsync(provider, "key", false, workspace.Revision(0), TestContext.Current.CancellationToken);

        result.Status.Should().NotBe(ResultStatus.Ok);
        result.Message.Should().Contain("no standard thinking-token budget");
        result.Data.Should().BeNull();
        (await workspace.Editor.ReadAsync(TestContext.Current.CancellationToken)).Revision.Should().Be(workspace.Revision(0));
    }
}
