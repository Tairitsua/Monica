using Monica.UI.Shared.Components.Visual;
using Microsoft.Extensions.Localization;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Localization;

namespace Monica.Configuration.UI.Support;

/// <summary>Describes what the declarations say about a write, independently of reload success.</summary>
internal static class ConfigurationImpactFormatter
{
    internal static MoVisualRole Role(ConfigurationChangeImpact impact) => impact switch
    {
        ConfigurationChangeImpact.RestartRequired => MoVisualRole.Warning,
        ConfigurationChangeImpact.OnlineReloadable => MoVisualRole.Success,
        _ => MoVisualRole.Info
    };

    internal static string Label(ConfigurationChangeImpact impact, IStringLocalizer<ConfigurationUIResource> localizer) =>
        impact switch
        {
            ConfigurationChangeImpact.RestartRequired => localizer["Impact:Labels:RestartRequired"],
            ConfigurationChangeImpact.OnlineReloadable => localizer["Impact:Labels:OnlineReloadable"],
            _ => localizer["Impact:Labels:NeedsReview"]
        };

    internal static string Description(ConfigurationChangeImpact impact, IStringLocalizer<ConfigurationUIResource> localizer) =>
        impact switch
        {
            ConfigurationChangeImpact.RestartRequired => localizer["Impact:Descriptions:RestartRequired"],
            ConfigurationChangeImpact.OnlineReloadable => localizer["Impact:Descriptions:OnlineReloadable"],
            _ => localizer["Impact:Descriptions:NeedsReview"]
        };
}
