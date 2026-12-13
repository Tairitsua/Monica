using AwesomeAssertions;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
        var shipment = run.GeneratedSources["Shipping.ShipmentChangeDataGen.g.cs"];
        shipment.Should().Contain("entity?.Number").And.Contain("entity?.Details?.Schedule?.Hours")
            .And.NotContain("Previous");
        run.GeneratedSources["Shipping.LinkChangeDataGen.g.cs"].Should().NotContain("Next");

        var repeated = run.RunAgain();
        repeated.GeneratedSources.Should().BeEquivalentTo(run.GeneratedSources);
        repeated.RunResult.Diagnostics.Should().BeEmpty();
        repeated.OutputErrors.Should().BeEmpty();
        Directory.Exists(project).Should().BeFalse();
    }

    [Fact]
    public void Generate_WhenTypeNamesRepeatAcrossNamespaces_ShouldHonorOutputNamesAndPreserveTitles()
    {
        var run = GeneratorTestHarness.Run("""
            using Monica.ApplicationModel.ChangeTracking.Annotations;
            using Monica.Repository.ChangeTracking.Abstractions;

            namespace Shipping
            {
                public sealed class Shipment : IChangeTrackedEntity
                {
                    [ChangeEntryProperty(Title = "Dock \"A\" \\ North\r\n// <Gate> & Co.")]
                    public int Number { get; set; }
                }
            }

            namespace Receiving
            {
                public sealed class Shipment : IChangeTrackedEntity { }

                [GenerateChangeData(Namespace = "Reports", ClassName = "ShipmentChangeDataGen")]
                public sealed class Parcel : IChangeTrackedEntity { }
            }
            """, new ChangeDataGenerator());

        run.RunResult.Diagnostics.Should().BeEmpty();
        run.OutputErrors.Should().BeEmpty();
        run.GeneratedSources.Keys.Should().BeEquivalentTo(
            "Shipping.ShipmentChangeDataGen.g.cs", "Receiving.ShipmentChangeDataGen.g.cs", "Reports.ShipmentChangeDataGen.g.cs");
        run.OutputCompilation.GetTypeByMetadataName("Reports.ShipmentChangeDataGen").Should().NotBeNull();
        var displayName = run.RunResult.GeneratedTrees.SelectMany(tree => tree.GetRoot().DescendantNodes())
            .OfType<AssignmentExpressionSyntax>().Single(assignment => assignment.Left.ToString() == "DisplayName");
        displayName.Right.GetFirstToken().ValueText.Should().Be("Dock \"A\" \\ North\r\n// <Gate> & Co.");
    }

    [Fact]
    public void Generate_WhenEntitiesTargetTheSameType_ShouldReportAGenerationFailure()
    {
        var run = GeneratorTestHarness.Run("""
            using Monica.ApplicationModel.ChangeTracking.Annotations;
            using Monica.Repository.ChangeTracking.Abstractions;

            namespace Shipping;
            public sealed class Shipment : IChangeTrackedEntity { }
            [GenerateChangeData(ClassName = "ShipmentChangeDataGen")]
            public sealed class Parcel : IChangeTrackedEntity { }
            """, new ChangeDataGenerator());

        run.RunResult.Diagnostics.Select(diagnostic => diagnostic.Id).Should().Equal("MOGEN001");
        run.GeneratedSources.Keys.Should().BeEquivalentTo("Shipping.ShipmentChangeDataGen.g.cs");
    }
}
