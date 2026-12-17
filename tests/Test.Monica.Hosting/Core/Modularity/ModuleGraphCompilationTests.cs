using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Monica.Core;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Diagnostics.Services;
using Monica.Core.Modularity.Exceptions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Modularity.Models.Internal;
using Monica.Modules;
using Xunit;

namespace Test.Monica.Core.Modularity;

public sealed class ModuleGraphCompilationTests
{
    [Fact]
    public void AddMonica_WhenDependencyAndHostContributeOptions_ShouldApplyHostContributionLast()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddModule<GraphDependencyModule, GraphDependencyModuleOption>(options =>
                options.Contributions.Add("host"));
            monica.AddModule<GraphConsumerModule, GraphConsumerModuleOption>();
        });

        using var host = builder.Build();
        var options = host.Services.GetRequiredService<IOptions<GraphDependencyModuleOption>>().Value;
        var observation = host.Services.GetRequiredService<GraphOptionObservation>();

        options.Contributions.Should().Equal("dependency", "host");
        observation.DependencyOptions.Should().BeSameAs(options);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddMonica_WhenFluentDependenciesAreDeclared_ShouldIncludeRequiredAndOrderPresentModules(
        bool includeOptionalTarget)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>()
                .Require<GraphConsumerModule>()
                .AfterIfPresent<OptionalTargetModule>();
            if (includeOptionalTarget)
            {
                monica.AddModule<OptionalTargetModule, OptionalTargetModuleOption>();
            }
        });

        using var host = builder.Build();
        var moduleTypes = host.Services.GetRequiredService<MonicaApplication>()
            .Modules.RuntimeSnapshots
            .Select(static snapshot => snapshot.ModuleType)
            .ToArray();

        moduleTypes.Should().ContainInOrder(
            typeof(GraphDependencyModule), typeof(GraphConsumerModule), typeof(IndependentGraphModule));
        if (includeOptionalTarget)
        {
            moduleTypes.Should().ContainInOrder(typeof(OptionalTargetModule), typeof(IndependentGraphModule));
        }
        else
        {
            moduleTypes.Should().NotContain(typeof(OptionalTargetModule));
        }
    }

    [Fact]
    public void Describe_WhenDefaultsAreNull_ShouldRejectCallbackBeforeAddingDependency()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
            monica.AddModule<NullDefaultsModule, NullDefaultsModuleOption>());

        using var host = builder.Build();
        var modules = host.Services.GetRequiredService<MonicaApplication>().Modules;
        modules.Registrations.Should().NotContainKey(typeof(GraphDependencyModule));
        modules.CompiledGraph.HardDependencies[typeof(NullDefaultsModule)].Should().BeEmpty();
    }

    [Fact]
    public void Registration_WhenScopedCallbacksAreNull_ShouldRejectBothBeforeChangingGraph()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            var parent = monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>();
            Assert.Throws<ArgumentNullException>("configureDependency", () =>
                parent.Require<GraphDependencyModule, GraphDependencyModuleOption>(null!));
            Assert.Throws<ArgumentNullException>("configureCompanion", () =>
                parent.Include<OptionalTargetModule, OptionalTargetModuleOption>(null!));
        });

        using var host = builder.Build();
        var modules = host.Services.GetRequiredService<MonicaApplication>().Modules;
        modules.Registrations.Keys.Should().Equal(typeof(IndependentGraphModule));
        modules.CompiledGraph.HardDependencies[typeof(IndependentGraphModule)].Should().BeEmpty();
        modules.CompanionIncludes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Registration_WhenConfiguringAnotherModule_ShouldKeepReceiverAndCapturedOwner(bool include)
    {
        var builder = Host.CreateApplicationBuilder();
        var owner = typeof(ModuleGraphCompilationTests);
        var parentType = typeof(IndependentGraphModule);
        var targetType = typeof(GraphDependencyModule);
        var applied = new List<(string Label, Type? ConfiguredBy, Type? RegistrationOwner)>();
        builder.AddMonica(monica =>
        {
            void Record(string label, GraphDependencyModuleOption options) =>
                applied.Add((label, options.Contributor, monica.Composition.RegistrationOwner));

            monica.AddModule<GraphDependencyModule, GraphDependencyModuleOption>(options => Record("host", options))
                .ConfigureProfile("blue", options => Record("host profile", options));
            monica.AddModule<PreSealAuthority, PreSealOptions>(authority => authority.Register = (registration, _, _) =>
            {
                ModuleRegistration<IndependentGraphModule, IndependentGraphModuleOption> parent = null!;
                registration.Composition.RunRegistration(owner, () =>
                    parent = registration.AddModule<IndependentGraphModule, IndependentGraphModuleOption>());

                var calls = 0;
                void ConfigureTarget(ModuleRegistration<GraphDependencyModule, GraphDependencyModuleOption> target)
                {
                    calls++;
                    target.Configure(options => Record("first", options))
                        .Configure(options => Record("second", options))
                        .ConfigureProfile("blue", options => Record("module profile", options));
                }

                var result = include
                    ? parent.Include<GraphDependencyModule, GraphDependencyModuleOption>(ConfigureTarget)
                    : parent.Require<GraphDependencyModule, GraphDependencyModuleOption>(ConfigureTarget);
                Assert.Same(parent, result);
                Assert.Equal(1, calls);
                Assert.Empty(applied);
            });
        });

        using var host = builder.Build();
        var modules = host.Services.GetRequiredService<MonicaApplication>().Modules;
        Assert.Contains((parentType, owner), modules.HostRoots);
        Assert.Equal(!include, modules.CompiledGraph.HardDependencies[parentType].Contains(targetType));
        Assert.Equal(!include, modules.CompiledGraph.OrderingDependencies[parentType].Contains(targetType));
        Assert.Empty(modules.CompiledGraph.OptionalOrderings[parentType]);
        Assert.Equal(include, modules.CompanionIncludes.Contains((parentType, targetType)));
        applied.Should().Equal(
            ("first", parentType, owner),
            ("second", parentType, owner),
            ("host", null, null),
            ("host profile", null, null),
            ("module profile", parentType, owner));
        var target = modules.Registrations[targetType];
        Assert.Null(((GraphDependencyModuleOption)target.ModuleOption).Contributor);
        Assert.Null(target.GetProfile<GraphDependencyModuleOption>("blue").Contributor);
    }

    [Fact]
    public void AddMonica_WhenModulesAreDeclaredAgain_ShouldKeepFirstIntroductionAndReverseProviderEdge()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>()
                .Require<GraphConsumerModule, GraphConsumerModuleOption>(consumer =>
                    consumer.Include<OptionalTargetModule, OptionalTargetModuleOption>(companion =>
                        companion.Require<GraphConsumerModule>()));
            monica.AddModule<OptionalTargetModule, OptionalTargetModuleOption>();
            monica.AddModule<GraphConsumerModule, GraphConsumerModuleOption>();
        });

        using var host = builder.Build();
        var modules = host.Services.GetRequiredService<MonicaApplication>().Modules;
        var root = typeof(IndependentGraphModule);
        var consumer = typeof(GraphConsumerModule);
        var companion = typeof(OptionalTargetModule);
        modules.HostRoots.Should().Equal((root, null), (companion, null), (consumer, null));
        modules.CompanionIncludes.Should().Equal((consumer, companion));
        Assert.Equal(new ModuleIntroduction(ModuleIntroductionKind.HostRoot, null), modules.Registrations[root].FirstIntroduction);
        Assert.Equal(new ModuleIntroduction(ModuleIntroductionKind.Require, root), modules.Registrations[consumer].FirstIntroduction);
        Assert.Equal(new ModuleIntroduction(ModuleIntroductionKind.Include, consumer), modules.Registrations[companion].FirstIntroduction);
        Assert.Equal(new ModuleIntroduction(ModuleIntroductionKind.Require, consumer),
            modules.Registrations[typeof(GraphDependencyModule)].FirstIntroduction);
        modules.CompiledGraph.HardDependencies[companion].Should().Equal(consumer);
        modules.CompiledGraph.OrderingDependencies[consumer].Should().NotContain(companion);
        modules.CompiledGraph.ActiveModules.Should().ContainInOrder(consumer, companion);
    }

    [Fact]
    public void AddMonica_WhenRequiredModuleUsesOptionsOwnedByAnotherModule_ShouldRejectComposition()
    {
        var builder = Host.CreateApplicationBuilder();

        Action compose = () => builder.AddMonica(monica =>
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>()
                .Require<MismatchedOptionsGraphModule>());

        compose.Should().Throw<ModuleRegistrationException>()
            .WithMessage("*MismatchedOptionsGraphModule*GraphDependencyModuleOption*ModuleOptions*");
    }

    [Fact]
    public void AddMonica_WhenOptionalOrderingTargetIsAbsent_ShouldNotIncludeIt()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
            monica.AddModule<OptionalFollowerModule, OptionalFollowerModuleOption>());

        using var host = builder.Build();
        var moduleTypes = host.Services.GetRequiredService<MonicaApplication>()
            .Modules.RuntimeSnapshots
            .Select(static snapshot => snapshot.ModuleType)
            .ToArray();

        moduleTypes.Should().Contain(typeof(OptionalFollowerModule));
        moduleTypes.Should().NotContain(typeof(OptionalTargetModule));
        host.Services.GetRequiredService<OptionalOptionObservation>().WasPresent.Should().BeFalse();
    }

    [Fact]
    public void AddMonica_WhenModuleIsExplicitlyDisabled_ShouldOmitItBeforeOptionsAreMaterialized()
    {
        var builder = Host.CreateApplicationBuilder();
        var optionsMaterialized = false;
        builder.AddMonica(monica => monica
            .AddModule<DisabledGraphModule, DisabledGraphModuleOption>(_ => optionsMaterialized = true)
            .Disable("Disabled for this host"));

        using var host = builder.Build();
        var application = host.Services.GetRequiredService<MonicaApplication>();
        var diagnostics = CreateDiagnostics(host.Services);

        optionsMaterialized.Should().BeFalse();
        application.Modules.IsRegistered(typeof(DisabledGraphModule)).Should().BeFalse();
        application.Modules.RuntimeSnapshots.Should().NotContain(
            snapshot => snapshot.ModuleType == typeof(DisabledGraphModule));
        diagnostics.Modules.Should().ContainSingle(module =>
            module.TypeName == nameof(DisabledGraphModule) && !module.IsActive);
        diagnostics.Modules.Single(module => module.TypeName == nameof(DisabledGraphModule)).DisabledReason
            .Should().Be("Disabled for this host");
    }

    [Fact]
    public void AddMonica_WhenRequiredModuleIsDisabled_ShouldDisableOnlyHardDependents()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.AddModule<DisabledGraphModule, DisabledGraphModuleOption>()
                .Disable("Provider intentionally omitted");
            monica.AddModule<DisabledGraphDependentModule, DisabledGraphDependentModuleOption>();
            monica.AddModule<OptionalTargetModule, OptionalTargetModuleOption>().Require<DisabledGraphDependentModule>();
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>();
        });

        using var host = builder.Build();
        var application = host.Services.GetRequiredService<MonicaApplication>();
        var runtimeTypes = application.Modules.RuntimeSnapshots
            .Select(static snapshot => snapshot.ModuleType)
            .ToArray();
        var diagnostics = CreateDiagnostics(host.Services);

        runtimeTypes.Should().Equal(typeof(IndependentGraphModule));
        diagnostics.Modules.Where(static module => !module.IsActive).Select(static module => module.TypeName)
            .Should().BeEquivalentTo(
                nameof(DisabledGraphModule),
                nameof(DisabledGraphDependentModule),
                nameof(OptionalTargetModule));
        diagnostics.Modules.Single(module => module.TypeName == nameof(DisabledGraphDependentModule)).DisabledReason
            .Should().Be("Required module DisabledGraphModule was disabled.");
        var registrations = application.Modules.Registrations;
        Assert.Null(registrations[typeof(DisabledGraphModule)].DisabledByModuleType);
        Assert.Equal(typeof(DisabledGraphModule), registrations[typeof(DisabledGraphDependentModule)].DisabledByModuleType);
        Assert.Equal(typeof(DisabledGraphDependentModule), registrations[typeof(OptionalTargetModule)].DisabledByModuleType);
        Assert.Equal("Required module DisabledGraphDependentModule was disabled.", registrations[typeof(OptionalTargetModule)].DisabledReason);
    }

    [Fact]
    public void AddMonica_WhenOptionalOrderingTargetIsDisabled_ShouldKeepFollowerActive()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddMonica(monica =>
        {
            monica.AddModule<OptionalTargetModule, OptionalTargetModuleOption>()
                .Disable("Optional capability omitted");
            monica.AddModule<OptionalFollowerModule, OptionalFollowerModuleOption>();
        });

        using var host = builder.Build();
        var application = host.Services.GetRequiredService<MonicaApplication>();

        application.Modules.IsRegistered(typeof(OptionalTargetModule)).Should().BeFalse();
        application.Modules.IsRegistered(typeof(OptionalFollowerModule)).Should().BeTrue();
    }

    [Fact]
    public void AddMonica_WhenRetainedRegistrationIsMutated_ShouldRejectMutation()
    {
        var builder = Host.CreateApplicationBuilder();
        ModuleRegistration<IndependentGraphModule, IndependentGraphModuleOption>? registration = null;
        builder.AddMonica(monica =>
            registration = monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>());

        Action mutate = () => registration!.Disable("Too late");

        mutate.Should().Throw<InvalidOperationException>()
            .WithMessage("*graph is sealed*");
    }

    private static ModuleDiagnosticsSnapshot CreateDiagnostics(IServiceProvider services)
    {
        return new ModuleDiagnosticsService(
                services.GetRequiredService<MonicaApplication>(),
                Options.Create(new ModuleSystemOption()),
                services.GetRequiredService<IHostEnvironment>())
            .GetSnapshot();
    }
}

