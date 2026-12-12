using Microsoft.Extensions.DependencyInjection;
using Monica.Core.DependencyInjection.Services;
using Xunit;

namespace Test.Monica.Core.DependencyInjection.Activation;

public sealed class CachedServiceProviderTests
{
    [Fact]
    public void KeyedLookup_WhenMissing_ShouldHonorTheRequestedModeInEitherOrder()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var cache = new CachedServiceProvider(services);

        Assert.Null(cache.GetKeyedService(typeof(object), "optional-first"));
        Assert.Throws<InvalidOperationException>(() => cache.GetRequiredKeyedService(typeof(object), "optional-first"));
        Assert.Throws<InvalidOperationException>(() => cache.GetRequiredKeyedService(typeof(object), "required-first"));
        Assert.Null(cache.GetKeyedService(typeof(object), "required-first"));
    }

    [Fact]
    public void KeyedLookup_WhenTransient_ShouldShareTheFirstResolutionOnlyForTheSameKey()
    {
        using var services = new ServiceCollection().AddTransient<object>()
            .AddKeyedTransient<object>("a").AddKeyedTransient<object>("b").BuildServiceProvider();
        var cache = new CachedServiceProvider(services);
        var first = cache.GetRequiredKeyedService(typeof(object), "a");

        Assert.Same(first, cache.GetKeyedService(typeof(object), "a"));
        Assert.NotSame(first, cache.GetRequiredKeyedService(typeof(object), "b"));
        Assert.NotSame(first, cache.GetService(typeof(object)));
    }
}
