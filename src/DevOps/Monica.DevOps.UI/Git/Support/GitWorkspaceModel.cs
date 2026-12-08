namespace Monica.DevOps.UI.Git.Support;

using Monica.DevOps.Git.Models;
using Monica.DevOps.UI.Git.State;
using Monica.UI.Shared.Components.Visual;

/// <summary>Derives detached Git workbench judgments from accepted observations.</summary>
public sealed class GitWorkspaceModel
{
    internal static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;
    internal IReadOnlyList<GitRepositoryRow> Repositories { get; }
    internal IReadOnlyList<GitSyncHistoryEntry> Events { get; }
    internal IReadOnlyList<GitRepositoryReference> References { get; }
    internal IReadOnlyList<GitCredentialRow> Credentials { get; }
    internal IReadOnlyList<GitMissingCredential> MissingCredentials { get; }
    internal bool CanCheckReferences { get; }
    internal bool HasAcceptedReferences { get; }
    internal IReadOnlyList<GitCriterion> RepositoryReasons { get; }
    internal IReadOnlyList<GitCriterion> HistoryReasons { get; }
    internal IReadOnlyList<GitCriterion> CredentialReasons { get; }
    internal int Attention => Repositories.Count(item => item.NeedsAttention);
    internal int Failed => Repositories.Count(item => item.HasError);
    internal int Dirty => Repositories.Count(item => item.LocalChanges);
    internal int Ready => Repositories.Count(item => item.ReadyAndClean);
    internal int NotReady => Repositories.Count(item => item.CleanNotReady);
    internal int Syncing => Repositories.Count(item => item.Status.State == GitRepositorySyncState.Syncing);

    internal GitWorkspaceModel(GitWorkspaceController workspace, GitWorkspacePageKind kind)
    {
        Events = workspace.History?.Entries ?? [];
        var history = Events.ToLookup(entry => entry.RepositoryId, Ids);
        var credentials = workspace.Credentials.ToLookup(item => item.Id, Ids);
        CanCheckReferences = workspace.MetadataObservedAt.HasValue && workspace.MetadataFailure is null;
        HasAcceptedReferences = kind == GitWorkspacePageKind.Repositories && workspace.RepositoriesObservedAt.HasValue
            || workspace.ReferencesObservedAt.HasValue;
        Repositories = workspace.Repositories.Select(status =>
        {
            var credential = credentials[status.CredentialId ?? string.Empty].FirstOrDefault();
            return new GitRepositoryRow(status, credential,
                CanCheckReferences && !string.IsNullOrEmpty(status.CredentialId) && credential is null,
                history[status.Id].ToArray());
        }).ToArray();
        References = kind == GitWorkspacePageKind.Repositories && workspace.RepositoriesObservedAt.HasValue
            ? Repositories.Select(row => new GitRepositoryReference(row.Status.Id, row.Status.CredentialId, row.Status.State, row.HasError)
            {
                Provider = row.Status.Provider,
                Branch = row.Status.ResolvedBranch ?? row.Status.ConfiguredBranch,
                LastError = row.Status.LastError,
                LocalChanges = row.LocalChanges
            }).ToArray()
            : workspace.References;
        var byCredential = References.Where(item => !string.IsNullOrEmpty(item.CredentialId))
            .ToLookup(item => item.CredentialId!, Ids);
        Credentials = workspace.Credentials.Select(item =>
                new GitCredentialRow(item, byCredential[item.Id].OrderBy(reference => reference.RepositoryId, Ids).ToArray()))
            .OrderByDescending(row => row.References.Count).ThenBy(row => row.Info.HasSecret).ThenBy(row => row.Info.Id, Ids)
            .ToArray();
        MissingCredentials = CanCheckReferences && (kind == GitWorkspacePageKind.Repositories || workspace.ReferencesFailure is null)
            ? byCredential.Where(group => !credentials.Contains(group.Key))
                .Select(group => new GitMissingCredential(group.Key, group.OrderBy(reference => reference.RepositoryId, Ids).ToArray()))
                .OrderBy(item => item.Id, Ids).ToArray()
            : [];
        RepositoryReasons =
        [
            new("GitWorkbench:ReasonLabels:Failed", Failed, MoVisualRole.Error),
            new("GitWorkbench:ReasonLabels:Dirty", Dirty, MoVisualRole.Warning),
            new("GitWorkbench:ReasonLabels:NotReady", NotReady, MoVisualRole.Neutral),
            new("GitWorkbench:ReasonLabels:Syncing", Syncing, MoVisualRole.Info),
            new("GitWorkbench:ReasonLabels:Ready", Ready, MoVisualRole.Success)
        ];
        HistoryReasons = Enum.GetValues<GitHistoryOutcome>()
            .Select(outcome => new GitCriterion($"GitWorkbench:HistReasons:{outcome}",
                Events.Count(item => item.Outcome == outcome), outcome == GitHistoryOutcome.UpToDate ? MoVisualRole.Neutral : Role(outcome)))
            .ToArray();
        CredentialReasons =
        [
            new("GitWorkbench:CredReasons:Present", Credentials.Count(row => row.Info.HasSecret), MoVisualRole.Primary),
            new("GitWorkbench:CredReasons:Missing", Credentials.Count(row => !row.Info.HasSecret), MoVisualRole.Warning),
            new("GitWorkbench:CredReasons:Unregistered", MissingCredentials.Count, MoVisualRole.Error),
            new("GitWorkbench:CredReasons:Resolvers", workspace.Resolvers.Count, MoVisualRole.Neutral)
        ];
    }

