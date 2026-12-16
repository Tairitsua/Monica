using AwesomeAssertions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.UI.Shared.Components.Markdown;
using Monica.UI.Shell.State;
using MudBlazor;
using MudBlazor.Services;
using Xunit;

namespace Test.Monica.UI;

public sealed class MoMarkdownLinkTests
{
    [Fact]
    public async Task SelectedLinks_ShouldKeepAuthoredIdentityAndFormattingWhileOtherUrlsUseTheResolver()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.Services.AddSingleton(new ThemeState(Options.Create(new ModuleUIConsoleOption())));
        context.Services.AddSingleton<IMoMarkdownAssetResolver, TestResolver>();
        string? activated = null;
        Func<MoMarkdownLink, RenderFragment?> template = link => link.Url == "topic.md#section"
            ? builder =>
            {
                builder.OpenComponent<MudLink>(0);
                builder.AddComponentParameter(1, nameof(MudLink.ChildContent), link.ChildContent);
                builder.AddComponentParameter(2, nameof(MudLink.OnClick), EventCallback.Factory.Create<Microsoft.AspNetCore.Components.Web.MouseEventArgs>(
                    context, () => activated = link.Url));
                builder.CloseComponent();
            }
            : null;

        var cut = context.Render<MoMarkdown>(parameters => parameters
            .Add(item => item.Value, "[**Topic** `code`](topic.md#section) [Other](other.md) ![Picture](image.png)")
            .Add(item => item.LinkTemplate, template));

        cut.Find("a strong").TextContent.Should().Be("Topic");
        cut.Find("a code").TextContent.Should().Be("code");
        cut.FindAll("a")[0].Click();
        activated.Should().Be("topic.md#section");
        cut.FindAll("a")[1].GetAttribute("href").Should().Be("/resolved/other.md");
        cut.Find("img").GetAttribute("src").Should().Be("/resolved/image.png");

        cut.Render(parameters => parameters.Add(item => item.Value, "[Changed](topic.md#section)"));
        cut.Find("a").TextContent.Should().Be("Changed");
    }

    [Fact]
    public async Task OrdinaryLinks_ShouldInvokeResolvedUrlCallbackAndKeepNativeHref()
    {
        await using var context = new BunitContext();
        context.Services.AddMudServices();
        context.Services.AddSingleton<IMoMarkdownAssetResolver, TestResolver>();
        string? activated = null;
        var cut = context.Render<MoMarkdown>(parameters => parameters
            .Add(item => item.Value, "[**Read**](guide.md)")
            .Add(item => item.OnLinkClick, async url =>
            {
                await Task.Yield();
                activated = url;
            }));

        var anchor = cut.Find("a");
        anchor.GetAttribute("href").Should().Be("/resolved/guide.md");
        anchor.QuerySelector("strong")!.TextContent.Should().Be("Read");
        await anchor.ClickAsync(new MouseEventArgs());
        activated.Should().Be("/resolved/guide.md");
    }

    [Fact]
    public async Task ExternalLinks_ShouldOpenSafelyAndHonorTargetOptOut()
    {
        await using var context = new BunitContext();
        context.Services.AddMudServices();
        context.Services.AddSingleton<IMoMarkdownAssetResolver, PassThroughMarkdownAssetResolver>();
        var cut = context.Render<MoMarkdown>(parameters => parameters
            .Add(item => item.Value, "[Remote](https://example.test/) [Local](guide.md)"));
        cut.FindAll("a")[0].GetAttribute("target").Should().Be("_blank");
        cut.FindAll("a")[0].GetAttribute("rel").Should().Be("noopener noreferrer");
        cut.FindAll("a")[1].HasAttribute("target").Should().BeFalse();

        cut.Render(parameters => parameters.Add(item => item.Props, new MoMarkdownProps { Link = { DisableTargetBlank = true } }));
        cut.FindAll("a")[0].HasAttribute("target").Should().BeFalse();
    }

    [Fact]
    public async Task ChangedLinkTemplateAndUrlOverride_ShouldNotMutateCachedInlines()
    {
        await using var context = new BunitContext();
        context.Services.AddMudServices();
        context.Services.AddSingleton<IMoMarkdownAssetResolver, PassThroughMarkdownAssetResolver>();
        Func<MoMarkdownLink, RenderFragment?> template = _ => builder => builder.AddContent(0, "Template");
        var cut = context.Render<MoMarkdown>(parameters => parameters.Add(item => item.Value, "[Label](guide.md)")
            .Add(item => item.LinkTemplate, template));
        cut.Find("p").TextContent.Should().Be("Template");

        cut.Render(parameters => parameters.Add(item => item.LinkTemplate, (Func<MoMarkdownLink, RenderFragment?>?)null));
        cut.Find("a").GetAttribute("href").Should().Be("guide.md");
        cut.Render(parameters => parameters.Add(item => item.Props, new MoMarkdownProps { Link = { OverrideUrl = _ => "javascript:" } }));
        cut.FindAll("a").Should().BeEmpty();
        cut.Find("p").TextContent.Should().Be("Label");
    }

    private sealed class TestResolver : IMoMarkdownAssetResolver
    {
        public string? ResolveUrl(string? originalUrl, bool isImage, string? scopeKey,
            string? documentRelativePath, string? documentCulture) => $"/resolved/{originalUrl}";
    }
}
