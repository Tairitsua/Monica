using System.Text.RegularExpressions;
using Xunit;

namespace Test.Monica.BuildingBlocks.CodeAnalysis.Services;

/// <summary>Reads the published C# fences, preserving the source a consumer would copy.</summary>
internal static class SkillExamples
{
    public static string[] Read(string template, string? section = null)
    {
        var name = $"BuildingBlockTemplates.{template}.md";
        using var stream = typeof(SkillExamples).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing skill template {name}.");
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        if (section is not null)
        {
            var match = Regex.Match(text, $@"(?ms)^## {Regex.Escape(section)}\r?\n(?<body>.*?)(?=^## |\z)");
            Assert.True(match.Success, $"{name} must contain '{section}'.");
            text = match.Groups["body"].Value;
        }

        var blocks = Regex.Matches(text, @"(?ms)^```csharp\r?\n(?<code>.*?)^```");
        Assert.True(blocks.Count > 0, $"Missing C# example in {name} {section}.");
        return blocks.Select(block => block.Groups["code"].Value).ToArray();
    }
}
