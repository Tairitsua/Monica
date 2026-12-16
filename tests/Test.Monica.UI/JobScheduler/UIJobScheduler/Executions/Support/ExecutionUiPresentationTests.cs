using Monica.JobScheduler.Models.Execution;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.UIJobScheduler.Executions.State;
using Monica.JobScheduler.UI.UIJobScheduler.Executions.Support;
using Monica.Testing.Localization;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.JobScheduler.UI.UIJobScheduler.Executions.Support;

public sealed class ExecutionUiPresentationTests
{
    [Fact]
    public void GetCancellationFeedback_WhenAuthorizationProviderFaults_ShouldPreserveItsDiagnosticInsteadOfGenericDeniedText()
    {
        var feedback = ExecutionUiPresentation.GetCancellationFeedback(new(false, null, "Authorization service unavailable"),
            new EchoStringLocalizer<JobSchedulerResource>());
        Assert.Equal("Authorization service unavailable", feedback.Message);
        Assert.Equal(MoNoticeKind.Error, feedback.Kind);
    }

    [Fact]
    public void GetCancellationFeedback_WhenAuthorizationIsDeniedWithoutFault_ShouldKeepOrdinaryDeniedFeedback()
    {
        var feedback = ExecutionUiPresentation.GetCancellationFeedback(new(false, null, null),
            new EchoStringLocalizer<JobSchedulerResource>());
        Assert.Equal("Access:ActionDenied", feedback.Message);
        Assert.Equal(MoNoticeKind.Error, feedback.Kind);
    }

    [Theory]
    [InlineData(JobCancellationStatus.Cancelled, "Executions:Cancel:Cancelled", MoNoticeKind.Success)]
    [InlineData(JobCancellationStatus.CancellationRequested, "Executions:Cancel:Requested", MoNoticeKind.Success)]
    [InlineData(JobCancellationStatus.AlreadyTerminal, "Executions:Cancel:AlreadyTerminal", MoNoticeKind.Info)]
    [InlineData(JobCancellationStatus.NotFound, "Executions:Cancel:NotFound", MoNoticeKind.Warning)]
    public void GetCancellationFeedback_WhenStoreReturnsAnOutcome_ShouldRetainItsActualMeaning(JobCancellationStatus status, string text, MoNoticeKind severity)
    {
        var feedback = ExecutionUiPresentation.GetCancellationFeedback(new(true, status, null),
            new EchoStringLocalizer<JobSchedulerResource>());
        Assert.Equal(text, feedback.Message);
        Assert.Equal(severity, feedback.Kind);
    }
}