    internal static bool Succeeded(GitSyncHistoryEntry entry) =>
        entry.Outcome is GitHistoryOutcome.Updated or GitHistoryOutcome.UpToDate;

    internal static MoVisualRole Role(GitHistoryOutcome outcome) => outcome switch
    {
        GitHistoryOutcome.Failed => MoVisualRole.Error,
        GitHistoryOutcome.Updated or GitHistoryOutcome.UpToDate => MoVisualRole.Success,
        GitHistoryOutcome.Syncing => MoVisualRole.Info,
        _ => MoVisualRole.Neutral
    };

    internal static MoVisualRole Role(GitRepositorySyncState state, bool hasError = false) => hasError
        ? MoVisualRole.Error
        : state switch
        {
            GitRepositorySyncState.Ready => MoVisualRole.Success,
            GitRepositorySyncState.Syncing => MoVisualRole.Info,
            GitRepositorySyncState.Failed => MoVisualRole.Error,
            _ => MoVisualRole.Neutral
        };
}

internal sealed record GitRepositoryRow(GitRepositoryStatus Status, GitCredentialInfo? Credential,
    bool CredentialMissing, IReadOnlyList<GitSyncHistoryEntry> History)
{
    internal bool CloneFailed => Status.State == GitRepositorySyncState.NotReady && !string.IsNullOrWhiteSpace(Status.LastError);
    internal bool HasError => Status.State == GitRepositorySyncState.Failed || CloneFailed;
    internal bool LocalChanges => Status.IsAvailable && Status.IsDirty;
    internal bool CleanNotReady => Status.State == GitRepositorySyncState.NotReady && !CloneFailed;
    internal bool ReadyAndClean => Status.State == GitRepositorySyncState.Ready && !LocalChanges && !CredentialMissing;
    internal bool NeedsAttention => HasError || CredentialMissing || LocalChanges || CleanNotReady;
    internal int AttentionRank => (HasError ? 100 : 0) + (CredentialMissing ? 50 : 0) + (LocalChanges ? 30 : 0)
        + (Status.State == GitRepositorySyncState.Syncing ? 20 : 0) + (CleanNotReady ? 10 : 0);
    internal GitSyncHistoryEntry? Latest => History.FirstOrDefault();
    internal int FailureStreak => History.Where(item => item.Outcome != GitHistoryOutcome.Syncing)
        .TakeWhile(item => item.Operation == GitHistoryOperation.Sync && item.Outcome == GitHistoryOutcome.Failed).Count();
    internal MoVisualRole Role => GitWorkspaceModel.Role(Status.State, HasError);
}

internal sealed record GitCredentialRow(GitCredentialInfo Info, IReadOnlyList<GitRepositoryReference> References);
internal sealed record GitMissingCredential(string Id, IReadOnlyList<GitRepositoryReference> References);

/// <summary>A localized reason, its measured population and semantic color.</summary>
public sealed record GitCriterion(string TextKey, int Count, MoVisualRole Role);