internal sealed class GraphConsumerModule : MonicaModule<GraphConsumerModuleOption>
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<GraphDependencyModule, GraphDependencyModuleOption>(options =>
            options.Contributions.Add("dependency"));
    }

    public override void ConfigureServices(ModuleContext<GraphConsumerModuleOption> context)
    {
        var dependencyOptions = context.Modules.Get<GraphDependencyModule, GraphDependencyModuleOption>();
        context.Services.AddSingleton(new GraphOptionObservation(dependencyOptions));
    }
}

internal sealed class GraphConsumerModuleOption : ModuleOptions<GraphConsumerModule>;

internal sealed class GraphDependencyModule : MonicaModule<GraphDependencyModuleOption>;

internal sealed class GraphDependencyModuleOption : ModuleOptions<GraphDependencyModule>
{
    internal List<string> Contributions { get; } = [];
    internal Type? Contributor => CurrentContributorModuleType;
}

internal sealed class NullDefaultsModule : MonicaModule<NullDefaultsModuleOption>
{
    public override void Describe(ModuleDescriptor module)
    {
        Assert.Throws<ArgumentNullException>("configure", () =>
            module.Require<GraphDependencyModule, GraphDependencyModuleOption>(null!));
    }
}

internal sealed class NullDefaultsModuleOption : ModuleOptions<NullDefaultsModule>;

