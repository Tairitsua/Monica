using Monica.JobScheduler.Models;
using Monica.JobScheduler.UI.UIJobScheduler.Support;
using Xunit;

namespace Test.Monica.JobScheduler.UI.UIJobScheduler.State;

public sealed class SchedulerPagingTests
{
    [Fact]
    public async Task RowAction_RequiresTheRenderedResultEvenWhenRefreshingTheSamePage()
    {
        var lifetime = new SchedulerOperationLifetime();
        var refresh = new TaskCompletionSource<QueryResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var result = new QueryResult<int>([1], 1);
        var first = true;
        var paging = new SchedulerPaging<int>(lifetime, 10, (_, _) =>
        {
            if (!first) return refresh.Task;
            first = false;
            return Task.FromResult(result);
        });
        await paging.LoadAsync(new(1, 10));
        var rendered = paging.Revision;
        Assert.True(paging.IsCurrent(rendered));

        var pending = paging.LoadAsync(paging.Current);
        Assert.False(paging.IsCurrent(rendered));
        refresh.SetResult(result);
        await pending;

        Assert.False(paging.IsCurrent(rendered));
        Assert.True(paging.IsCurrent(paging.Revision));
        await lifetime.RetireAsync(() => { });
        Assert.False(paging.IsCurrent(paging.Revision));
    }

    [Fact]
    public async Task NewerRequest_CancelsOldReadAndRejectsNonCooperativeCompletion()
    {
        var lifetime = new SchedulerOperationLifetime();
        var late = new TaskCompletionSource<QueryResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken first = default;
        var paging = new SchedulerPaging<int>(lifetime, 10, (page, token) =>
        {
            if (page.Number == 2) return Task.FromResult(new QueryResult<int>([11], 11));
            first = token;
            return late.Task;
        });
        var pending = paging.LoadAsync(new(1, 10));
        await paging.LoadAsync(new(2, 10));
        Assert.True(first.IsCancellationRequested);
        late.SetResult(new([1], 11));
        await pending;

        Assert.Equal(new SchedulerPage(2, 10), paging.Current);
        Assert.Equal([11], paging.Rows);
        Assert.Equal(11, paging.Total);
        Assert.False(paging.Loading);
        await lifetime.RetireAsync(() => { });
    }

    [Fact]
    public async Task RemovedLastPage_RecoversLastValidPageOnce()
    {
        var lifetime = new SchedulerOperationLifetime();
        var reads = new List<SchedulerPage>();
        var paging = new SchedulerPaging<int>(lifetime, 10, (page, _) =>
        {
            reads.Add(page);
            return Task.FromResult(new QueryResult<int>(page.Number == 2 ? [11] : [], 11));
        });
        await paging.LoadAsync(new(int.MaxValue, 10));

        Assert.Equal([new(int.MaxValue, 10), new(2, 10)], reads);
        Assert.Equal(new SchedulerPage(2, 10), paging.Current);
        Assert.Equal([11], paging.Rows);
        Assert.Equal(11, paging.Total);
        await lifetime.RetireAsync(() => { });
    }

    [Fact]
    public async Task RetiringDuringRead_DrainsWithoutPublishingOrCorrectingThePage()
    {
        var lifetime = new SchedulerOperationLifetime();
        var late = new TaskCompletionSource<QueryResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var paging = new SchedulerPaging<int>(lifetime, 20, (_, _) =>
        {
            reads++;
            return late.Task;
        });
        var pending = paging.LoadAsync(new(3, 20));
        var retirement = lifetime.RetireAsync(() => { });
        Assert.False(retirement.IsCompleted);

        late.SetResult(new([1], 1));
        await pending;
        await retirement;
        await paging.LoadAsync(new(1, 20));

        Assert.Equal(1, reads);
        Assert.Empty(paging.Rows);
        Assert.False(paging.Loading);
    }
}
