using System.Text.Json;
using AwesomeAssertions;
using Bunit;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Monica.AI.RAG.Models;
using Monica.AI.UI.Localization;
using Monica.AI.UI.UIRAG.Components;
using Monica.Modules;
using Monica.Testing.Localization;
using Monica.UI.Localization;
using Monica.UI.Shared.Components.Markdown;
using Monica.UI.Shared.Components.Visual;
using Monica.UI.Shell.State;
using MudBlazor;
using MudBlazor.Services;
using Test.Monica.UI.UIModuleSystem;
using Xunit;

namespace Test.Monica.UI;

public sealed class MoMarkdownCodeTests
{
    [Theory]
    [InlineData("目标：src/Services/FlightPlanAppService.cs。", "src/Services/FlightPlanAppService.cs")]
    [InlineData("Read ../src/订单/OrderService.cs:52:4.", "../src/订单/OrderService.cs:52:4")]
    [InlineData(@"Read D:\Code\Orders\OrderService.cs.", @"D:\Code\Orders\OrderService.cs")]
    [InlineData("Read /home/dev/src/dispatch.ts.", "/home/dev/src/dispatch.ts")]
    [InlineData("Read **src/main.tsx**.", "src/main.tsx")]
    [InlineData("Read `src/Orders.csproj`.", "src/Orders.csproj")]
    [InlineData("Read `../src/订单/OrderService.cs:52:4`.", "../src/订单/OrderService.cs:52:4")]
    [InlineData(@"Read `D:\Code\Orders\OrderService.cs`.", @"D:\Code\Orders\OrderService.cs")]
    public async Task FilePaths_ShouldCopyOnlyTheRenderedValue(string markdown, string expected)
    {
        await using var context = CreateContext();
        context.JSInterop.Setup<bool>("MoClipboard.copyText", expected).SetResult(true);
        var cut = context.Render<MoMarkdown>(parameters => parameters.Add(item => item.Value, markdown));

        var button = cut.Find("button.mo-markdown-code");
        button.QuerySelector("code")!.TextContent.Should().Be(expected);
        await button.ClickAsync(new MouseEventArgs());

        context.JSInterop.VerifyInvoke("MoClipboard.copyText").Arguments.Should().Equal(expected);
        cut.Find("[role=status]").TextContent.Should().Be("Markdown:Copied");
    }

    [Theory]
    [InlineData("BSSR / BSEC / BRWY / BRTA / BCWP")]
    [InlineData("flight data exchange")]
    [InlineData("data field / sub-field")]
    [InlineData("Order.Id")]
    [InlineData("Order.cs")]
    [InlineData("dotnet build src/Orders.csproj")]
    [InlineData("src/Orders.csproj --no-restore")]
    [InlineData("https://example.test/src/Order.cs")]
    public async Task OtherInlineCode_ShouldRemainPassive(string text)
    {
        await using var context = CreateContext();
        var cut = context.Render<MoMarkdown>(parameters => parameters.Add(item => item.Value,
            $"| Term |\n| --- |\n| `{text}` |"));

        cut.Find("td code").TextContent.Should().Be(text);
        cut.FindAll(".mo-markdown-code").Should().BeEmpty();
    }

    [Fact]
    public async Task LinksImagesUrlsAndRawHtml_ShouldNotContainCopyButtons()
    {
        await using var context = CreateContext();
        var cut = context.Render<MoMarkdown>(parameters => parameters.Add(item => item.Value,
            "[src/Order.cs and **`Order.Id`**](guide.md) ![src/Logo.cs](logo.png) https://example.test/src/Order.cs " +
            "api/v1.2 and Order.cs\n\nInline <a href=\"guide.md\">src/Order.cs</a>.")
            .Add(item => item.DisableHtml, false));

        cut.FindAll(".mo-markdown-code").Should().BeEmpty();
        cut.Find("a code").TextContent.Should().Be("Order.Id");
        cut.Find("a").GetAttribute("href").Should().Be("guide.md");
        cut.Find("img").GetAttribute("alt").Should().Be("src/Logo.cs");
        var rawAnchor = cut.FindAll("a[href='guide.md']").Single(anchor => anchor.TextContent == "src/Order.cs");
        rawAnchor.TextContent.Should().Be("src/Order.cs");
        rawAnchor.QuerySelectorAll("button").Should().BeEmpty();
    }

