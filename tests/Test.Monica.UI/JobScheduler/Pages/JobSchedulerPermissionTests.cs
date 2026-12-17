using Monica.JobScheduler.UI.UIJobScheduler.Support;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.UI.Components;
using Monica.JobScheduler.UI.Pages;
using Monica.JobScheduler.UI.UIJobScheduler.Components;
using Monica.JobScheduler.UI.UIJobScheduler.State;
using Monica.Modules;
using Monica.UI.Shared.Components.Dialogs;
using Test.Monica.JobScheduler.UI.Infrastructure;
using Xunit;
using static Monica.Modules.JobSchedulerPermissions;

namespace Test.Monica.JobScheduler.UI.Pages;

public sealed class JobSchedulerPermissionTests
{
    private static bool Demo(string permission, JobAuthorizationResource? _) => permission == View;

    [Fact]
    public async Task JobDetail_WhenCallerOrSelectedJobChanges_ShouldReevaluateRunAndPolicyIndependently()
    {
        await using var context = new JobSchedulerUiTestContext();
        context.Permissions.RequireTargets = true;
        context.Permissions.Allow = Demo;
        var target = new JobAuthorizationResource(JobSchedulerUiTestContext.SCOPE, JobSchedulerUiTestContext.OWNER,
            context.RecurringDefinition.Declaration.JobKey);
        var page = context.Render<JobDefinitionDetailPage>(parameters => parameters
            .Add(component => component.OwnerKey, target.OwnerKey)
            .Add(component => component.JobKey, target.JobKey!));

        void AssertRecurringActions(bool run, bool edit) => page.WaitForAssertion(() =>
        {
            var header = page.FindComponent<JobDefinitionDetailHeader>();
            Assert.Equal(run, Enabled(header, "Workspace:RunNow"));
            Assert.Equal(edit, Enabled(header, "Workspace:PauseSchedule"));
            Assert.Equal(edit, Enabled(header, "Workspace:EditCron"));
            Assert.Equal(edit, Enabled(header, "Workspace:EditPolicy"));
        });

        AssertRecurringActions(false, false);
        await page.InvokeAsync(() => context.Permissions.ChangeCaller((permission, resource) =>
            permission == View || permission == Trigger && resource == target));
        AssertRecurringActions(true, false);
        await page.InvokeAsync(() => context.Permissions.ChangeCaller((permission, resource) =>
            permission == View || permission == UpdatePolicy && resource == target));
        AssertRecurringActions(false, true);

        page.Render(parameters => parameters
            .Add(component => component.OwnerKey, target.OwnerKey)
            .Add(component => component.JobKey, context.TriggeredDefinition.Declaration.JobKey));
        page.WaitForAssertion(() =>
        {
            var header = page.FindComponent<JobDefinitionDetailHeader>();
            Assert.Equal(context.TriggeredDefinition.Id, header.Instance.Summary.Definition.Id);
            Assert.False(Enabled(header, "Catalog:Actions:Trigger"));
            Assert.False(Enabled(header, "Workspace:EditPolicy"));
        });
        await page.InvokeAsync(() => context.Permissions.ChangeCaller((_, _) => true));
        page.WaitForAssertion(() =>
        {
            var header = page.FindComponent<JobDefinitionDetailHeader>();
            Assert.True(Enabled(header, "Catalog:Actions:Trigger"));
            Assert.True(Enabled(header, "Workspace:EditPolicy"));
        });
        await page.InvokeAsync(() => context.Permissions.ChangeCaller((_, _) => false));
        page.WaitForAssertion(() => Assert.Empty(page.FindComponents<JobDefinitionDetailHeader>()));
        await page.InvokeAsync(() => context.Permissions.ChangeCaller(Demo));
        page.WaitForAssertion(() => Assert.False(Enabled(page.FindComponent<JobDefinitionDetailHeader>(), "Workspace:EditPolicy")));
    }

