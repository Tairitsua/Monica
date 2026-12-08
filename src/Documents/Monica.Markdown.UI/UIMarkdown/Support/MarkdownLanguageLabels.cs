using System.Globalization;
using Microsoft.Extensions.Localization;
using Monica.Markdown.UI.Localization;
using Monica.Markdown.Models;

namespace Monica.Markdown.UI.UIMarkdown.Support;

internal static class MarkdownLanguageLabels
{
    internal static string GetLabel(MarkdownDocumentLanguage language, IStringLocalizer<MarkdownResource> localizer)
    {
        if (string.Equals(language.Culture, "zh-CN", StringComparison.OrdinalIgnoreCase))
            return localizer["MarkdownViewer:Workbench:SimplifiedChinese"];
        if (string.Equals(language.Culture, "en-US", StringComparison.OrdinalIgnoreCase))
            return localizer["MarkdownViewer:Workbench:English"];
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en"
            ? CultureInfo.GetCultureInfo(language.Culture).EnglishName
            : language.DisplayName;
    }
}
