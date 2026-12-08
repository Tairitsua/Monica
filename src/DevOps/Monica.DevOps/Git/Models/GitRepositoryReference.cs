namespace Monica.DevOps.Git.Models;

/// <summary>A registration and its last observed in-memory state, with no worktree or credential resolution.</summary>
/// <param name="RepositoryId">Configured repository identity.</param>
/// <param name="CredentialId">Configured credential identity, or null for an anonymous remote.</param>
/// <param name="State">The last cached runtime state, initially NotReady.</param>
/// <param name="HasError">Whether the cached state carries operation failure evidence.</param>
public sealed record GitRepositoryReference(
    string RepositoryId,
    string? CredentialId,
    GitRepositorySyncState State,
    bool HasError)
{
    /// <summary>Gets the configured provider label.</summary>
    public string? Provider { get; init; }

    /// <summary>Gets the last observed or configured branch, if known.</summary>
    public string? Branch { get; init; }

    /// <summary>Gets the redacted last error held in runtime state.</summary>
    public string? LastError { get; init; }

    /// <summary>Gets whether an available working copy last reported local changes.</summary>
    public bool LocalChanges { get; init; }
}
