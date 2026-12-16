using Monica.Testing.Hosting;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Monica.Application.Abstractions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Results;
using Monica.Core.DependencyInjection.Abstractions;
using Monica.Core.DependencyInjection.Annotations;
using Monica.Core.DependencyInjection.Facades;
using Monica.Core.DependencyInjection.Models;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Core.DependencyInjection.Activation;

public sealed class ConventionalRegistrationTests
{
    private const string KEYED_ONLY_SERVICE_KEY = "keyed-only";

    [Fact]
    public void Composition_WhenLifetimeAndExposureAreInherited_ShouldRegisterDerivedImplementation()
    {
        using var host = BuildHost(enableDiagnostics: false);
        using var firstScope = host.Services.CreateScope();
        using var secondScope = host.Services.CreateScope();

        var first = firstScope.ServiceProvider.GetRequiredService<IInheritedService>();
        var repeated = firstScope.ServiceProvider.GetRequiredService<IInheritedService>();
        var second = secondScope.ServiceProvider.GetRequiredService<IInheritedService>();

        first.Should().BeOfType<InheritedService>();
        first.Should().BeSameAs(repeated);
        first.Should().BeSameAs(firstScope.ServiceProvider.GetRequiredService<InheritedService>());
        first.Should().NotBeSameAs(second);
    }

    [Fact]
    public void Composition_WhenDefaultExposureIsUsed_ShouldReuseConventionInterfaceAndSelfInstance()
    {
        using var host = BuildHost(enableDiagnostics: false);

        var exposed = host.Services.GetRequiredService<IConventionNamedService>();
        var implementation = host.Services.GetRequiredService<ConventionNamedService>();

        exposed.Should().BeSameAs(implementation);
    }

    [Fact]
    public async Task Composition_WhenDomainServiceOverridesLifetime_ShouldUseDirectActivationAndHostLogger()
    {
        using var first = BuildHost(enableDiagnostics: true);
        using var second = BuildHost(enableDiagnostics: false);

        var service = first.Services.GetRequiredService<SingletonDomainService>();
        service.Should().BeSameAs(first.Services.GetRequiredService<SingletonDomainService>());
        service.HostLogger.Should().BeSameAs(first.Services.GetRequiredService<ILogger<SingletonDomainService>>());
        service.HostLogger.Should().NotBeSameAs(second.Services.GetRequiredService<SingletonDomainService>().HostLogger);

        var snapshot = await first.Services.GetRequiredService<DependencyInjectionDiagnosticsFacade>().GetSnapshotAsync();
        snapshot.Data!.Descriptors.Should().ContainSingle(d =>
            d.ServiceType.EndsWith($".{nameof(SingletonDomainService)}", StringComparison.Ordinal)
            && d.IsAutoRegistered && d.Lifetime == ServiceLifetime.Singleton
            && d.Activation == DependencyInjectionActivation.Direct
            && d.ImplementationKind == DependencyInjectionDescriptorImplementationKind.Type);
    }

    [Fact]
    public void Composition_WhenOnlyKeyedExposureIsDeclared_ShouldSuppressDefaultServices()
    {
        using var host = BuildHost(enableDiagnostics: false);

        var keyed = host.Services.GetRequiredKeyedService<IKeyedOnlyService>(KEYED_ONLY_SERVICE_KEY);

        keyed.Should().BeOfType<KeyedOnlyService>();
        host.Services.GetService<IKeyedOnlyService>().Should().BeNull();
        host.Services.GetService<KeyedOnlyService>().Should().BeNull();
    }

    [Fact]
    public async Task Diagnostics_WhenEnabled_ShouldCaptureRegistrationsCreatedDuringDiscoveryCommit()
    {
        using var host = BuildHost(enableDiagnostics: true);
        using var hostFacadeScope = host.Services.CreateScope();
        var facade = hostFacadeScope.ServiceProvider.GetRequiredService<DependencyInjectionDiagnosticsFacade>();

        var result = await facade.GetSnapshotAsync();

        result.Status.Should().Be(ResultStatus.Ok);
        result.Data.Should().NotBeNull();
        result.Data!.Descriptors.Should().Contain(descriptor =>
            descriptor.ServiceType.EndsWith($".{nameof(IConventionNamedService)}", StringComparison.Ordinal)
            && descriptor.Lifetime == ServiceLifetime.Singleton
            && descriptor.IsAutoRegistered);
    }

