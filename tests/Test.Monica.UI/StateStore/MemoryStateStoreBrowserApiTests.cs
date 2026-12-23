using Monica.Modules;
using Monica.StateStore.Abstractions;
using Monica.StateStore.Models;
using Monica.StateStore.UI.Models;
using Monica.StateStore.UI.Services.Browser;
using NSubstitute;
using Xunit;

namespace Test.Monica.UI.StateStore;

public sealed class MemoryStateStoreBrowserApiTests
{
    [Fact]
    public async Task BrowseAsync_WhenAutomaticScansAreOffByDefault_ShouldStillCountAllExplicitMatches()
    {
        var options = new ModuleStateStoreUIOption();
        Assert.False(options.AutoScanOnOpen);
        var store = Substitute.For<IMemoryStateStore>();
        var token = TestContext.Current.CancellationToken;
        var keys = Enumerable.Range(0, options.MaxKeysPerPage + 1).Select(index => $"job:{index}").ToList();
        store.ScanKeysAsync("job:*", token).Returns(keys);

        var result = await new MemoryStateStoreBrowserApi().BrowseAsync(store, new StateStoreKeyBrowseRequest
        {
            Query = "job:*", SearchMode = EStateStoreKeySearchMode.PatternScan, Limit = options.MaxKeysPerPage
        }, token);

        Assert.Equal(keys.Count, result.TotalCount);
        Assert.Equal(options.MaxKeysPerPage, result.Items.Count);
        Assert.True(result.HasMore);
    }

    [Fact]
    public async Task BrowseAsync_WhenExactKeyContainsAWildcard_ShouldSkipScanning()
    {
        var store = Substitute.For<IMemoryStateStore>();
        var token = TestContext.Current.CancellationToken;
        store.ExistAsync("job:*", token).Returns(true);
        store.GetStateAndETagAsync<object>("job:*", token).Returns(((object?)"found", "1"));

        var result = await new MemoryStateStoreBrowserApi().BrowseAsync(store, new StateStoreKeyBrowseRequest
        {
            Query = "job:*", SearchMode = EStateStoreKeySearchMode.ExactKey
        }, token);

        Assert.Equal("job:*", Assert.Single(result.Items).Key);
        await store.DidNotReceive().ScanKeysAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoadKeyAsync_WhenAConcurrentWriteSeparatesReads_ShouldPairTheValueWithItsOwnETag()
    {
        var store = Substitute.For<IMemoryStateStore>();
        var token = TestContext.Current.CancellationToken;
        store.ExistAsync("sample", token).Returns(true);
        store.GetStateAsync<object>("sample", token).Returns("before");
        store.GetStateAndETagAsync<object>("sample", token).Returns(((object?)"after", "2"));

        var item = await new MemoryStateStoreBrowserApi().LoadKeyAsync(store, "sample", token);

        Assert.Equal("\"after\"", item.RawValue);
        Assert.Equal("2", item.ETag);
        Assert.Null(item.ReadFailure);
    }

    [Fact]
    public async Task LoadKeyAsync_WhenAScannedKeyHasExpired_ShouldNotOfferAnUnversionedEdit()
    {
        var store = Substitute.For<IMemoryStateStore>();
        var token = TestContext.Current.CancellationToken;
        store.ExistAsync("sample", token).Returns(true);
        store.GetStateAndETagAsync<object>("sample", token).Returns(((object?)null, string.Empty));

        var item = await new MemoryStateStoreBrowserApi().LoadKeyAsync(store, "sample", token);

        Assert.Equal(StateStoreDiagnosticKeyOutcome.Missing, item.ReadFailure);
        Assert.Null(item.ETag);
        Assert.Null(item.RawValue);
    }
}
