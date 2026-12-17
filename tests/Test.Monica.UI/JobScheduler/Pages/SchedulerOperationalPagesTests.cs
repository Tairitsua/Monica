using Monica.JobScheduler.UI.UIJobScheduler.Support;
using AwesomeAssertions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Results;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Analytics;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.Models.Operations;
using Monica.JobScheduler.UI.Components;
using Monica.JobScheduler.UI.Pages;
using Monica.JobScheduler.UI.UIJobScheduler.Executions.State;
using Monica.JobScheduler.UI.UIJobScheduler.Components;
using Monica.JobScheduler.UI.UIJobScheduler.State;
using Monica.UI.Shared.Components.Dialogs;
using Test.Monica.JobScheduler.UI.Infrastructure;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Pages;

public sealed class SchedulerOperationalPagesTests
{
    [Fact]
    public async Task DirectRoute_WhenCircuitIsUnauthorized_ShouldDenyBeforeLoadingSchedulerData()
    {
        await using var context = new JobSchedulerUiTestContext(isAuthorized: false);

        var cut = context.Render<JobCatalogPage>();

        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Access:DeniedTitle"));
        cut.Markup.Should().NotContain(JobSchedulerUiTestContext.OWNER);
    }

    [Fact]
    public async Task CatalogState_ShouldPauseAndResumeRecurringMaterializationWithoutChangingDeclaration()
    {
        await using var context = new JobSchedulerUiTestContext();
        await using var state = context.Services.GetRequiredService<JobCatalogPageStateFactory>().Create(20);
        await state.InitializeAsync();
        await state.LoadTableAsync(new SchedulerPage(1, 20), Xunit.TestContext.Current.CancellationToken);
        var recurring = state.Summaries.Single(summary =>
            summary.Definition.Declaration.JobType == JobType.Recurring);

        (await state.SetDisabledAsync(recurring, true)).Status.Should().Be(ResultStatus.Ok);
        state.Summaries.Single(summary => summary.Definition.Declaration.JobKey ==
                                        recurring.Definition.Declaration.JobKey)
            .RecurringScheduleStatus.Should().Be(JobRecurringScheduleStatus.Suspended);

        var persisted = await context.Store.GetDefinitionAsync(
            JobSchedulerUiTestContext.SCOPE,
            JobSchedulerUiTestContext.OWNER,
            recurring.Definition.Declaration.JobKey,
            Xunit.TestContext.Current.CancellationToken);
        persisted!.IsDisabled.Should().BeTrue();
        persisted.Declaration.CronExpression.Should().Be("0 */5 * * * *");
    }

    [Fact]
    public async Task CatalogState_ShouldAllowRunNowWhileRecurringMaterializationIsPaused()
    {
        await using var context = new JobSchedulerUiTestContext();
        await using var state = context.Services.GetRequiredService<JobCatalogPageStateFactory>().Create(20);
        await state.InitializeAsync();
        await state.LoadTableAsync(new SchedulerPage(1, 20), Xunit.TestContext.Current.CancellationToken);
        var recurring = state.Summaries.Single(row => row.Definition.Id == context.RecurringDefinition.Id);
        (await state.SetDisabledAsync(recurring, true)).Status.Should().Be(ResultStatus.Ok);
        recurring = state.Summaries.Single(row => row.Definition.Id == context.RecurringDefinition.Id);

        var result = await state.RunRecurringNowAsync(recurring);

        result.Status.Should().Be(ResultStatus.Ok);
        result.Data.Should().NotBeNull();
        result.Data!.Origin.Should().Be(JobExecutionOrigin.RecurringRunNow);
        result.Data.State.Should().Be(JobExecutionState.Queued);
    }

