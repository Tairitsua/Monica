namespace Monica.ApplicationModel.ModelQuery.Abstractions;

public interface IHasRequestFeature
{
    /// <summary>
    /// Additional request features.
    /// Use <c>Distinct</c> to deduplicate projected tuples on selected pages. Typed reads and streams ignore it.
    /// </summary>
    public string? Features { get; set; }

    public FeatureSetting? GetSetting()
    {
        if (string.IsNullOrEmpty(Features)) return null;
        ERequestFeature features = default;
        foreach (var key in Features.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Enum.TryParse(key, true, out ERequestFeature feature))
            {
                features |= feature;
            }
        }
        return features == default ? null : new FeatureSetting { FeatureFlags = features };
    }
}

public class FeatureSetting
{
    /// <summary>
    /// Parsed feature flags.
    /// </summary>
    public ERequestFeature? FeatureFlags { get; set; }
}

[Flags]
public enum ERequestFeature
{
    /// <summary>
    /// Deduplicates the result set. Only supported after <c>Select</c> is applied.
    /// </summary>
    Distinct = 1 << 0,
}
