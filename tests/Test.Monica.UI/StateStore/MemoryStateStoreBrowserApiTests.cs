using Monica.StateStore.Abstractions;
using Monica.StateStore.Models;
using Monica.StateStore.UI.Services.Browser;
using NSubstitute;
using Xunit;

namespace Test.Monica.UI.StateStore;

public sealed class MemoryStateStoreBrowserApiTests
{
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