    [Fact]
    public async Task CatalogState_WhenManualModeAloneSuppressesMaterialization_ShouldRejectQuickPauseAndAllowRunNow()
    {
        await using var context = new JobSchedulerUiTestContext();
        await SetManualSuppressionAsync(context);
        await using var state = context.Services.GetRequiredService<JobCatalogPageStateFactory>().Create(20);
        await state.InitializeAsync();
        await state.LoadTableAsync(new SchedulerPage(1, 20), Xunit.TestContext.Current.CancellationToken);
        var recurring = state.Summaries.Single(row => row.Definition.Id == context.RecurringDefinition.Id);
        recurring.SuspensionReasons.Should().Be(JobRecurringScheduleSuspensionReason.Manual);

        var pause = await state.SetDisabledAsync(recurring, true);
        pause.IsFailure().Should().BeTrue();

        state.ToggleSelection(recurring);
        var batchPause = await state.SetSelectedDisabledAsync(true);
        batchPause.IsFailure().Should().BeTrue();

        var runNow = await state.RunRecurringNowAsync(recurring);
        runNow.Status.Should().Be(ResultStatus.Ok);
        var persisted = await context.Store.GetDefinitionAsync(
            JobSchedulerUiTestContext.SCOPE,
            JobSchedulerUiTestContext.OWNER,
            recurring.Definition.Declaration.JobKey,
            Xunit.TestContext.Current.CancellationToken);
        persisted!.IsDisabled.Should().BeFalse();
    }

    [Fact]
    public async Task Catalog_WhenManualModeSuppressesMaterialization_ShouldRejectPauseAndPermitRun()
    {
        await using var context = new JobSchedulerUiTestContext();
        await SetManualSuppressionAsync(context);

        var cut = context.Render<JobCatalogPage>();
        cut.WaitForAssertion(() =>
        {
            var schedule = cut.FindComponents<SchedulerScheduleState>()
                .Single(component => component.Instance.Summary.Definition.Id == context.RecurringDefinition.Id);
            schedule.Instance.Summary.SuspensionReasons.Should().Be(JobRecurringScheduleSuspensionReason.Manual);
            schedule.Instance.Summary.NextOccurrenceUtc.Should().BeNull();
        });
        var name = context.RecurringDefinition.EffectiveConfiguration.JobName;
        await cut.Find($"button[aria-label='Catalog:Actions:Pause · {name}']").ClickAsync();
        await cut.Find($"button[aria-label='Catalog:Actions:Run · {name}']").ClickAsync();

        var persisted = await context.Store.GetOperationalSummaryAsync(JobSchedulerUiTestContext.SCOPE,
            context.RecurringDefinition.Id, Xunit.TestContext.Current.CancellationToken);
        persisted!.Definition.Policy.ConcurrencyStamp.Should().Be(context.RecurringDefinition.Policy.ConcurrencyStamp);
        persisted.Definition.IsDisabled.Should().BeFalse();
        persisted.SuspensionReasons.Should().Be(JobRecurringScheduleSuspensionReason.Manual);
        persisted.QueuedExecutionCount.Should().Be(1);
        persisted.LatestExecution!.Origin.Should().Be(JobExecutionOrigin.RecurringRunNow);
    }

    [Fact]
    public async Task CatalogState_WhenPolicyAndManualBothSuppressMaterialization_ShouldResumeOnlyOperatorPolicy()
    {
        await using var context = new JobSchedulerUiTestContext();
        await using var state = context.Services.GetRequiredService<JobCatalogPageStateFactory>().Create(20);
        await state.InitializeAsync();
        await state.LoadTableAsync(new SchedulerPage(1, 20), Xunit.TestContext.Current.CancellationToken);
        var recurring = state.Summaries.Single(row => row.Definition.Id == context.RecurringDefinition.Id);
        (await state.SetDisabledAsync(recurring, true)).Status.Should().Be(ResultStatus.Ok);
        await SetManualSuppressionAsync(context);
        await state.LoadTableAsync(new SchedulerPage(1, 20), Xunit.TestContext.Current.CancellationToken);
        recurring = state.Summaries.Single(row => row.Definition.Id == context.RecurringDefinition.Id);
        recurring.SuspensionReasons.Should().Be(
            JobRecurringScheduleSuspensionReason.OperatorPolicy | JobRecurringScheduleSuspensionReason.Manual);

        (await state.SetDisabledAsync(recurring, false)).Status.Should().Be(ResultStatus.Ok);

        var optimistic = state.Summaries.Single(row => row.Definition.Id == context.RecurringDefinition.Id);
        optimistic.SuspensionReasons.Should().Be(JobRecurringScheduleSuspensionReason.Manual);
        optimistic.RecurringScheduleStatus.Should().Be(JobRecurringScheduleStatus.Suspended);
    }

