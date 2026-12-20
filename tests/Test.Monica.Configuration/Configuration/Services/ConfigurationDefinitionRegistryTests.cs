using AwesomeAssertions;
using Monica.Configuration.Models;
using Monica.Configuration.Services;
using Xunit;

namespace Test.Monica.Configuration.Services;

public sealed class ConfigurationDefinitionRegistryTests
{
    [Fact]
    public void RegisterRange_WhenSourceEnumerationFails_ShouldPreserveThePreviousSnapshot()
    {
        var registry = new ConfigurationDefinitionRegistry();
        var existing = TestConfigurationFactory.Definition();
        registry.Register(existing);

        var act = () => registry.RegisterRange(EnumerateThenFail());

        act.Should().Throw<InvalidOperationException>().WithMessage("Analysis failed.");
        registry.GetAll().Should().ContainSingle().Which.Should().BeSameAs(existing);
    }

    [Fact]
    public void Register_WhenAnExistingDefinitionMovesIntoAnotherSection_ShouldLeaveBothOwnersIntact()
    {
        var a = TestConfigurationFactory.Definition();
        var b = a with { DefinitionKey = "Test.Other", SectionPath = "Test:Other" };
        var registry = new ConfigurationDefinitionRegistry();
        registry.RegisterRange([a, b]);
        var updated = a with { DisplayName = "Updated" };
        registry.Register(updated);

        Action replace = () => registry.Register(b with { SectionPath = "test:app:Child" });

        replace.Should().Throw<InvalidOperationException>().WithMessage("*Test.AppOptions*Test:App*test:app:Child*Test.Other*");
        registry.GetRequired(a.DefinitionKey).Should().BeSameAs(updated);
        registry.GetRequired(b.DefinitionKey).Should().BeSameAs(b);
    }

    [Theory]
    [InlineData(ConfigurationKind.Startup, ConfigurationKind.Managed)]
    [InlineData(ConfigurationKind.Managed, ConfigurationKind.Startup)]
    public void RegisterRange_WhenOnlyOneSectionIsManaged_ShouldAllowParentAndChild(
        ConfigurationKind parentKind, ConfigurationKind childKind)
    {
        var child = TestConfigurationFactory.Definition() with { Kind = childKind };
        var parent = child with { DefinitionKey = "Test.Group", SectionPath = "Test", Kind = parentKind };
        var registry = new ConfigurationDefinitionRegistry();

        registry.RegisterRange([parent, child]);

        registry.GetAll().Should().HaveCount(2);
    }

    private static IEnumerable<ConfigurationDefinition> EnumerateThenFail()
    {
        yield return TestConfigurationFactory.Definition() with
        {
            DefinitionKey = "Test.Pending"
        };
        throw new InvalidOperationException("Analysis failed.");
    }
}
