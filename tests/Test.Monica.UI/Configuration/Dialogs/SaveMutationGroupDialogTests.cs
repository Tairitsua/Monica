using System.ComponentModel.DataAnnotations;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Annotations;
using Monica.Configuration.Bootstrap;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Components;
using Monica.Configuration.UI.Dialogs;
using Monica.Configuration.UI.Models;
using Monica.Configuration.UI.State;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Testing.Hosting;
using Monica.UI.Shared.Components.Dialogs;
using Test.Monica.Configuration.UI.Infrastructure;
using Xunit;
using TestContext = Xunit.TestContext;

namespace Test.Monica.Configuration.UI.Dialogs;

public sealed class SaveMutationGroupDialogTests : IDisposable
{
    private static readonly TimeSpan RenderTimeout = TimeSpan.FromSeconds(10);
    private const string KEY = "ui.save";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"monica-ui-save-{Guid.NewGuid():N}");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Save_WhenPreviewIsValid_ShouldApplyDirectlyAndReturnDurableOutcome()
    {
        await using var app = await CreateApplicationAsync();
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        var state = (await facade.GetDefinitionStateAsync(KEY)).Data!;
        await using var context = new ConfigurationUiTestContext(facade, new ModuleConfigurationUIOption { EnableAffectedServiceConfirmation = false });
        var dialog = await OpenAsync(context, Change(state, "\"new\""));
        var surface = context.DialogOutlet;
        await WaitForSaveAsync(surface);
        Assert.Empty(surface.FindComponents<ConfigurationAffectedServiceConfirmationDialog>());
        await surface.InvokeAsync(() => FindButton(surface, "Common:Actions:Save").ClickAsync());
        var result = Assert.IsType<SaveMutationGroupDialogResult>((await dialog.Completion.WaitAsync(RenderTimeout, Token)).Value);
        Assert.Equal(ConfigurationMutationGroupApplyStatus.Applied, result.ApplyResult!.Status);
        Assert.Contains("\"new\"", (await store.GetAsync(KEY, Token))!.Json);
    }

    [Fact]
    public async Task Save_WhenImpactSummaryIsEnabled_ShouldShowItInTheSameReviewAndCancelWithoutWriting()
    {
        await using var app = await CreateApplicationAsync();
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        var state = (await facade.GetDefinitionStateAsync(KEY)).Data!;
        await using var context = new ConfigurationUiTestContext(facade);
        var dialog = await OpenAsync(context, Change(state, "\"new\""));
        var surface = context.DialogOutlet;
        await surface.WaitForAssertionAsync(() =>
            Assert.NotNull(surface.FindComponent<ConfigurationAffectedServiceConfirmationDialog>().Instance.Impact),
            RenderTimeout);
        await surface.InvokeAsync(() => FindButton(surface, "Common:Actions:Cancel").ClickAsync());
        Assert.False((await dialog.Completion.WaitAsync(RenderTimeout, Token)).Accepted);
        Assert.Equal(state.EffectiveValueVersion, (await store.GetAsync(KEY, Token))!.Version);
    }

    [Fact]
    public async Task Preview_WhenInvalid_ShouldDisplayStructuredIssueAndDisableSave()
    {
        await using var app = await CreateApplicationAsync();
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var state = (await facade.GetDefinitionStateAsync(KEY)).Data!;
        await using var context = new ConfigurationUiTestContext(facade, new ModuleConfigurationUIOption { EnableAffectedServiceConfirmation = false });
        _ = await OpenAsync(context, Change(state, "\"\""));
        var surface = context.DialogOutlet;
        await surface.WaitForAssertionAsync(() =>
        {
            var issue = Assert.Single(surface.FindComponent<ConfigurationValidationIssueList>().Instance.Issues);
            Assert.Equal(ConfigurationValidationIssueCode.Required, issue.Code);
            Assert.Equal(LogicalPath.FromProperties("Name"), issue.LogicalPath);
            Assert.True(FindButton(surface, "Common:Actions:Save").HasAttribute("disabled"));
        }, RenderTimeout);
    }

    [Fact]
    public async Task Save_WhenVersionConflicts_ShouldOfferReloadAndKeepPersistedValue()
    {
        await using var app = await CreateApplicationAsync();
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        var state = (await facade.GetDefinitionStateAsync(KEY)).Data!;
        await using var context = new ConfigurationUiTestContext(facade, new ModuleConfigurationUIOption { EnableAffectedServiceConfirmation = false });
        var dialog = await OpenAsync(context, Change(state, "\"new\"") with { ExpectedVersion = state.EffectiveValueVersion + 1 });
        var surface = context.DialogOutlet;
        await WaitForSaveAsync(surface);
        await surface.InvokeAsync(() => FindButton(surface, "Common:Actions:Save").ClickAsync());
        await surface.WaitForAssertionAsync(() => Assert.NotNull(FindButton(surface, "State:Target:ReloadConflict")), RenderTimeout);
        Assert.Equal(state.EffectiveValueVersion, (await store.GetAsync(KEY, Token))!.Version);
        await surface.InvokeAsync(() => FindButton(surface, "State:Target:ReloadConflict").ClickAsync());
        Assert.True(Assert.IsType<SaveMutationGroupDialogResult>((await dialog.Completion.WaitAsync(RenderTimeout, Token)).Value).ReloadRequested);
    }

    [Fact]
    public async Task Save_WhenCandidateBecomesInvalidAfterPreview_ShouldDisplayActualWriteIssues()
    {
        await using var app = await CreateApplicationAsync();
        using var appFacadeScope = app.Services.CreateScope();
        var facade = appFacadeScope.ServiceProvider.GetRequiredService<ConfigurationFacade>();
        var store = app.Services.GetRequiredService<IConfigurationStore>();
        var state = (await facade.GetDefinitionStateAsync(KEY)).Data!;
        await using var context = new ConfigurationUiTestContext(facade, new ModuleConfigurationUIOption { EnableAffectedServiceConfirmation = false });
        _ = await OpenAsync(context, Change(state, "\"new\""));
        var surface = context.DialogOutlet;
        await WaitForSaveAsync(surface);
        await store.SaveAsync(new()
        {
            Definition = state.Definition, ExpectedVersion = state.EffectiveValueVersion,
            Json = """{"Name":"old","Other":"new"}"""
        }, Token);
        await surface.InvokeAsync(() => FindButton(surface, "Common:Actions:Save").ClickAsync());
        await surface.WaitForAssertionAsync(() =>
        {
            var issue = Assert.Single(surface.FindComponent<ConfigurationValidationIssueList>().Instance.Issues);
            Assert.Equal(ConfigurationValidationIssueCode.ObjectRule, issue.Code);
            Assert.Equal("Name and Other must differ.", issue.Message);
        }, RenderTimeout);
        Assert.Contains("\"Name\":\"old\"", (await store.GetAsync(KEY, Token))!.Json);
    }

    private Task<MonicaTestApplication> CreateApplicationAsync() => new ScenarioFactory(_directory).CreateAsync(cancellationToken: Token);

    private static Task<MoDialogSession> OpenAsync(ConfigurationUiTestContext context, PendingChange change) =>
        context.DialogOutlet.InvokeAsync(() => context.Services.GetRequiredService<MoDialogs>().Open<SaveMutationGroupDialog>(
            "Save group", new Dictionary<string, object?> { [nameof(SaveMutationGroupDialog.Changes)] = new[] { change } }));

    private static PendingChange Change(ConfigurationDefinitionState state, string json) => new()
    {
        DefinitionKey = state.Definition.DefinitionKey, DefinitionDisplayName = state.Definition.DisplayName,
        LogicalPath = LogicalPath.FromProperties("Name"), NodeDisplayName = "Name",
        MutationKind = ConfigurationMutationKind.Set, Value = ConfigurationStoredValue.FromJson(json),
        OriginalValue = ConfigurationStoredValue.FromJson("\"old\""), ExpectedVersion = state.EffectiveValueVersion,
        TargetKind = ConfigurationMutationTargetKind.MonicaEffectiveStore, TargetSourceKey = state.TargetSourceKey,
        NodeKind = ConfigurationNodeKind.Scalar, ValueKind = ConfigurationValueKind.String
    };

    private static Task WaitForSaveAsync(IRenderedComponent<MoDialogOutlet> surface) =>
        surface.WaitForAssertionAsync(() => Assert.False(FindButton(surface, "Common:Actions:Save").HasAttribute("disabled")), RenderTimeout);

    private static AngleSharp.Dom.IElement FindButton(IRenderedComponent<MoDialogOutlet> surface, string key) =>
        surface.FindAll("button").Single(button => button.TextContent.Contains(key, StringComparison.Ordinal));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed class ScenarioFactory(string directory) : MonicaTestApplicationFactory<SaveMutationGroupDialogTests>
    {
        protected override Func<Type, bool>? FilterDiscoveredType => type => type == typeof(OptionsFixture);
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddAuthorization(auth => auth.ForGroup(ConfigurationPermissions.Group).AllowAnonymous());
            builder.AddConfiguration(
            MonicaConfigurationInputPlan.Create(plan => plan.UseFileConfigurationStore(options => options.RootDirectory = directory)));
        }
    }

    [Configuration("UiSave", DefinitionKey = KEY)]
    public sealed class OptionsFixture : IValidatableObject
    {
        [Required] public string Name { get; set; } = "old";
        public string Other { get; set; } = "other";

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (Name == Other) yield return new ValidationResult("Name and Other must differ.", [nameof(Name), nameof(Other)]);
        }
    }
}
