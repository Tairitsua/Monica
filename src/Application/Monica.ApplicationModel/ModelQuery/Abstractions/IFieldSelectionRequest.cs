namespace Monica.ApplicationModel.ModelQuery.Abstractions;

/// <summary>Optional, mutually exclusive field inclusion and exclusion parameters.</summary>
public interface IFieldSelectionRequest
{
    /// <summary>Query names to include; null or empty means no inclusion was requested.</summary>
    string[]? IncludeFields { get; set; }
    /// <summary>Query names to exclude; null or empty means no exclusion was requested.</summary>
    string[]? ExcludeFields { get; set; }
}
