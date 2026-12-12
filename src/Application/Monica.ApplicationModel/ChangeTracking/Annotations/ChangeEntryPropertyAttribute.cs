namespace Monica.ApplicationModel.ChangeTracking.Annotations;

/// <summary>
/// Used to configure the property behavior when ChangeItemData is generated
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class ChangeEntryPropertyAttribute : Attribute
{
    /// <summary>
    /// Whether to ignore this attribute and not generate it in ChangeItemData
    /// </summary>
    public bool Ignore { get; set; } = false;
    
    /// <summary>
    /// The display name returned by <c>GetChanges</c>. A blank or omitted title uses the property name.
    /// </summary>
    public string? Title { get; set; }
}