export function bindSheet(invoker, initialFocusSelector) {
    const dialog = invoker?.closest('[role="dialog"]');
    if (!dialog) return;

    if (initialFocusSelector) {
        // The native trap saves the opener before focusing its fallback element.
        const trap = invoker.closest(".mud-focus-trap");
        const moveInitialFocus = target => {
            if (target?.parentElement === trap && target.tabIndex === -1) {
                dialog.querySelector(initialFocusSelector)?.focus({ preventScroll: true });
            }
        };
        if (trap?.contains(document.activeElement)) moveInitialFocus(document.activeElement);
        else trap?.addEventListener("focusin", event => moveInitialFocus(event.target), { once: true });
    }

    dialog.addEventListener("keyup", event => {
        if (event.key !== "Escape" || !invoker.isConnected || !invoker.hasAttribute("data-dismiss-on-escape")) return;
        // Dispatch from the button, so Blazor doesn't serialize the focused editor's value.
        event.preventDefault();
        event.stopPropagation();
        invoker.click();
    }, true);
}
