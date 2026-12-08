using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Monica.Core.Modularity.Abstractions;
using Monica.Core.Modularity.Annotations;
using Monica.Core.TypeDiscovery.Models;
using Monica.Core.TypeDiscovery.Services;
using Xunit;

namespace Test.Monica.Core.TypeDiscovery;

public sealed class TypeDiscoveryCompilerTests
{
    /// <summary>
    /// How long the test keeps forcing collections while it waits for the runtime to unload a collectible assembly.
    /// A real retention never unloads and fails here.
    /// </summary>
    private static readonly TimeSpan COLLECTIBLE_UNLOAD_TIMEOUT = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Pause between two forced collections, so work elsewhere in the process that still references the assembly
    /// can finish in between.
    /// </summary>
    private static readonly TimeSpan COLLECTIBLE_UNLOAD_POLL_DELAY = TimeSpan.FromMilliseconds(10);

    [Fact]
    public void Compile_WhenInputsRepeatAndQueriesOverlap_ShouldDeduplicateTypesAndReuseShapes()
    {
        var query = TypeQuery.ClosedClass.AssignableTo<IDiscoveryMarker>();
        var equivalentQuery = TypeQuery.AllOf(
            TypeQuery.All,
            TypeQuery.ClosedClass,
            TypeQuery.All.AssignableTo<IDiscoveryMarker>(),
            TypeQuery.All.AssignableTo<IDiscoveryMarker>());
        var differentQuery = TypeQuery.ClosedClass.HasAttribute<InheritedDiscoveryAttribute>(inherit: true);
        var plan = CreatePlan(query, equivalentQuery, differentQuery);

        var compilation = TypeDiscoveryCompiler.Compile(
            [typeof(AttributedGenericCandidate), typeof(AttributedGenericCandidate)],
            [(ITypeDiscoveryPlan)plan]);

        var matches = compilation.GetMatches(query);
        var equivalentMatches = compilation.GetMatches(equivalentQuery);
        var differentMatches = compilation.GetMatches(differentQuery);

        matches.Should().BeSameAs(equivalentMatches);
        matches.Should().ContainSingle().Which.Type.Should().Be(typeof(AttributedGenericCandidate));
        differentMatches.Should().ContainSingle();
        differentMatches[0].Shape.Should().BeSameAs(matches[0].Shape);
        compilation.EnumeratedTypeCount.Should().Be(1);
        compilation.ExcludedTypeCount.Should().Be(0);
        compilation.Queries.Should().HaveCount(2);
        compilation.MatchCount.Should().Be(2);
    }

    [Fact]
    public void Compile_WhenQueryUsesInheritedAttributeAndOpenGenericInterface_ShouldCaptureMatchAndApplyGlobalExclusion()
    {
        var inheritedGenericQuery = TypeQuery.ClosedClass
            .HasAttribute<InheritedDiscoveryAttribute>(inherit: true)
            .ImplementsOpenGeneric(typeof(IDiscoveryContract<>));
        var directlyAttributedQuery = TypeQuery.ClosedClass
            .HasAttribute<InheritedDiscoveryAttribute>(inherit: false);
        var plan = CreatePlan(inheritedGenericQuery, directlyAttributedQuery, TypeQuery.All);

        var compilation = TypeDiscoveryCompiler.Compile(
            [typeof(AttributedGenericCandidate), typeof(ExcludedAttributedGenericCandidate)],
            [(ITypeDiscoveryPlan)plan]);

        var match = compilation.GetMatches(inheritedGenericQuery).Should().ContainSingle().Which;
        var openGenericMatch = match.OpenGenericInterfaces.Should().ContainSingle().Which;

        match.Type.Should().Be(typeof(AttributedGenericCandidate));
        openGenericMatch.ImplementationType.Should().Be(typeof(AttributedGenericCandidate));
        openGenericMatch.ClosedInterface.Should().Be(typeof(IDiscoveryContract<string>));
        openGenericMatch.GenericArguments.Should().Equal(typeof(string));
        compilation.GetMatches(directlyAttributedQuery).Should().BeEmpty();
        compilation.GetMatches(TypeQuery.All)
            .Should().ContainSingle()
            .Which.Shape.Should().BeSameAs(match.Shape);
        compilation.EnumeratedTypeCount.Should().Be(2);
        compilation.ExcludedTypeCount.Should().Be(1);
        compilation.MatchCount.Should().Be(2);
    }

    [Fact]
    public void Compile_WhenTypesShareAncestors_ShouldHonorInheritanceOfConcreteAttributes()
    {
        var inheritedMarker = TypeQuery.All.HasAttribute<MarkerAttribute>(inherit: true);
        var directMarker = TypeQuery.All.HasAttribute<InheritableMarkerAttribute>();
        var localOnly = TypeQuery.All.HasAttribute<LocalMarkerAttribute>(inherit: true);

        var compilation = TypeDiscoveryCompiler.Compile(
            [typeof(LocallyMarkedSibling), typeof(MarkedBase), typeof(InheritingSibling)],
            [(ITypeDiscoveryPlan)CreatePlan(inheritedMarker, directMarker, localOnly)]);

        compilation.GetMatches(inheritedMarker).Select(match => match.Type)
            .Should().Equal(typeof(LocallyMarkedSibling), typeof(MarkedBase), typeof(InheritingSibling));
        compilation.GetMatches(directMarker).Select(match => match.Type).Should().Equal(typeof(MarkedBase));
        compilation.GetMatches(localOnly).Select(match => match.Type)
            .Should().Equal(typeof(LocallyMarkedSibling), typeof(MarkedBase));
    }

