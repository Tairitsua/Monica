using AwesomeAssertions;
using Bunit;
using Markdig.Syntax.Inlines;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Monica.UI.Shared.Components.Markdown;
using Xunit;

namespace Test.Monica.UI;

public sealed class MoMarkdownLinkTests
{
    [Fact]
    public async Task SelectedLinks_ShouldKeepAuthoredIdentityAndFormattingWhileOtherUrlsUseTheResolver()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<IMoMarkdownAssetResolver, TestResolver>();
        string? activated = null;
        Func<MoMarkdownLink, RenderFragment?> template = link => link.Url == "topic.md#section"
            ? builder =>
            {
                builder.OpenElement(0, "a");
                builder.AddAttribute(1, "href", link.Url);
                builder.AddAttribute(2, "onclick", EventCallback.Factory.Create<MouseEventArgs>(
                    context, () => activated = link.Url));
                builder.AddContent(3, link.ChildContent);
                builder.CloseElement();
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

    [Fact]
    public void ComposingAssetResolution_ShouldPreserveTheSourceAndPropagateSuppression()
    {
        var resolver = new ScopedResolver();
        var link = new LinkInline { IsImage = true, Url = "picture.svg" };
        var source = new MoMarkdownProps
        {
            Link = { OverrideUrl = item => item.Url is null ? null : $"media/{item.Url}" }
        };

        var options = MoMarkdownProps.ForDocument(source, resolver, "manual", "intro.md", "en-US")!;

        options.Link.OverrideUrl!(link).Should().BeNull();
        resolver.Calls.Should().Equal(("media/picture.svg", true, "manual", "intro.md", "en-US"));
        source.Link.OverrideUrl!(link).Should().Be("media/picture.svg");
        link.Url.Should().Be("picture.svg");
        options.Link.OverrideUrl(new LinkInline()).Should().BeNull();
        resolver.Calls.Should().ContainSingle();
        MoMarkdownProps.ForDocument(source, null, null, null).Should().BeSameAs(source);
    }

    private sealed class ScopedResolver : IMoMarkdownAssetResolver
    {
        public List<(string? Url, bool IsImage, string? Scope, string? Path, string? Culture)> Calls { get; } = [];

        public string? ResolveUrl(string? originalUrl, bool isImage, string? scopeKey,
            string? documentRelativePath, string? documentCulture)
        {
            Calls.Add((originalUrl, isImage, scopeKey, documentRelativePath, documentCulture));
            return null;
        }
    }

    private sealed class TestResolver : IMoMarkdownAssetResolver
    {
        public string? ResolveUrl(string? originalUrl, bool isImage, string? scopeKey,
            string? documentRelativePath, string? documentCulture) => $"/resolved/{originalUrl}";
    }
}