    [Fact]
    public async Task JobDetail_WhenManualModeSuppressesMaterialization_ShouldPreservePolicyAndPermitRun()
    {
        await using var context = new JobSchedulerUiTestContext();
        await SetManualSuppressionAsync(context);

        var cut = context.Render<JobDefinitionDetailPage>(parameters => parameters
            .Add(page => page.OwnerKey, JobSchedulerUiTestContext.OWNER)
            .Add(page => page.JobKey, context.RecurringDefinition.Declaration.JobKey));

        cut.WaitForAssertion(() =>
        {
            var summary = cut.FindComponent<JobDefinitionDetailHeader>().Instance.Summary;
            summary.Definition.IsDisabled.Should().BeFalse();
            summary.SuspensionReasons.Should().Be(JobRecurringScheduleSuspensionReason.Manual);
            summary.NextOccurrenceUtc.Should().BeNull();
        });

        await FindAction(cut, "Workspace:PauseSchedule").ClickAsync();
        await FindAction(cut, "Workspace:RunNow").ClickAsync();

        var persisted = await context.Store.GetOperationalSummaryAsync(JobSchedulerUiTestContext.SCOPE,
            context.RecurringDefinition.Id, Xunit.TestContext.Current.CancellationToken);
        persisted!.Definition.Policy.ConcurrencyStamp.Should().Be(context.RecurringDefinition.Policy.ConcurrencyStamp);
        persisted.Definition.IsDisabled.Should().BeFalse();
        persisted.SuspensionReasons.Should().Be(JobRecurringScheduleSuspensionReason.Manual);
        persisted.QueuedExecutionCount.Should().Be(1);
        persisted.LatestExecution!.Origin.Should().Be(JobExecutionOrigin.RecurringRunNow);
    }

    [Fact]
    public async Task JobDetailState_WhenTriggeredPolicyChanges_ShouldRemainNotRecurring()
    {
        await using var context = new JobSchedulerUiTestContext();
        await using var state = context.Services
            .GetRequiredService<JobDefinitionDetailPageStateFactory>()
            .Create(new JobId(JobSchedulerUiTestContext.OWNER, context.TriggeredDefinition.Declaration.JobKey));

        await state.InitializeAsync();
        (await state.SetDisabledAsync(true)).Status.Should().Be(ResultStatus.Ok);

        state.Summary.Should().NotBeNull();
        state.Summary!.Definition.IsDisabled.Should().BeTrue();
        state.Summary.RecurringScheduleStatus.Should().Be(JobRecurringScheduleStatus.NotRecurring);
        state.Summary.SuspensionReasons.Should().Be(JobRecurringScheduleSuspensionReason.None);
        state.Summary.NextOccurrenceUtc.Should().BeNull();

        (await state.SetDisabledAsync(false)).Status.Should().Be(ResultStatus.Ok);
        state.Summary.Definition.IsDisabled.Should().BeFalse();
        state.Summary.RecurringScheduleStatus.Should().Be(JobRecurringScheduleStatus.NotRecurring);
        state.Summary.SuspensionReasons.Should().Be(JobRecurringScheduleSuspensionReason.None);
    }

