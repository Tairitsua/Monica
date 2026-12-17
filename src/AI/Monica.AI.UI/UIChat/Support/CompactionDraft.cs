using System.Globalization;
using Monica.AI.UI.Shared.Support;

namespace Monica.AI.UI.UIChat.Support;

/// <summary>Shared validation for the quick editor and full conversation settings.</summary>
internal sealed class CompactionDraft
{
    public string ThresholdPercent { get; set; } = string.Empty;
    public IntegerDraft Retained { get; } = new();
    public IntegerDraft Output { get; } = new(optional: true);

    public double? Threshold => double.TryParse(ThresholdPercent, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var percent)
        && percent is >= 1 and <= 99 ? percent / 100 : null;

    public bool OutputFits(int? contextWindow) => Output.IsValid && !(Output.Value >= contextWindow);

    public bool IsValid(int? contextWindow) => Threshold.HasValue && Retained.IsValid && OutputFits(contextWindow);

    public void Reset(double threshold, int retained, int? output)
    {
        ThresholdPercent = (threshold * 100).ToString("0.############", CultureInfo.CurrentCulture);
        Retained.Value = retained;
        Output.Value = output;
    }
}
