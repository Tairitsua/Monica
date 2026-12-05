using Monica.DevOps.K8S.Models;
using Monica.DevOps.K8S.State;
using Test.Monica.DevOps.K8S.Support;
using Xunit;

namespace Test.Monica.DevOps.K8S.State;

public sealed class K8SRuntimeConfigVisitControllerTests
{
    private const string STORED_PASSWORD = "fixture-secret";

    [Fact]
    public async Task Load_WhenPasswordIsStored_ShouldKeepItOutOfTheDraft()
    {
        var fixture = new K8SStateFixture();
        await using var visit = new K8SRuntimeConfigVisitController(fixture.Facade, () => Task.CompletedTask);

        await visit.LoadAsync();

        Assert.Null(visit.Draft!.Password);
        Assert.False(visit.Draft.ClearPassword);
        Assert.True(visit.HasPassword);
        Assert.False(visit.IsDirty);
    }

    [Fact]
    public async Task Save_WhenDraftChanges_ShouldNormalizeStoreWithoutConnecting()
    {
        var fixture = new K8SStateFixture();
        await using var visit = new K8SRuntimeConfigVisitController(fixture.Facade, () => Task.CompletedTask);
        await visit.LoadAsync();
        visit.NamespaceScope = "alpha; ALPHA, beta";
        visit.NameKeywords = "api; API";
        visit.ShowPassword = true;

        await visit.SaveAsync();

        var config = fixture.Store.GetCurrent();
        Assert.Equal(new[] { "alpha", "beta" }, config.NamespaceScope);
        Assert.Equal("api", Assert.Single(config.SensitiveOperationNameRestrictions));
        Assert.Equal(STORED_PASSWORD, config.Password);
        Assert.Empty(fixture.Provider.Commands);
        Assert.True(visit.Saved);
        Assert.False(visit.IsDirty);
        Assert.False(visit.ShowPassword);
        Assert.True(visit.HasPassword);
    }

    [Fact]
    public async Task Save_WhenNewPasswordIsEntered_ShouldReplaceStoredPasswordAndDropItFromTheDraft()
    {
        var fixture = new K8SStateFixture();
        await using var visit = new K8SRuntimeConfigVisitController(fixture.Facade, () => Task.CompletedTask);
        await visit.LoadAsync();
        visit.Draft!.Password = "rotated-secret";

        Assert.Contains(K8SRuntimeConfigField.Password, visit.ChangedFields);

        await visit.SaveAsync();

        Assert.Equal("rotated-secret", fixture.Store.GetCurrent().Password);
        Assert.Null(visit.Draft!.Password);
        Assert.True(visit.HasPassword);
        Assert.False(visit.IsDirty);
        Assert.False(visit.ShowPassword);
        Assert.True(visit.Saved);
        Assert.Empty(fixture.Provider.Commands);
    }

    [Fact]
    public async Task Save_WhenClearPasswordIsChecked_ShouldClearStoredPassword()
    {
        var fixture = new K8SStateFixture();
        await using var visit = new K8SRuntimeConfigVisitController(fixture.Facade, () => Task.CompletedTask);
        await visit.LoadAsync();
        visit.Draft!.ClearPassword = true;

        Assert.Contains(K8SRuntimeConfigField.Password, visit.ChangedFields);

        await visit.SaveAsync();

        Assert.Empty(fixture.Store.GetCurrent().Password);
        Assert.False(visit.HasPassword);
        Assert.False(visit.Draft!.ClearPassword);
        Assert.False(visit.IsDirty);
        Assert.True(visit.Saved);
        Assert.Empty(fixture.Provider.Commands);
    }

    [Fact]
    public async Task Save_WhenPasswordWasRotatedElsewhere_ShouldKeepTheRotatedPassword()
    {
        var fixture = new K8SStateFixture();
        await using var visit = new K8SRuntimeConfigVisitController(fixture.Facade, () => Task.CompletedTask);
        await visit.LoadAsync();
        var rotated = fixture.Store.GetCurrent();
        rotated.Password = "rotated-elsewhere";
        fixture.Store.Update(rotated);
        visit.NameKeywords = "api";

        await visit.SaveAsync();

        var saved = fixture.Store.GetCurrent();
        Assert.Equal("rotated-elsewhere", saved.Password);
        Assert.Equal("api", Assert.Single(saved.SensitiveOperationNameRestrictions));
    }

