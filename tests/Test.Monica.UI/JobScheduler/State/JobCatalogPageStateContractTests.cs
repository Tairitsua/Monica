using Monica.JobScheduler.UI.Support;
using Monica.Core.Results;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Models.Definitions;
using Monica.JobScheduler.Models.Operations;
using NSubstitute;
using Test.Monica.JobScheduler.UI.Infrastructure;
using Xunit;

namespace Test.Monica.JobScheduler.UI.State;

public sealed class JobCatalogPageStateContractTests
{
    private static readonly TimeSpan ObservationTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task BatchAdmission_RejectsReplacedTargetsAndPagesButKeepsVisibleSelections()
    {
        var token = TestContext.Current.CancellationToken;
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(token);
        await using var state = boundary.CreateCatalog();
        var page = await state.LoadTableAsync(Table(), token);
        state.ToggleSelection(page.Items[0]);
        var displayed = state.CaptureSelection();
        Assert.True(state.IsCurrent(displayed));

        state.ToggleSelection(page.Items[0]);
        state.ToggleSelection(page.Items[1]);
        Assert.False(state.IsCurrent(displayed));
        var replacement = state.CaptureSelection();
        Assert.True(state.IsCurrent(replacement));

        await state.LoadTableAsync(Table(), token);
        Assert.False(state.IsCurrent(replacement));
        Assert.Equal(page.Items[1].Definition.Id, Assert.Single(state.SelectedJobIds));
        Assert.True(state.IsCurrent(state.CaptureSelection()));

        await state.LoadTableAsync(new(1, 1), token);
        Assert.Empty(state.SelectedJobIds);
    }

    [Fact]
    public async Task RefreshCompositionAsync_WhenViewIsRevokedDuringSampleRead_ShouldDiscardPreviouslyAcceptedEvidence()
    {
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(TestContext.Current.CancellationToken);
        await using var state = boundary.CreateCatalog();
        await state.InitializeAsync();
        Assert.NotEmpty(state.Catalog);
        boundary.LoadCatalog = (query, token) =>
        {
            boundary.Permissions.Allow = (_, _) => false;
            return boundary.Store.QueryOperationalSummariesAsync(SchedulerStateTestBoundary.Scope, query, token);
        };

        await state.RefreshCompositionAsync();

        Assert.False(state.IsAuthorized);
        Assert.Empty(state.Catalog);
        Assert.Empty(state.Evidence);
        Assert.Empty(state.SelectedJobIds);
    }

    [Fact]
    public async Task ApplyInitialQuery_WhenOwnerContainsWhitespaceAndReservedUnicode_ShouldQueryItsExactStoredIdentity()
    {
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(TestContext.Current.CancellationToken);
        await boundary.Store.SyncOwnerSnapshotAsync(new JobOwnerSnapshot(
            SchedulerStateTestBoundary.Scope, SchedulerStateTestBoundary.Owner.Trim(),
            [new JobDeclaration { JobKey = SchedulerStateTestBoundary.Job, JobName = "Other owner", JobType = JobType.Triggered, JobArgsKey = "Test.JobArgs" }]),
            TestContext.Current.CancellationToken);
        await using var state = boundary.CreateCatalog();
        state.ApplyInitialQuery(null, SchedulerStateTestBoundary.Owner);
        await ObserveAsync(state.InitializeAsync());
        var page = await state.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
        var items = page.Items;
        Assert.NotNull(items);

        Assert.Equal(SchedulerStateTestBoundary.Owner, state.OwnerId);
        Assert.Equal(2, page.TotalCount);
        Assert.All(items, item => Assert.Equal(SchedulerStateTestBoundary.Owner, item.Definition.OwnerKey));
        Assert.Contains(state.Catalog, item => item.Definition.OwnerKey == SchedulerStateTestBoundary.Owner.Trim());
    }

