using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Monica.UI.Hosting;
using NSubstitute;
using Xunit;

namespace Test.Monica.UI.Hosting;

public sealed class DraftNavigationGuardTests
{
    [Fact]
    public async Task OverlappingOwnersShouldShareOneConfirmationUntilTheLastOwnerRetires()
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions()));
        var navigation = new Navigation();
        var browser = Substitute.For<IJSObjectReference>();
        var calls = 0;
        browser.InvokeAsync<bool>("confirmDeparture", Arg.Any<CancellationToken>(), Arg.Any<object?[]>())
            .Returns(_ => ValueTask.FromResult(++calls == 1));
        var guard = CreateGuard(navigation, browser, lifetime);

        guard.Attach();
        guard.Attach();
        Assert.True(await navigation.TryLeaveAsync());
        Assert.Equal(1, calls);

        await guard.DetachAsync();
        Assert.False(await navigation.TryLeaveAsync());
        await guard.DetachAsync();
        Assert.True(await navigation.TryLeaveAsync());
        Assert.Equal(2, calls);

        guard.Attach();
        Assert.False(await navigation.TryLeaveAsync());
        Assert.Equal(3, calls);
        await guard.DetachAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingConfirmationShouldVetoNavigationAndPermitAFreshDecision(bool timedOut)
    {
        using var lifetime = new UIBrowserLifetime(Options.Create(new CircuitOptions()));
        var navigation = new Navigation();
        var browser = Substitute.For<IJSObjectReference>();
        var calls = 0;
        browser.InvokeAsync<bool>("confirmDeparture", Arg.Any<CancellationToken>(), Arg.Any<object?[]>())
            .Returns(_ => ++calls > 1 ? ValueTask.FromResult(true) : timedOut
                ? ValueTask.FromCanceled<bool>(new CancellationToken(canceled: true))
                : ValueTask.FromException<bool>(new JSDisconnectedException("No browser response.")));
        var guard = CreateGuard(navigation, browser, lifetime);

        guard.Attach();
        Assert.False(await navigation.TryLeaveAsync());
        Assert.True(await navigation.TryLeaveAsync());
        await guard.DetachAsync();
    }

    private static DraftNavigationGuard CreateGuard(Navigation navigation, IJSObjectReference browser, UIBrowserLifetime lifetime)
    {
        var js = Substitute.For<IJSRuntime>();
        js.InvokeAsync<IJSObjectReference>("import", Arg.Any<CancellationToken>(), Arg.Any<object?[]>())
            .Returns(browser);
        return new DraftNavigationGuard(navigation, js, lifetime);
    }

    private sealed class Navigation : NavigationManager
    {
        internal Navigation() => Initialize("https://app.test/lab/", "https://app.test/lab/jobs");
        internal ValueTask<bool> TryLeaveAsync() => NotifyLocationChangingAsync(BaseUri, null, false);
        protected override void SetNavigationLockState(bool value) { }
    }
}
