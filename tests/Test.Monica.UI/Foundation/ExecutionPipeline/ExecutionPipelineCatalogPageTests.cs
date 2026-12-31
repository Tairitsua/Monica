using AwesomeAssertions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Execution.Models;
using Monica.Core.Modularity.Models;
using Monica.Core.UI.Pages;
using Monica.Core.UI.ExecutionPipeline.Models;
using Monica.Modules;
using Xunit;

namespace Test.Monica.UI.ExecutionPipeline;

public sealed class ExecutionPipelineCatalogPageTests
{
    [Fact]
    public async Task Empty_observed_catalog_explains_when_exact_plans_appear()
    {
        var snapshot = ExecutionPipelineUiTestContext.CreateSnapshot(
            registrations: [ExecutionPipelineUiTestContext.CreateRegistration("LoggingBehavior", 100)]);
        await using var context = new ExecutionPipelineUiTestContext(snapshot);

        var cut = context.Render<ExecutionPipelinePage>();

        await cut.WaitForAssertionAsync(() =>
            cut.Markup.Should().Contain("Pipeline:NoPlansTitle").And.Contain("Pipeline:NoPlans"), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Page_disposal_is_idempotent_after_initial_capture()
    {
        await using var context = new ExecutionPipelineUiTestContext(
            ExecutionPipelineUiTestContext.CreateSnapshot());
        var cut = context.Render<ExecutionPipelinePage>();

        await cut.WaitForAssertionAsync(() =>
            cut.Markup.Should().Contain("Pipeline:DisplayLabel"), TimeSpan.FromSeconds(10));

        await cut.InvokeAsync(() => cut.Instance.DisposeAsync().AsTask());
        await cut.InvokeAsync(() => cut.Instance.DisposeAsync().AsTask());
    }

    [Fact]
    public void Ready_plans_match_registered_behaviors_by_identity_including_the_direct_path()
    {
        var authorization = ExecutionPipelineUiTestContext.CreateRegistration("AuthorizationBehavior", -1000);
        var timing = ExecutionPipelineUiTestContext.CreateRegistration("TimingBehavior", 1000);
        var chained = ExecutionPipelineUiTestContext.CreatePlan(
            "ApproveOrder",
            behaviors:
            [
                ExecutionPipelineUiTestContext.CreateBehavior(1, "AuthorizationBehavior", -1000),
                ExecutionPipelineUiTestContext.CreateBehavior(2, "TimingBehavior", 1000)
            ]);
        var direct = ExecutionPipelineUiTestContext.CreatePlan("DirectOperation");
        var snapshot = ExecutionPipelineUiTestContext.CreateSnapshot([chained, direct], [authorization, timing]);
        var view = new ExecutionPipelineView(snapshot, previous: null);

        var registration = view.FindRegistration(authorization.BehaviorType.Diagnostics.AssemblyQualifiedName)!;
        registration.Name.Should().Be("Example.AuthorizationBehavior");
        registration.Applied.Should().Be(1);
        registration.Registration.Lifetime.Should().Be(ServiceLifetime.Scoped);
        registration.Registration.SourceModuleKey.Should().Be(ModuleKey.FromModuleType(typeof(ModuleExecutionPipeline)));
        registration.Registration.HasDescriptorFilter.Should().BeTrue();
        var query = new ExecutionPipelineQuery(Behavior: registration.Key);
        var row = view.Filter(query).Should().ContainSingle().Which;
        row.Plan.Behaviors.Select(link => link.Order).Should().Equal(-1000, 1000);
        view.Filter(query with { Applied = "0" }).Should().ContainSingle().Which.Plan.Should().Be(direct);
    }

    [Fact]
    public void Faulted_plans_retain_error_evidence_and_are_excluded_from_unapplied_behavior_counts()
    {
        var error = new ExecutionPipelinePlanErrorSnapshot(
            "System.InvalidOperationException", "Descriptor filter rejected the operation.");
        var plan = ExecutionPipelineUiTestContext.CreatePlan("FaultedOperation",
            ExecutionPipelinePlanStatus.Faulted, error: error);
        var registration = ExecutionPipelineUiTestContext.CreateRegistration("AuthorizationBehavior", -1000);
        var snapshot = ExecutionPipelineUiTestContext.CreateSnapshot([plan], [registration]);
        var view = new ExecutionPipelineView(snapshot, previous: null);

        view.Faulted.Should().ContainSingle().Which.Plan.Error.Should().Be(error);
        view.Ready.Should().BeEmpty();
        view.Blocking.Should().Be(1);
        view.Filter(new ExecutionPipelineQuery(Behavior: view.Registrations.Single().Key, Applied: "0"))
            .Should().BeEmpty();
    }

    [Fact]
    public void Search_matches_applied_behavior_and_source_module_names()
    {
        var plan = ExecutionPipelineUiTestContext.CreatePlan(
            "ApproveOrder",
            behaviors: [ExecutionPipelineUiTestContext.CreateBehavior(1, "AuthorizationBehavior", -1000)]);
        var snapshot = ExecutionPipelineUiTestContext.CreateSnapshot(plans: [plan]);
        var view = new ExecutionPipelineView(snapshot, previous: null);

        view.Filter(new(Q: "AuthorizationBehavior")).Should().ContainSingle().Which.Plan.Id.Should().Be(plan.Id);
        view.Filter(new(Q: "ExecutionPipeline")).Should().ContainSingle().Which.Plan.Id.Should().Be(plan.Id);
        view.Filter(new(Q: "missing-behavior")).Should().BeEmpty();
    }

    [Fact]
    public void Clearing_filters_restores_the_complete_capture()
    {
        var plan = ExecutionPipelineUiTestContext.CreatePlan("ApproveOrder");
        var other = ExecutionPipelineUiTestContext.CreatePlan("InspectOrder", isBusinessOperation: false);
        var snapshot = ExecutionPipelineUiTestContext.CreateSnapshot([plan, other]);
        var view = new ExecutionPipelineView(snapshot, previous: null);
        var query = new ExecutionPipelineQuery(Point: plan.Descriptor.Point.Value, Business: "yes",
            Tx: plan.Descriptor.TransactionMode.ToString(), Status: plan.Status.ToString());

        view.Filter(query).Should().ContainSingle().Which.Plan.Should().Be(plan);
        view.Filter(query with { Point = "missing" }).Should().BeEmpty();
        view.Filter(query with { Status = "missing" }).Should().BeEmpty();
        view.Filter(query with { Tx = "missing" }).Should().BeEmpty();
        view.Filter(new ExecutionPipelineQuery()).Select(row => row.Plan).Should().Equal(plan, other);
    }
}