    [Fact]
    public async Task RecentActivity_WhenDetailsClose_ShouldRefreshTheOwningOverview()
    {
        await using var context = new JobSchedulerUiTestContext();
        var execution = await context.Store.EnqueueAsync(new JobEnqueueRequest
        {
            SchedulerScopeKey = JobSchedulerUiTestContext.SCOPE,
            InstanceId = "overview-refresh-after-detail-0001",
            JobKey = context.TriggeredDefinition.Declaration.JobKey,
            OwnerKey = context.TriggeredDefinition.OwnerKey,
            JobArgs = "{}"
        }, Xunit.TestContext.Current.CancellationToken);
        var refreshCount = 0;
        var cut = context.Render<RecentExecutionsPanel>(parameters => parameters
            .Add(component => component.Executions, [JobExecutionSummary.From(execution)])
            .Add(component => component.OnRefresh, () => refreshCount++));

        var openTask = cut.Find($"button[aria-label*='{execution.InstanceId}']").ClickAsync();
        try
        {
            context.DialogOutlet.WaitForAssertion(() =>
            {
                context.DialogOutlet.FindComponent<ExecutionEvidenceFacts>().Instance.Execution.InstanceId.Should().Be(execution.InstanceId);
                refreshCount.Should().Be(0);
            });

            await context.DialogOutlet.InvokeAsync(context.Services.GetRequiredService<MoDialogs>().Active.Single().Cancel);
            await openTask.WaitAsync(TimeSpan.FromSeconds(10), Xunit.TestContext.Current.CancellationToken);
            refreshCount.Should().Be(1);
        }
        finally
        {
            // Release an opened dialog even when an assertion fails, so the test host can retire the inspector.
            if (!openTask.IsCompleted)
                await context.DialogOutlet.InvokeAsync(() => context.Services.GetRequiredService<MoDialogs>().Retire(navigation: true));
        }
    }

    [Fact]
    public async Task AnalyticsSlowExecution_ShouldReportTheExactDisplayedCaptureWithoutNavigating()
    {
        await using var context = new JobSchedulerUiTestContext();
        var execution = await context.Store.EnqueueAsync(new JobEnqueueRequest
        {
            SchedulerScopeKey = JobSchedulerUiTestContext.SCOPE,
            InstanceId = "analytics-slow-execution-0001",
            JobKey = context.TriggeredDefinition.Declaration.JobKey,
            OwnerKey = context.TriggeredDefinition.OwnerKey,
            JobArgs = "{}"
        }, Xunit.TestContext.Current.CancellationToken);
        var completedAtUtc = new DateTimeOffset(2026, 8, 14, 2, 0, 0, TimeSpan.Zero);
        var snapshot = new JobExecutionAnalyticsSnapshot
        {
            StartTimeUtc = completedAtUtc.AddHours(-1),
            EndTimeUtc = completedAtUtc,
            BucketSize = JobExecutionAnalyticsBucketSize.Hour,
            StateTotals = Enum.GetValues<JobExecutionState>()
                .ToDictionary(static state => state, static _ => 0L),
            Duration = new JobExecutionDurationStatistics(),
            Trend = [],
            TopJobsByVolume = [],
            TopJobsByFailures = [],
            SlowestExecutions =
            [
                new JobExecutionAnalyticsSlowExecution
                {
                    InstanceId = execution.InstanceId,
                    JobName = execution.Template.JobName,
                    OwnerKey = execution.Template.OwnerKey,
                    JobKey = execution.Template.JobKey,
                    State = JobExecutionState.Succeeded,
                    StartedAtUtc = completedAtUtc.AddSeconds(-4),
                    CompletedAtUtc = completedAtUtc
                }
            ]
        };
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        var originalUri = navigation.Uri;
        JobExecutionAnalyticsSlowExecution? selected = null;
        var cut = context.Render<SchedulerAnalyticsDurationEvidence>(parameters => parameters
            .Add(component => component.Snapshot, snapshot)
            .Add(component => component.InspectExecution, capture => selected = capture));

        var activity = cut.Find($"button[aria-label*='{execution.InstanceId}']");
        await activity.ClickAsync();

        selected.Should().BeSameAs(snapshot.SlowestExecutions.Single());
        navigation.Uri.Should().Be(originalUri);
    }

