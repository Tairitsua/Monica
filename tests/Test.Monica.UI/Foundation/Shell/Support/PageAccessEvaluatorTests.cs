using AwesomeAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.UI.Pages;
using Monica.UI.Pages;
using Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.UI.Shell.Support;

public sealed class PageAccessEvaluatorTests
{
    [Fact]
    public async Task IsAuthorizedAsync_WhenPageHasNoPolicy_ShouldAllowAccess()
    {
        var registry = new PageRegistry();
        registry.RegisterPage<TestPage>("open", "Open");
        registry.Seal();
        using var services = new ServiceCollection().BuildServiceProvider();
        var evaluator = new PageAccessEvaluator(registry, services);

        var authorized = await evaluator.IsAuthorizedAsync(
            "/OPEN/",
            TestContext.Current.CancellationToken);

        authorized.Should().BeTrue();
    }

    [Fact]
    public async Task IsAuthorizedAsync_WhenRegisteredPolicyDenies_ShouldDenyNavigationAndRoute()
    {
        var registry = new PageRegistry();
        registry.RegisterPage<TestPage>(
            "protected",
            "Protected",
            addToNav: true,
            accessPolicyType: typeof(DenyPolicy));
        registry.Seal();
        await using var services = new ServiceCollection()
            .AddSingleton(new DenyPolicy())
            .BuildServiceProvider();
        var evaluator = new PageAccessEvaluator(registry, services);

        (await evaluator.IsAuthorizedAsync("protected", TestContext.Current.CancellationToken))
            .Should().BeFalse();
        (await evaluator.IsAuthorizedAsync(
                registry.GetNavItems().Single(),
                TestContext.Current.CancellationToken))
            .Should().BeFalse();
    }

    [Fact]
    public async Task IsAuthorizedAsync_WhenPolicyRegistrationIsMissingOrFails_ShouldFailClosed()
    {
        var missingRegistry = CreateProtectedRegistry<AllowPolicy>();
        using var missingServices = new ServiceCollection().BuildServiceProvider();
        var missingEvaluator = new PageAccessEvaluator(missingRegistry, missingServices);

        (await missingEvaluator.IsAuthorizedAsync("protected", TestContext.Current.CancellationToken))
            .Should().BeFalse();

        var throwingRegistry = CreateProtectedRegistry<ThrowingPolicy>();
        await using var throwingServices = new ServiceCollection()
            .AddSingleton(new ThrowingPolicy())
            .BuildServiceProvider();
        var throwingEvaluator = new PageAccessEvaluator(throwingRegistry, throwingServices);

        (await throwingEvaluator.IsAuthorizedAsync("protected", TestContext.Current.CancellationToken))
            .Should().BeFalse();

        var activationRegistry = CreateProtectedRegistry<ThrowingConstructorPolicy>();
        await using var activationServices = new ServiceCollection()
            .AddSingleton<ThrowingConstructorPolicy>()
            .BuildServiceProvider();
        var activationEvaluator = new PageAccessEvaluator(activationRegistry, activationServices);

        (await activationEvaluator.IsAuthorizedAsync("protected", TestContext.Current.CancellationToken))
            .Should().BeFalse();
    }

    [Fact]
    public async Task IsAuthorizedAsync_WhenCancellationIsRequested_ShouldPropagateCancellation()
    {
        var registry = CreateProtectedRegistry<AllowPolicy>();
        await using var services = new ServiceCollection()
            .AddSingleton(new AllowPolicy())
            .BuildServiceProvider();
        var evaluator = new PageAccessEvaluator(registry, services);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var act = () => evaluator.IsAuthorizedAsync("protected", cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task IsRouteAuthorizedAsync_WhenModuleComponentIsUnregistered_ShouldDenyAccess()
    {
        var registry = new PageRegistry();
        registry.RegisterPage<TestPage>("open", "Open");
        registry.Seal();
        using var services = new ServiceCollection().BuildServiceProvider();
        var evaluator = new PageAccessEvaluator(registry, services);

        (await evaluator.IsRouteAuthorizedAsync(
                typeof(UnregisteredPage),
                TestContext.Current.CancellationToken))
            .Should().BeFalse();
        (await evaluator.IsRouteAuthorizedAsync(
                typeof(TestPage),
                TestContext.Current.CancellationToken))
            .Should().BeTrue();
    }

    [Fact]
    public async Task IsRouteAuthorizedAsync_WhenSystemOrHostProductComponentIsUnregistered_ShouldAllowAccess()
    {
        var registry = new PageRegistry();
        registry.AddHostPageAssembly(typeof(UnregisteredPage).Assembly);
        registry.Seal();
        using var services = new ServiceCollection().BuildServiceProvider();
        var evaluator = new PageAccessEvaluator(registry, services);
        var token = TestContext.Current.CancellationToken;

        (await evaluator.IsRouteAuthorizedAsync(typeof(UnregisteredPage), token)).Should().BeTrue();
        (await evaluator.IsRouteAuthorizedAsync(typeof(ErrorPage), token)).Should().BeTrue();
        (await evaluator.IsRouteAuthorizedAsync(typeof(NotFoundPage), token)).Should().BeTrue();
        (await evaluator.IsRouteAuthorizedAsync(typeof(UISystemInfoPage), token)).Should().BeFalse();
    }

    [Fact]
    public async Task IsRouteAuthorizedAsync_WhenComponentOwnsSeveralAliases_ShouldEnforceEveryDistinctPolicy()
    {
        var registry = new PageRegistry();
        registry.RegisterPage<TestPage>("public-alias", "Public alias");
        registry.RegisterPage<TestPage>("allowed-alias", "Allowed alias", accessPolicyType: typeof(AllowPolicy));
        registry.RegisterPage<TestPage>("allowed-alias-2", "Second allowed alias", accessPolicyType: typeof(AllowPolicy));
        registry.RegisterPage<TestPage>("denied-alias", "Denied alias", accessPolicyType: typeof(DenyPolicy));
        registry.Seal();
        var allowPolicy = new AllowPolicy();
        await using var services = new ServiceCollection()
            .AddSingleton(allowPolicy)
            .AddSingleton(new DenyPolicy())
            .BuildServiceProvider();
        var evaluator = new PageAccessEvaluator(registry, services);

        var authorized = await evaluator.IsRouteAuthorizedAsync(
            typeof(TestPage),
            TestContext.Current.CancellationToken);

        authorized.Should().BeFalse();
        allowPolicy.Evaluations.Should().Be(1);
    }

    private static PageRegistry CreateProtectedRegistry<TPolicy>()
        where TPolicy : class, IPageAccessPolicy
    {
        var registry = new PageRegistry();
        registry.RegisterPage<TestPage>("protected", "Protected", accessPolicyType: typeof(TPolicy));
        registry.Seal();
        return registry;
    }

    private sealed class TestPage : ComponentBase;

    private sealed class UnregisteredPage : ComponentBase;

    private sealed class AllowPolicy : IPageAccessPolicy
    {
        public int Evaluations { get; private set; }

        public Task<bool> IsAuthorizedAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Evaluations++;
            return Task.FromResult(true);
        }
    }

    private sealed class DenyPolicy : IPageAccessPolicy
    {
        public Task<bool> IsAuthorizedAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class ThrowingPolicy : IPageAccessPolicy
    {
        public Task<bool> IsAuthorizedAsync(CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("Policy failure");
        }
    }

    private sealed class ThrowingConstructorPolicy : IPageAccessPolicy
    {
        public ThrowingConstructorPolicy()
        {
            throw new InvalidOperationException("Policy activation failure");
        }

        public Task<bool> IsAuthorizedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
