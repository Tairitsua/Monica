using Xunit;
using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.State;
using Monica.Core.Results;
using NSubstitute;

namespace Test.Monica.Configuration.UI.State;

public sealed class ConfigurationSnapshotsStateTests
{
    [Fact]
    public async Task Route_ShouldOnlyReadRequestedPairAndRestoreDefaultsWhenCleared()
    {
        var reads = new List<(long, long)>();
        await using var state = State((origin, target) =>
        {
            reads.Add((origin, target));
            return Task.FromResult(Result.Success(Comparison(origin, target)));
        });

        await state.LoadAsync((3, 2));
        await state.ApplyRouteAsync(3, 2);
        Assert.Equal(new[] { (3L, 2L) }, reads);
        await state.ApplyRouteAsync(null, null);
        Assert.Equal(new[] { (3L, 2L), (1L, 3L) }, reads);
    }

    [Theory]
    [InlineData(99, 2)]
    [InlineData(2, 99)]
    [InlineData(99, 98)]
    public async Task MissingRouteVersion_ShouldNeverSubstituteAnotherComparison(long origin, long target)
    {
        var reads = 0;
        await using var state = State((a, b) =>
        {
            reads++;
            return Task.FromResult(Result.Success(Comparison(a, b)));
        });
        await state.LoadAsync((origin, target));
        Assert.Equal(0, reads);
        Assert.Equal(origin, state.OriginVersion);
        Assert.Equal(target, state.TargetVersion);
        Assert.Null(state.SelectedComparison);
        Assert.Equal("Snapshots:Compare:OutsideList", state.ComparisonError);

        await state.ApplyRouteAsync(2, 1);
        Assert.NotNull(state.SelectedComparison);
        Assert.Null(state.ComparisonError);
        await state.ApplyRouteAsync(origin, target);
        Assert.Null(state.SelectedComparison);
        Assert.Equal("Snapshots:Compare:OutsideList", state.ComparisonError);
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task SelectionDuringListRead_ShouldWinWithoutReadingTheEarlierPair()
    {
        var pending = NewCompletion<Result<IReadOnlyList<ConfigurationSnapshotSummary>>>();
        var reads = new List<(long, long)>();
        await using var state = State((a, b) =>
        {
            reads.Add((a, b));
            return Task.FromResult(Result.Success(Comparison(a, b)));
        }, load: () => pending.Task);

        var load = state.LoadAsync((1, 2));
        await state.ApplyRouteAsync(2, 1);
        pending.SetResult(Versions([new() { SnapshotId = 2 }, new() { SnapshotId = 1 }]));
        await ObserveAsync(load);
        Assert.Equal(new[] { (2L, 1L) }, reads);
    }

    [Fact]
    public async Task Selection_WhenCachedPairSupersedesPendingRead_ShouldKeepCachedPair()
    {
        var pending = NewCompletion<Result<ConfigurationSnapshotComparison>>();
        var calls = new List<(long, long)>();
        await using var state = State((origin, target) =>
        {
            calls.Add((origin, target));
            return origin == 2 ? pending.Task : Task.FromResult(Result.Success(Comparison(origin, target)));
        });
        await ObserveAsync(state.LoadAsync());
        var cached = Assert.IsType<ConfigurationSnapshotComparison>(state.SelectedComparison);
        var older = state.SelectComparisonAsync(2, 3);
        Assert.True(state.ComparisonLoading);

        await ObserveAsync(state.SelectComparisonAsync(1, 3));
        Assert.Same(cached, state.SelectedComparison);
        Assert.False(state.ComparisonLoading);
        pending.SetResult(Result.Success(Comparison(2, 3)));
        await ObserveAsync(older);
        Assert.Same(cached, state.SelectedComparison);
        Assert.Equal(1, state.OriginVersion);
        Assert.Equal(3, state.TargetVersion);
        Assert.Equal(new[] { (1L, 3L), (2L, 3L) }, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Selection_WhenClearedOrRejected_ShouldRetirePendingComparison(bool invalidPair)
    {
        var pending = NewCompletion<Result<ConfigurationSnapshotComparison>>();
        await using var state = State((origin, target) => origin == 2
            ? pending.Task : Task.FromResult(Result.Success(Comparison(origin, target))));
        await ObserveAsync(state.LoadAsync());
        var older = state.SelectComparisonAsync(2, 3);
        await ObserveAsync(invalidPair ? state.SelectComparisonAsync(99, 3)
            : state.CompareWithPreviousAsync(new() { SnapshotId = 1 }));
        pending.SetResult(Result.Success(Comparison(2, 3)));
        await ObserveAsync(older);
        Assert.Null(state.SelectedComparison);
        Assert.False(state.ComparisonLoading);
        if (invalidPair) Assert.NotNull(state.ComparisonError);
        else Assert.Null(state.OriginVersion);
    }

    [Fact]
    public async Task LatestSelection_ShouldCompareAnEqualPairRatherThanClearSelection()
    {
        await using var state = State();
        await ObserveAsync(state.LoadAsync());
        await ObserveAsync(state.SelectVersionAsync(3));
        var comparison = Assert.IsType<ConfigurationSnapshotComparison>(state.SelectedComparison);
        Assert.Equal(3, comparison.Origin.Summary.SnapshotId);
        Assert.Equal(3, comparison.Target.Summary.SnapshotId);
        Assert.Empty(comparison.Changes);
    }

    [Fact]
    public async Task Reload_ShouldPreserveExplicitReversedPair()
    {
        await using var state = State();
        await ObserveAsync(state.LoadAsync());
        await ObserveAsync(state.SelectComparisonAsync(3, 1));
        await ObserveAsync(state.LoadAsync());
        Assert.Equal(3, state.OriginVersion);
        Assert.Equal(1, state.TargetVersion);
        var comparison = Assert.IsType<ConfigurationSnapshotComparison>(state.SelectedComparison);
        Assert.Equal(3, comparison.Origin.Summary.SnapshotId);
        Assert.Equal(1, comparison.Target.Summary.SnapshotId);
    }

    [Fact]
    public async Task Reload_WhenNewerEmptyLoadCompletesFirst_ShouldRejectOlderList()
    {
        var oldList = NewCompletion<Result<IReadOnlyList<ConfigurationSnapshotSummary>>>();
        var calls = 0;
        await using var state = State(load: () => ++calls == 1 ? oldList.Task : Task.FromResult(Versions([])));
        var older = state.LoadAsync();
        await ObserveAsync(state.LoadAsync());
        oldList.SetResult(Versions([new() { SnapshotId = 99 }]));
        await ObserveAsync(older);
        Assert.True(state.HasLoadedVersions);
        Assert.False(state.HasLoadFailure);
        Assert.False(state.HasVersions);
        Assert.Empty(state.Versions);
        Assert.Null(state.SelectedComparison);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("empty")]
    [InlineData("failure")]
    public async Task Reload_WhenAcceptedListExists_ShouldRetainItUntilNewestOutcomeIsAccepted(string outcome)
    {
        var pending = NewCompletion<Result<IReadOnlyList<ConfigurationSnapshotSummary>>>();
        var calls = 0;
        await using var state = State(load: () => ++calls == 1
            ? Task.FromResult(Versions([new() { SnapshotId = 3 }, new() { SnapshotId = 2 }])) : pending.Task);
        await ObserveAsync(state.LoadAsync());
        var accepted = state.Versions;

        var refresh = state.LoadAsync();

        Assert.True(state.Loading);
        Assert.True(state.HasLoadedVersions);
        Assert.Same(accepted, state.Versions);
        Assert.Equal(new long[] { 3, 2 }, state.Versions.Select(version => version.SnapshotId));
        pending.SetResult(outcome switch
        {
            "failure" => Result.Failure<IReadOnlyList<ConfigurationSnapshotSummary>>("refresh unavailable"),
            "empty" => Versions([]),
            _ => Versions([new() { SnapshotId = 4 }])
        });
        await ObserveAsync(refresh);

        Assert.False(state.Loading);
        Assert.Equal(outcome != "failure", state.HasLoadedVersions);
        Assert.Equal(outcome == "failure", state.HasLoadFailure);
        Assert.Equal(outcome == "failure" ? "refresh unavailable" : null, state.ErrorText);
        if (outcome == "success")
        {
            Assert.Equal(4, Assert.Single(state.Versions).SnapshotId);
            Assert.Equal(4, state.OriginVersion);
            Assert.Equal(4, state.TargetVersion);
        }
        else
        {
            Assert.Empty(state.Versions);
            Assert.Null(state.SelectedComparison);
            Assert.Null(state.OriginVersion);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reload_WhenNewestRefreshFails_ShouldNotRestoreEvidenceFromLateOlderOutcome(bool olderFails)
    {
        var pending = NewCompletion<Result<IReadOnlyList<ConfigurationSnapshotSummary>>>();
        var calls = 0;
        var reports = new List<string>();
        await using var state = State(load: () => ++calls switch
        {
            1 => Task.FromResult(Versions([new() { SnapshotId = 3 }])),
            2 => pending.Task,
            _ => Task.FromResult<Result<IReadOnlyList<ConfigurationSnapshotSummary>>>(Result.Failure<IReadOnlyList<ConfigurationSnapshotSummary>>("newest unavailable"))
        }, reports: reports);
        await ObserveAsync(state.LoadAsync());
        var older = state.LoadAsync();
        await ObserveAsync(state.LoadAsync());
        pending.SetResult(olderFails ? Result.Failure<IReadOnlyList<ConfigurationSnapshotSummary>>("older unavailable") : Versions([new() { SnapshotId = 99 }]));
        await ObserveAsync(older);

        Assert.False(state.Loading);
        Assert.False(state.HasLoadedVersions);
        Assert.Empty(state.Versions);
        Assert.Equal("newest unavailable", state.ErrorText);
        Assert.Null(state.SelectedComparison);
        Assert.Single(reports);
    }

    [Fact]
    public async Task Reload_WhenNewestRefreshSucceeds_ShouldRejectLateOlderEmptyList()
    {
        var pending = NewCompletion<Result<IReadOnlyList<ConfigurationSnapshotSummary>>>();
        var calls = 0;
        await using var state = State(load: () => ++calls switch
        {
            1 => Task.FromResult(Versions([new() { SnapshotId = 3 }])),
            2 => pending.Task,
            _ => Task.FromResult(Versions([new() { SnapshotId = 4 }]))
        });
        await ObserveAsync(state.LoadAsync());
        var older = state.LoadAsync();
        await ObserveAsync(state.LoadAsync());
        var accepted = state.Versions;
        pending.SetResult(Versions([]));
        await ObserveAsync(older);

        Assert.True(state.HasLoadedVersions);
        Assert.False(state.HasLoadFailure);
        Assert.Same(accepted, state.Versions);
        Assert.Equal(4, Assert.Single(state.Versions).SnapshotId);
        Assert.Equal(4, state.OriginVersion);
        Assert.Equal(4, state.TargetVersion);
    }

    [Fact]
    public async Task Load_WhenUnavailableThenEmpty_ShouldKeepThoseEvidenceStatesDistinct()
    {
        var calls = 0;
        await using var state = State(load: () => Task.FromResult(++calls == 1
            ? Result.Failure<IReadOnlyList<ConfigurationSnapshotSummary>>("version store unavailable") : Versions([])));
        await ObserveAsync(state.LoadAsync());
        Assert.False(state.HasLoadedVersions);
        Assert.True(state.HasLoadFailure);
        Assert.Equal("version store unavailable", state.ErrorText);
        Assert.False(state.Loading);
        await ObserveAsync(state.LoadAsync());
        Assert.True(state.HasLoadedVersions);
        Assert.False(state.HasLoadFailure);
        Assert.Null(state.ErrorText);
        Assert.Empty(state.Versions);
    }

    [Fact]
    public async Task Comparison_WhenUnavailable_ShouldNotBeAnEmptySuccessfulComparison()
    {
        await using var state = State((_, _) => Task.FromResult<Result<ConfigurationSnapshotComparison>>(Result.Failure<ConfigurationSnapshotComparison>("snapshot deleted")));
        await ObserveAsync(state.LoadAsync());
        Assert.True(state.HasLoadedVersions);
        Assert.Null(state.SelectedComparison);
        Assert.Equal("snapshot deleted", state.ComparisonError);
        Assert.False(state.ComparisonLoading);
    }

    [Fact]
    public async Task Load_WhenSuccessfulResponseHasNoList_ShouldRemainUnavailable()
    {
        var missing = new Result<IReadOnlyList<ConfigurationSnapshotSummary>> { Status = ResultStatus.Ok };
        await using var state = State(load: () => Task.FromResult(missing));

        await ObserveAsync(state.LoadAsync());

        Assert.False(state.HasLoadedVersions);
        Assert.True(state.HasLoadFailure);
        Assert.Equal("Common:Errors:LoadFailed", state.ErrorText);
        Assert.Empty(state.Versions);
    }

    [Fact]
    public async Task Comparison_WhenSuccessfulResponseHasNoData_ShouldRemainUnavailable()
    {
        var missing = new Result<ConfigurationSnapshotComparison> { Status = ResultStatus.Ok };
        await using var state = State((_, _) => Task.FromResult(missing));

        await ObserveAsync(state.LoadAsync());

        Assert.True(state.HasLoadedVersions);
        Assert.Null(state.SelectedComparison);
        Assert.Equal("Common:Errors:LoadFailed", state.ComparisonError);
        Assert.False(state.ComparisonLoading);
    }

    [Fact]
    public async Task Retirement_ShouldJoinActualTokenlessReadAndRejectLateAdoption()
    {
        var pending = NewCompletion<Result<IReadOnlyList<ConfigurationSnapshotSummary>>>();
        var reports = new List<string>();
        var calls = 0;
        var state = State(load: () => { calls++; return pending.Task; }, reports: reports);
        var load = state.LoadAsync();
        var retirement = state.DisposeAsync().AsTask();
        Assert.Same(retirement, state.DisposeAsync().AsTask());
        Assert.False(retirement.IsCompleted);
        pending.SetResult(Result.Failure<IReadOnlyList<ConfigurationSnapshotSummary>>("late failure"));
        await ObserveAsync(load);
        await ObserveAsync(retirement);
        Assert.Empty(reports);
        Assert.False(state.HasLoadedVersions);
        Assert.Null(state.ErrorText);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ObserveAsync(state.LoadAsync()));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ErrorReporter_ShouldRunOutsideAdmissionGateAndPermitRetirement()
    {
        ConfigurationSnapshotsState? state = null;
        Task? retirement = null;
        state = State(load: () => Task.FromResult<Result<IReadOnlyList<ConfigurationSnapshotSummary>>>(Result.Failure<IReadOnlyList<ConfigurationSnapshotSummary>>("failed")),
            report: _ => retirement = state!.DisposeAsync().AsTask());
        await ObserveAsync(state.LoadAsync());
        Assert.NotNull(retirement);
        await ObserveAsync(retirement);
        Assert.True(state.IsDisposed);
    }

    private static ConfigurationSnapshotsState State(
        Func<long, long, Task<Result<ConfigurationSnapshotComparison>>>? compare = null,
        Func<Task<Result<IReadOnlyList<ConfigurationSnapshotSummary>>>>? load = null,
        List<string>? reports = null, Action<string>? report = null)
    {
        var localizer = Substitute.For<IStringLocalizer<ConfigurationUIResource>>();
        localizer[Arg.Any<string>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        localizer[Arg.Any<string>(), Arg.Any<object[]>()].Returns(call => new LocalizedString(call.Arg<string>(), call.Arg<string>()));
        return new(load ?? (() => Task.FromResult(Versions([new() { SnapshotId = 1 }, new() { SnapshotId = 3 }, new() { SnapshotId = 2 }]))),
            compare ?? ((origin, target) => Task.FromResult(Result.Success(Comparison(origin, target)))),
            report ?? (message => reports?.Add(message)), localizer);
    }

    private static Result<IReadOnlyList<ConfigurationSnapshotSummary>> Versions(IReadOnlyList<ConfigurationSnapshotSummary> versions) => Result.Success(versions);
    private static ConfigurationSnapshotComparison Comparison(long origin, long target) => new()
    {
        Origin = new() { Summary = new() { SnapshotId = origin } },
        Target = new() { Summary = new() { SnapshotId = target } }
    };
    private static TaskCompletionSource<T> NewCompletion<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task ObserveAsync(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
}