    [Fact]
    public async Task PolicyWorkbench_ShouldPreserveInvalidCronDraftWithoutMutatingTheCatalog()
    {
        await using var context = new JobSchedulerUiTestContext();
        var summary = (await context.Store.GetOperationalSummaryAsync(
            JobSchedulerUiTestContext.SCOPE,
            new JobId(JobSchedulerUiTestContext.OWNER, context.RecurringDefinition.Declaration.JobKey),
            Xunit.TestContext.Current.CancellationToken))!;
        var dialogService = context.Services.GetRequiredService<MoDialogs>();
        dialogService.Open<JobPolicyDialog>(
            "Policy",
            new Dictionary<string, object?> {
                [nameof(JobPolicyDialog.Definition)] = context.RecurringDefinition,
                [nameof(JobPolicyDialog.OperationalSummary)] = summary,
                [nameof(JobPolicyDialog.ObservedAtUtc)] = DateTimeOffset.UtcNow,
                [nameof(JobPolicyDialog.ScheduleOnly)] = true
            });

        var provider = context.DialogOutlet;
        var editor = provider.FindComponent<OperationalPolicyScheduleEditor>();
        editor.Instance.Draft.EffectiveExpression.Should().Be(context.RecurringDefinition.Declaration.CronExpression);
        await editor.Find("input[aria-label='Workspace:CronEditor:Expression']").InputAsync("not-a-cron");
        editor.Instance.Draft.EffectiveExpression.Should().Be("not-a-cron");
        editor.Instance.Draft.Evaluation.IsValid.Should().BeFalse();
        FindAction(provider, "Workspace:SaveCron").HasAttribute("disabled").Should().BeTrue();

        var persisted = await context.Store.GetDefinitionAsync(
            JobSchedulerUiTestContext.SCOPE,
            JobSchedulerUiTestContext.OWNER,
            context.RecurringDefinition.Declaration.JobKey,
            Xunit.TestContext.Current.CancellationToken);
        persisted!.Declaration.CronExpression.Should().Be("0 */5 * * * *");
        persisted.Policy.Overrides.ScheduleOverride.Should().BeNull();
        persisted.Policy.ConcurrencyStamp.Should().Be(context.RecurringDefinition.Policy.ConcurrencyStamp);
    }

    [Fact]
    public async Task PolicyWorkbench_WhenEffectivePolicyIsPaused_ShouldPreviewWithoutResumingMaterialization()
    {
        await using var context = new JobSchedulerUiTestContext();
        await context.Store.UpdatePolicyAsync(
            JobSchedulerUiTestContext.SCOPE,
            context.RecurringDefinition.OwnerKey,
            context.RecurringDefinition.Declaration.JobKey,
            new()
            {
                Overrides = context.RecurringDefinition.Policy.Overrides with { DisabledOverride = true },
                ExpectedConcurrencyStamp = context.RecurringDefinition.Policy.ConcurrencyStamp
            },
            Xunit.TestContext.Current.CancellationToken);
        var summary = (await context.Store.GetOperationalSummaryAsync(
            JobSchedulerUiTestContext.SCOPE,
            new JobId(JobSchedulerUiTestContext.OWNER, context.RecurringDefinition.Declaration.JobKey),
            Xunit.TestContext.Current.CancellationToken))!;
        var dialogService = context.Services.GetRequiredService<MoDialogs>();

        var dialog = dialogService.Open<JobPolicyDialog>(
            "Policy",
            new Dictionary<string, object?> {
                [nameof(JobPolicyDialog.Definition)] = summary.Definition,
                [nameof(JobPolicyDialog.OperationalSummary)] = summary,
                [nameof(JobPolicyDialog.ScheduleOnly)] = true
            });

        var provider = context.DialogOutlet;
        var editor = provider.FindComponent<OperationalPolicyScheduleEditor>();
        editor.Instance.IsPaused.Should().BeTrue();
        editor.Instance.Draft.AuthoritativeNextOccurrenceUtc.Should().BeNull();
        editor.Instance.Draft.Evaluation.Occurrences.Should().NotBeEmpty();
        await editor.Find("input[aria-label='Workspace:CronEditor:Expression']").InputAsync("0 */10 * * * *");
        // Verify explicit field-name matching regardless of entry ordering.
        await SubmitPolicyAsync(provider.FindComponent<JobPolicyDialog>(), new Dictionary<string, string>
        {
            ["end:mode"] = "Inherit",
            ["expression"] = "0 */10 * * * *",
            ["start:mode"] = "Inherit"
        }, string.Empty);
        (await dialog.Completion).Accepted.Should().BeTrue();

        var persisted = await context.Store.GetOperationalSummaryAsync(JobSchedulerUiTestContext.SCOPE,
            context.RecurringDefinition.Id, Xunit.TestContext.Current.CancellationToken);
        persisted!.Definition.IsDisabled.Should().BeTrue();
        persisted.Definition.EffectiveConfiguration.Schedule!.CronExpression.Should().Be("0 */10 * * * *");
        persisted.Definition.EffectiveConfiguration.Schedule.TimeZoneId.Should().Be(context.RecurringDefinition.Declaration.TimeZoneId);
        persisted.RecurringScheduleStatus.Should().Be(JobRecurringScheduleStatus.Suspended);
        persisted.NextOccurrenceUtc.Should().BeNull();
    }