    [Fact]
    public async Task Catalog_WhenBatchPermissionChanges_ShouldOnlySelectEditableRecurringJobs()
    {
        await using var context = new JobSchedulerUiTestContext();
        context.Permissions.RequireTargets = true;
        context.Permissions.Allow = Demo;
        await using var state = context.Services.GetRequiredService<JobCatalogPageStateFactory>().Create(20);
        var table = new SchedulerPage(1, 20);
        await state.LoadTableAsync(table, Xunit.TestContext.Current.CancellationToken);
        state.SelectAllRecurring(true);
        Assert.Empty(state.SelectedJobIds);

        context.Permissions.Allow = (permission, resource) => permission == View ||
            permission == UpdatePolicy && resource?.JobKey == context.RecurringDefinition.Declaration.JobKey;
        await state.LoadTableAsync(table, Xunit.TestContext.Current.CancellationToken);
        state.SelectAllRecurring(true);
        Assert.Equal(context.RecurringDefinition.Id, Assert.Single(state.SelectedJobIds));
        context.Permissions.Allow = Demo;
        await state.LoadTableAsync(table, Xunit.TestContext.Current.CancellationToken);
        Assert.Empty(state.SelectedJobIds);
    }

    [Fact]
    public async Task ExecutionInspector_WhenCallerChanges_ShouldKeepTrajectoryAndRevokePayloadAndCancelSeparately()
    {
        await using var context = new JobSchedulerUiTestContext();
        context.Permissions.RequireTargets = true;
        context.Permissions.Allow = Demo;
        var execution = await context.Store.EnqueueAsync(new JobEnqueueRequest
        {
            SchedulerScopeKey = JobSchedulerUiTestContext.SCOPE,
            OwnerKey = JobSchedulerUiTestContext.OWNER,
            JobKey = context.TriggeredDefinition.Declaration.JobKey,
            InstanceId = "operator-inspector",
            JobArgs = """{"report":"private-arguments"}"""
        }, Xunit.TestContext.Current.CancellationToken);
        var target = new JobAuthorizationResource(JobSchedulerUiTestContext.SCOPE, execution.Template.OwnerKey, execution.Template.JobKey);
        context.Services.GetRequiredService<MoDialogs>().Open<ExecutionDetailDialog>("Execution",
            new Dictionary<string, object?> { [nameof(ExecutionDetailDialog.InstanceId)] = execution.InstanceId });
        var provider = context.DialogOutlet;

        void AssertInspector(bool sensitive, bool cancel) => provider.WaitForAssertion(() =>
        {
            var ledger = provider.FindComponent<ExecutionHistoryLedger>().Instance;
            var facts = provider.FindComponent<ExecutionEvidenceFacts>().Instance;
            Assert.NotEmpty(ledger.Entries);
            Assert.Equal(sensitive, ledger.Sensitive is not null);
            Assert.Equal(sensitive ? execution.JobArgs : null, facts.Sensitive?.JobArgs);
            Assert.Equal(cancel, Enabled(provider, "Executions:Actions:Cancel"));
            if (!sensitive) Assert.DoesNotContain("private-arguments", provider.Markup);
        });

        AssertInspector(false, false);
        await provider.InvokeAsync(() => context.Permissions.ChangeCaller((permission, resource) =>
            permission == View || permission == Cancel && resource == target));
        AssertInspector(false, true);
        await provider.InvokeAsync(() => context.Permissions.ChangeCaller((permission, resource) =>
            permission == View || permission == ViewSensitive && resource == target));
        AssertInspector(true, false);
        await provider.InvokeAsync(() => context.Permissions.ChangeCaller(Demo));
        AssertInspector(false, false);
    }

    private static bool Enabled<T>(IRenderedComponent<T> surface, string label) where T : IComponent =>
        surface.FindAll("button").Any(button => button.TextContent.Trim() == label && !button.HasAttribute("disabled"));
}
