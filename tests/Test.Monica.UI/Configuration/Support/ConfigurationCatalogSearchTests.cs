using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;
using Monica.Configuration.UI.Support;
using Monica.Testing.Localization;
using Xunit;

namespace Test.Monica.Configuration.UI.Support;

public sealed class ConfigurationCatalogSearchTests
{
    private static readonly EchoStringLocalizer<ConfigurationUIResource> Localizer = new();

    [Fact]
    public void Tokenize_WhenWhitespaceAndRepeatedTerms_ShouldReturnDistinctTerms()
    {
        Assert.Equal(["alpha", "BETA", "gamma"], ConfigurationCatalogSearch.Tokenize(" alpha\tBETA\r\nAlpha gamma "));
        Assert.Empty(ConfigurationCatalogSearch.Tokenize("  \t"));
    }

    [Fact]
    public void Highlight_ShouldMatchLongestTokenAtEachPositionAndPreserveOriginalText()
    {
        var parts = ConfigurationCatalogSearch.Highlight("<A&b> AbC ab", ["ab", "abc", "&", ""]).ToArray();

        Assert.Equal("<A&b> AbC ab", string.Concat(parts.Select(part => part.Text)));
        Assert.Equal(["&", "AbC", "ab"], parts.Where(part => part.Match).Select(part => part.Text));
    }

    [Fact]
    public void MatchesDefinition_WhenTermsSpanCatalogMetadata_ShouldRequireEveryTerm()
    {
        var summary = new ConfigurationDefinitionSummary
        {
            DefinitionKey = "scheduling.worker", DisplayName = "Worker options", SectionPath = "Scheduler:Worker",
            ClrTypeName = "Acme.Scheduling.WorkerOptions, Acme.Scheduling", FromProject = "Acme.Scheduling",
            Category = "Runtime", SchemaHash = "abcdef", Description = "Controls background processing"
        };

        Assert.True(ConfigurationCatalogSearch.MatchesDefinition(summary,
            ConfigurationCatalogSearch.Tokenize("Acme.Scheduling WorkerOptions background"), Localizer));
        Assert.True(ConfigurationCatalogSearch.MatchesDefinition(summary,
            ConfigurationCatalogSearch.Tokenize("Scheduler:Worker runtime abcdef"), Localizer));
        Assert.False(ConfigurationCatalogSearch.MatchesDefinition(summary,
            ConfigurationCatalogSearch.Tokenize("Worker nonexistent"), Localizer));
    }

    [Fact]
    public void FindNodeMatches_WhenTermsSpanNamePathAndDescription_ShouldReturnDescriptionExcerptOnlyWhenNeeded()
    {
        var node = Node("Timeout", LogicalPath.FromProperties("Network", "Timeout")) with
        {
            DisplayName = "Request time limit",
            Description = "A very long introductory description about retries and request processing before the connection closes permanently."
        };
        var definition = Definition(node, Node("Retry", LogicalPath.FromProperties("Retry")));

        var direct = Assert.Single(ConfigurationCatalogSearch.FindNodeMatches(definition, ["network", "limit"]));
        Assert.False(direct.MatchedInDescription);
        Assert.Null(direct.DescriptionSnippet);

        var description = Assert.Single(ConfigurationCatalogSearch.FindNodeMatches(definition, ["timeout", "retries"]));
        Assert.True(description.MatchedInDescription);
        Assert.Contains("retries", description.DescriptionSnippet);
        Assert.StartsWith("…", description.DescriptionSnippet);
        Assert.EndsWith("…", description.DescriptionSnippet);
        Assert.False(description.MatchedInValue);
        Assert.Empty(ConfigurationCatalogSearch.FindNodeMatches(definition, ["timeout", "missing"]));
    }