    [Fact]
    public async Task PolicyDialog_WhenAccessIsRevokedBeforeSave_ShouldRejectTheMutation()
    {
        await using var context = new JobSchedulerUiTestContext();
        var dialogService = context.Services.GetRequiredService<MoDialogs>();
        var dialog = dialogService.Open<JobPolicyDialog>(
            "Policy",
            new Dictionary<string, object?> {
                [nameof(JobPolicyDialog.Definition)] = context.TriggeredDefinition
            });
        var provider = context.DialogOutlet;
        await FindAction(provider, "Policy:ForceDisabled").ClickAsync();
        context.Access.IsAuthorized = false;

        var save = FindAction(provider, "Common:Save");
        save.HasAttribute("disabled").Should().BeFalse();
        await SubmitPolicyAsync(provider.FindComponent<JobPolicyDialog>(), EmptyOperationalPolicyFields(), "disabled");

        provider.FindAll("[role=alert]:not([hidden])").Should().NotBeEmpty();
        dialog.Completion.IsCompleted.Should().BeFalse();
        var definition = await context.Store.GetDefinitionAsync(
            JobSchedulerUiTestContext.SCOPE,
            JobSchedulerUiTestContext.OWNER,
            context.TriggeredDefinition.Declaration.JobKey,
            Xunit.TestContext.Current.CancellationToken);
        definition!.Policy.ConcurrencyStamp.Should().Be(context.TriggeredDefinition.Policy.ConcurrencyStamp);
        definition.Policy.Overrides.DisabledOverride.Should().BeNull();
    }

    [Fact]
    public async Task PolicyDialog_WhenClosedDuringAuthorization_ShouldCancelAndJoinSaveWithoutMutation()
    {
        await using var context = new JobSchedulerUiTestContext();
        var dialogService = context.Services.GetRequiredService<MoDialogs>();
        var dialog = dialogService.Open<JobPolicyDialog>(
            "Policy",
            new Dictionary<string, object?> {
                [nameof(JobPolicyDialog.Definition)] = context.TriggeredDefinition
            });
        var provider = context.DialogOutlet;
        await FindAction(provider, "Policy:ForceDisabled").ClickAsync();
        var save = FindAction(provider, "Common:Save");
        save.HasAttribute("disabled").Should().BeFalse();

        context.Access.BlockAuthorization();
        var saveTask = SubmitPolicyAsync(provider.FindComponent<JobPolicyDialog>(), EmptyOperationalPolicyFields(), "disabled");
        try
        {
            await context.Access.AuthorizationStarted.WaitAsync(TimeSpan.FromSeconds(10), Xunit.TestContext.Current.CancellationToken);
            saveTask.IsCompleted.Should().BeFalse();
        }
        finally
        {
            await provider.InvokeAsync(() => dialog.Cancel());
        }
        await saveTask.WaitAsync(TimeSpan.FromSeconds(10), Xunit.TestContext.Current.CancellationToken);
        provider.WaitForAssertion(() => provider.FindComponents<JobPolicyDialog>().Should().BeEmpty());

        var definition = await context.Store.GetDefinitionAsync(
            JobSchedulerUiTestContext.SCOPE,
            JobSchedulerUiTestContext.OWNER,
            context.TriggeredDefinition.Declaration.JobKey,
            Xunit.TestContext.Current.CancellationToken);
        definition!.Policy.ConcurrencyStamp.Should().Be(context.TriggeredDefinition.Policy.ConcurrencyStamp);
        definition.Policy.Overrides.DisabledOverride.Should().BeNull();
    }