    [Fact]
    public async Task Load_WhenDiscardReloadFails_ShouldKeepEnteredDraft()
    {
        var fixture = new K8SStateFixture();
        await using var visit = new K8SRuntimeConfigVisitController(fixture.Facade, () => Task.CompletedTask);
        await visit.LoadAsync();
        var draft = visit.Draft!;
        draft.ExecutionNode = "unsaved-node";
        visit.NameKeywords = "unsaved-keyword";
        fixture.Store.FailRead = true;

        await visit.LoadAsync();

        Assert.Same(draft, visit.Draft);
        Assert.Equal("unsaved-node", visit.Draft!.ExecutionNode);
        Assert.Equal("unsaved-keyword", visit.NameKeywords);
        Assert.True(visit.ReloadFailed);
        Assert.True(visit.IsDirty);
        Assert.NotNull(visit.Failure);
    }

    [Fact]
    public async Task Load_WhenDiscardSucceeds_ShouldAdoptCurrentSharedConfigAndRemask()
    {
        var fixture = new K8SStateFixture();
        await using var visit = new K8SRuntimeConfigVisitController(fixture.Facade, () => Task.CompletedTask);
        await visit.LoadAsync();
        visit.Draft!.ExecutionNode = "discarded-node";
        visit.ShowPassword = true;
        var changed = fixture.Store.GetCurrent();
        changed.ExecutionNode = "another-session-node";
        fixture.Store.Update(changed);

        await visit.LoadAsync();

        Assert.Equal("another-session-node", visit.Draft!.ExecutionNode);
        Assert.False(visit.IsDirty);
        Assert.False(visit.ShowPassword);
        Assert.Empty(fixture.Provider.Commands);
    }

    [Fact]
    public async Task Save_WhenValidationFails_ShouldRetainDraftAndStoredConfig()
    {
        var fixture = new K8SStateFixture();
        await using var visit = new K8SRuntimeConfigVisitController(fixture.Facade, () => Task.CompletedTask);
        await visit.LoadAsync();
        var originalNode = fixture.Store.GetCurrent().ExecutionNode;
        visit.Draft!.ExecutionNode = string.Empty;

        await visit.SaveAsync();

        Assert.Empty(visit.Draft!.ExecutionNode);
        Assert.Equal(originalNode, fixture.Store.GetCurrent().ExecutionNode);
        Assert.Equal(STORED_PASSWORD, fixture.Store.GetCurrent().Password);
        Assert.True(visit.IsDirty);
        Assert.NotNull(visit.Failure);
        Assert.False(visit.Saved);
    }

    [Theory]
    [InlineData("master-node", "master-node")]
    [InlineData("", "worker-node")]
    public async Task Save_WhenOverrideIsCleared_ShouldPreserveThePoolFallbackOnReload(string masters, string expectedNode)
    {
        var fixture = new K8SStateFixture();
        await using var visit = new K8SRuntimeConfigVisitController(fixture.Facade, () => Task.CompletedTask);
        await visit.LoadAsync();
        visit.Draft!.ExecutionNode = string.Empty;
        visit.MasterAddresses = masters;
        visit.WorkerAddresses = "worker-node";

        await visit.SaveAsync();
        Assert.True(visit.Saved);
        await visit.LoadAsync();

        var saved = fixture.Store.GetCurrent();
        Assert.Empty(saved.ExecutionNode);
        Assert.Equal(expectedNode, saved.ResolvedExecutionNode);
        Assert.Empty(visit.Draft!.ExecutionNode);
        Assert.Equal(expectedNode, visit.Draft.ResolvedExecutionNode);
        Assert.False(visit.IsDirty);
        Assert.Empty(fixture.Provider.Commands);
    }

    [Fact]
    public async Task Dispose_WhenDraftHeldANewPassword_ShouldClearOwnedCredentialReferences()
    {
        var fixture = new K8SStateFixture();
        var visit = new K8SRuntimeConfigVisitController(fixture.Facade, () => Task.CompletedTask);
        await visit.LoadAsync();
        var draft = visit.Draft!;
        draft.Password = "unsaved-secret";
        visit.ShowPassword = true;

        await visit.DisposeAsync();

        Assert.Null(draft.Password);
        Assert.Null(visit.Draft);
        Assert.Equal(STORED_PASSWORD, fixture.Store.GetCurrent().Password);
    }
}