    [Fact]
    public void Release_WhenOneShapeIsRetained_ShouldAllowUnrelatedCollectibleBaseTypesToUnload()
    {
        var (retainedShape, collectibleBase) = CompileCollectibleHierarchy();

        // A collectible assembly is unloaded by the next round of collections once nothing references it, which here
        // is normally the first round. Other work in the process can keep it reachable for a while longer: dynamic
        // assemblies are listed by AppDomain.GetAssemblies(), so a concurrent snapshot of the loaded assemblies holds
        // them until it goes away. Wait for that within a bounded budget instead of requiring the unload after a fixed
        // number of back-to-back rounds.
        var clock = Stopwatch.StartNew();
        while (collectibleBase.IsAlive && clock.Elapsed < COLLECTIBLE_UNLOAD_TIMEOUT)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Thread.Sleep(COLLECTIBLE_UNLOAD_POLL_DELAY);
        }

        collectibleBase.IsAlive.Should().BeFalse(
            "the runtime should unload the collectible assembly within the {0} wait budget",
            COLLECTIBLE_UNLOAD_TIMEOUT);
        GC.KeepAlive(retainedShape);
    }

    [Fact]
    public void Release_AfterCompilation_ShouldRejectMatchAccessAndDropQueryReferences()
    {
        var query = TypeQuery.All;
        var compilation = TypeDiscoveryCompiler.Compile(
            [typeof(AttributedGenericCandidate)],
            [(ITypeDiscoveryPlan)CreatePlan(query)]);

        compilation.Release();

        compilation.Queries.Should().BeEmpty();
        var getMatches = () => compilation.GetMatches(query);
        getMatches.Should().Throw<InvalidOperationException>()
            .WithMessage("*already been released*");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (BusinessTypeShape Retained, WeakReference CollectibleBase) CompileCollectibleHierarchy()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("CollectibleDiscoveryHierarchy"), AssemblyBuilderAccess.RunAndCollect);
        var module = assembly.DefineDynamicModule("Hierarchy");
        var baseType = module.DefineType("CollectibleBase", TypeAttributes.Public).CreateType()!;
        var candidate = module.DefineType("CollectibleCandidate", TypeAttributes.Public, baseType).CreateType()!;
        var inheritedMarker = TypeQuery.All.HasAttribute<MarkerAttribute>(inherit: true);

        var compilation = TypeDiscoveryCompiler.Compile(
            [candidate, typeof(InheritingSibling)],
            [(ITypeDiscoveryPlan)CreatePlan(inheritedMarker)]);
        var retained = compilation.GetMatches(inheritedMarker).Single().Shape;
        compilation.Release();
        return (retained, new WeakReference(baseType));
    }

    private static TypeDiscoveryPlan<DiscoveryOptions> CreatePlan(params TypeQuery[] queries)
    {
        var plan = new TypeDiscoveryPlan<DiscoveryOptions>();
        foreach (var query in queries)
        {
            plan.Match(query, static (_, _) => { });
        }

        return plan;
    }

    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    private abstract class MarkerAttribute : Attribute
    {
        protected MarkerAttribute() => throw new InvalidOperationException("Discovery must only read attribute metadata.");
    }

    [AttributeUsage(AttributeTargets.Class, Inherited = true)]
    private sealed class InheritableMarkerAttribute : MarkerAttribute;

    private sealed class LocalMarkerAttribute : MarkerAttribute;

    [InheritableMarker, LocalMarker]
    private abstract class MarkedBase;

    private abstract class Intermediate : MarkedBase;

    private sealed class InheritingSibling : Intermediate;

    [LocalMarker]
    private sealed class LocallyMarkedSibling : Intermediate;

    private sealed class DiscoveryOptions : IModuleOptions;
}

internal interface IDiscoveryMarker;

internal interface IDiscoveryContract<T>;

[AttributeUsage(AttributeTargets.Class, Inherited = true)]
internal sealed class InheritedDiscoveryAttribute : Attribute;

[InheritedDiscovery]
internal abstract class AttributedDiscoveryBase;

internal sealed class AttributedGenericCandidate :
    AttributedDiscoveryBase,
    IDiscoveryMarker,
    IDiscoveryContract<string>;

[ExcludeFromBusinessTypeDiscovery]
internal sealed class ExcludedAttributedGenericCandidate :
    AttributedDiscoveryBase,
    IDiscoveryMarker,
    IDiscoveryContract<string>;
