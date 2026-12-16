namespace Monica.UI.Shell.Support;

/// <summary>Identifies a local UI redirect. The Shell uses a null target for its dynamic home endpoint.</summary>
/// <param name="Target">The fixed local target, or null for the authorized home lookup.</param>
public sealed record ShellRouteRedirect(string? Target);