    [Fact]
    public async Task BalancedHtml_ShouldNotSuppressMarkdownSiblings()
    {
        await using var context = CreateContext();
        var cut = context.Render<MoMarkdown>(parameters => parameters.Add(item => item.Value,
            "Before <a href=\"guide.md\">src/Order.cs</a> " +
            "<span>**Bold** <span>`src/Inner.cs`</span></span><br><wbr> " +
            "[Next](next.md) ![**Logo**](logo.png) src/After.cs")
            .Add(item => item.DisableHtml, false));

        cut.Find("a[href='guide.md']").TextContent.Should().Be("src/Order.cs");
        cut.Find("a[href='next.md']").TextContent.Should().Be("Next");
        cut.Find("span > strong").TextContent.Should().Be("Bold");
        cut.Find("span span > code").TextContent.Should().Be("src/Inner.cs");
        cut.Find("img").GetAttribute("alt").Should().Be("Logo");
        cut.FindAll("br, wbr").Should().HaveCount(2);
        cut.FindComponents<MoMarkdownInlineCode>().Should().ContainSingle().Which.Instance.Text.Should().Be("src/After.cs");
    }

    [Fact]
    public async Task RawHtmlAndMailLinks_ShouldRenderAsTextUntilTheHostOptsIn()
    {
        await using var context = CreateContext();
        const string markdown = "<details>\n<summary>More</summary>\n<p>Body</p>\n</details>\n\n" +
                                "Inline <b>text</b>. [Contact](mailto:editor@example.test)";
        var cut = context.Render<MoMarkdown>(parameters => parameters.Add(item => item.Value, markdown));

        cut.FindAll("details, summary, b, a").Should().BeEmpty();
        cut.Find(".mo-markdown-body").TextContent.Should().Contain("<summary>More</summary>")
            .And.Contain("<b>text</b>").And.Contain("Contact");

        cut.Render(parameters => parameters.Add(item => item.DisableHtml, false));
        cut.Find("details summary").TextContent.Should().Be("More");
        cut.Find("details p").TextContent.Should().Be("Body");
        cut.Find("b").TextContent.Should().Be("text");
        cut.Find("a").GetAttribute("href").Should().Be("mailto:editor@example.test");
    }

    [Theory]
    [InlineData("javascript:")]
    [InlineData("vbscript:")]
    [InlineData("data:text/html,plain")]
    public async Task UnsafeMarkdownUrls_ShouldRenderOnlyTheirLabels(string url)
    {
        await using var context = CreateContext();
        var cut = context.Render<MoMarkdown>(parameters => parameters.Add(item => item.Value,
            $"[Blocked]({url}) ![Picture]({url}) <span>[Nested]({url})</span>")
            .Add(item => item.DisableHtml, false));

        cut.FindAll("a, img").Should().BeEmpty();
        cut.Find("p").TextContent.Should().Contain("Blocked").And.Contain("Picture").And.Contain("Nested");
    }

    [Fact]
    public async Task ListsTablesAndParameterChanges_ShouldPreserveMarkdownAndHonorOptOut()
    {
        await using var context = CreateContext();
        var cut = context.Render<MoMarkdown>(parameters => parameters.Add(item => item.Value,
            "- src/Order.cs and `Order.Id`\n\n| File |\n| --- |\n| src/main.ts |"));

        cut.FindAll("li .mo-markdown-code").Should().HaveCount(1);
        cut.Find("li > p > code").TextContent.Should().Be("Order.Id");
        cut.FindAll("td .mo-markdown-code").Should().HaveCount(1);

        cut.Render(parameters => parameters.Add(item => item.EnableCodeCopy, false));
        cut.FindAll(".mo-markdown-code").Should().BeEmpty();
        cut.Find("li code").TextContent.Should().Be("Order.Id");
        cut.Find("td").TextContent.Should().Be("src/main.ts");
    }