internal sealed class MismatchedOptionsGraphModule : MonicaModule<GraphDependencyModuleOption>;

internal sealed record GraphOptionObservation(GraphDependencyModuleOption DependencyOptions);

internal sealed class OptionalFollowerModule : MonicaModule<OptionalFollowerModuleOption>
{
    public override void Describe(ModuleDescriptor module)
    {
        module.AfterIfPresent<OptionalTargetModule>();
    }

    public override void ConfigureServices(ModuleContext<OptionalFollowerModuleOption> context)
    {
        var wasPresent = context.Modules.TryGet<OptionalTargetModule, OptionalTargetModuleOption>(out _);
        context.Services.AddSingleton(new OptionalOptionObservation(wasPresent));
    }
}

internal sealed class OptionalFollowerModuleOption : ModuleOptions<OptionalFollowerModule>;

internal sealed record OptionalOptionObservation(bool WasPresent);

internal sealed class OptionalTargetModule : MonicaModule<OptionalTargetModuleOption>;

internal sealed class OptionalTargetModuleOption : ModuleOptions<OptionalTargetModule>;

internal sealed class DisabledGraphModule : MonicaModule<DisabledGraphModuleOption>;

internal sealed class DisabledGraphModuleOption : ModuleOptions<DisabledGraphModule>;

internal sealed class DisabledGraphDependentModule : MonicaModule<DisabledGraphDependentModuleOption>
{
    public override void Describe(ModuleDescriptor module)
    {
        module.Require<DisabledGraphModule>();
    }
}

internal sealed class DisabledGraphDependentModuleOption : ModuleOptions<DisabledGraphDependentModule>;

internal sealed class IndependentGraphModule : MonicaModule<IndependentGraphModuleOption>;

internal sealed class IndependentGraphModuleOption : ModuleOptions<IndependentGraphModule>;
