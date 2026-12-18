using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Diagnostics.Facades;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Exceptions;
using Monica.Core.Modularity.Extensions;
using Monica.Core.Modularity.Models;
using Monica.Core.Results;
using Monica.Modules;
using Monica.Testing.Hosting;
using Xunit;
using static Monica.Core.Modularity.Diagnostics.Models.ModuleIntroductionKind;

namespace Test.Monica.Core.Modularity;

public sealed class ModuleExplanationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static string Id<T>() => ModuleKey.FromModuleType(typeof(T)).Id;

    [Fact]
    public async Task Origin_WhenHostMixesModuleSources_ShouldAgreeAcrossDiagnostics()
    {
        await using var app = await new Factory(monica =>
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>()).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ModuleDiagnosticsFacade>();
        var snapshot = (await facade.GetSnapshotAsync()).Data!;
        var export = (await facade.CreateExportAsync()).Data!;
        foreach (var (id, expected) in new[]
                 {
                     (Id<ModuleSystem>(), ModuleOrigin.Framework),
                     (Id<IndependentGraphModule>(), ModuleOrigin.Custom)
                 })
        {
            var module = Assert.Single(snapshot.Modules, item => item.ModuleKey.Id == id);
            Assert.Equal(expected, module.Origin);
            Assert.Equal(expected, (await facade.ExplainModuleAsync(module.ModuleKey, Token)).Data!.Origin);
            Assert.Equal(expected, Assert.Single(export.Modules, item => item.ModuleId == id).Origin);
        }
    }

    [Fact]
    public async Task ExplainModuleAsync_WhenRootsShareADiamond_ShouldSeparateFirstDeclarationFromOneDeterministicPath()
    {
        await using var app = await new Factory(monica =>
        {
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>()
                .Require<OptionalTargetModule, OptionalTargetModuleOption>(right => right.Require<GraphDependencyModule>())
                .Require<GraphConsumerModule>()
                .AfterIfPresent<GraphDependencyModule>();
            monica.AddModule<FeaturelessProbeModule, FeaturelessProbeModuleOption>().Require<OptionalTargetModule>();
        }).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ModuleDiagnosticsFacade>();

        var result = await Explain<GraphDependencyModule>(facade);
        Assert.Equal(Id<GraphDependencyModule>(), result.ModuleId);
        Assert.Equal(nameof(GraphDependencyModule), result.TypeName);
        Assert.Equal(typeof(GraphDependencyModule).FullName, result.FullTypeName);
        Assert.Equal(typeof(GraphDependencyModule).Assembly.GetName().Name, result.AssemblyName);
        Assert.True(result.IsActive);
        Assert.False(result.DeclaredAsRoot);
        Assert.Null(result.RootRegistrationOwnerTypeName);
        Assert.Null(result.DisabledReason);
        Assert.Empty(result.DisabledChain);
        Assert.Equal(new ModuleFirstIntroduction(Require, Id<OptionalTargetModule>()), result.FirstIntroduction);
        Assert.Equal([Id<GraphConsumerModule>(), Id<OptionalTargetModule>()], result.RequiredBy);
        Assert.Empty(result.IncludedBy);
        Assert.Equal([
            new ModuleInclusionStep(HostRoot, Id<IndependentGraphModule>()),
            new ModuleInclusionStep(Require, Id<GraphConsumerModule>()),
            new ModuleInclusionStep(Require, result.ModuleId)
        ], result.InclusionPath);
        var other = await Explain<OptionalTargetModule>(facade);
        Assert.Equal([Id<FeaturelessProbeModule>(), Id<IndependentGraphModule>()], other.RequiredBy);
        Assert.Equal(Id<IndependentGraphModule>(), other.InclusionPath[0].ModuleId);

        var json = JsonSerializer.Serialize(result);
        Assert.Equal(json, JsonSerializer.Serialize(await Explain<GraphDependencyModule>(facade)));
        Assert.Equal(json, JsonSerializer.Serialize(JsonSerializer.Deserialize<ModuleExplanation>(json)));
    }

    [Fact]
    public async Task ExplainModuleAsync_WhenCompanionRequiresIncluder_ShouldTraverseTheCycleOnlyOnce()
    {
        await using var app = await new Factory(monica =>
        {
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>()
                .Include<OptionalTargetModule, OptionalTargetModuleOption>(companion =>
                    companion.Require<IndependentGraphModule>().Require<GraphDependencyModule>().Require<GraphConsumerModule>());
            monica.AddModule<FeaturelessProbeModule, FeaturelessProbeModuleOption>()
                .Include<OptionalTargetModule, OptionalTargetModuleOption>(_ => { });
            monica.AddModule<GraphDependencyModule, GraphDependencyModuleOption>();
        }).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ModuleDiagnosticsFacade>();

        var root = await Explain<IndependentGraphModule>(facade);
        Assert.Equal(new ModuleFirstIntroduction(HostRoot, null), root.FirstIntroduction);
        Assert.Equal([Id<OptionalTargetModule>()], root.RequiredBy);
        var companion = await Explain<OptionalTargetModule>(facade);
        Assert.Empty(companion.RequiredBy);
        Assert.Equal([Id<FeaturelessProbeModule>(), root.ModuleId], companion.IncludedBy);
        Assert.Equal(new ModuleFirstIntroduction(Include, root.ModuleId), companion.FirstIntroduction);
        Assert.Equal([new ModuleInclusionStep(HostRoot, root.ModuleId), new ModuleInclusionStep(Include, companion.ModuleId)],
            companion.InclusionPath);
        var beyondCycle = await Explain<GraphConsumerModule>(facade);
        Assert.Equal([root.ModuleId, companion.ModuleId, beyondCycle.ModuleId],
            beyondCycle.InclusionPath.Select(step => step.ModuleId));
        var repeated = await Explain<GraphDependencyModule>(facade);
        Assert.True(repeated.DeclaredAsRoot);
        Assert.Equal(new ModuleFirstIntroduction(Require, companion.ModuleId), repeated.FirstIntroduction);
        Assert.Equal(new ModuleInclusionStep(HostRoot, repeated.ModuleId), Assert.Single(repeated.InclusionPath));
    }

    [Fact]
    public async Task ExplainModuleAsync_WhenDisablePropagates_ShouldFollowLinksRegardlessOfReasonText()
    {
        const string reason = "Required module IndependentGraphModule was disabled.";
        await using var app = await new Factory(monica =>
        {
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>().Require<DisabledGraphDependentModule>();
            monica.AddModule<DisabledGraphModule, DisabledGraphModuleOption>()
                .RequireFeature("zeta").RequireFeature("beta").RequireFeature("alpha").RequireFeature("delta")
                .SatisfyFeature("delta").SatisfyFeature("beta").Disable(reason);
        }).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ModuleDiagnosticsFacade>();

        var direct = await Explain<DisabledGraphModule>(facade);
        Assert.Equal(reason, direct.DisabledReason);
        Assert.Equal(new ModuleDisableChainStep(direct.ModuleId, reason), Assert.Single(direct.DisabledChain));
        Assert.Equal(["alpha", "beta", "delta", "zeta"], direct.Required);
        Assert.Equal(["beta", "delta"], direct.Satisfied);
        Assert.Equal(["alpha", "zeta"], direct.Missing);

        var dependent = await Explain<IndependentGraphModule>(facade);
        Assert.False(dependent.IsActive);
        Assert.Equal(ModulePhase.Disabled, dependent.Phase);
        Assert.Equal([dependent.ModuleId, Id<DisabledGraphDependentModule>(), direct.ModuleId],
            dependent.DisabledChain.Select(step => step.ModuleId));
        Assert.Equal(dependent.DisabledReason, dependent.DisabledChain[0].Reason);
        Assert.Equal(direct.DisabledChain[0], dependent.DisabledChain[^1]);
    }

    [Fact]
    public async Task ExplainModuleAsync_WhenOwnersContributeProfiles_ShouldMatchExecutionWithoutReadingOptionsOrReplaying()
    {
        var owner = typeof(ModuleExplanationTests);
        var calls = new List<string>();
        var reads = 0;
        await using var app = await new Factory(monica =>
        {
            monica.AddModule<ProbeModule, ProbeOptions>(option =>
                {
                    option.OnRead = () => reads++;
                    calls.Add("host");
                })
                .ConfigureProfile("zeta", _ => calls.Add("host profile"))
                .ConfigureProfile("alpha", _ => calls.Add("other profile"));
            monica.AddModule<PreSealAuthority, PreSealOptions>(authority => authority.Register = (registration, _, _) =>
                registration.Composition.RunRegistration(owner, () =>
                {
                    registration.AddModule<IndependentGraphModule, IndependentGraphModuleOption>()
                        .Require<ProbeModule, ProbeOptions>(target => target
                            .Configure(_ => calls.Add("dependency"))
                            .ConfigureProfile("zeta", _ => calls.Add("dependency profile")));
                    registration.AddModule<OptionalTargetModule, OptionalTargetModuleOption>()
                        .Include<ProbeModule, ProbeOptions>(target => target.Configure(_ => calls.Add("companion")));
                    registration.AddModule<ProbeModule, ProbeOptions>(_ => calls.Add("owned host"));
                }));
        }).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ModuleDiagnosticsFacade>();
        var parent = await Explain<IndependentGraphModule>(facade);
        Assert.Equal(owner.FullName, parent.RootRegistrationOwnerTypeName);
        var result = await Explain<ProbeModule>(facade);
        Assert.Null(result.RootRegistrationOwnerTypeName);
        Assert.Equal([
            new ModuleOptionContribution(parent.ModuleId, owner.FullName, null, 0, false),
            new ModuleOptionContribution(Id<OptionalTargetModule>(), owner.FullName, null, 1, false),
            new ModuleOptionContribution(null, null, null, 2, true),
            new ModuleOptionContribution(null, owner.FullName, null, 3, true),
            new ModuleOptionContribution(null, null, "zeta", 4, true),
            new ModuleOptionContribution(parent.ModuleId, owner.FullName, "zeta", 5, false),
            new ModuleOptionContribution(null, null, "alpha", 6, true)
        ], result.OptionContributions);
        Assert.DoesNotContain("private-value", JsonSerializer.Serialize(result));
        Assert.Equal(0, reads);
        Assert.Equal(["dependency", "companion", "host", "owned host", "host profile", "dependency profile", "other profile"], calls);
    }

    [Fact]
    public async Task ExplainModuleAsync_WhenGrantedOnlyViewCatalog_ShouldWithholdProvenanceAndDenyExplanation()
    {
        await using var app = await new Factory(monica =>
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>()
                .RequireFeature("private-feature").ConfigureProfile("private-profile", _ => { })
                .Disable("private-reason"), catalogOnly: true).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var facade = scope.Resolve<ModuleDiagnosticsFacade>();
        var catalog = await facade.GetCatalogAsync(Token);
        Assert.Equal(ResultStatus.Ok, catalog.Status);
        var module = Assert.Single(catalog.Data!.Modules, item => item.ModuleKey.Id == Id<IndependentGraphModule>());
        Assert.Equal(ModuleOrigin.Custom, module.Origin);
        Assert.Equal(ModuleOrigin.Framework, Assert.Single(catalog.Data.Modules, item => item.ModuleKey.Id == Id<ModuleSystem>()).Origin);
        var json = JsonSerializer.Serialize(catalog.Data);
        foreach (var hidden in new[] { "FirstIntroduction", "DeclaredAsRoot", "RootRegistrationOwnerTypeName", "InclusionPath",
                     "RequiredBy", "IncludedBy", "DisabledChain", "OptionContributions", "private-feature", "private-profile", "private-reason" })
            Assert.DoesNotContain(hidden, json);

        var denied = await facade.ExplainModuleAsync(module.ModuleKey, Token);
        Assert.Equal(ResultStatus.Forbidden, denied.Status);
        Assert.Equal("Access denied.", denied.Message);
        Assert.Null(denied.Data);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            facade.ExplainModuleAsync(module.ModuleKey, new CancellationToken(true)));
    }

    [Fact]
    public async Task ExplainModuleAsync_WhenKeyIsUnknown_ShouldReturnASafeFailure()
    {
        await using var app = await new Factory(_ => { }).CreateAsync(cancellationToken: Token);
        await using var scope = app.CreateScope(Token);
        var result = await scope.Resolve<ModuleDiagnosticsFacade>().ExplainModuleAsync(ModuleKey.FromModuleType(typeof(ProbeModule)), Token);
        Assert.Equal(ResultStatus.BadRequest, result.Status);
        Assert.Equal("Failed to explain the module.", result.Message);
        Assert.Null(result.Data);
    }

    [Fact]
    public void AddMonica_WhenFeaturesAreMissing_ShouldExposeEachModuleAndItsCausalPathBeforeStartup()
    {
        var builder = Host.CreateApplicationBuilder();
        var exception = Assert.Throws<ModuleRegistrationException>(() => builder.AddMonica(monica =>
        {
            monica.AddModule<RequiredFeatureProbeModule, RequiredFeatureProbeModuleOption>().RequireFeature("Another");
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>()
                .Include<DependencyFeatureConsumerModule, DependencyFeatureConsumerModuleOption>(_ => { });
        }));

        Assert.Equal(2, exception.Failures.Length);
        var root = Assert.Single(exception.Failures, failure => failure.ModuleId == Id<RequiredFeatureProbeModule>());
        Assert.Equal(["Another", "Provider"], root.MissingFeatures);
        Assert.Equal(new ModuleInclusionStep(HostRoot, root.ModuleId), Assert.Single(root.InclusionPath));
        Assert.Contains($"HostRoot({root.ModuleId})", exception.Message);
        Assert.Contains("Another, Provider", exception.Message);
        var dependency = Assert.Single(exception.Failures, failure => failure.ModuleId == Id<DependencyFeatureProviderModule>());
        Assert.Equal(["provider"], dependency.MissingFeatures);
        Assert.Equal([
            new ModuleInclusionStep(HostRoot, Id<IndependentGraphModule>()),
            new ModuleInclusionStep(Include, Id<DependencyFeatureConsumerModule>()),
            new ModuleInclusionStep(Require, dependency.ModuleId)
        ], dependency.InclusionPath);
        Assert.Contains($"Include({Id<DependencyFeatureConsumerModule>()}) -> Require({dependency.ModuleId})", exception.Message);
        Assert.Contains("missing required features: provider", exception.Message);
    }

    [Fact]
    public void AddMonica_WhenDependencyNeedsWebHost_ShouldExposeReasonAndInclusion()
    {
        var builder = Host.CreateApplicationBuilder();
        var exception = Assert.Throws<ModuleRegistrationException>(() => builder.AddMonica(monica =>
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>()
                .Require<OptionalWebProbeModule, OptionalWebProbeModuleOption>(web => web.RequireWebHost("Web probe"))));

        var failure = Assert.Single(exception.Failures);
        Assert.Equal(Id<OptionalWebProbeModule>(), failure.ModuleId);
        Assert.Empty(failure.MissingFeatures);
        Assert.Contains("Web probe", failure.Reason);
        Assert.Contains($"HostRoot({Id<IndependentGraphModule>()}) -> Require({failure.ModuleId})", exception.Message);
    }

    [Fact]
    public void AddMonica_WhenDiscoveryDeclarationFails_ShouldKeepTheOriginalErrorAndExplainTheDeclaringModule()
    {
        var builder = Host.CreateApplicationBuilder();
        var exception = Assert.Throws<ModuleRegistrationException>(() => builder.AddMonica(monica =>
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>().Require<FailingDiscoveryModule>()));

        Assert.Equal("discovery-declaration-failure", exception.InnerException?.Message);
        Assert.Equal(Id<FailingDiscoveryModule>(), Assert.Single(exception.Failures).ModuleId);
        Assert.Contains($"HostRoot({Id<IndependentGraphModule>()}) -> Require({Id<FailingDiscoveryModule>()})", exception.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddMonica_WhenStartupWorkOrDiscoveryCommitFails_ShouldSeparateEvidenceFromExceptionDetails(bool worker)
    {
        static void Fail() => throw new InvalidOperationException("private callback details");
        var builder = Host.CreateApplicationBuilder();
        var exception = Assert.Throws<ModuleRegistrationException>(() => builder.AddMonica(monica =>
        {
            monica.ConfigureTypeDiscovery(static options => options.ExcludeDefault());
            monica.AddModule<IndependentGraphModule, IndependentGraphModuleOption>()
                .Include<StartupWorkProbeModuleOne, StartupWorkProbeModuleOneOption>(probe => probe.Configure(options =>
                {
                    if (worker) options.AddConfigureServicesWork("failed work", Fail);
                    else options.TypeDiscoveryReached = Fail;
                }));
        }));

        var failure = Assert.Single(exception.Failures);
        Assert.Equal(Id<StartupWorkProbeModuleOne>(), failure.ModuleId);
        Assert.Equal(new ModuleInclusionStep(Include, failure.ModuleId), failure.InclusionPath[^1]);
        Assert.Contains("private callback details", exception.ToString());
        Assert.DoesNotContain("private callback details", JsonSerializer.Serialize(failure));
    }

    private static async Task<ModuleExplanation> Explain<T>(ModuleDiagnosticsFacade facade)
    {
        var result = await facade.ExplainModuleAsync(ModuleKey.FromModuleType(typeof(T)), Token);
        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Null(result.Message);
        return Assert.IsType<ModuleExplanation>(result.Data);
    }

    private sealed class Factory(Action<IMonicaBuilder> configure, bool catalogOnly = false)
        : MonicaTestApplicationFactory<ModuleExplanationTests>
    {
        protected override Func<Type, bool> FilterDiscoveredType => static _ => false;

        protected override void ConfigureMonica(IMonicaBuilder builder)
        {
            builder.AddModuleSystem();
            builder.AddAuthorization(auth =>
            {
                if (catalogOnly)
                {
                    auth.For(ModuleSystemPermissions.ViewCatalog).AllowAnonymous();
                    auth.For(ModuleSystemPermissions.View).Deny("CatalogOnly");
                }
                else auth.For(ModuleSystemPermissions.View).AllowAnonymous();
            });
            configure(builder);
        }
    }

    private sealed class ProbeModule : MonicaModule<ProbeOptions>;

    private sealed class ProbeOptions : ModuleOptions<ProbeModule>
    {
        internal Action? OnRead { get; set; }
        public string Value
        {
            get
            {
                OnRead?.Invoke();
                return "private-value";
            }
        }
    }
}
