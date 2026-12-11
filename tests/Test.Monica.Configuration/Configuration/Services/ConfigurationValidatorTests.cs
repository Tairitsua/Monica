using System.ComponentModel.DataAnnotations;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Monica.Configuration.Abstractions;
using Monica.Configuration.Annotations;
using Monica.Configuration.Models;
using Monica.Configuration.Services;
using Xunit;

namespace Test.Monica.Configuration.Services;

public sealed class ConfigurationValidatorTests
{
    [Fact]
    public void Validate_WhenInstanceHasInvalidNestedValues_ShouldReturnTypedIssuesAndPreserveCustomMessages()
    {
        IConfigurationValidator validator = new ConfigurationValidator();
        var value = new Options();
        var issues = validator.Validate(value);
        issues.Should().Contain(issue => issue.Code == ConfigurationValidationIssueCode.Required && issue.LogicalPath == LogicalPath.FromProperties("Name"));
        var range = issues.Single(issue => issue.Code == ConfigurationValidationIssueCode.Range);
        range.Parameters.Min.Should().Be(1);
        range.Parameters.Max.Should().Be(10);
        issues.Should().Contain(issue => issue.Code == ConfigurationValidationIssueCode.Regex && issue.Parameters.Pattern == "^AB$");
        issues.Should().Contain(issue => issue.Code == ConfigurationValidationIssueCode.MinLength && issue.Parameters.Length == 3);
        issues.Should().Contain(issue => issue.Code == ConfigurationValidationIssueCode.MaxLength && issue.Parameters.Length == 5);
        issues.Should().Contain(issue => issue.Code == ConfigurationValidationIssueCode.AllowedValues && issue.LogicalPath == LogicalPath.FromProperties("Mode"));
        issues.Should().Contain(issue => issue.Code == ConfigurationValidationIssueCode.ObjectRule && issue.Message == "Custom attribute message.");
        issues.Should().Contain(issue => issue.Code == ConfigurationValidationIssueCode.ObjectRule && issue.Message == "Original object validation message."
            && issue.LogicalPath == LogicalPath.FromProperties("AliasedLimit"));
        issues.Should().Contain(issue => issue.Code == ConfigurationValidationIssueCode.DuplicateItem
            && issue.LogicalPath.Segments.First().Value == "Names");
        issues.Should().Contain(issue => issue.Code == ConfigurationValidationIssueCode.DuplicateItem
            && issue.LogicalPath.Segments.First().Value == "Items");
        value.Calls.Should().Be(1);
    }


    [Fact]
    public void IsSensitivePath_WhenAChildIsUnknown_ShouldReturnFalseEvenUnderASensitiveAncestor()
    {
        var schema = TestConfigurationFactory.RootNode() with { IsSensitive = true };
        ConfigurationSchemaNavigator.IsSensitivePath(schema, LogicalPath.FromProperties("WorkerId")).Should().BeTrue();
        ConfigurationSchemaNavigator.IsSensitivePath(schema, LogicalPath.FromProperties("Unknown")).Should().BeFalse();
    }

    private sealed class Options : IValidatableObject
    {
        [Required] public string? Name { get; set; }
        [Range(1, 10)] public int Count { get; set; }
        [RegularExpression("^AB$")] public string Code { get; set; } = "bad";
        [MinLength(3)] public string Short { get; set; } = "a";
        [MaxLength(5)] public string Long { get; set; } = "too long";
        [AlwaysInvalid] public int Invalid { get; set; }
        public Mode Mode { get; set; } = (Mode)99;
        [ConfigurationKeyName("AliasedLimit")] public int Limit { get; set; }
        public List<string> Names { get; set; } = ["same", "same"];
        [OptionSetting(AllowDuplicateListItems = true)] public List<string> AllowedNames { get; set; } = ["same", "same"];
        public List<Item> Items { get; set; } = [new() { Key = "A" }, new() { Key = "A" }];
        internal int Calls { get; private set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            Calls++;
            yield return new ValidationResult("Original object validation message.", [nameof(Limit)]);
        }
    }

    private sealed class AlwaysInvalidAttribute : ValidationAttribute
    {
        protected override ValidationResult IsValid(object? value, ValidationContext validationContext) =>
            new("Custom attribute message.");
    }

    private sealed class Item
    {
        [OptionSetting(IsListItemKey = true)] public string Key { get; set; } = "";
    }

    private enum Mode { One = 1, Two = 2 }
}
