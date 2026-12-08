using AwesomeAssertions;
using Bunit;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Dialogs;
using Monica.Configuration.UI.Models;
using Monica.Modules;
using NSubstitute;
using Test.Monica.Configuration.UI.Infrastructure;
using Xunit;
using static Test.Monica.Configuration.UI.Dialogs.SaveMutationGroupDialogTestSupport;

namespace Test.Monica.Configuration.UI.Dialogs;

public sealed class ConfigurationAffectedServiceConfirmationDialogTests
{
    [Fact]
    public async Task Cancel_WhenSelected_ShouldCancelWithoutConfirming()
    {
        var impactService = CreateSuccessfulImpactService();
        var applyService = CreateSuccessfulApplyService();
        await using var context = new ConfigurationUiTestContext(
            CreateFacade(impactService, applyService),
            new ModuleConfigurationUIOption { EnableAffectedServiceConfirmation = true });
        var (surface, dialog) = await ShowSaveDialogAsync(context);

        await FindButton(surface, "Dialogs:SaveGroup:ReviewAffectedServices").ClickAsync();
        surface.FindComponent<ConfigurationAffectedServiceConfirmationDialog>().Instance.Impact.Should().NotBeNull();
        await surface.Find("button[aria-label='Common:Actions:Close']").ClickAsync();

        var result = await dialog.Result;
        result.Should().NotBeNull();
        result!.Canceled.Should().BeTrue();
        await applyService.DidNotReceive().ApplyAsync(
            Arg.Any<ConfigurationMutationGroupApplyRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Confirm_WhenImpactIsAvailable_ShouldReturnApproval()
    {
        var impactService = CreateSuccessfulImpactService();
        var applyService = CreateSuccessfulApplyService();
        await using var context = new ConfigurationUiTestContext(
            CreateFacade(impactService, applyService),
            new ModuleConfigurationUIOption { EnableAffectedServiceConfirmation = true });
        var (surface, dialog) = await ShowSaveDialogAsync(context);

        await FindButton(surface, "Dialogs:SaveGroup:ReviewAffectedServices").ClickAsync();
        dialog.Result.IsCompleted.Should().BeFalse();
        await applyService.DidNotReceive().ApplyAsync(
            Arg.Any<ConfigurationMutationGroupApplyRequest>(), Arg.Any<CancellationToken>());
        await FindButton(surface, "Dialogs:SaveGroup:Impact:Actions:ConfirmSave").ClickAsync();

        var result = await dialog.Result;
        result.Should().NotBeNull();
        result!.Canceled.Should().BeFalse();
        result.Data.Should().BeOfType<SaveMutationGroupDialogResult>().Which.ApplyResult!.Status
            .Should().Be(ConfigurationMutationGroupApplyStatus.Applied);
        await applyService.Received(1).ApplyAsync(
            Arg.Any<ConfigurationMutationGroupApplyRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Render_WhenAnalysisFails_ShouldExposeOnlyExplicitSaveAnywayApproval()
    {
        var impactService = Substitute.For<IConfigurationDefinitionChangeImpactService>();
        impactService.GetImpactAsync(
                Arg.Any<IReadOnlyCollection<ConfigurationParameterChangeTarget>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<ConfigurationDefinitionChangeImpact>(
                new InvalidOperationException("publisher metadata is unavailable")));
        var applyService = CreateSuccessfulApplyService();
        await using var context = new ConfigurationUiTestContext(
            CreateFacade(impactService, applyService),
            new ModuleConfigurationUIOption { EnableAffectedServiceConfirmation = true });
        var (surface, dialog) = await ShowSaveDialogAsync(context);

        await FindButton(surface, "Dialogs:SaveGroup:ReviewAffectedServices").ClickAsync();
        var impact = surface.FindComponent<ConfigurationAffectedServiceConfirmationDialog>().Instance;
        impact.Impact.Should().BeNull();
        impact.AnalysisError.Should().Contain("publisher metadata is unavailable");
        dialog.Result.IsCompleted.Should().BeFalse();
        surface.FindAll("button").Should().NotContain(button => button.TextContent.Contains(
            "Dialogs:SaveGroup:Impact:Actions:ConfirmSave", StringComparison.Ordinal));
        await applyService.DidNotReceive().ApplyAsync(
            Arg.Any<ConfigurationMutationGroupApplyRequest>(), Arg.Any<CancellationToken>());

        await FindButton(surface, "Dialogs:SaveGroup:Impact:Actions:SaveAnyway").ClickAsync();
        var result = await dialog.Result;
        result.Should().NotBeNull();
        result!.Canceled.Should().BeFalse();
        result.Data.Should().BeOfType<SaveMutationGroupDialogResult>().Which.ApplyResult!.Status
            .Should().Be(ConfigurationMutationGroupApplyStatus.Applied);
    }
}