    [Fact]
    public async Task FencedCodeAndMermaid_ShouldKeepTheirExistingRenderers()
    {
        await using var context = CreateContext();
        var controller = RegisterMermaidRuntime(context);
        var cut = context.Render<MoMarkdown>(parameters => parameters.Add(item => item.Value,
            "```csharp\nvar path = \"src/Order.cs\";\n```\n\n```mermaid\ngraph TD\nA-->B\n```"));

        const string code = "var path = \"src/Order.cs\";";
        cut.FindComponents<MoMarkdownCodeBlock>().Should().ContainSingle().Which.Instance.Text.Should().Be(code);
        cut.Find("pre code").TextContent.Should().Be(code);
        cut.Find("pre code .mo-code-tok--keyword").TextContent.Should().Be("var");
        cut.Find("pre code .mo-code-tok--string").TextContent.Should().Be("\"src/Order.cs\"");
        context.JSInterop.Setup<bool>("MoClipboard.copyText", code).SetResult(true);
        await cut.Find(".mo-markdown-code-block button").ClickAsync(new MouseEventArgs());
        context.JSInterop.VerifyInvoke("MoClipboard.copyText").Arguments.Should().Equal(code);
        var mermaid = cut.FindComponents<MoMarkdownMermaidBlock>().Should().ContainSingle().Which;
        mermaid.Instance.Definition.ReplaceLineEndings("\n").Trim().Should().Be("graph TD\nA-->B");
        cut.WaitForAssertion(() => controller.Definition.Should().Be(mermaid.Instance.Definition));
        cut.FindComponents<MoMarkdownInlineCode>().Should().BeEmpty();
    }

    [Fact]
    public async Task MermaidTabs_ShouldForwardLinkCallbacksAndHtmlPolicyToDescriptions()
    {
        await using var context = CreateContext();
        RegisterMermaidRuntime(context);
        const string markdown = """
            ````mermaid-tabs
            ## Overview
            ```mermaid
            graph TD
            A-->B
            ```

            [Inspect](guide.md) <b>literal</b>
            ````
            """;
        string? activated = null;
        var cut = context.Render<MoMarkdown>(parameters => parameters.Add(item => item.Value, markdown)
            .Add(item => item.DisableHtml, true).Add(item => item.OnLinkClick, url => activated = url));

        cut.FindComponents<MoMarkdownMermaidViews>().Should().ContainSingle();
        cut.FindComponents<MoMarkdownMermaidBlock>().Should().ContainSingle();
        var description = cut.Find(".mo-mermaid-view__description");
        description.TextContent.Should().Contain("<b>literal</b>");
        description.QuerySelector("b").Should().BeNull();
        await description.QuerySelector("a")!.ClickAsync(new MouseEventArgs());
        activated.Should().Be("guide.md");
    }

    [Fact]
    public async Task DisabledMermaid_ShouldRenderDiagramFencesAsCode()
    {
        await using var context = CreateContext();
        var cut = context.Render<MoMarkdown>(parameters => parameters
            .Add(item => item.Value, "```mermaid\ngraph TD\nA-->B\n```")
            .Add(item => item.EnableMermaid, false)
            .Add(item => item.Styling, new MoMarkdownStyling { CodeBlock = { CopyButton = false } }));

        cut.FindComponents<MoMarkdownMermaidBlock>().Should().BeEmpty();
        cut.FindComponents<MoMarkdownCodeBlock>().Should().ContainSingle().Which.Instance.Language.Should().Be("mermaid");
        cut.Find("pre code").TextContent.Should().Be("graph TD\nA-->B");
        cut.FindComponents<MoCopyButton>().Should().BeEmpty();
    }

    [Fact]
    public async Task FencedCopyCommand_ShouldCopyTheSameSourceWithoutASecondButton()
    {
        await using var context = CreateContext();
        const string code = "int Count = 3;\r\n  Count++;";
        var cut = context.Render<MoMarkdown>(parameters => parameters
            .Add(item => item.Value, $"```cs\r\n{code}\r\n```")
            .Add(item => item.FencedCodeCopyLabel, "Copy code"));

        cut.Find("figcaption").TextContent.Should().Contain("cs").And.Contain("Copy code");
        cut.FindComponent<MoMarkdownCodeBlock>().Instance.Text.Should().Be(code);
        var copy = cut.FindComponents<MoCopyButton>().Should().ContainSingle().Which;
        copy.Instance.Value.Should().Be(code);
        context.JSInterop.Setup<bool>("MoClipboard.copyText", code).SetResult(true);
        await cut.Find("figcaption button").ClickAsync(new MouseEventArgs());
        context.JSInterop.VerifyInvoke("MoClipboard.copyText").Arguments.Should().Equal(code);
    }

