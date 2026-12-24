using AwesomeAssertions;
using Monica.BuildingBlocks.Models;
using Monica.Modules;
using Xunit;

namespace Test.Monica.BuildingBlocks;

public sealed class BuildingBlockKindTests
{
    [Fact]
    public void Values_ShouldPreservePublishedNumericContract()
    {
        var expected = new Dictionary<BuildingBlockKind, int>
        {
            [BuildingBlockKind.None] = 0,
            [BuildingBlockKind.DomainService] = 3,
            [BuildingBlockKind.Repository] = 4,
            [BuildingBlockKind.DomainEvent] = 5,
            [BuildingBlockKind.DistributedEventHandler] = 6,
            [BuildingBlockKind.LocalEventHandler] = 7,
            [BuildingBlockKind.Seeder] = 8,
            [BuildingBlockKind.RecurringJob] = 9,
            [BuildingBlockKind.TriggeredJob] = 10,
            [BuildingBlockKind.GrpcApi] = 12,
            [BuildingBlockKind.StateStore] = 13,
            [BuildingBlockKind.EventBus] = 14,
            [BuildingBlockKind.Actor] = 15,
            [BuildingBlockKind.Entity] = 16,
            [BuildingBlockKind.Configuration] = 18,
            [BuildingBlockKind.HostedService] = 19,
            [BuildingBlockKind.ApplicationContract] = 21,
            [BuildingBlockKind.CommandHandler] = 22,
            [BuildingBlockKind.QueryHandler] = 23,
            [BuildingBlockKind.ResourceService] = 24,
            [BuildingBlockKind.DataChannelSetup] = 25
        };

        Enum.GetValues<BuildingBlockKind>().Should().HaveCount(expected.Count);
        foreach (var (kind, value) in expected)
        {
            ((int)kind).Should().Be(value);
        }
    }

    [Fact]
    public void MonicaBuildingBlocksAssembly_ShouldNotReferenceLoggingOrSerilog()
    {
        var references = typeof(ModuleBuildingBlocks).Assembly.GetReferencedAssemblies()
            .Select(name => name.Name);
        references.Should().NotContain("Monica.Logging").And.NotContain("Serilog");
    }
}
