using AwesomeAssertions;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.UI.Shell.State;
using Monica.UI.Theming;
using Xunit;

namespace Test.Monica.UI.Theming;

public sealed class ThemeStateTests
{
    [Fact]
    public void SetTheme_ShouldPublishOnceWithTheCompletePreference()
    {
        var state = CreateState();
        var changes = new List<ThemePreference>();
        state.OnThemeChanged += () => changes.Add(state.Preference);

        state.SetTheme(MonicaThemeKind.Grove, true);
        state.SetTheme(MonicaThemeKind.Grove, true);

        changes.Should().Equal(new ThemePreference(MonicaThemeKind.Grove, true));
        state.GetThemeDataAttribute().Should().Be("grove-dark");
    }

    [Fact]
    public void SystemMode_ShouldTrackEffectiveAppearanceUntilExplicitlyOverridden()
    {
        var state = CreateState();
        var changes = 0;
        state.OnThemeChanged += () => changes++;

        state.SetTheme(MonicaThemeKind.Fresh, null);
        state.SetSystemDarkMode(true);
        state.SetSystemDarkMode(true);
        state.CurrentThemeKind = MonicaThemeKind.ZenInk;

        state.Preference.Should().Be(new ThemePreference(MonicaThemeKind.ZenInk, null));
        state.GetThemeDataAttribute().Should().Be("zen-ink-dark");
        changes.Should().Be(3);

        state.IsDarkMode = true;
        state.SetSystemDarkMode(false);

        state.Preference.IsDarkMode.Should().BeTrue();
        state.IsDarkMode.Should().BeTrue();
        changes.Should().Be(4);

        state.ToggleTheme();
        state.GetThemeDataAttribute().Should().Be("zen-ink-light");
    }

    [Fact]
    public void BuiltInIdentities_ShouldKeepNumericMeaningAndDistinctModeTokens()
    {
        var kinds = Enum.GetValues<MonicaThemeKind>();

        ((MonicaThemeKind)1).Should().Be(MonicaThemeKind.Classic);
        MonicaThemeKind.Classic.ToDataAttribute(false).Should().Be("classic-light");
        MonicaThemeKind.MaterialDesign3.ToDataAttribute(true).Should().Be("material-design-3-dark");
        kinds.SelectMany(kind => new[] { kind.ToDataAttribute(false), kind.ToDataAttribute(true) })
            .Should().OnlyHaveUniqueItems();
    }

    private static ThemeState CreateState() => new(Options.Create(new ModuleUIConsoleOption()));
}
