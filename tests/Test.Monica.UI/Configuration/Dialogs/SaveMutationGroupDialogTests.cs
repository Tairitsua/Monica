using Xunit;
using AwesomeAssertions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Facades;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Components;
using Monica.Configuration.UI.Dialogs;
using Monica.Configuration.UI.State;
using Monica.Modules;
using MudBlazor;
using NSubstitute;
using Test.Monica.Configuration.UI.Infrastructure;
using static Test.Monica.Configuration.UI.Dialogs.SaveMutationGroupDialogTestSupport;

namespace Test.Monica.Configuration.UI.Dialogs;

public sealed class SaveMutationGroupDialogTests
{
    [Fact]
    public async Task Save_WhenConfirmationIsDisabled_ShouldApplyWithoutImpactLookup()
    {
        var impactService = Substitute.For<IConfigurationDefinitionChangeImpactService>();
        var applyService = CreateSuccessfulApplyService();
        await using var context = new ConfigurationUiTestContext(
            CreateFacade(impactService, applyService),
            new ModuleConfigurationUIOption { EnableAffectedServiceConfirmation = false });
        var (surface, dialog) = await ShowSaveDialogAsync(context);

        await FindButton(surface, "Group:SaveCount").ClickAsync();

        var result = await dialog.Result;
        result.Should().NotBeNull();
        result!.Canceled.Should().BeFalse();
        impactService.ReceivedCalls().Should().BeEmpty();
        await applyService.Received(1).ApplyAsync(
            Arg.Any<ConfigurationMutationGroupApplyRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Save_WhenConfirmationIsEnabledAndCanceled_ShouldNotApply()
    {
        var impactService = CreateSuccessfulImpactService();
        var applyService = CreateSuccessfulApplyService();
        await using var context = new ConfigurationUiTestContext(
            CreateFacade(impactService, applyService),
            new ModuleConfigurationUIOption { EnableAffectedServiceConfirmation = true });
        var (surface, dialog) = await ShowSaveDialogAsync(context);

        await FindButton(surface, "Dialogs:SaveGroup:ReviewAffectedServices").ClickAsync();
        surface.WaitForAssertion(() =>
            FindButton(surface, "Dialogs:SaveGroup:Impact:Actions:ConfirmSave").Should().NotBeNull());
        await FindButton(surface, "Dialogs:SaveGroup:BackToReview").ClickAsync();

        surface.WaitForAssertion(() =>
            surface.FindComponents<ConfigurationAffectedServiceConfirmationDialog>().Should().BeEmpty());
        await applyService.DidNotReceive().ApplyAsync(
            Arg.Any<ConfigurationMutationGroupApplyRequest>(), Arg.Any<CancellationToken>());
        var impactCall = impactService.ReceivedCalls().Single();
        var targets = (IReadOnlyCollection<ConfigurationParameterChangeTarget>)impactCall.GetArguments()[0]!;
        targets.Should().ContainSingle();
        targets.Single().DefinitionKey.Should().Be("Sample.Options");
        targets.Single().LogicalPath.ToCanonicalString().Should().Be("Name");

        await FindButton(surface, "Common:Actions:Cancel").ClickAsync();
        var result = await dialog.Result;
        result.Should().NotBeNull();
        result!.Canceled.Should().BeTrue();
    }

    [Fact]
    public async Task Save_WhenConfirmationIsEnabledAndApproved_ShouldApplyExistingMutationPath()
    {
        var impactService = CreateSuccessfulImpactService();
        var applyService = CreateSuccessfulApplyService();
        await using var context = new ConfigurationUiTestContext(
            CreateFacade(impactService, applyService),
            new ModuleConfigurationUIOption { EnableAffectedServiceConfirmation = true });
        var (surface, dialog) = await ShowSaveDialogAsync(context);

        await FindButton(surface, "Dialogs:SaveGroup:ReviewAffectedServices").ClickAsync();
        surface.WaitForAssertion(() =>
            FindButton(surface, "Dialogs:SaveGroup:Impact:Actions:ConfirmSave").Should().NotBeNull());
        await FindButton(surface, "Dialogs:SaveGroup:Impact:Actions:ConfirmSave").ClickAsync();

        var result = await dialog.Result;
        result.Should().NotBeNull();
        result!.Canceled.Should().BeFalse();
        var applyCall = applyService.ReceivedCalls().Single(call => call.GetMethodInfo().Name == nameof(applyService.ApplyAsync));
        var request = (ConfigurationMutationGroupApplyRequest)applyCall.GetArguments()[0]!;
        request.Commands.Should().ContainSingle(command => command.DefinitionKey == "Sample.Options");
    }

    [Fact]
    public async Task Save_WhenReviewWasUndone_ShouldAnalyzeOnlyExactRemainingParameterTargets()
    {
        var impactService = CreateSuccessfulImpactService();
        var applyService = CreateSuccessfulApplyService();
        await using var context = new ConfigurationUiTestContext(
            CreateFacade(impactService, applyService),
            new ModuleConfigurationUIOption { EnableAffectedServiceConfirmation = true });
        var (surface, dialog) = await ShowSaveDialogAsync(
            context,
            [
                CreatePendingChange("Alpha.Options", "Alpha options", "AlphaName"),
                CreatePendingChange("Zulu.Options", "Zulu options", "ZuluName")
            ],
            enableUndo: true);

        var review = surface.FindComponent<ConfigurationPendingReviewTabs>();
        await review.InvokeAsync(() => review.Instance.UndoRequested.InvokeAsync(
            ConfigurationPendingReviewUndoRequest.ForDefinition("Alpha.Options")));
        review.Instance.Review.Changes.Should().ContainSingle(change => change.DefinitionKey == "Zulu.Options");

        await FindButton(surface, "Dialogs:SaveGroup:ReviewAffectedServices").ClickAsync();
        surface.WaitForAssertion(() =>
            FindButton(surface, "Dialogs:SaveGroup:Impact:Actions:ConfirmSave").Should().NotBeNull());

        var impactCall = impactService.ReceivedCalls().Single();
        var targets = (IReadOnlyCollection<ConfigurationParameterChangeTarget>)impactCall.GetArguments()[0]!;
        targets.Should().ContainSingle();
        targets.Single().DefinitionKey.Should().Be("Zulu.Options");
        targets.Single().LogicalPath.ToCanonicalString().Should().Be("ZuluName");

        await FindButton(surface, "Dialogs:SaveGroup:BackToReview").ClickAsync();
        surface.WaitForAssertion(() =>
            surface.FindComponents<ConfigurationAffectedServiceConfirmationDialog>().Should().BeEmpty());
        await FindButton(surface, "Common:Actions:Cancel").ClickAsync();
        (await dialog.Result)!.Canceled.Should().BeTrue();
    }

    [Fact]
    public async Task Save_WhenImpactAnalysisFails_ShouldApplyOnlyAfterSaveAnyway()
    {
        var impactService = Substitute.For<IConfigurationDefinitionChangeImpactService>();
        impactService.GetImpactAsync(
                Arg.Any<IReadOnlyCollection<ConfigurationParameterChangeTarget>>(),
                Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<ConfigurationDefinitionChangeImpact>(
                new InvalidOperationException("publisher metadata failed")));
        var applyService = CreateSuccessfulApplyService();
        await using var context = new ConfigurationUiTestContext(
            CreateFacade(impactService, applyService),
            new ModuleConfigurationUIOption { EnableAffectedServiceConfirmation = true });
        var (surface, dialog) = await ShowSaveDialogAsync(context);

        await FindButton(surface, "Dialogs:SaveGroup:ReviewAffectedServices").ClickAsync();
        surface.WaitForAssertion(() =>
            FindButton(surface, "Dialogs:SaveGroup:Impact:Actions:SaveAnyway").Should().NotBeNull());
        surface.FindComponent<ConfigurationAffectedServiceConfirmationDialog>().Instance.AnalysisError
            .Should().Contain("publisher metadata failed");
        await applyService.DidNotReceive().ApplyAsync(
            Arg.Any<ConfigurationMutationGroupApplyRequest>(), Arg.Any<CancellationToken>());

        await FindButton(surface, "Dialogs:SaveGroup:Impact:Actions:SaveAnyway").ClickAsync();

        var result = await dialog.Result;
        result.Should().NotBeNull();
        result!.Canceled.Should().BeFalse();
        await applyService.Received(1).ApplyAsync(
            Arg.Any<ConfigurationMutationGroupApplyRequest>(), Arg.Any<CancellationToken>());
    }

}

internal static class SaveMutationGroupDialogTestSupport
{
    internal static IConfigurationDefinitionChangeImpactService CreateSuccessfulImpactService()
    {
        var impactService = Substitute.For<IConfigurationDefinitionChangeImpactService>();
        impactService.GetImpactAsync(
                Arg.Any<IReadOnlyCollection<ConfigurationParameterChangeTarget>>(),
                Arg.Any<CancellationToken>())
            .Returns(new ConfigurationDefinitionChangeImpact
            {
                AffectedPublishers =
                [
                    new ConfigurationAffectedPublisher
                    {
                        PublisherKey = "sample-service",
                        Parameters =
                        [
                            new ConfigurationAffectedParameter
                            {
                                DefinitionKey = "Sample.Options",
                                DefinitionDisplayName = "Sample options",
                                LogicalPath = LogicalPath.FromProperties("Name"),
                                ParameterDisplayName = "Name",
                                ObservationKind = ConfigurationReloadBehaviorObservationKind.Inferred,
                                ReloadBehavior = ConfigurationReloadBehavior.OnlineReloadable
                            }
                        ]
                    }
                ],
                ParametersWithoutKnownConsumers = []
            });
        return impactService;
    }

    internal static IConfigurationMutationGroupApplyService CreateSuccessfulApplyService()
    {
        var applyService = Substitute.For<IConfigurationMutationGroupApplyService>();
        applyService.PreviewAsync(
                Arg.Any<ConfigurationMutationGroupApplyRequest>(),
                Arg.Any<CancellationToken>())
            .Returns(call => new ConfigurationMutationGroupValidationPreview
            {
                ValidationFingerprint = "reviewed-group",
                Definitions = call.Arg<ConfigurationMutationGroupApplyRequest>().Commands
                    .Select(command => command.DefinitionKey)
                    .Distinct(StringComparer.Ordinal)
                    .Select(key => new ConfigurationCandidateValidationReport
                    {
                        DefinitionKey = key,
                        DefinitionDisplayName = key,
                        ScopePath = LogicalPath.Root,
                        Scope = ConfigurationValidationScope.CompleteAggregate,
                        Coverage = ConfigurationValidationCoverage.Complete
                    }).ToArray()
            });
        applyService.ApplyAsync(
                Arg.Any<ConfigurationMutationGroupApplyRequest>(),
                Arg.Any<CancellationToken>())
            .Returns(call => new ConfigurationMutationGroupApplyResult
            {
                Status = ConfigurationMutationGroupApplyStatus.Applied,
                Outcomes = call.Arg<ConfigurationMutationGroupApplyRequest>().Commands
                    .Select(command => new ConfigurationMutationOutcome
                    {
                        RequestId = command.RequestId,
                        Status = ConfigurationMutationOutcomeStatus.Applied
                    }).ToArray(),
                MutationGroup = new ConfigurationMutationGroup
                {
                    GroupId = "group-1",
                    Label = call.Arg<ConfigurationMutationGroupApplyRequest>().Label,
                    DefinitionKeys = ["Sample.Options"],
                    MutationCount = 1,
                    CreatedTime = DateTimeOffset.UtcNow
                }
            });
        return applyService;
    }

    internal static ConfigurationFacade CreateFacade(
        IConfigurationDefinitionChangeImpactService impactService,
        IConfigurationMutationGroupApplyService applyService)
    {
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IConfigurationDefinitionChangeImpactService)).Returns(impactService);
        services.GetService(typeof(IConfigurationMutationGroupApplyService)).Returns(applyService);
        services.GetService(typeof(IConfigurationOptionsValidationDiagnostics))
            .Returns(Substitute.For<IConfigurationOptionsValidationDiagnostics>());
        return new ConfigurationFacade(services);
    }

