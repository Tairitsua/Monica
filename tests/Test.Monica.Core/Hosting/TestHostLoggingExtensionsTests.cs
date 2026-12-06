using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Logging.Debug;
using Microsoft.Extensions.Logging.EventLog;
using Monica.Core.Modularity.Abstractions;
using Monica.Testing.Hosting;
using Xunit;

namespace Test.Monica.Core.Hosting;

public sealed class TestHostLoggingExtensionsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemoveEventLogProvider_WhenEventLogProviderIsRegistered_ShouldDropOnlyThatProvider(bool useWebHost)
    {
        // The builders are inspected and never built, so they cannot log.
        IHostApplicationBuilder builder = useWebHost ? WebApplication.CreateBuilder() : Host.CreateApplicationBuilder();
        RegisterDefaultEventLogProvider(builder);
        var registered = ProviderDescriptors(builder);

        builder.Logging.RemoveEventLogProvider();

        ProviderDescriptors(builder).Should().Equal(
            registered.Where(descriptor => descriptor.ImplementationType != typeof(EventLogLoggerProvider)));
        registered.Should().Contain(descriptor => descriptor.ImplementationType == typeof(EventLogLoggerProvider));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemoveEventLogProvider_WhenCalledAgain_ShouldLeaveTheRegistrationSetUnchanged(bool useWebHost)
    {
        // The builders are inspected and never built, so they cannot log.
        IHostApplicationBuilder builder = useWebHost ? WebApplication.CreateBuilder() : Host.CreateApplicationBuilder();
        RegisterDefaultEventLogProvider(builder);
        builder.Logging.RemoveEventLogProvider();
        var afterFirstCall = ProviderDescriptors(builder);

        builder.Logging.RemoveEventLogProvider();

        ProviderDescriptors(builder).Should().Equal(afterFirstCall);
    }

    [Fact]
    public async Task CreateAsync_ShouldOmitTheEventLogProviderAndKeepTheDefaultOutputProviders()
    {
        await using var application = await new EmptyFactory()
            .CreateAsync(cancellationToken: TestContext.Current.CancellationToken);

        // Default builders register the EventLog provider on Windows only; there the absence proves the
        // factory removed the default registration instead of leaving it in place.
        var providerTypes = application.Services.GetServices<ILoggerProvider>()
            .Select(provider => provider.GetType())
            .ToArray();

        providerTypes.Should().NotContain(typeof(EventLogLoggerProvider));
        providerTypes.Should().Contain([typeof(ConsoleLoggerProvider), typeof(DebugLoggerProvider)]);
    }

    // The registration the default host builders add on Windows.
    private static void RegisterDefaultEventLogProvider(IHostApplicationBuilder builder)
    {
        builder.Services.TryAddEnumerable(
            ServiceDescriptor.Singleton(typeof(ILoggerProvider), typeof(EventLogLoggerProvider)));
    }

    private static ServiceDescriptor[] ProviderDescriptors(IHostApplicationBuilder builder)
    {
        return builder.Services.Where(descriptor => descriptor.ServiceType == typeof(ILoggerProvider)).ToArray();
    }

    private sealed class EmptyFactory : MonicaTestApplicationFactory<TestHostLoggingExtensionsTests>
    {
        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
        }
    }
}