    [Fact]
    public async Task ExecutionDetail_ShouldPreserveRetainedEvidenceAndOpenIndependentJob()
    {
        await using var context = new JobSchedulerUiTestContext();
        var execution = await context.Store.EnqueueAsync(new JobEnqueueRequest
        {
            SchedulerScopeKey = JobSchedulerUiTestContext.SCOPE,
            InstanceId = "execution-detail-test-0001",
            JobKey = context.TriggeredDefinition.Declaration.JobKey,
            OwnerKey = context.TriggeredDefinition.OwnerKey,
            JobArgs = "{\"report\":\"daily\"}",
            AvailableAtUtc = DateTimeOffset.UtcNow
        }, Xunit.TestContext.Current.CancellationToken);
        var dialogService = context.Services.GetRequiredService<MoDialogs>();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        dialogService.Open<ExecutionDetailDialog>(
            "Execution",
            new Dictionary<string, object?> {
                [nameof(ExecutionDetailDialog.InstanceId)] = execution.InstanceId
            });

        var provider = context.DialogOutlet;
        provider.WaitForAssertion(() =>
        {
            provider.FindComponent<ExecutionEvidenceFacts>().Instance.Execution.InstanceId.Should().Be(execution.InstanceId);
            provider.FindComponent<ExecutionDetailHero>().Instance.Execution.Template.Should().BeEquivalentTo(execution.Template);
        });

        var stored = await context.Store.GetExecutionAsync(JobSchedulerUiTestContext.SCOPE,
            execution.InstanceId, Xunit.TestContext.Current.CancellationToken);
        provider.FindComponent<ExecutionHistoryLedger>().Instance.Sensitive!.History.Should().BeEquivalentTo(stored!.History);
        await FindAction(provider, "ExecutionDetail:Actions:ViewCatalog").ClickAsync();
        new Uri(navigation.Uri).AbsolutePath.Should().Be(
            $"/job-scheduler/jobs/{Uri.EscapeDataString(execution.Template.OwnerKey)}/{Uri.EscapeDataString(execution.Template.JobKey)}");
    }

