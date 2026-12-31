using Monica.AI.Skills;

namespace Monica.AI.Chat.Models;

/// <summary>Execution policy for this loaded conversation only. It never expands publication or caller permissions.</summary>
public enum ChatAccessMode
{
    /// <summary>Apply the application policy and explicit grants for this conversation.</summary>
    Default,
    /// <summary>Only expose verified reads, including searches and evidence links.</summary>
    ReadOnly = -1,
    /// <summary>Skip confirmation only for tools the application allows the user to delegate.</summary>
    FullAccess = 1
}

/// <summary>A user's decision on the single outstanding request.</summary>
public enum ChatApprovalChoice
{
    /// <summary>Decline this call.</summary>
    Reject,
    /// <summary>Approve this call without changing later turns.</summary>
    AllowOnce,
    /// <summary>Also permit this exact native tool in later turns of this loaded session.</summary>
    AllowForSession
}

/// <summary>How a call requiring confirmation was admitted. Recorded evidence conveys no permission.</summary>
public enum ChatApprovalSource
{
    /// <summary>The user approved the individual call.</summary>
    Once,
    /// <summary>The user approved this call and its successful invocation established a session grant.</summary>
    Granted,
    /// <summary>The user previously granted this tool in this conversation.</summary>
    Session,
    /// <summary>The application permits delegation and the user selected full access.</summary>
    FullAccess
}

/// <summary>A session grant identifies the native publication, not just a model-visible alias.</summary>
/// <param name="Origin">Kind of native contract.</param>
/// <param name="Id">Stable publication ID within that source.</param>
/// <param name="Name">Exact model-visible name of the function.</param>
public sealed record ChatToolGrant(ToolOrigin Origin, string Id, string Name);