    internal static async Task<(IRenderedComponent<MudDialogProvider> Surface, IDialogReference Dialog)>
        ShowSaveDialogAsync(
            ConfigurationUiTestContext context,
            IReadOnlyList<PendingChange>? changes = null,
            bool enableUndo = false)
    {
        var parameters = new DialogParameters<SaveMutationGroupDialog>();
        parameters.Add(component => component.Changes, changes ?? [CreatePendingChange()]);
        parameters.Add(component => component.ValidationIssues, Array.Empty<ConfigurationValidationIssue>());
        if (enableUndo)
        {
            parameters.Add(
                component => component.UndoRequested,
                EventCallback.Factory.Create<ConfigurationPendingReviewUndoRequest>(
                    context,
                    static _ => Task.CompletedTask));
        }

        var dialog = await context.Services.GetRequiredService<IDialogService>()
            .ShowAsync<SaveMutationGroupDialog>("Save group", parameters);
        return (context.DialogProvider, dialog);
    }

    internal static PendingChange CreatePendingChange(
        string definitionKey = "Sample.Options",
        string definitionDisplayName = "Sample options",
        string propertyName = "Name")
    {
        return new PendingChange
        {
            DefinitionKey = definitionKey,
            DefinitionDisplayName = definitionDisplayName,
            LogicalPath = LogicalPath.FromProperties(propertyName),
            NodeDisplayName = propertyName,
            MutationKind = ConfigurationMutationKind.Set,
            NewValue = ConfigurationStoredValue.FromJson("\"new value\""),
            OriginalValue = ConfigurationStoredValue.FromJson("\"old value\""),
            OriginalDisplayValue = "old value",
            NewDisplayValue = "new value",
            ExpectedSchemaVersion = 1,
            ExpectedValueVersion = 1,
            NodeKind = ConfigurationNodeKind.Scalar,
            ValueKind = ConfigurationValueKind.String,
            ReloadBehavior = ConfigurationReloadBehavior.OnlineReloadable
        };
    }

    internal static AngleSharp.Dom.IElement FindButton(
        IRenderedComponent<MudDialogProvider> surface,
        string text)
    {
        return surface.FindAll("button")
            .Single(button => button.TextContent.Contains(text, StringComparison.Ordinal));
    }

}
