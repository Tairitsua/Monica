using Monica.Core.Authorization;
using Monica.Modules;
using Microsoft.Extensions.Logging;
using Monica.UI.UIDiffHighlight.Abstractions;
using Monica.UI.UIDiffHighlight.Models;
using Monica.Core.Results;

namespace Monica.UI.UIDiffHighlight.Facades;

/// <summary>
/// UI-facing service for diff highlighting operations.
/// </summary>
public sealed class DiffHighlightFacade(
    IPermissionAuthorizer authorizer,
    IDiffHighlight diffHighlight, ILogger<DiffHighlightFacade> logger)
{
    /// <summary>
    /// Runs a text diff and returns the highlighted result.
    /// </summary>
    /// <param name="oldText">The original text.</param>
    /// <param name="newText">The updated text.</param>
    /// <param name="options">The diff options to apply.</param>
    /// <returns>A response containing the highlighted result.</returns>
    public async Task<Result<DiffHighlightResult>> HighlightAsync(string oldText, string newText, DiffHighlightOptions? options = null)
    {
        var decision = await authorizer.AuthorizeAsync(DiffHighlightPermissions.View);
        if (!decision.IsAllowed) return decision.ToFailure<DiffHighlightResult>();

        try
        {
            return Result.Success(await diffHighlight.HighlightAsync(oldText, newText, options));
        }
        catch (ArgumentException ex)
        {
            logger.LogWarning(ex, "Invalid text comparison request.");
            return Result.Failure<DiffHighlightResult>("Invalid text comparison request.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Text comparison failed.");
            return Result.Failure<DiffHighlightResult>("Text comparison failed.", ResultStatus.InternalError);
        }
    }

    /// <summary>Returns statistics for the supplied texts.</summary>
    public async Task<Result<DiffStatistics>> GetStatisticsAsync(string oldText, string newText, DiffHighlightOptions? options = null)
    {
        var result = await HighlightAsync(oldText, newText, options);
        return result.IsFailure() ? Result.FromFailure<DiffStatistics>(result) : Result.Success(result.Data!.Statistics);
    }

    /// <summary>Checks whether the supplied texts are identical.</summary>
    public async Task<Result<bool>> IsIdenticalAsync(string oldText, string newText, DiffHighlightOptions? options = null)
    {
        var result = await HighlightAsync(oldText, newText, options);
        return result.IsFailure() ? Result.FromFailure<bool>(result) : Result.Success(!result.Data!.HasChanges);
    }
}
