namespace Monica.Repository.Entity.Abstractions.Auditing;

/// <summary>Carries the optional identity recorded when an entity is created.</summary>
public interface IHasCreator
{
    /// <summary>Gets the creator ID, or null when no user was recorded.</summary>
    string? CreatorId { get; }
}

/// <summary>Supplies the creator name for display when available.</summary>
public interface IHasCreatorName
{
    /// <summary>Gets or sets the optional display name.</summary>
    string? Creator { get; set; }
}