    [Fact]
    public void FindNodeMatches_WhenSafeEffectiveValueCompletesTheQuery_ShouldReturnValueExcerpt()
    {
        var path = LogicalPath.FromProperties("Endpoint");
        var node = Node("Endpoint", path);
        var definition = Definition(node);
        var value = Value(path, "prefix-prefix-prefix-region-west.example.invalid/detailed/path/suffix");

        Assert.Empty(ConfigurationCatalogSearch.FindNodeMatches(definition, ["endpoint", "region-west"]));
        var hit = Assert.Single(ConfigurationCatalogSearch.FindNodeMatches(definition, ["endpoint", "region-west"], [value]));
        Assert.True(hit.MatchedInValue);
        Assert.Contains("region-west", hit.ValueSnippet);
        Assert.StartsWith("…", hit.ValueSnippet);
        Assert.EndsWith("…", hit.ValueSnippet);
        Assert.False(hit.MatchedInDescription);

        var metadata = Assert.Single(ConfigurationCatalogSearch.FindNodeMatches(definition, ["endpoint"], [value]));
        Assert.False(metadata.MatchedInValue);
        Assert.Null(metadata.ValueSnippet);
    }

    [Fact]
    public void FindNodeMatches_WhenSnapshotIsSensitiveByValueSchemaOrSubtree_ShouldExcludeItsValue()
    {
        var flagged = Node("Flagged", LogicalPath.FromProperties("Flagged"));
        var secret = Node("Secret", LogicalPath.FromProperties("Secret")) with { IsSensitive = true };
        var nested = Node("Token", LogicalPath.FromProperties("Credentials", "Token")) with { IsSensitive = true };
        var container = Node("Credentials", LogicalPath.FromProperties("Credentials")) with
        {
            NodeKind = ConfigurationNodeKind.Object, Children = [nested]
        };
        var privateChild = Node("Value", LogicalPath.FromProperties("Private", "Value"));
        var inherited = Node("Private", LogicalPath.FromProperties("Private")) with
        {
            NodeKind = ConfigurationNodeKind.Object, IsSensitive = true, Children = [privateChild]
        };
        var safe = Node("PublicItems", LogicalPath.FromProperties("PublicItems")) with { NodeKind = ConfigurationNodeKind.Object };
        var definition = Definition(flagged, secret, container, inherited, safe);
        ConfigurationEffectiveValue[] values =
        [
            Value(flagged.RelativePath, "flag-only-marker") with { IsSensitive = true },
            Value(secret.RelativePath, "schema-only-marker"),
            Value(nested.RelativePath, "nested-secret-marker"),
            Value(container.RelativePath, "{\"Token\":\"composite-secret-marker\"}"),
            Value(privateChild.RelativePath, "inherited-secret-marker"),
            Value(safe.RelativePath, "{\"Region\":\"public-nested-marker\"}")
        ];
        foreach (var marker in new[] { "flag-only-marker", "schema-only-marker", "nested-secret-marker",
                     "composite-secret-marker", "inherited-secret-marker" })
        {
            Assert.Empty(ConfigurationCatalogSearch.FindNodeMatches(definition, [marker], values));
        }

        var hit = Assert.Single(ConfigurationCatalogSearch.FindNodeMatches(definition, ["public-nested-marker"], values));
        Assert.Equal(safe, hit.Node);
        Assert.Contains("public-nested-marker", hit.ValueSnippet);

        // A sensitive field may still match its public schema identity, never its value.
        var nameHit = Assert.Single(ConfigurationCatalogSearch.FindNodeMatches(definition, ["flagged"], values));
        Assert.False(nameHit.MatchedInValue);
        Assert.Null(nameHit.ValueSnippet);
    }

    private static ConfigurationDefinition Definition(params ConfigurationNodeDefinition[] children) => new()
    {
        DefinitionKey = "catalog.search", DisplayName = "Catalog Search", SectionPath = "Catalog", ClrTypeName = "CatalogOptions",
        FromProject = "Test.Catalog", SchemaHash = "hash",
        Root = Node("Root", LogicalPath.Root) with { NodeKind = ConfigurationNodeKind.Object, Children = children }
    };

    private static ConfigurationNodeDefinition Node(string name, LogicalPath path) => new()
    {
        Name = name, NodeKey = path.ToCanonicalString(), RelativePath = path, ClrTypeName = "System.String",
        NodeKind = ConfigurationNodeKind.Scalar, ValueKind = ConfigurationValueKind.String
    };

    private static ConfigurationEffectiveValue Value(LogicalPath path, string text) => new()
    {
        DefinitionKey = "catalog.search", LogicalPath = path, DisplayValue = text
    };
}
