using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.Core.Results;
using Monica.Markdown.Abstractions;
using Monica.Markdown.Models;
using Monica.Tool.Algorithms.Trees;

namespace Monica.Markdown.Facades;

/// <summary>
/// Host-facing markdown entry point for UI components and other presentation adapters.
/// Converts internal exceptions into the unified <see cref="Result"/> result model.
/// </summary>
public sealed class MarkdownFacade(
    IPermissionAuthorizer authorizer,
    IMarkdownDocumentCatalog markdownCatalog,
    IMarkdownDocumentSearcher markdownSearcher,
    ILogger<MarkdownFacade> logger)
{
    /// <summary>
    /// Gets all registered document groups.
    /// </summary>
    public async Task<Result<List<MarkdownDocumentGroup>>> GetAllDocumentGroupsAsync()
    {
        var decision = await authorizer.AuthorizeAsync(MarkdownPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<List<MarkdownDocumentGroup>>();

        try
        {
            var groups = await markdownCatalog.GetAllDocumentGroupsAsync();
            return Result.Success(groups);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load document groups.");
            return Result.Failure<List<MarkdownDocumentGroup>>("Failed to load document groups.");
        }
    }

    /// <summary>
    /// Gets a single document group by key.
    /// </summary>
    public async Task<Result<MarkdownDocumentGroup>> GetDocumentGroupAsync(string groupKey)
    {
        var decision = await authorizer.AuthorizeAsync(MarkdownPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<MarkdownDocumentGroup>();

        try
        {
            var group = await markdownCatalog.GetDocumentGroupAsync(groupKey);
            return Result.Success(group);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load document group '{GroupKey}'.", groupKey);
            return Result.Failure<MarkdownDocumentGroup>("Failed to load document group.");
        }
    }

    /// <summary>
    /// Gets the hierarchical tree structure for a document group.
    /// For multilingual groups, providing a culture returns the visible tree
    /// rooted at that language folder.
    /// </summary>
    public async Task<Result<TreeNode<MarkdownDocumentNodeData>>> GetDocumentTreeAsync(
        string groupKey,
        string? culture = null)
    {
        var decision = await authorizer.AuthorizeAsync(MarkdownPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<TreeNode<MarkdownDocumentNodeData>>();

        try
        {
            var tree = await markdownCatalog.GetDocumentTreeAsync(groupKey, culture);
            return Result.Success(tree);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load document tree for group '{GroupKey}'.", groupKey);
            return Result.Failure<TreeNode<MarkdownDocumentNodeData>>("Failed to load document tree.");
        }
    }

    /// <summary>
    /// Reads the raw markdown content of a document.
    /// </summary>
    public async Task<Result<string>> GetDocumentContentAsync(MarkdownDocument document)
    {
        var decision = await authorizer.AuthorizeAsync(MarkdownPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<string>();

        try
        {
            var content = await markdownCatalog.GetDocumentContentAsync(document);
            return Result.Success<string>(content);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to load markdown document content from '{Path}'.", document.FilePath);
            return Result.Failure<string>("Failed to load document content.");
        }
    }

    /// <summary>
    /// Searches markdown documents and returns UI-friendly result descriptors.
    /// </summary>
    public async Task<Result<IReadOnlyList<MarkdownDocumentSearchResult>>> SearchDocumentsAsync(
        MarkdownDocumentSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        var decision = await authorizer.AuthorizeAsync(MarkdownPermissions.View, ct: cancellationToken);
        if (!decision.IsAllowed) return decision.ToFailure<IReadOnlyList<MarkdownDocumentSearchResult>>();

        try
        {
            var results = await markdownSearcher.SearchAsync(request, cancellationToken);
            return Result.Success<IReadOnlyList<MarkdownDocumentSearchResult>>(results);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to search markdown documents for query '{Query}'.", request.Query);
            return Result.Failure<IReadOnlyList<MarkdownDocumentSearchResult>>("Failed to search markdown documents.");
        }
    }

    /// <summary>
    /// Rescans a specific document group.
    /// </summary>
    public async Task<Result> RefreshGroupAsync(string groupKey)
    {
        var decision = await authorizer.AuthorizeAsync(MarkdownPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure();

        try
        {
            await markdownCatalog.RefreshAsync(groupKey);
            return Result.Success().WithMessage("Group refreshed successfully");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to refresh markdown group '{GroupKey}'.", groupKey);
            return Result.Failure("Failed to refresh group.");
        }
    }

    /// <summary>
    /// Rescans all registered document groups.
    /// </summary>
    public async Task<Result> RefreshAllAsync()
    {
        var decision = await authorizer.AuthorizeAsync(MarkdownPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure();

        try
        {
            await markdownCatalog.RefreshAllAsync();
            return Result.Success().WithMessage("All groups refreshed successfully");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to refresh all markdown groups.");
            return Result.Failure("Failed to refresh all groups.");
        }
    }
}
