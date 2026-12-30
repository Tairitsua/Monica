using Monica.UI.Hosting;
using Monica.Configuration.Models;
using Monica.Configuration.UI.Support;
using Monica.Core.Results;

namespace Monica.Configuration.UI.State;

/// <summary>Owns the current debug entries and per-line reveal state for one page.</summary>
internal sealed class ConfigurationDebugPageState : IAsyncDisposable
{
    private readonly OperationLifetime _lifetime;
    private readonly Func<Task<Result<IReadOnlyList<ConfigurationDebugLine>>>> _load;
    private readonly HashSet<int> _revealedLines = [];

    internal ConfigurationDebugPageState(Func<Task<Result<IReadOnlyList<ConfigurationDebugEntry>>>> load,
        string unavailableText, OperationLifetime? lifetime = null)
    {
        _load = async () =>
        {
            var result = await load();
            if (result.IsFailure()) return Result.FromFailure<IReadOnlyList<ConfigurationDebugLine>>(result);
            return result.Data is null ? Result.Failure<IReadOnlyList<ConfigurationDebugLine>>(unavailableText)
                : Result.Success<IReadOnlyList<ConfigurationDebugLine>>(result.Data.Select(ConfigurationDebugLine.FromEntry).ToArray());
        };
        _lifetime = lifetime ?? new();
        Read = new(_lifetime, unavailableText, staleCopy: lines => lines.Select(line =>
            line.IsSensitive ? line with { RawText = line.MaskedText } : line).ToArray());
    }

    internal ConfigurationReadState<IReadOnlyList<ConfigurationDebugLine>> Read { get; }
    internal IReadOnlySet<int> RevealedLines => _revealedLines;

    internal Task LoadAsync() => _lifetime.RunAsync(async _ =>
    {
        long request = 0;
        if (!_lifetime.TryApply(() =>
            {
                _revealedLines.Clear();
                request = Read.BeginRead();
            })) return;
        await Read.ReadReservedAsync(request, _load);
    });

    /// <summary>Changes deliberate reveal only for an accepted sensitive line while no refresh is pending.</summary>
    internal void ToggleSensitiveLine(int lineIndex) => _lifetime.TryApply(() =>
    {
        if (Read.Loading || Read.Value?.Any(line => line.Index == lineIndex && line.IsSensitive) != true) return;
        if (!_revealedLines.Add(lineIndex)) _revealedLines.Remove(lineIndex);
    });

    public ValueTask DisposeAsync() => _lifetime.RetireAsync();
}