    [Fact]
    public async Task LoadTableAsync_WhenRequestsOverlap_ShouldRetainEachFrozenQueryAndReturnItsOwnPage()
    {
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(TestContext.Current.CancellationToken);
        const string otherOwner = "alternate-owner";
        await boundary.Store.SyncOwnerSnapshotAsync(new JobOwnerSnapshot(SchedulerStateTestBoundary.Scope, otherOwner,
        [
            new JobDeclaration { JobKey = SchedulerStateTestBoundary.Job, JobName = "Alpha report", JobType = JobType.Triggered, JobArgsKey = "Test.JobArgs" },
            new JobDeclaration { JobKey = "another-job", JobName = "Alpha review", JobType = JobType.Triggered, JobArgsKey = "Test.JobArgs" }
        ]), TestContext.Current.CancellationToken);
        var authorize = Signal<bool>();
        boundary.Access.Authorize = _ => boundary.Access.Calls == 1 ? authorize.Task : Task.FromResult(true);
        var state = boundary.CreateCatalog();
        try
        {
            state.SearchText = SchedulerStateTestBoundary.Job;
            state.CatalogSort = "name";
            var first = state.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
            state.SearchText = "another-job";
            state.CatalogSort = "owner";
            var second = state.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
            Assert.Empty(boundary.CatalogQueries);
            authorize.TrySetResult(true);
            var firstPage = await first.WaitAsync(ObservationTimeout, TestContext.Current.CancellationToken);
            var secondPage = await second.WaitAsync(ObservationTimeout, TestContext.Current.CancellationToken);
            var firstItems = firstPage.Items;
            var secondItems = secondPage.Items;
            Assert.NotNull(firstItems);
            Assert.NotNull(secondItems);

            Assert.Equal(2, firstPage.TotalCount);
            Assert.Equal(2, secondPage.TotalCount);
            Assert.All(firstItems, item => Assert.Equal(SchedulerStateTestBoundary.Job, item.Definition.Declaration.JobKey));
            Assert.All(secondItems, item => Assert.Equal("another-job", item.Definition.Declaration.JobKey));
            Assert.Equal([otherOwner, SchedulerStateTestBoundary.Owner], firstItems.Select(item => item.Definition.OwnerKey));
            Assert.Equal([SchedulerStateTestBoundary.Owner, otherOwner], secondItems.Select(item => item.Definition.OwnerKey));
            Assert.Equal(secondItems, state.Summaries);
        }
        finally
        {
            authorize.TrySetResult(true);
            await ObserveAsync(state.DisposeAsync().AsTask());
        }
    }

    [Fact]
    public async Task SetSelectedDisabledAsync_WhenSelectionChangesDuringAuthorization_ShouldMutateOnlyConfirmedTargets()
    {
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(TestContext.Current.CancellationToken);
        var state = boundary.CreateCatalog();
        var authorize = Signal<bool>();
        try
        {
            var page = await state.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
            var items = page.Items;
            Assert.NotNull(items);
            var target = items.Single(item => item.Definition.Declaration.JobKey == SchedulerStateTestBoundary.Job);
            var other = items.Single(item => item.Definition.Declaration.JobKey == "another-job");
            state.ToggleSelection(target);
            JobOperationalSummary[] confirmed = [target];
            boundary.Access.Authorize = _ => authorize.Task;
            var mutation = state.SetSelectedDisabledAsync(true, confirmed);
            confirmed[0] = other;
            state.SelectAllRecurring(false);
            state.ToggleSelection(other);
            authorize.TrySetResult(true);
            var result = await mutation.WaitAsync(ObservationTimeout, TestContext.Current.CancellationToken);
            var batch = result.Data;
            Assert.False(result.IsFailure());
            Assert.NotNull(batch);
            Assert.Equal(SchedulerStateTestBoundary.Job, Assert.Single(batch.Items).JobKey);
            var targetDefinition = await boundary.Store.GetDefinitionAsync(SchedulerStateTestBoundary.Scope, SchedulerStateTestBoundary.Owner,
                SchedulerStateTestBoundary.Job, TestContext.Current.CancellationToken);
            var otherDefinition = await boundary.Store.GetDefinitionAsync(SchedulerStateTestBoundary.Scope, SchedulerStateTestBoundary.Owner,
                "another-job", TestContext.Current.CancellationToken);
            Assert.True(targetDefinition!.IsDisabled);
            Assert.False(otherDefinition!.IsDisabled);
            Assert.Equal(other.Definition.Id, Assert.Single(state.SelectedJobIds));
        }
        finally
        {
            authorize.TrySetResult(true);
            await ObserveAsync(state.DisposeAsync().AsTask());
        }
    }

