using Monica.JobScheduler.UI.Components;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.UIJobScheduler.Executions.Support;
using Monica.Testing.Localization;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.JobScheduler.UI.UIJobScheduler.Executions.Support;

public sealed class ExecutionDetailDialogLauncherTests
{
    [Theory]
    [InlineData(" execution ")]
    [InlineData(" \towner:上海/job?revision=2026#execution%25 \r\n")]
    public void Open_WhenIdentityContainsWhitespaceUnicodeOrReservedCharacters_ShouldPassItVerbatimToNativeService(
        string instanceId)
    {
        using var service = new MoDialogs();
        var actual = ExecutionDetailDialogLauncher.Open(
            service, new EchoStringLocalizer<JobSchedulerResource>(), instanceId);

        Assert.Same(Assert.Single(service.Active), actual);
        Assert.Equal(typeof(ExecutionDetailDialog), actual.ComponentType);
        Assert.Equal(instanceId, actual.Parameters[nameof(ExecutionDetailDialog.InstanceId)]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    public void Open_WhenIdentityIsBlank_ShouldRejectBeforeCallingNativeService(string? instanceId)
    {
        using var service = new MoDialogs();
        Assert.ThrowsAny<ArgumentException>(() =>
            ExecutionDetailDialogLauncher.Open(
                service, new EchoStringLocalizer<JobSchedulerResource>(), instanceId!));
        Assert.Empty(service.Active);
    }
}
