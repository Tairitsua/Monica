using Monica.Configuration.Models;
using Monica.Core.Configuration;
using Monica.Core.Results;

namespace Monica.AI.Configuration.Services;

/// <summary>Shared handling for optional editors in scoped AI administration services.</summary>
internal static class AISettingsEditing
{
    internal const string ReviewMessage = "Settings saved. Check the active configuration and change history.";

    internal static bool NeedsImpactReview(this OptionsWriteResult result) =>
        result.Impact is ConfigurationChangeImpact.NeedsReview or ConfigurationChangeImpact.RestartRequired;

    internal static bool RequiresReview(this OptionsWriteResult result) => result.NeedsImpactReview() || result.Warnings.Count > 0;

    public static async Task<OptionsDocument<T>?> ReadForEditingAsync<T>(
        this IOptionsEditor<T>? editor, CancellationToken ct) where T : class
    {
        if (editor is null) return null;
        try { return await editor.ReadAsync(ct); }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static async Task<OptionsWriteResult> CommitAsync<T>(
        this IOptionsEditor<T>? editor, OptionsRevision? expected, Action<IOptionsEdit<T>> edit,
        string reason, CancellationToken ct) where T : class
    {
        if (editor is null) throw new AISettingsEditException(OptionsWriteStatus.Forbidden);
        var result = expected is null
            ? await editor.UpdateAsync(edit, reason, ct)
            : await editor.UpdateAsync(expected, edit, reason, ct);
        if (!result.IsSuccess) throw new AISettingsEditException(result.Status);
        return result;
    }
}

/// <summary>Exposes only safe diagnostics, never configuration values or store errors.</summary>
internal sealed class AISettingsEditException(OptionsWriteStatus status) : Exception(status switch
{
    OptionsWriteStatus.Conflict => "Settings changed. Reload settings before saving.",
    OptionsWriteStatus.Forbidden => "Editing is disabled or access is denied.",
    OptionsWriteStatus.ValidationFailed => "The settings were rejected. Check the supplied values.",
    _ => "Could not save settings."
})
{
    public ResultStatus ResultStatus => status switch
    {
        OptionsWriteStatus.Conflict => ResultStatus.Conflict,
        OptionsWriteStatus.Forbidden => ResultStatus.Forbidden,
        OptionsWriteStatus.ValidationFailed => ResultStatus.BadRequest,
        _ => ResultStatus.InternalError
    };
}
