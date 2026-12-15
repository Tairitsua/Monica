using Monica.Core.Authorization;
using Monica.Modules;
using System.Text.Json;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Monica.Core.Extensions;
using Monica.Core.Results;
using Monica.Utilities.UI.Localization;
using Monica.Utilities.UI.Text.Models;
using Monica.Utilities.UI.Text.Services;

namespace Monica.Utilities.UI.Text.Facades;

/// <summary>
/// Result-envelope entry point for text and JSON transformations consumed by UI pages or APIs.
/// </summary>
public sealed class TextTransformFacade
{
    private readonly IPermissionAuthorizer _authorizer;
    private readonly TextTransformService _textTransformService;
    private readonly IStringLocalizer<UtilitiesResource> _localizer;
    private readonly ILogger<TextTransformFacade> _logger;

    /// <summary>
    /// Creates the text transformation facade.
    /// </summary>
    /// <param name="authorizer">Checks the current caller on each operation.</param>
    /// <param name="textTransformService">Service that performs escaped-text and JSON rewriting operations.</param>
    /// <param name="localizer">Localizer used for developer-facing result messages.</param>
    /// <param name="logger">Logger used to record unexpected failures.</param>
    public TextTransformFacade(
        IPermissionAuthorizer authorizer,
        TextTransformService textTransformService,
        IStringLocalizer<UtilitiesResource> localizer,
        ILogger<TextTransformFacade> logger)
    {
        _authorizer = authorizer;
        _textTransformService = textTransformService;
        _localizer = localizer;
        _logger = logger;
    }

    /// <summary>
    /// Executes the requested text transformation and wraps the output in Monica's result envelope.
    /// </summary>
    /// <param name="request">Transformation request describing the input text and operation.</param>
    /// <returns>A result envelope containing the transformed output.</returns>
    public async Task<Result<TextTransformResult>> TransformAsync(TextTransformRequest request)
    {
        var decision = await _authorizer.AuthorizeAsync(UtilitiesPermissions.TextTransform);
        if (!decision.IsAllowed) return decision.ToFailure<TextTransformResult>();

        try
        {
            return Result.Success(_textTransformService.Transform(request));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to execute utilities text transform {Operation}.", request.Operation);
            return Result.Failure<TextTransformResult>(
                _localizer["ServiceMessages:TextTransformFailed"].Value,
                GetStatus(ex));
        }
    }

    private static ResultStatus GetStatus(Exception exception)
    {
        return exception switch
        {
            ArgumentException => ResultStatus.BadRequest,
            JsonException => ResultStatus.BadRequest,
            FormatException => ResultStatus.BadRequest,
            _ => ResultStatus.InternalError
        };
    }
}
