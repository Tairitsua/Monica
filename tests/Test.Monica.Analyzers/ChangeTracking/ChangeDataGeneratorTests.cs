using AwesomeAssertions;
using Monica.Generators.ChangeDataGenerator;
using Test.Monica.Generators.AutoController;
using Xunit;

namespace Test.Monica.Generators.ChangeTracking;

public sealed class ChangeDataGeneratorTests
{
    [Fact]
    public void Generate_WhenNavigationsFormCycles_ShouldStopAtBackReferencesAndKeepTrackedFields()
    {
        var project = Path.Combine(Path.GetTempPath(), $"monica-change-data-{Guid.NewGuid():N}");
        var run = GeneratorTestHarness.RunWithProjectDirectory("""
            global using System.Linq;
            using Microsoft.EntityFrameworkCore;
            using Monica.Repository.ChangeTracking.Abstractions;

            namespace Shipping;

            public sealed class Shipment : IChangeTrackedEntity
            {
                public Details? Details { get; set; }
                public int Number { get; set; }
            }

            public sealed class Details
            {
                public Shipment? Shipment { get; set; }
                public Schedule Schedule { get; set; } = new();
            }

            [Owned]
            public sealed class Schedule
            {
                public Schedule? Previous { get; set; }
                public int Hours { get; set; }
            }

            public sealed class Link : IChangeTrackedEntity
            {
                public Link? Next { get; set; }
            }
            """, project, new ChangeDataGenerator());

        run.RunResult.Diagnostics.Should().BeEmpty();
        run.OutputErrors.Should().BeEmpty();
        var shipment = run.GeneratedSources["ShipmentChangeDataGen.g.cs"];
        shipment.Should().Contain("entity?.Number").And.Contain("entity?.Details?.Schedule?.Hours")
            .And.NotContain("Previous");
        run.GeneratedSources["LinkChangeDataGen.g.cs"].Should().NotContain("Next");

        var repeated = run.RunAgain();
        repeated.GeneratedSources.Should().BeEquivalentTo(run.GeneratedSources);
        repeated.RunResult.Diagnostics.Should().BeEmpty();
        repeated.OutputErrors.Should().BeEmpty();
        Directory.Exists(project).Should().BeFalse();
    }
}
