using MudBlazor;

namespace Monica.EventBus.Kafka.UIEventBusKafka.Support;

/// <summary>
/// Creates the consistent dialog layouts used by the Kafka console.
/// </summary>
internal static class KafkaDialogPresets
{
    /// <summary>
    /// Gets a full-width option set for standard editor and confirmation dialogs.
    /// </summary>
    public static DialogOptions Standard => Create(MaxWidth.Medium);

    private static DialogOptions Create(MaxWidth maxWidth) => new()
    {
        CloseOnEscapeKey = true,
        MaxWidth = maxWidth,
        FullWidth = true
    };
}