    [Fact]
    public async Task SetSelectedDisabledAsync_WhenOneRevisionIsStale_ShouldRetainFailedSelectionAndIndependentSuccessfulItem()
    {
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(TestContext.Current.CancellationToken);
        await using var state = boundary.CreateCatalog();
        var page = await state.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
        var items = page.Items;
        Assert.NotNull(items);
        var stale = items.Single(item => item.Definition.Declaration.JobKey == SchedulerStateTestBoundary.Job);
        state.SelectAllRecurring(true);
        await boundary.Store.UpdatePolicyAsync(SchedulerStateTestBoundary.Scope, SchedulerStateTestBoundary.Owner, SchedulerStateTestBoundary.Job,
            new JobPolicyChange
            {
                Overrides = stale.Definition.Policy.Overrides with { MaxRetainedHistoryRecords = 0 },
                ExpectedConcurrencyStamp = stale.Definition.Policy.ConcurrencyStamp
            }, TestContext.Current.CancellationToken);

        var result = await state.SetSelectedDisabledAsync(true, items.ToArray());

        var batch = result.Data;
        Assert.False(result.IsFailure());
        Assert.NotNull(batch);
        Assert.Equal(1, batch.SucceededCount);
        Assert.Equal(1, batch.FailedCount);
        Assert.Equal(stale.Definition.Id, Assert.Single(state.SelectedJobIds));
        var retained = await boundary.Store.GetDefinitionAsync(SchedulerStateTestBoundary.Scope, SchedulerStateTestBoundary.Owner,
            SchedulerStateTestBoundary.Job, TestContext.Current.CancellationToken);
        Assert.False(retained!.IsDisabled);
        Assert.Equal(0, retained.Policy.Overrides.MaxRetainedHistoryRecords);
        var succeeded = await boundary.Store.GetDefinitionAsync(SchedulerStateTestBoundary.Scope, SchedulerStateTestBoundary.Owner,
            "another-job", TestContext.Current.CancellationToken);
        Assert.True(succeeded!.IsDisabled);
    }

    [Fact]
    public async Task InitializeAsync_WhenFacetReadFails_ShouldDistinguishFailureFromSuccessfulEmptyAndKeepPriorEvidence()
    {
        var boundary = new SchedulerStateTestBoundary { FacetFailure = new IOException("Facet store unavailable.") };
        await boundary.SeedAsync(TestContext.Current.CancellationToken);
        await using var state = boundary.CreateCatalog();
        await ObserveAsync(state.InitializeAsync());
        Assert.False(state.HasLoadedFacets);
        Assert.Empty(state.OwnerFacets);
        Assert.NotNull(state.FacetsError);
        Assert.Equal("Failed to load the scheduler overview.", state.FacetsError);

        boundary.FacetFailure = null;
        await ObserveAsync(state.InitializeAsync());
        Assert.True(state.HasLoadedFacets);
        var accepted = state.OwnerFacets;
        Assert.Equal(2, Assert.Single(accepted).Value);
        Assert.Null(state.FacetsError);
        boundary.FacetFailure = new IOException("Next facet capture failed.");
        await ObserveAsync(state.InitializeAsync());
        Assert.True(state.HasLoadedFacets);
        Assert.Same(accepted, state.OwnerFacets);
        Assert.NotNull(state.FacetsError);
        Assert.Equal("Failed to load the scheduler overview.", state.FacetsError);

        var emptyBoundary = new SchedulerStateTestBoundary();
        await using var empty = emptyBoundary.CreateCatalog();
        await ObserveAsync(empty.InitializeAsync());
        Assert.True(empty.HasLoadedFacets);
        Assert.Empty(empty.OwnerFacets);
        Assert.Null(empty.FacetsError);
    }

