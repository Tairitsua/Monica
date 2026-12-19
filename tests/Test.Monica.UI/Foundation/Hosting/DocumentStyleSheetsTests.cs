using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using Monica.Core.UI.Pages;
using Monica.Modules;
using Monica.UI.Hosting;
using Monica.UI.Routing;
using Test.Monica.UI.Shell.Components.Support;
using Test.Monica.UI.Shell.Support;
using Xunit;

namespace Test.Monica.UI.Hosting;

public sealed class DocumentStyleSheetsTests
{
    [Fact]
    public void ResolveEntrySurface_WhenOnlyOneDocumentIsActive_ShouldUseThatDocument()
    {
        var host = new ModuleUIHostOption();
        var pages = Catalog();
        var entry = typeof(RegisteredTestPage).Assembly;

        Assert.Equal(UISurface.Product, DocumentStyleSheets.ResolveEntrySurface(host, pages, entry, "Banner.razor.css"));
        host.UseConsoleDocument<ConsoleDocument>();
        Assert.Equal(UISurface.Console, DocumentStyleSheets.ResolveEntrySurface(host, pages, entry, "Banner.razor.css"));
    }

    [Fact]
    public void ResolveEntrySurface_WhenMixed_ShouldInferFromTheRegisteredPagesAndDocuments()
    {
        var host = MixedHost();
        var pages = Catalog();

        Assert.Equal(UISurface.Product, DocumentStyleSheets.ResolveEntrySurface(
            host, pages, typeof(RegisteredTestPage).Assembly, "Product.razor.css"));
        Assert.Equal(UISurface.Console, DocumentStyleSheets.ResolveEntrySurface(
            host, pages, typeof(SystemInfoPage).Assembly, "Tool.razor.css"));
        Assert.Equal(UISurface.Console, DocumentStyleSheets.ResolveEntrySurface(
            host, pages, typeof(ConsoleDocument).Assembly, "Document.razor.css"));
    }

    [Fact]
    public void ResolveEntrySurface_WhenEntryProvidesProductLayout_ShouldRejectAConsoleClaim()
    {
        var host = new ModuleUIHostOption { DefaultLayout = typeof(EntryLayout) };
        host.AddPageAssembly(typeof(BodyLayout).Assembly);
        host.UseConsoleDocument<ConsoleDocument>();
        var entry = typeof(EntryLayout).Assembly;
        Assert.Equal(UISurface.Product, DocumentStyleSheets.ResolveEntrySurface(host, Catalog(), entry, "Layout.razor.css"));

        var pages = TestPagePermissions.Registry();
        pages.AddPage<RegisteredTestPage>(new() { Title = UIRegistryText.Literal("Tool") });
        pages.Seal();
        var conflict = Assert.Throws<InvalidOperationException>(() =>
            DocumentStyleSheets.ResolveEntrySurface(host, pages, entry, "Layout.razor.css"));
        Assert.Contains("separate Razor libraries", conflict.Message);
    }

    private sealed class EntryLayout : LayoutComponentBase;

    [Theory]
    [InlineData(UISurface.Product)]
    [InlineData(UISurface.Console)]
    public void ResolveEntrySurface_WhenEntryHasNoRegisteredPagesOrRoot_ShouldRequireAnExplicitOwner(UISurface owner)
    {
        var host = MixedHost();
        var pages = Catalog();
        var entry = typeof(LayoutComponentBase).Assembly;

        var error = Assert.Throws<InvalidOperationException>(() =>
            DocumentStyleSheets.ResolveEntrySurface(host, pages, entry, "Banner.razor.css"));
        Assert.Contains(nameof(host.EntryStyleSheetSurface), error.Message);
        Assert.Contains("Banner.razor.css", error.Message);

        host.EntryStyleSheetSurface = owner;
        Assert.Equal(owner, DocumentStyleSheets.ResolveEntrySurface(host, pages, entry, "Banner.razor.css"));
    }

    [Fact]
    public void ResolveEntrySurface_WhenDeclarationConflictsOrBothDocumentsUseEntry_ShouldRejectStyles()
    {
        var host = MixedHost();
        var pages = Catalog();
        var entry = typeof(RegisteredTestPage).Assembly;
        host.EntryStyleSheetSurface = UISurface.Console;
        var conflict = Assert.Throws<InvalidOperationException>(() =>
            DocumentStyleSheets.ResolveEntrySurface(host, pages, entry, "Banner.razor.css"));
        Assert.Contains(nameof(host.EntryStyleSheetSurface), conflict.Message);

        host.UseConsoleDocument<RegisteredTestPage>();
        var shared = Assert.Throws<InvalidOperationException>(() =>
            DocumentStyleSheets.ResolveEntrySurface(host, pages, entry, "Banner.razor.css"));
        Assert.Contains("separate Razor libraries", shared.Message);
    }

    [Fact]
    public void Constructor_WhenMixed_ShouldRejectAggregateStyles()
    {
        var host = MixedHost();
        host.AddStyleSheet(UISurface.Product, "Storefront.styles.css");
        var error = Assert.Throws<InvalidOperationException>(() => new DocumentStyleSheets(Options.Create(host), Catalog()));
        Assert.Contains("Storefront.styles.css", error.Message);
    }

    private static ModuleUIHostOption MixedHost()
    {
        var host = new ModuleUIHostOption();
        host.AddPageAssembly(typeof(RegisteredTestPage).Assembly);
        host.UseConsoleDocument<ConsoleDocument>();
        return host;
    }

    private static PageRegistry Catalog()
    {
        var pages = TestPagePermissions.Registry();
        pages.AddPage<SystemInfoPage>(new() { Title = UIRegistryText.Literal("System") });
        pages.Seal();
        return pages;
    }
}
