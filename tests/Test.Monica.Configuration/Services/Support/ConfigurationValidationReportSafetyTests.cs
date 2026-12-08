using Monica.Configuration.Exceptions;
using System.Text.Json;
using AwesomeAssertions;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.Configuration.Services;
using Monica.Configuration.Services.Support;
using NSubstitute;
using Xunit;

namespace Test.Monica.Configuration.Services.Support;

public sealed class ConfigurationValidationReportSafetyTests
{
    [Theory]
    [InlineData("{\"Items\":{\"Token\":\"synthetic-secret\"},\"Label\":\"safe\"}")]
    [InlineData("{\"Items\":[],\"Label\":{\"Token\":\"synthetic-secret\"}}")]
    [InlineData("{\"Items\":[],\"Label\":\"safe\",\"retired\":{\"Token\":\"synthetic-secret\"}}")]
    public void Reports_WhenRejectedShapesContainSensitiveDescendants_ShouldExposePathsWithoutJsonOrSourceValues(string json)
    {
        var definition = new ConfigurationDefinitionScanner(new ConfigurationSchemaHasher()).Scan(typeof(SensitiveContainerOptions));
        var result = ConfigurationValidationTestServices.CreateCoordinator(typeof(SensitiveContainerOptions))
            .ValidateCompleteValue(definition, json);
        var inspector = Substitute.For<IConfigurationSourceInspector>();
        var runtime = ConfigurationValidationReportFactory.Create(definition, result, inspector);
        var candidate = result.Issues.Select(issue => ConfigurationCandidateValidationService.ToCandidateIssue(definition, issue)).ToArray();

        result.IsValid.Should().BeFalse();
        runtime.Issues.Should().OnlyContain(issue => issue.EffectiveDisplayValue == null && issue.SourceChain.Values.Count == 0);
        candidate.Should().OnlyContain(issue => issue.CandidateDisplayValue == null);
        JsonSerializer.Serialize(runtime).Should().NotContain("synthetic-secret");
        JsonSerializer.Serialize(candidate).Should().NotContain("synthetic-secret");
        inspector.DidNotReceive().GetSourceChain(Arg.Any<ConfigurationDefinition>(), Arg.Any<LogicalPath>());
    }

    [Fact]
    public void SensitiveStableKey_RemainsAddressableInPreflightAndIsRemovedFromRuntimeReportAndLog()
    {
        const string secret = "validation-report-marker";
        var definition = new ConfigurationDefinitionScanner(new ConfigurationSchemaHasher()).Scan(typeof(SensitiveKeyOptions));
        var coordinator = ConfigurationValidationTestServices.CreateCoordinator(typeof(SensitiveKeyOptions));
        var result = coordinator.ValidateCompleteValue(definition,
            """{"Items":[{"Token":"validation-report-marker","Amount":99}]}""");
        var issue = result.Issues.First(item => item.LogicalPath.Segments.OfType<ListItemKeySegment>().Any());
        var sensitiveScalar = result.Issues.First(item => item.Node.Name == nameof(KeyedItem.Token));
        var scalarCandidate = ConfigurationCandidateValidationService.ToCandidateIssue(definition, sensitiveScalar);
        scalarCandidate.CandidateDisplayValue.Should().BeNull();
        scalarCandidate.IsSensitive.Should().BeTrue();
        scalarCandidate.ValidationRules.Should().NotBeEmpty();
        scalarCandidate.Problem.Should().Be(sensitiveScalar.Message);
        var candidate = ConfigurationCandidateValidationService.ToCandidateIssue(definition, issue);
        candidate.LogicalPath.ToCanonicalString().Should().Contain(secret);
        candidate.ValidationRules.Should().NotBeEmpty();
        var inspector = Substitute.For<IConfigurationSourceInspector>();
        inspector.GetSourceChain(definition, Arg.Any<LogicalPath>()).Returns(call => new ConfigurationSourceChain
        {
            DefinitionKey = definition.DefinitionKey, LogicalPath = call.Arg<LogicalPath>(),
            ConfigurationPath = $"ReportKeys:Items:{secret}:Amount",
            Values = [new ConfigurationSourceValue { DisplayValue = secret, IsEffective = true,
                Source = new ConfigurationSourceDescriptor { DisplayName = "input", SourceKey = "input", ProviderType = "test" } }]
        });
        var report = ConfigurationValidationReportFactory.Create(definition, result, inspector);
        report.IsValid.Should().BeFalse();
        var safe = report.Issues.First(item => item.SourceChain.Values.Count > 0);
        safe.SourceChain.Values.Single().DisplayValue.Should().BeNull();
        safe.SourceChain.LogicalPath.ToCanonicalString().Should().Contain("<redacted>");
        safe.SourceChain.ConfigurationPath.Should().NotContain(secret);
        JsonSerializer.Serialize(report).Should().NotContain(secret);
        new ConfigurationRuntimeValidationException(report).Message.Should().NotContain(secret);
        new ConfigurationRuntimeValidationException(report, startup: true).Message.Should().NotContain(secret);
    }

    [Configuration("ReportKeys")]
    private sealed class SensitiveKeyOptions
    {
        public List<KeyedItem> Items { get; set; } = [];
    }

    private sealed class KeyedItem
    {
        [System.ComponentModel.DataAnnotations.MaxLength(5)]
        [OptionSetting(IsSensitive = true, IsListItemKey = true)] public string Token { get; set; } = string.Empty;
        [System.ComponentModel.DataAnnotations.Range(1, 5)] public int Amount { get; set; }
    }

    [Configuration("ReportSafety")]
    private sealed class SensitiveContainerOptions
    {
        public List<SensitiveItem> Items { get; set; } = [];
        public string Label { get; set; } = "safe";
    }

    private sealed class SensitiveItem
    {
        [OptionSetting(IsSensitive = true)] public string Token { get; set; } = string.Empty;
    }
}