    [Fact]
    public async Task DisposeAsync_WhenAuthorizationIgnoresCancellation_ShouldDrainInitializationAndStandaloneAccessCheck()
    {
        var boundary = new SchedulerStateTestBoundary();
        var authorize = Signal<bool>();
        boundary.Access.Authorize = _ => authorize.Task;
        var state = boundary.CreateCatalog();
        var initialization = state.InitializeAsync();
        var reauthorization = state.ReauthorizeAsync();
        var retirement = state.DisposeAsync().AsTask();
        try
        {
            Assert.Same(retirement, state.DisposeAsync().AsTask());
            Assert.False(retirement.IsCompleted);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => state.LoadTableAsync(Table(), TestContext.Current.CancellationToken));
            authorize.TrySetResult(true);
            await ObserveAsync(initialization);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ObserveAsync(reauthorization));
            await ObserveAsync(retirement);
            Assert.False(state.AccessChecked);
            Assert.False(state.HasLoadedFacets);
            Assert.Empty(boundary.CatalogQueries);
        }
        finally
        {
            authorize.TrySetResult(true);
            await ObserveAsync(state.DisposeAsync().AsTask());
        }
    }

    [Fact]
    public async Task SetDisabledAsync_WhenAnotherOperatorChangedThePolicy_ShouldRejectTheStaleEditAndReadTheNewRevision()
    {
        var token = TestContext.Current.CancellationToken;
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(token);
        await using var state = boundary.CreateCatalog();
        var page = new SchedulerPage(2, 1);
        var stale = Assert.Single((await state.LoadTableAsync(page, token)).Items);
        var definition = stale.Definition;
        var latest = await boundary.Store.UpdatePolicyAsync(SchedulerStateTestBoundary.Scope,
            definition.OwnerKey, definition.Declaration.JobKey, new JobPolicyChange
            {
                Overrides = definition.Policy.Overrides with { MaxRetainedHistoryRecords = 0 },
                ExpectedConcurrencyStamp = definition.Policy.ConcurrencyStamp
            }, token);

        var result = await state.SetDisabledAsync(stale, true);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Null(result.Data);
        var refreshed = Assert.Single((await state.LoadTableAsync(page, token)).Items).Definition;
        Assert.Equal(definition.Id, refreshed.Id);
        Assert.Equal(latest.ConcurrencyStamp, refreshed.Policy.ConcurrencyStamp);
        Assert.Equal(0, refreshed.Policy.Overrides.MaxRetainedHistoryRecords);
        Assert.False(refreshed.IsDisabled);
        await boundary.Boundary.Received(1).UpdatePolicyAsync(Arg.Any<string>(), Arg.Any<string>(),
            Arg.Any<string>(), Arg.Any<JobPolicyChange>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SetDisabledAsync_WhenAuthorizationIsRevoked_ShouldClearEvidenceAndLeavePolicyUnchanged()
    {
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(TestContext.Current.CancellationToken);
        await using var state = boundary.CreateCatalog();
        await ObserveAsync(state.InitializeAsync());
        var page = await state.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
        var items = page.Items;
        Assert.NotNull(items);
        var target = items.First();
        boundary.Access.Authorized = false;
        var result = await state.SetDisabledAsync(target, true);
        Assert.True(result.IsFailure());
        Assert.False(state.IsAuthorized);
        Assert.Empty(state.Summaries);
        Assert.Empty(state.OwnerFacets);
        Assert.False(state.HasLoadedFacets);
        var definition = await boundary.Store.GetDefinitionAsync(SchedulerStateTestBoundary.Scope, target.Definition.OwnerKey,
            target.Definition.Declaration.JobKey, TestContext.Current.CancellationToken);
        Assert.False(definition!.IsDisabled);
    }

    [Fact]
    public async Task DisposeAsync_WhenQueryOwnerIsReplaced_ShouldKeepNewPresenceScopeIndependentOfLateRowsAndConfirmation()
    {
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(TestContext.Current.CancellationToken);
        var oldState = boundary.CreateCatalog();
        await using var replacement = boundary.CreateCatalog();
        var pending = Signal<QueryResult<JobOperationalSummary>>();
        try
        {
            oldState.ApplyInitialQuery(true, SchedulerStateTestBoundary.Owner);
            var accepted = await oldState.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
            var oldRows = oldState.Summaries;
            var acceptedItems = accepted.Items;
            Assert.NotNull(acceptedItems);
            Assert.Equal(2, accepted.TotalCount);
            var confirmed = acceptedItems.ToArray();
            Assert.All(confirmed, item =>
            {
                Assert.True(item.Definition.IsPresent);
                Assert.Equal(SchedulerStateTestBoundary.Owner, item.Definition.OwnerKey);
            });
            boundary.LoadCatalog = (_, _) => pending.Task;
            var oldLoad = oldState.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
            var retirement = oldState.DisposeAsync().AsTask();
            Assert.False(retirement.IsCompleted);

            await boundary.Store.SyncOwnerSnapshotAsync(
                new JobOwnerSnapshot(SchedulerStateTestBoundary.Scope, SchedulerStateTestBoundary.Owner, [])
                {
                    ExpectedPreviousManifestHash = await boundary.Store.GetOwnerManifestHashAsync(
                        SchedulerStateTestBoundary.Scope, SchedulerStateTestBoundary.Owner, TestContext.Current.CancellationToken)
                },
                TestContext.Current.CancellationToken);
            boundary.LoadCatalog = null;
            replacement.ApplyInitialQuery(false, SchedulerStateTestBoundary.Owner);
            await ObserveAsync(replacement.InitializeAsync());
            var replacementPage = await replacement.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
            var replacementItems = replacementPage.Items;
            Assert.NotNull(replacementItems);
            Assert.Equal(2, replacementPage.TotalCount);
            Assert.All(replacementItems, item => Assert.False(item.Definition.IsPresent));
            Assert.Null(replacement.SelectedJobType);
            Assert.Equal(SchedulerStateTestBoundary.Owner, replacement.OwnerId);
            var replacementRows = replacement.Summaries;
            var selected = replacementItems.First();
            replacement.ToggleSelection(selected);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => oldState.SetSelectedDisabledAsync(true, confirmed));
            pending.TrySetResult(new([.. confirmed], accepted.TotalCount));
            // Linked cancellation may race the caller's result; retired owners must never adopt that result.
            try { await ObserveAsync(oldLoad); }
            catch (OperationCanceledException) { }
            await ObserveAsync(retirement);
            Assert.Same(oldRows, oldState.Summaries);
            Assert.Same(replacementRows, replacement.Summaries);
            Assert.Equal(selected.Definition.Id, Assert.Single(replacement.SelectedJobIds));
            var definition = await boundary.Store.GetDefinitionAsync(SchedulerStateTestBoundary.Scope,
                selected.Definition.OwnerKey, selected.Definition.Declaration.JobKey, TestContext.Current.CancellationToken);
            Assert.False(definition!.IsDisabled);
            Assert.All(replacement.Summaries, item => Assert.Equal(SchedulerStateTestBoundary.Owner, item.Definition.OwnerKey));
        }
        finally
        {
            pending.TrySetResult(new([], 0));
            await ObserveAsync(oldState.DisposeAsync().AsTask());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MutationAsync_WhenAuthorizationThrows_ShouldReturnLocalFailureWithoutPolicyOrQueueMutation(bool runNow)
    {
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(TestContext.Current.CancellationToken);
        await using var state = boundary.CreateCatalog();
        var page = await state.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
        var items = page.Items;
        Assert.NotNull(items);
        var target = items.First();
        boundary.Access.Authorize = _ => throw new IOException("Operator access lookup unavailable.");

        if (runNow)
        {
            var result = await state.RunRecurringNowAsync(target);
            var error = result;
            Assert.True(result.IsFailure());
            Assert.Equal("Operator access lookup unavailable.", error.Message);
        }
        else
        {
            var result = await state.SetDisabledAsync(target, true);
            var error = result;
            Assert.True(result.IsFailure());
            Assert.Equal("Operator access lookup unavailable.", error.Message);
        }
        Assert.Equal("Operator access lookup unavailable.", state.Error);
        Assert.True(state.AccessChecked);
        Assert.False(state.IsAuthorized);
        Assert.False(state.IsMutating);
        Assert.Empty(state.Summaries);
        Assert.DoesNotContain(boundary.Boundary.ReceivedCalls(), call =>
            call.GetMethodInfo().Name is "UpdatePolicyAsync" or "RunRecurringNowAsync");
        var durable = await boundary.Store.GetOperationalSummaryAsync(SchedulerStateTestBoundary.Scope,
            target.Definition.Id, TestContext.Current.CancellationToken);
        Assert.NotNull(durable);
        Assert.False(durable.Definition.IsDisabled);
        Assert.Equal(0, durable.QueuedExecutionCount);
    }

    [Fact]
    public async Task SetSelectedDisabledAsync_WhenAuthorizationThrows_ShouldRejectAllConfirmedMutationsWithLocalError()
    {
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(TestContext.Current.CancellationToken);
        await using var state = boundary.CreateCatalog();
        var page = await state.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
        var items = page.Items;
        Assert.NotNull(items);
        state.SelectAllRecurring(true);
        boundary.Access.Authorize = _ => Task.FromException<bool>(new IOException("Batch access unavailable."));

        var result = await state.SetSelectedDisabledAsync(true, items.ToArray());

        var error = result;
        Assert.True(result.IsFailure());
        Assert.Equal("Batch access unavailable.", error.Message);
        Assert.Equal("Batch access unavailable.", state.Error);
        Assert.False(state.IsAuthorized);
        Assert.Empty(state.SelectedJobIds);
        Assert.DoesNotContain(boundary.Boundary.ReceivedCalls(), call => call.GetMethodInfo().Name == "UpdatePolicyAsync");
        foreach (var target in items)
        {
            var definition = await boundary.Store.GetDefinitionAsync(SchedulerStateTestBoundary.Scope,
                target.Definition.OwnerKey, target.Definition.Declaration.JobKey, TestContext.Current.CancellationToken);
            Assert.NotNull(definition);
            Assert.False(definition.IsDisabled);
        }
    }

    [Fact]
    public async Task ReauthorizeAsync_WhenAuthorizationThrows_ShouldRejectAccessLocallyAndClearInaccessibleEvidence()
    {
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(TestContext.Current.CancellationToken);
        await using var state = boundary.CreateCatalog();
        await ObserveAsync(state.InitializeAsync());
        await state.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
        Assert.NotEmpty(state.Summaries);
        Assert.True(state.HasLoadedFacets);
        var acceptedReadCount = boundary.CatalogQueries.Count;
        boundary.Access.Authorize = _ => throw new IOException("Access service unavailable.");

        Assert.False(await state.ReauthorizeAsync());

        Assert.True(state.AccessChecked);
        Assert.False(state.IsAuthorized);
        Assert.Equal("Access service unavailable.", state.Error);
        Assert.Empty(state.Summaries);
        Assert.Empty(state.OwnerFacets);
        Assert.False(state.HasLoadedFacets);
        Assert.Equal(acceptedReadCount, boundary.CatalogQueries.Count);
    }

    [Fact]
    public async Task ReauthorizeAsync_WhenAccessProviderCancels_ShouldPreserveCancellationInsteadOfInventingDenial()
    {
        var boundary = new SchedulerStateTestBoundary();
        await boundary.SeedAsync(TestContext.Current.CancellationToken);
        await using var state = boundary.CreateCatalog();
        await state.LoadTableAsync(Table(), TestContext.Current.CancellationToken);
        var accepted = state.Summaries;
        boundary.Access.Authorize = _ => Task.FromCanceled<bool>(new CancellationToken(canceled: true));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => state.ReauthorizeAsync());

        Assert.True(state.IsAuthorized);
        Assert.Same(accepted, state.Summaries);
        Assert.Null(state.Error);
        Assert.Single(boundary.CatalogQueries);
    }

    private static SchedulerPage Table() => new(1, 20);
    private static Task ObserveAsync(Task task) => task.WaitAsync(ObservationTimeout, TestContext.Current.CancellationToken);
    private static TaskCompletionSource<T> Signal<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
