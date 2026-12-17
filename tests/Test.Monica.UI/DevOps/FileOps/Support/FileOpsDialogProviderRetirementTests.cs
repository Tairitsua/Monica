using Monica.DevOps.UI;
using Monica.DevOps.UI.FileOps.Dialogs;
using Monica.UI.Shared.Components.Dialogs;
using Xunit;

namespace Test.Monica.DevOps.FileOps.Support;

public sealed class FileOpsDialogProviderRetirementTests
{
    [Fact]
    public async Task ConsoleDisposal_WhileUploadWaitsForDiscard_ShouldCancelBothDialogsWithoutAnOutlet()
    {
        using var dialogs = new MoDialogs();
        await using var uploads = new DevOpsDialogOwner(dialogs);
        await using var decisions = new DevOpsDialogOwner(dialogs);
        var upload = uploads.ShowAsync<FileOpsUploadDialog>("Upload", new());
        var discard = decisions.ShowAsync<FileOpsDiscardDialog>("Discard", new());
        var sessions = dialogs.Active;
        Assert.Equal(2, sessions.Count);

        dialogs.Dispose();

        await Task.WhenAll(upload, discard).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(new MoDialogOutcome(false, null), await upload);
        Assert.Equal(new MoDialogOutcome(false, null), await discard);
        Assert.All(sessions, session => Assert.True(session.Retirement.IsCompletedSuccessfully));
        Assert.Empty(dialogs.Active);
    }
}
