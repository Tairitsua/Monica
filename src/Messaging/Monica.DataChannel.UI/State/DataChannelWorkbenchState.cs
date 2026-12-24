using Microsoft.Extensions.Localization;
using Monica.DataChannel.UI.Localization;
using Microsoft.Extensions.Logging;
using Monica.Core.Results;
using Monica.DataChannel.Facades;
using Monica.DataChannel.Models;

namespace Monica.DataChannel.UI.State;

/// <summary>Retains detached DataChannel evidence and serializes circuit-local reads and history clearing.</summary>
/// <remarks>
/// Register as scoped. Routed components borrow this state and own their cancellation, dialogs and pending tasks.
/// This state owns no timer, host pipeline, debugger, component callback or disposable page lifetime.
/// Capture time advances only after a complete successful read. A failed refresh retains the previous evidence.
/// </remarks>
public sealed class DataChannelWorkbenchState(DataChannelFacade facade,
    IStringLocalizer<DataChannelResource> localizer, ILogger<DataChannelWorkbenchState> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Gets the last complete successful capture, or null before a capture succeeds.</summary>
    public DataChannelManagementSnapshot? Snapshot { get; private set; }

    /// <summary>Gets the most recent refresh error, retained until a refresh succeeds.</summary>
    public string? RefreshError { get; private set; }

    /// <summary>Gets whether an admitted capture is currently being read.</summary>
    public bool IsRefreshing { get; private set; }

    /// <summary>Gets whether a capture has been attempted, including failed or cancelled reads.</summary>
    public bool HasAttemptedCapture { get; private set; }

    /// <summary>Reads all management evidence through one facade capture and adopts it only while the caller is active.</summary>
    /// <param name="cancellationToken">Cancels admission and rejects adoption after the caller retires.</param>
    /// <returns>The complete admitted read, including failure recording; cancellation propagates.</returns>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            IsRefreshing = true;
            HasAttemptedCapture = true;
            try
            {
                // Large directories can require synchronous snapshot work. Keep it off the circuit renderer.
                var result = await Task.Run(() => facade.GetManagementSnapshotAsync(cancellationToken), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (result.IsFailure())
                {
                    RefreshError = result.Message ?? result.ToString();
                    return;
                }

                Snapshot = result.Data
                    ?? throw new InvalidOperationException("The DataChannel management capture returned no data.");
                RefreshError = null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                cancellationToken.ThrowIfCancellationRequested();
                logger.LogError(exception, "DataChannel management capture failed");
                RefreshError = localizer["Workbench:OperationFailed"].Value;
            }
        }
        finally
        {
            IsRefreshing = false;
            _gate.Release();
        }
    }

    /// <summary>Clears retained exception evidence for one channel while preserving lifetime counters.</summary>
    /// <param name="channelId">The exact identifier frozen before confirmation.</param>
    /// <param name="registrationId">The registration seen before confirmation.</param>
    /// <param name="cancellationToken">Cancels admission and suppresses adoption after retirement.</param>
    /// <returns>The actual clear outcome; clearing does not recover a pipeline or acknowledge a fault.</returns>
    /// <remarks>The underlying synchronous monitor clear cannot be interrupted once admitted.</remarks>
    public async Task<Result> ClearHistoryAsync(string channelId, string registrationId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await facade.ClearChannelExceptionsAsync(channelId, registrationId);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally { _gate.Release(); }
    }
}
