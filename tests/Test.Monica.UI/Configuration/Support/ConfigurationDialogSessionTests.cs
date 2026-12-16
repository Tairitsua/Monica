using Monica.Configuration.UI.Support;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationDialogSessionTests
{
    [Fact]
    public async Task DuplicateOpens_JoinTheActualDecision()
    {
        using var dialogs = new MoDialogs();
        var session = new ConfigurationDialogSession(() => Open(dialogs));
        var operation = session.OpenAsync();
        Assert.Same(operation, session.OpenAsync());
        var dialog = Assert.Single(dialogs.Active);
        dialog.Accept("persisted");

        Assert.Same(await ObserveAsync(dialog.Completion), await ObserveAsync(operation));
        await ObserveAsync(session.DisposeAsync().AsTask());
        Assert.Empty(dialogs.Active);
    }

    [Fact]
    public async Task Retirement_ClosesAReentrantOpeningAndWaitsForCleanup()
    {
        using var dialogs = new MoDialogs();
        var release = Signal();
        Task? retirement = null;
        ConfigurationDialogSession? session = null;
        session = new ConfigurationDialogSession(() =>
        {
            var dialog = Open(dialogs);
            Assert.True(dialog.TryRegisterRetirement(() => release.Task));
            retirement = session!.DisposeAsync().AsTask();
            return dialog;
        });
        var operation = session.OpenAsync();
        Assert.NotNull(retirement);
        Assert.Same(retirement, session.DisposeAsync().AsTask());
        Assert.Empty(dialogs.Active);
        Assert.False(operation.IsCompleted);
        Assert.False(retirement.IsCompleted);

        release.SetResult();
        Assert.False((await ObserveAsync(operation))!.Accepted);
        await ObserveAsync(retirement);
    }

    [Fact]
    public async Task CloseFailure_DoesNotSkipCleanup()
    {
        using var dialogs = new MoDialogs();
        var release = Signal();
        var session = new ConfigurationDialogSession(() => Open(dialogs));
        var operation = session.OpenAsync();
        var dialog = Assert.Single(dialogs.Active);
        Assert.True(dialog.TryRegisterRetirement(() => release.Task));
        static void Fail() => throw new InvalidOperationException("close");
        dialogs.Changed += Fail;
        var retirement = session.DisposeAsync().AsTask();
        dialogs.Changed -= Fail;

        Assert.False(retirement.IsCompleted);
        release.SetResult();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ObserveAsync(operation));
        Assert.Equal("close", error.Message);
        var failed = await Assert.ThrowsAsync<AggregateException>(() => ObserveAsync(retirement));
        Assert.Contains(error, failed.InnerExceptions);
        Assert.Same(retirement, session.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task Close_CanReenterSharedRetirement()
    {
        using var dialogs = new MoDialogs();
        var session = new ConfigurationDialogSession(() => Open(dialogs));
        var operation = session.OpenAsync();
        Task? reentered = null;
        var calls = 0;
        dialogs.Changed += () => { calls++; reentered = session.DisposeAsync().AsTask(); };

        var retirement = session.DisposeAsync().AsTask();
        Assert.Same(retirement, reentered);
        Assert.Equal(1, calls);
        Assert.False((await ObserveAsync(operation))!.Accepted);
        await ObserveAsync(retirement);
    }

    [Fact]
    public async Task ForeignCleanupCancellation_IsNotHiddenByOwnerRetirement()
    {
        using var dialogs = new MoDialogs();
        using var owner = new CancellationTokenSource();
        var session = new ConfigurationDialogSession(() => Open(dialogs), owner.Token);
        var operation = session.OpenAsync();
        var dialog = Assert.Single(dialogs.Active);
        var foreign = new CancellationToken(canceled: true);
        Assert.True(dialog.TryRegisterRetirement(() => Task.FromCanceled(foreign)));

        await owner.CancelAsync();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => ObserveAsync(operation));
        Assert.Equal(foreign, Assert.IsAssignableFrom<OperationCanceledException>(failure.InnerException).CancellationToken);
        var retired = await Assert.ThrowsAsync<AggregateException>(() => ObserveAsync(session.DisposeAsync().AsTask()));
        Assert.Contains(failure, retired.InnerExceptions);
    }

    private static MoDialogSession Open(MoDialogs dialogs) => dialogs.OpenConfirmation("Review", "Apply?", "Apply", "Cancel");
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static Task ObserveAsync(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    private static Task<T> ObserveAsync<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
}