    [Fact]
    public async Task Diagnostics_WhenRegistrationsOverlap_ShouldKeepDirectProvenanceAndExactKeyIdentity()
    {
        using var host = BuildHost(enableDiagnostics: true, beforeMonica: services =>
        {
            services.AddSingleton<IConventionNamedService, ConventionNamedService>();
            services.AddKeyedSingleton<IKeyedOnlyService, KeyedOnlyService>(42);
            services.AddKeyedSingleton<IKeyedOnlyService, KeyedOnlyService>("42");
        });

        using var hostFacadeScope = host.Services.CreateScope();
        var result = await hostFacadeScope.ServiceProvider.GetRequiredService<DependencyInjectionDiagnosticsFacade>().GetSnapshotAsync();
        result.Status.Should().Be(ResultStatus.Ok);
        var descriptors = result.Data!.Descriptors;
        var conventions = descriptors.Where(d => d.ServiceType.EndsWith($".{nameof(IConventionNamedService)}", StringComparison.Ordinal)).ToArray();
        conventions.Should().HaveCount(2);
        conventions[0].IsAutoRegistered.Should().BeFalse();
        conventions[1].IsDirectConventionMatch.Should().BeTrue();
        conventions[1].Activation.Should().Be(DependencyInjectionActivation.Forward);
        conventions[0].ServiceIdentityIndex.Should().Be(conventions[1].ServiceIdentityIndex);
        conventions[1].AutoRegistration!.ExposedServices.Should().Contain(e =>
            e.ServiceType.EndsWith($".{nameof(IConventionNamedService)}", StringComparison.Ordinal) && e.ServiceIdentityIndex == conventions[1].ServiceIdentityIndex);

        var sameLabel = descriptors.Where(d => d.ServiceType.EndsWith($".{nameof(IKeyedOnlyService)}", StringComparison.Ordinal) && d.ServiceKey == "42").ToArray();
        sameLabel.Should().HaveCount(2);
        sameLabel.Select(d => d.ServiceIdentityIndex).Should().OnlyHaveUniqueItems();
    }

    private static IHost BuildHost(bool enableDiagnostics, Action<IServiceCollection>? beforeMonica = null)
    {
        var builder = Host.CreateApplicationBuilder();
        beforeMonica?.Invoke(builder.Services);
        builder.AddMonicaWithTestDiscovery(typeof(ConventionalRegistrationTests).Assembly, TestTypeDiscovery.InNamespace("Test.Monica.Core.DependencyInjection"), monica =>
        {
            monica.ConfigureTypeDiscovery(options => options
                .ExcludeDefault()
                .Add(typeof(ConventionalRegistrationTests).Assembly));
            monica.AddAuthorization(auth => auth.For(DependencyInjectionPermissions.View).AllowAnonymous());
            var dependencyInjection = monica.AddDependencyInjection();
            if (enableDiagnostics)
            {
                dependencyInjection.EnableAutoRegistrationDiagnostics();
            }
        });
        return builder.Build();
    }

    public interface IInheritedService;

    [Dependency(ServiceLifetime.Scoped)]
    [ExposeServices(typeof(IInheritedService), IncludeSelf = true)]
    public abstract class InheritedServiceBase : IInheritedService;

    public sealed class InheritedService : InheritedServiceBase;

    public interface IConventionNamedService;

    public sealed class ConventionNamedService : IConventionNamedService, ISingletonDependency;

    [Dependency(ServiceLifetime.Singleton)]
    public sealed class SingletonDomainService(ILogger<SingletonDomainService> logger) : DomainService
    {
        public ILogger<SingletonDomainService> HostLogger { get; } = logger;
    }

    public interface IKeyedOnlyService;

    [Dependency(ServiceLifetime.Singleton)]
    [ExposeKeyedService<IKeyedOnlyService>(KEYED_ONLY_SERVICE_KEY)]
    public sealed class KeyedOnlyService : IKeyedOnlyService;
}
