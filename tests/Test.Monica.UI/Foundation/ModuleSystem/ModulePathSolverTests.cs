using AwesomeAssertions;
using Monica.Core.Modularity.Diagnostics.Models;
using Monica.Core.Modularity.Models;
using Monica.Core.UI.ModuleSystem.Support;
using Xunit;

namespace Test.Monica.UI.ModuleSystem;

public sealed class ModulePathSolverTests
{
    private static readonly ModuleKey Consumer = ModuleKey.FromModuleType(typeof(ConsumerModule));
    private static readonly ModuleKey Left = ModuleKey.FromModuleType(typeof(LeftModule));
    private static readonly ModuleKey Right = ModuleKey.FromModuleType(typeof(RightModule));
    private static readonly ModuleKey Hub = ModuleKey.FromModuleType(typeof(HubModule));

    [Fact]
    public void Find_WhenDirectAndDiamondPathsExist_ShouldGroupShortestFirstAndPreserveAlternateBranches()
    {
        var solver = Create((Consumer, Right), (Right, Hub), (Consumer, Left), (Left, Hub), (Consumer, Hub));

        solver.Defaults.Should().Be((Consumer, Hub));
        var paths = solver.Find(Consumer, Hub);

        paths.Keys.Should().Equal(1, 2);
        paths[1].Should().ContainSingle().Which.Should().Equal(Consumer, Hub);
        paths[2].Should().HaveCount(2);
        paths[2][0].Should().Equal(Consumer, Left, Hub);
        paths[2][1].Should().Equal(Consumer, Right, Hub);

        var layout = ModulePathSolver.Layout(paths[2], 1);
        layout.Nodes.Should().HaveCount(4);
        layout.Nodes.Single(node => node.Key == Right).Active.Should().BeTrue();
        layout.Nodes.Single(node => node.Key == Left).FirstPath.Should().Be(0);
        layout.Edges.Where(edge => edge.Active).Select(edge => edge.To.Key).Should().BeEquivalentTo([Right, Hub]);
    }

    [Fact]
    public void Defaults_PreferAnImmediatelyVisibleDiamondOverAnEarlierDirectShortcut()
    {
        var other = ModuleKeys(1)[0];
        var solver = Create((Consumer, Left), (Consumer, Right), (Consumer, other), (Left, other),
            (Left, Hub), (Right, Hub));

        solver.Defaults.Should().Be((Consumer, Hub));
        solver.Find(Consumer, Hub).First().Value.Should().HaveCount(2);
    }

    [Fact]
    public void Find_WhenEndpointsAreDisconnectedOrReversed_ShouldReturnNoDirectedPaths()
    {
        var solver = Create((Consumer, Left), (Right, Hub));

        solver.Find(Consumer, Hub).Should().BeEmpty();
        solver.Find(Left, Consumer).Should().BeEmpty();
    }

    [Fact]
    public void Find_WhenEndpointsAreIdentical_ShouldReturnNoPaths()
    {
        var solver = Create((Consumer, Left), (Left, Hub));

        solver.Find(Left, Left).Should().BeEmpty();
    }

    [Fact]
    public void Find_WhenTheGraphIsDense_ShouldLimitResultsAfterTakingTheShortestPaths()
    {
        var keys = ModuleKeys(10);
        var solver = Create([.. keys.SelectMany((from, index) => keys.Skip(index + 1).Select(to => (from, to)))]);

        var groups = solver.Find(keys[0], keys[^1]);

        groups.Values.Sum(bucket => bucket.Count).Should().Be(80);
        groups[1].Should().ContainSingle().Which.Should().Equal(keys[0], keys[^1]);
        groups[2].Should().HaveCount(8);
    }

    [Fact]
    public void Find_WhenAChainExceedsTenHops_ShouldStopAtTheDepthLimit()
    {
        var keys = ModuleKeys(12);
        var solver = Create([.. keys.Zip(keys.Skip(1))]);

        solver.Find(keys[0], keys[10]).Keys.Should().Equal(10);
        solver.Find(keys[0], keys[11]).Should().BeEmpty();
    }

    // Distinct CLR identities let the tests exercise long chains without defining a module per step.
    private static ModuleKey[] ModuleKeys(int count) => Enumerable.Range(1, count)
        .Select(rank => ModuleKey.FromModuleType(typeof(ConsumerModule).MakeArrayType(rank))).ToArray();

    private static ModulePathSolver Create(params (ModuleKey From, ModuleKey To)[] links)
    {
        var modules = links.SelectMany(link => new[] { link.From, link.To }).Distinct().Select(key => new ModuleDiagnosticsModule
        {
            ModuleKey = key,
            TypeName = key.Value,
            FullTypeName = key.Value,
            AssemblyName = nameof(ModulePathSolverTests),
            IsActive = true,
            DependencyDepth = key == Consumer ? 2 : key == Hub ? 0 : 1,
            DirectDependentCount = links.Count(link => link.To == key)
        }).ToArray();
        return new(modules, new ModuleDiagnosticsTopology
        {
            Edges = [.. links.Select(link => new ModuleDiagnosticsDependencyEdge
            {
                SourceModule = link.From,
                TargetModule = link.To
            })]
        });
    }

    private sealed class ConsumerModule;
    private sealed class LeftModule;
    private sealed class RightModule;
    private sealed class HubModule;
}
