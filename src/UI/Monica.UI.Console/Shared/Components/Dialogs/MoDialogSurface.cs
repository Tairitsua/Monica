using Microsoft.AspNetCore.Components;

namespace Monica.UI.Shared.Components.Dialogs;

/// <summary>
/// A controlled inline modal or the root surface for one <see cref="MoDialogSession"/>.
/// An inline owner accepts dismissal by setting Open to false. Hosted surfaces cancel their own session.
/// </summary>
public abstract class MoDialogSurface : ComponentBase
{
    [CascadingParameter] private MoDialogSession? DialogSession { get; set; }
    [CascadingParameter(Name = "MoInsideDialog")] private bool Nested { get; set; }

    /// <summary>Localized fallback when TitleContent is absent. Defaults to the session title.</summary>
    [Parameter] public string? Title { get; set; }

    /// <summary>Custom heading content. Include the visible accessible name here.</summary>
    [Parameter] public RenderFragment? TitleContent { get; set; }

    /// <summary>The scrollable body.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>Optional stationary actions below the body.</summary>
    [Parameter] public RenderFragment? FooterContent { get; set; }

    /// <summary>Additional classes on the native dialog.</summary>
    [Parameter] public string? Class { get; set; }

    /// <summary>Requested CSS width, capped at the viewport. Defaults to 34rem for a dialog or 480px for a sheet.</summary>
    [Parameter] public string? Width { get; set; }

    /// <summary>Optional localized title-bar close label.</summary>
    [Parameter] public string? CloseLabel { get; set; }

    /// <summary>Optional initial focus selector, scoped to the dialog.</summary>
    [Parameter] public string? FocusSelector { get; set; }

    /// <summary>Inline visibility, initially false. The root of a hosted session opens automatically.</summary>
    [Parameter] public bool Open { get; set; }

    /// <summary>Requests false on inline dismissal. The owner controls the resulting visibility.</summary>
    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    /// <summary>Allows user dismissal by default. Disable while submitting a guarded action.</summary>
    [Parameter] public bool Dismissible { get; set; } = true;

    /// <summary>Allow a backdrop click to request dismissal by default. Dismissible still gates every request.</summary>
    [Parameter] public bool DismissOnBackdrop { get; set; } = true;

    /// <summary>
    /// When present, the owner decides all Escape, backdrop and title-bar requests.
    /// To accept, set Open to false or cancel the hosted session. Disposal bypasses this callback.
    /// </summary>
    [Parameter] public EventCallback DismissRequested { get; set; }

    private MoDialogSession? Session => Nested ? null : DialogSession;

    /// <summary>Stable id used by aria-labelledby.</summary>
    protected string HeadingId { get; } = $"mo-heading-{Guid.NewGuid():N}";

    /// <summary>Whether this modal is active in its own scope.</summary>
    protected bool Visible => Session is not null || Open;

    /// <summary>Whether both the owner and the surface permit user dismissal.</summary>
    protected bool CanDismiss => Dismissible && Session?.Options.Dismissible != false;

    /// <summary>The visible plain-text heading.</summary>
    protected string Heading => Title ?? Session?.Title ?? string.Empty;

    /// <summary>The requested width, before component defaults or viewport constraints.</summary>
    protected string? RequestedWidth => Width ?? Session?.Options.Width;

    /// <summary>Routes all user requests through the current owner's dismissal policy.</summary>
    protected Task RequestCloseAsync()
    {
        if (!CanDismiss) return Task.CompletedTask;
        if (DismissRequested.HasDelegate) return DismissRequested.InvokeAsync();
        if (Session is null) return OpenChanged.InvokeAsync(false);
        Session.Cancel();
        return Task.CompletedTask;
    }
}
