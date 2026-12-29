using Monica.Core.Localization.Models;
using Monica.Markdown.Abstractions;
using Monica.Markdown.Models;
using Monica.Modules;

namespace Monica.Markdown.Providers.FileSystem;

/// <summary>
/// Scans Markdown groups and reads their content from disk. Custom providers can delegate to this
/// implementation when they only need to transform a document's content.
/// </summary>
public class FileSystemMarkdownDocumentProvider(
    IMarkdownDocumentTitleResolver titleProvider,
    LocalizationProfile localizationProfile) : IMarkdownDocumentProvider
{
    public Task<MarkdownDocumentGroup> ScanGroupAsync(
        MarkdownDocumentGroupRegistration registration,
        ModuleMarkdownOption options)
    {
        return FileSystemMarkdownScanner.ScanAsync(
            registration,
            options,
            titleProvider,
            localizationProfile);
    }

    public async Task<string> GetDocumentContentAsync(string documentPath)
    {
        var absolutePath = Path.GetFullPath(documentPath);
        if (!File.Exists(absolutePath))
            throw new FileNotFoundException(
                $"File not found: '{absolutePath}'.", absolutePath);

        return await File.ReadAllTextAsync(absolutePath);
    }

    public IMarkdownChangeNotifier? GetChangeNotifier()
    {
        return new FileSystemMarkdownChangeNotifier();
    }
}
