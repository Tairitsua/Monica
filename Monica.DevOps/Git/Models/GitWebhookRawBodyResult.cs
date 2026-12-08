namespace Monica.DevOps.Git.Models;

/// <summary>
/// A bounded read of a webhook request body, preserving the original bytes.
/// </summary>
public readonly struct GitWebhookRawBodyResult
{
    internal GitWebhookRawBodyResult(ReadOnlyMemory<byte> bytes, bool exceededLimit = false)
    {
        Bytes = bytes;
        ExceededLimit = exceededLimit;
    }

    internal static GitWebhookRawBodyResult TooLarge => new(default, exceededLimit: true);

    /// <summary>
    /// Gets the raw body bytes. Empty when the size limit was exceeded.
    /// </summary>
    public ReadOnlyMemory<byte> Bytes { get; }

    /// <summary>
    /// Gets whether the body exceeded the configured size limit.
    /// </summary>
    public bool ExceededLimit { get; }
}
