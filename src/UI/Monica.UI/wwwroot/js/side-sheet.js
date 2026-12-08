export function bindSheet(invoker, initialFocusSelector) {
    const dialog = invoker?.closest('[role="dialog"]');
    if (!dialog) return;

    if (initialFocusSelector) {
        // The native trap saves the opener before focusing its fallback element.
        const trap = invoker.closest(".mud-focus-trap");
        const focusInitial = target => {
            if (target?.parentElement === trap && target.tabIndex === -1) {
                dialog.querySelector(initialFocusSelector)?.focus({ preventScroll: true });
            }
        };
        if (trap?.contains(document.activeElement)) focusInitial(document.activeElement);
        else trap?.addEventListener("focusin", event => focusInitial(event.target), { once: true });

        // Wrap on the visible controls so the native trap sentinels do not become tab stops.
        dialog.addEventListener("keydown", event => {
            if (event.key !== "Tab" || event.defaultPrevented || !invoker.isConnected
                || event.target.closest('[role="dialog"]') !== dialog) return;

            const controls = Array.from(dialog.querySelectorAll(
                'a[href], button, input, select, textarea, summary, [contenteditable="true"], [tabindex]:not(.fixed.pointer-events-none)'))
                .filter(element => element.tabIndex >= 0 && !element.matches(":disabled")
                    && !element.closest('[hidden], [inert], [aria-hidden="true"]')
                    && element.getClientRects().length > 0 && getComputedStyle(element).visibility === "visible");
            const first = controls[0];
            const last = controls.at(-1);
            if (!first || (event.shiftKey ? event.target !== first : event.target !== last)) return;
            event.preventDefault();
            (event.shiftKey ? last : first).focus();
        }, true);
    }

    dialog.addEventListener("keyup", event => {
        if (event.key !== "Escape" || !invoker.isConnected || !invoker.hasAttribute("data-dismiss-on-escape")) return;
        // Dispatch from the button, so Blazor doesn't serialize the focused editor's value.
        event.preventDefault();
        event.stopPropagation();
        invoker.click();
    }, true);
}