    [Theory]
    [InlineData("cs", "int x = 3;")]
    [InlineData("csharp", "int x = 3;")]
    [InlineData("json", """{"enabled": true}""")]
    [InlineData("xml", "<Node name=\"one\" />")]
    [InlineData("html", "<Node name=\"one\" />")]
    [InlineData("svg", "<Node name=\"one\" />")]
    [InlineData("css", "a { color: #123; }")]
    [InlineData("scss", "a { color: #123; }")]
    [InlineData("js", "const x = 3;")]
    [InlineData("javascript", "const x = 3;")]
    [InlineData("ts", "const x = 3;")]
    [InlineData("typescript", "const x = 3;")]
    [InlineData("sql", "SELECT 3;")]
    [InlineData("bash", "echo \"three\"")]
    [InlineData("sh", "echo \"three\"")]
    [InlineData("shell", "echo \"three\"")]
    [InlineData("powershell", "Write-Host 'three'")]
    [InlineData("ps1", "Write-Host 'three'")]
    [InlineData("yaml", "enabled: true")]
    [InlineData("yml", "enabled: true")]
    [InlineData("diff", "+added\n-removed")]
    public async Task SupportedLanguages_ShouldHighlightWithoutChangingCode(string language, string code)
    {
        await using var context = CreateContext();
        var cut = context.Render<MoMarkdownCodeBlock>(parameters => parameters
            .Add(item => item.Text, code).Add(item => item.Language, language).Add(item => item.ShowCopyButton, false));
        cut.Find("code").TextContent.Should().Be(code);
        cut.FindAll("code span").Should().NotBeEmpty();
        cut.FindAll("button").Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unknown")]
    public async Task UnrecognizedLanguages_ShouldRemainPlainText(string? language)
    {
        await using var context = CreateContext();
        const string code = "<Node /> + 4";
        var cut = context.Render<MoMarkdownCodeBlock>(parameters => parameters.Add(item => item.Text, code)
            .Add(item => item.Language, language).Add(item => item.ShowCopyButton, false));
        cut.Find("code").TextContent.Should().Be(code);
        cut.FindAll("code span, code Node").Should().BeEmpty();
    }

    [Fact]
    public async Task Headings_ShouldShareTheParsedDocumentAndNotifyOnlyWhenChanged()
    {
        await using var context = CreateContext();
        var builder = new MarkdownPipelineBuilder().UseAdvancedExtensions();
        builder.Extensions.TryRemove<AutoIdentifierExtension>();
        var parses = 0;
        builder.DocumentProcessed += _ => parses++;
        var pipeline = builder.Build();
        var notifications = new List<IReadOnlyList<MoMarkdownHeading>>();
        const string markdown = "# Read Me {#custom}\n\n## Punctuation?\n\nText";
        var cut = context.Render<MoMarkdown>(parameters => parameters.Add(item => item.Value, markdown)
            .Add(item => item.MarkdownPipeline, pipeline)
            .Add(item => item.HeadingsChanged, headings => notifications.Add(headings)));

        parses.Should().Be(1);
        var headings = notifications.Should().ContainSingle().Which;
        headings.Should().Equal(new MoMarkdownHeading("read-me", "Read Me", 1) { ExplicitId = "custom" },
            new MoMarkdownHeading("punctuation%3F", "Punctuation?", 2));
        cut.Find("h1").Id.Should().Be(headings[0].Id);
        cut.Find("h2").Id.Should().Be(headings[1].Id);

        cut.Render(parameters => parameters.Add(item => item.EnableCodeCopy, false));
        parses.Should().Be(1);
        cut.Render(parameters => parameters.Add(item => item.Value, markdown.Replace("Text", "Other text")));
        parses.Should().Be(2);
        notifications.Should().ContainSingle();

        cut.Render(parameters => parameters.Add(item => item.MarkdownPipeline, new MarkdownPipelineBuilder().Build()));
        notifications.Should().HaveCount(2);
        notifications[1][0].ExplicitId.Should().BeNull();
        cut.Find("h1").Id.Should().Be(notifications[1][0].Id);
    }

    [Fact]
    public async Task DefaultPipeline_ShouldKeepAuthoredHeadingAliases()
    {
        await using var context = CreateContext();
        IReadOnlyList<MoMarkdownHeading> headings = [];
        var cut = context.Render<MoMarkdown>(parameters => parameters
            .Add(item => item.Value, "# First\n\n## Second {#custom}").Add(item => item.HeadingsChanged, value => headings = value));
        headings.Should().Equal(new MoMarkdownHeading("first", "First", 1),
            new MoMarkdownHeading("second", "Second", 2) { ExplicitId = "custom" });
        cut.Find("h2").Id.Should().Be("second");
    }

    [Fact]
    public async Task StandardAndExtendedBlocks_ShouldPreserveTheirContentAndSemantics()
    {
        await using var context = CreateContext();
        var props = new MoMarkdownProps { Heading = { OverrideTypo = _ => Typo.h4 }, Body = { OverrideTypo = Typo.body2 } };
        var styling = new MoMarkdownStyling { Table = { IsStriped = false, IsBordered = true, Dense = true, CellMinWidth = 80, Elevation = 0 } };
        var cut = context.Render<MoMarkdown>(parameters => parameters
            .Add(item => item.Value, "## Heading\n\n3. **First**\n   - `Order.Id`\n\n> **Quoted**\n\n| Left | Right |\n| :--- | ---: |\n| A | B |\n\n---\n\n- [x] Done\n\n~~Old~~ H~2~O X^2^ ++New++ ==Mark==")
            .Add(item => item.Props, props).Add(item => item.Styling, styling));

        cut.Find("h2").ClassList.Should().Contain("mud-typography-h4");
        cut.Find("ol").GetAttribute("start").Should().Be("3");
        cut.Find("ol > li > p > strong").TextContent.Should().Be("First");
        cut.Find("ol ul > li > p > code").TextContent.Should().Be("Order.Id");
        cut.Find("blockquote p").ClassList.Should().Contain("mud-typography-body2");
        cut.Find("blockquote strong").TextContent.Should().Be("Quoted");
        cut.Find("thead th").GetAttribute("style").Should().Contain("text-align: left").And.Contain("min-width: 80px");
        cut.FindAll("tbody td")[1].GetAttribute("style").Should().Contain("text-align: right");
        cut.FindComponent<MudSimpleTable>().Instance.Dense.Should().BeTrue();
        cut.FindComponents<MudDivider>().Should().ContainSingle();
        var checkbox = cut.Find("input[type=checkbox]");
        checkbox.HasAttribute("disabled").Should().BeTrue();
        checkbox.HasAttribute("checked").Should().BeTrue();
        cut.Find("del").TextContent.Should().Be("Old");
        cut.Find("sub").TextContent.Should().Be("2");
        cut.Find("sup").TextContent.Should().Be("2");
        cut.Find("ins").TextContent.Should().Be("New");
        cut.Find("mark").TextContent.Should().Be("Mark");
    }

    [Fact]
    public async Task ExtensionContainers_ShouldPreserveTheirChildContent()
    {
        await using var context = CreateContext();
        var cut = context.Render<MoMarkdown>(parameters => parameters.Add(item => item.Value,
            """
            Footnote reference[^note].

            Term
            : Definition

            ::: note
            **Container content**
            :::

            [^note]: Footnote content.
            """));

        var body = cut.Find(".mo-markdown-body");
        body.TextContent.Should().Contain("Footnote content.").And.Contain("Term").And.Contain("Definition");
        body.QuerySelector("strong")!.TextContent.Should().Be("Container content");
    }

    [Fact]
    public async Task RagChunkRanges_ShouldGroupBlocksWithoutBreakingListsOrQuotes()
    {
        await using var context = CreateContext();
        const string markdown = "Lead\n\n- First\n- Second\n\n> Quote A\n>\n> Quote B";
        var first = markdown.IndexOf("First", StringComparison.Ordinal);
        var second = markdown.IndexOf("Second", StringComparison.Ordinal);
        var quoteA = markdown.IndexOf("Quote A", StringComparison.Ordinal);
        var quoteB = markdown.IndexOf("Quote B", StringComparison.Ordinal);
        ChunkHighlight[] chunks =
        [
            new() { Index = 3, Start = first, End = second },
            new() { Index = 4, Start = first + 4, End = first + 5 },
            new() { Index = 5, Start = second, End = second + 6 },
            new() { Index = 6, Start = quoteA, End = quoteA + 7 },
            new() { Index = 7, Start = quoteB, End = quoteB + 7 }
        ];
        var cut = context.Render<RAGChunkMarkdown>(parameters => parameters.Add(item => item.Value, markdown)
            .Add(item => item.Chunks, chunks).Add(item => item.MatchedChunkIndex, 4));

        cut.FindAll("ul > div").Should().BeEmpty();
        cut.FindAll("ul > li").Should().HaveCount(2);
        var overlap = cut.Find("ul > li > [data-rag-chunk-ids='3,4']");
        overlap.GetAttribute("data-rag-chunk-target").Should().Be("true");
        overlap.ClassList.Should().Contain("rag-chunk--overlap").And.Contain("rag-chunk--matched");
        overlap.TextContent.Should().Be("First");
        cut.Find("ul > li > [data-rag-chunk-ids='5']").TextContent.Should().Be("Second");
        cut.Find("blockquote > [data-rag-chunk-ids='6']").TextContent.Should().Be("Quote A");
        cut.Find("blockquote > [data-rag-chunk-ids='7']").TextContent.Should().Be("Quote B");
    }

    [Fact]
    public async Task RefusedClipboardWrite_ShouldReportFailureAndAllowRetry()
    {
        await using var context = CreateContext();
        var clipboard = context.JSInterop.Setup<bool>("MoClipboard.copyText", "Order.Id").SetResult(false);
        var cut = context.Render<MoMarkdownInlineCode>(parameters => parameters.Add(item => item.Text, "Order.Id"));

        await cut.Find("button").ClickAsync(new MouseEventArgs());
        cut.Find("[role=status]").TextContent.Should().Be("Markdown:CopyFailed");

        clipboard.SetResult(true);
        await cut.Find("button").ClickAsync(new MouseEventArgs());
        cut.Find("[role=status]").TextContent.Should().Be("Markdown:Copied");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClipboardErrorOrTimeout_ShouldReportFailure(bool timeout)
    {
        await using var context = CreateContext();
        context.JSInterop.Setup<bool>("MoClipboard.copyText", "Order.Id")
            .SetException<Exception>(timeout ? new TaskCanceledException() : new JSException("Clipboard unavailable"));
        var cut = context.Render<MoMarkdownInlineCode>(parameters => parameters.Add(item => item.Text, "Order.Id"));

        await cut.Find("button").ClickAsync(new MouseEventArgs());

        cut.Find("[role=status]").TextContent.Should().Be("Markdown:CopyFailed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateClipboardCompletion_ShouldNotUpdateChangedOrDisposedContent(bool dispose)
    {
        await using var context = CreateContext();
        var clipboard = context.JSInterop.Setup<bool>("MoClipboard.copyText", "Order.Id");
        var cut = context.Render<MoMarkdownInlineCode>(parameters => parameters.Add(item => item.Text, "Order.Id"));
        var copying = cut.Find("button").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => context.JSInterop.VerifyInvoke("MoClipboard.copyText"));

        if (dispose) await cut.InvokeAsync(cut.Instance.Dispose);
        else cut.Render(parameters => parameters.Add(item => item.Text, "Order.Total"));
        clipboard.SetResult(true);
        await copying;

        cut.Find("[role=status]").TextContent.Should().BeEmpty();
    }

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        context.Services.AddScoped<global::Monica.UI.Shared.Components.Dialogs.MoNotifications>();
        context.Services.AddSingleton<IStringLocalizer<SharedResource>, EchoStringLocalizer<SharedResource>>();
        context.Services.AddSingleton<IStringLocalizer<AIResource>, EchoStringLocalizer<AIResource>>();
        context.Services.AddSingleton(new ThemeState(Options.Create(new ModuleUIConsoleOption())));
        context.Services.AddSingleton<IMoMarkdownAssetResolver, PassThroughMarkdownAssetResolver>();
        return context;
    }

    private static MermaidReaderReference RegisterMermaidRuntime(BunitContext context)
    {
        var controller = new MermaidReaderReference();
        var module = new ControlledJsReference((identifier, _) =>
        {
            identifier.Should().Be("connectReader");
            return ValueTask.FromResult<object?>(controller);
        });
        context.Services.AddSingleton<IJSRuntime>(new TestJsModuleRuntime(context.JSInterop.JSRuntime,
            "./_content/Monica.UI/js/mo-markdown-mermaid.js", module));
        return controller;
    }

    private sealed class MermaidReaderReference : IJSObjectReference
    {
        internal string? Definition { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            if (identifier == "dispose") return ValueTask.FromResult(default(TValue)!);
            identifier.Should().Be("render");
            Definition = (string)args![0]!;
            // Use the JS wire result, not the private .NET implementation type.
            return ValueTask.FromResult(JsonSerializer.Deserialize<TValue>(
                """{"rendered":true,"roles":[]}""", JsonSerializerOptions.Web)!);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
