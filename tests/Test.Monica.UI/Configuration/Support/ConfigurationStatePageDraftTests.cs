using Monica.Configuration.Models;
using Monica.Configuration.UI.Models;
using Monica.Configuration.UI.State;
using Xunit;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationStatePageDraftTests
{
    [Fact]
    public void AppliedOutcome_RemovesOnlyUnchangedCapturedDraftAndIsIdempotent()
    {
        var store = new ConfigurationStateStore();
        var captured = Change("value", "1");
        var untouched = Change("other", "3");
        store.Stage(captured);
        store.Stage(untouched);
        store.AcceptApplied([captured], Applied(captured));
        store.AcceptApplied([captured], Applied(captured));
        Assert.Null(store.Get(captured.DefinitionKey, captured.LogicalPath));
        Assert.Same(untouched, Assert.Single(store.GetPending()));
    }

    [Fact]
    public void AppliedOutcome_PreservesNewerDraftAtTheSameRequestIdentity()
    {
        var store = new ConfigurationStateStore();
        var captured = Change("value", "1");
        var newer = captured with { Value = ConfigurationStoredValue.FromJson("2") };
        store.Stage(captured);
        store.Stage(newer);
        store.AcceptApplied([captured], Applied(captured));
        Assert.Same(newer, Assert.Single(store.GetPending()));
    }

    [Fact]
    public void RejectedOutcome_DoesNotRemoveCapturedDraft()
    {
        var store = new ConfigurationStateStore();
        var captured = Change("value", "1");
        store.Stage(captured);
        store.AcceptApplied([captured], new() { Status = ConfigurationMutationGroupApplyStatus.Rejected });
        Assert.Same(captured, Assert.Single(store.GetPending()));
    }

    [Fact]
    public void StagingMorePaths_ShouldKeepTheOriginalStoreVersionUntilDraftsAreRemoved()
    {
        var store = new ConfigurationStateStore();
        store.Stage(Change("a", "1"));
        store.Stage(Change("b", "2") with { ExpectedVersion = 9 });
        Assert.All(store.GetPending(), change => Assert.Equal(1, change.ExpectedVersion));
        store.Clear();
        store.Stage(Change("b", "2") with { ExpectedVersion = 9 });
        Assert.Equal(9, Assert.Single(store.GetPending()).ExpectedVersion);
    }

    [Fact]
    public void ImportChildUnderExistingParent_ShouldPreserveParentAndMergeIndependentPaths()
    {
        var store = new ConfigurationStateStore();
        var parent = Change("parent", "{}");
        store.Stage(parent);
        var child = parent with { LogicalPath = parent.LogicalPath.Append(new PropertySegment("child")), Value = ConfigurationStoredValue.FromJson("1") };
        var independent = Change("other", "2");
        Assert.Equal(1, store.MergeImportDraft(new ConfigurationJsonDraftResult
        {
            DefinitionKey = parent.DefinitionKey, DefinitionDisplayName = parent.DefinitionDisplayName, ScopePath = LogicalPath.Root,
            Changes = [child, independent]
        }));
        Assert.Equal(2, store.GetPending().Count);
        Assert.Same(parent, store.Get(parent.DefinitionKey, parent.LogicalPath));
    }

    private static PendingChange Change(string property, string json) => new()
    {
        DefinitionKey = "configuration.test", DefinitionDisplayName = "Configuration",
        LogicalPath = LogicalPath.FromProperties(property), NodeDisplayName = property,
        Value = ConfigurationStoredValue.FromJson(json), ExpectedVersion = 1
    };

    private static ConfigurationMutationGroupApplyResult Applied(PendingChange change) => new()
    {
        Status = ConfigurationMutationGroupApplyStatus.Applied,
        Outcomes = [new() { RequestId = change.RequestId, Status = ConfigurationMutationOutcomeStatus.Applied }]
    };
}
