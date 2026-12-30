using AwesomeAssertions;
using Monica.Configuration.Models;
using Monica.Configuration.Services;
using Xunit;

namespace Test.Monica.Configuration.Services;

public sealed class ConfigurationDefinitionRegistryTests
{
    [Fact]
    public void Publish_WhenSourceEnumerationFails_ShouldNotExposePartialDefinitions()
    {
        var registry = new ConfigurationDefinitionRegistry();

        var act = () => registry.Publish(EnumerateThenFail());

        act.Should().Throw<InvalidOperationException>().WithMessage("Analysis failed.");
        registry.GetAll().Should().BeEmpty();
    }

    [Fact]
    public void Publish_WhenSectionsOverlap_ShouldRejectTheEntireBatch()
    {
        var a = TestConfigurationFactory.Definition();
        var b = a with { DefinitionKey = "Test.Other", SectionPath = "test:app:Child" };
        var registry = new ConfigurationDefinitionRegistry();

        Action publish = () => registry.Publish([a, b]);

        publish.Should().Throw<InvalidOperationException>().WithMessage("*Test.AppOptions*Test:App*test:app:Child*Test.Other*");
        registry.GetAll().Should().BeEmpty();
    }

    [Fact]
    public void Publish_WhenAlreadyPublished_ShouldRetainOriginalDefinitions()
    {
        var registry = new ConfigurationDefinitionRegistry();
        var existing = TestConfigurationFactory.Definition();
        registry.Publish([existing]);

        Action replace = () => registry.Publish([existing with { DisplayName = "Updated" }]);

        replace.Should().Throw<InvalidOperationException>();
        registry.GetRequired(existing.DefinitionKey).Should().BeSameAs(existing);
    }

    [Theory]
    [InlineData(ConfigurationKind.Startup, ConfigurationKind.Managed)]
    [InlineData(ConfigurationKind.Managed, ConfigurationKind.Startup)]
    public void Publish_WhenOnlyOneSectionIsManaged_ShouldAllowParentAndChild(
        ConfigurationKind parentKind, ConfigurationKind childKind)
    {
        var child = TestConfigurationFactory.Definition() with { Kind = childKind };
        var parent = child with { DefinitionKey = "Test.Group", SectionPath = "Test", Kind = parentKind };
        var registry = new ConfigurationDefinitionRegistry();

        registry.Publish([parent, child]);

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