    [Fact]
    public async Task ExecutionLedgerState_WhenDisposedDuringAuthorization_ShouldCancelAndJoinTheLoad()
    {
        await using var context = new JobSchedulerUiTestContext();
        context.Access.BlockAuthorization();
        var state = context.Services.GetRequiredService<JobExecutionsStateFactory>().CreatePageState();

        var load = state.InitializeAsync();
        await context.Access.AuthorizationStarted.WaitAsync(Xunit.TestContext.Current.CancellationToken);
        await state.DisposeAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);
        state.IsDisposed.Should().BeTrue();
        state.Executions.Should().BeEmpty();
    }

    [Fact]
    public async Task ExecutionsDeepLink_ShouldApplyStatesAndRequestedInstanceFilter()
    {
        await using var context = new JobSchedulerUiTestContext();
        var execution = await context.Store.EnqueueAsync(new JobEnqueueRequest
        {
            SchedulerScopeKey = JobSchedulerUiTestContext.SCOPE,
            InstanceId = "execution-deep-link-0001",
            JobKey = context.TriggeredDefinition.Declaration.JobKey,
            OwnerKey = context.TriggeredDefinition.OwnerKey,
            JobArgs = "{}",
            AvailableAtUtc = DateTimeOffset.UtcNow
        }, Xunit.TestContext.Current.CancellationToken);

        await using var state = context.Services.GetRequiredService<JobExecutionsStateFactory>().CreatePageState();
        state.ApplyInitialQuery("queued,Running,invalid", execution.InstanceId);
        await state.InitializeAsync();
        await state.LoadTableAsync(new ExecutionPageRequest(1, 20), Xunit.TestContext.Current.CancellationToken);

        state.SelectedStates.Should().BeEquivalentTo(
            [JobExecutionState.Queued, JobExecutionState.Running]);
        state.SearchText.Should().Be(execution.InstanceId);
        state.Executions.Should().ContainSingle(item => item.InstanceId == execution.InstanceId);
    }

    [Fact]
    public async Task ExecutionCancellation_ShouldReauthorizeBeforePersistingAndReloadThroughTableState()
    {
        await using var context = new JobSchedulerUiTestContext();
        var execution = await context.Store.EnqueueAsync(new JobEnqueueRequest
        {
            SchedulerScopeKey = JobSchedulerUiTestContext.SCOPE,
            InstanceId = "execution-cancel-test-0001",
            JobKey = context.TriggeredDefinition.Declaration.JobKey,
            OwnerKey = context.TriggeredDefinition.OwnerKey,
            JobArgs = "{}",
            AvailableAtUtc = DateTimeOffset.UtcNow
        }, Xunit.TestContext.Current.CancellationToken);
        await using var state = context.Services.GetRequiredService<JobExecutionsStateFactory>().CreatePageState();
        await state.InitializeAsync();

        context.Access.IsAuthorized = false;
        var denied = await state.RequestCancellationAsync(execution.InstanceId);
        denied.IsAuthorized.Should().BeFalse();
        var unchanged = await context.Store.GetExecutionAsync(
            JobSchedulerUiTestContext.SCOPE,
            execution.InstanceId,
            Xunit.TestContext.Current.CancellationToken);
        unchanged!.State.Should().Be(JobExecutionState.Queued);

        context.Access.IsAuthorized = true;
        var applied = await state.RequestCancellationAsync(execution.InstanceId);
        applied.Status.Should().Be(JobCancellationStatus.Cancelled);
        await state.LoadTableAsync(new ExecutionPageRequest(1, 20), Xunit.TestContext.Current.CancellationToken);
        state.Executions.Should().ContainSingle(item =>
            item.InstanceId == execution.InstanceId && item.State == JobExecutionState.Cancelled);
    }

    // Simulate the local browser adapter's acknowledgement and complete submission, not a second button path.
    private static Task SubmitPolicyAsync(IRenderedComponent<JobPolicyDialog> editor, Dictionary<string, string> fields, string mode)
    {
        var id = editor.Find("form").Id!;
        return editor.InvokeAsync(async () =>
        {
            editor.Instance.AcknowledgeEdit(id, 1);
            await editor.Instance.SubmitAsync(id, 1, 1, fields, mode);
        });
    }

    private static Dictionary<string, string> EmptyOperationalPolicyFields() => new()
    {
        ["MaxDays"] = string.Empty,
        ["MaxRecords"] = string.Empty,
        ["ExecutionTimeout"] = string.Empty,
        ["RetryCount"] = string.Empty,
        ["MaxConcurrency"] = string.Empty
    };

    private static AngleSharp.Dom.IElement FindAction<T>(IRenderedComponent<T> surface, string label)
        where T : IComponent => surface.FindAll("button")
        .Single(button => string.Equals(button.TextContent.Trim(), label, StringComparison.Ordinal));

    private static async Task SetManualSuppressionAsync(JobSchedulerUiTestContext context)
    {
        await context.Store.SynchronizeRecurringScheduleAsync(
            new RecurringScheduleSynchronization
            {
                CursorKey = new RecurringScheduleCursorKey
                {
                    SchedulerScopeKey = JobSchedulerUiTestContext.SCOPE,
                    OwnerKey = JobSchedulerUiTestContext.OWNER,
                    JobKey = context.RecurringDefinition.Declaration.JobKey
                },
                HostSuspensionReasons = JobRecurringScheduleSuspensionReason.Manual
            },
            Xunit.TestContext.Current.CancellationToken);
    }
}
