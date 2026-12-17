using System.Globalization;

namespace Monica.JobScheduler.UI.UIJobScheduler.State;

internal enum PolicyNumber
{
    MaxConcurrency,
    RetryCount,
    ExecutionTimeout,
    MaxRecords,
    MaxDays
}

internal enum PolicyInputError
{
    None,
    WholeNumber,
    Number,
    Minimum,
    Timeout
}

/// <summary>
/// Holds the raw text separately from the last valid semantic override. A malformed value is never inheritance.
/// </summary>
internal sealed class PolicyNumberDraft
{
    private decimal? _accepted;

    internal PolicyNumberDraft(PolicyNumber field, JobPolicyEditorState state)
    {
        Field = field;
        _accepted = ReadOverride(state);
        Text = Format(_accepted);
    }

    internal PolicyNumber Field { get; }
    internal int Minimum => Field is PolicyNumber.MaxConcurrency or PolicyNumber.MaxDays ? 1 : 0;
    internal bool IsTimeout => Field == PolicyNumber.ExecutionTimeout;
    internal string Text { get; private set; }
    internal PolicyInputError Error { get; private set; }
    internal bool IsValid => Error == PolicyInputError.None;

    internal void Edit(JobPolicyEditorState state, string text)
    {
        Text = text;
        Error = IsTimeout ? UpdateTimeout(state) : UpdateInteger(state);
        if (IsValid) _accepted = ReadOverride(state);
    }

    // Rebase updates only rows that adopted another operator's value. Preserve a local spelling such as "1e1".
    internal void Rebase(JobPolicyEditorState state)
    {
        var value = ReadOverride(state);
        if (value == _accepted) return;
        _accepted = value;
        Text = Format(value);
        Error = PolicyInputError.None;
    }

    private PolicyInputError UpdateInteger(JobPolicyEditorState state)
    {
        int? value = null;
        if (!string.IsNullOrWhiteSpace(Text))
        {
            if (!int.TryParse(Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                return PolicyInputError.WholeNumber;
            if (number < Minimum) return PolicyInputError.Minimum;
            value = number;
        }

        switch (Field)
        {
            case PolicyNumber.MaxConcurrency: state.MaxConcurrencyOverride = value; break;
            case PolicyNumber.RetryCount: state.RetryCountOverride = value; break;
            case PolicyNumber.MaxRecords: state.MaxRetainedHistoryRecords = value; break;
            case PolicyNumber.MaxDays: state.MaxRetentionDays = value; break;
        }
        return PolicyInputError.None;
    }

    private PolicyInputError UpdateTimeout(JobPolicyEditorState state)
    {
        decimal? minutes = null;
        if (!string.IsNullOrWhiteSpace(Text))
        {
            if (!decimal.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                return PolicyInputError.Number;
            minutes = number;
        }
        return state.TrySetTimeoutMinutes(minutes) ? PolicyInputError.None : PolicyInputError.Timeout;
    }

    private decimal? ReadOverride(JobPolicyEditorState state) => Field switch
    {
        PolicyNumber.MaxConcurrency => state.MaxConcurrencyOverride,
        PolicyNumber.RetryCount => state.RetryCountOverride,
        PolicyNumber.ExecutionTimeout => state.HasTimeoutOverride
            ? state.EffectiveTimeout.Ticks / (decimal)TimeSpan.TicksPerMinute : null,
        PolicyNumber.MaxRecords => state.MaxRetainedHistoryRecords,
        PolicyNumber.MaxDays => state.MaxRetentionDays,
        _ => throw new ArgumentOutOfRangeException()
    };

    private static string Format(decimal? number) => number?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
}
