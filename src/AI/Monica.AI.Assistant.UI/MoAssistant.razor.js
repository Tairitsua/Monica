export function connect() {
    const listeners = new AbortController();
    const hide = () => document.querySelector("button[data-mo-companion-hide]:enabled");
    window.addEventListener("keydown", event => {
        if (event.defaultPrevented || event.isComposing || event.keyCode === 229 || event.repeat ||
            event.ctrlKey || event.metaKey || document.querySelector("dialog:modal, [popover]:popover-open")) return;
        if (event.key === "Escape" && document.querySelector(".ma-floating .ma-panel")) {
            hide()?.click();
            return;
        }
        if (!event.altKey || !event.shiftKey || event.key.toLowerCase() !== "a") return;
        const trigger = hide() ?? document.querySelector("button[data-mo-companion]:enabled");
        if (!trigger || trigger.closest("[inert]")) return;
        event.preventDefault();
        trigger.click();
    }, { signal: listeners.signal });
    return {
        reveal() {
            // Native detail sheets own the top layer. Leave the underlying conversation in place.
            requestAnimationFrame(() => {
                const button = hide();
                if (!listeners.signal.aborted && !document.querySelector("dialog:modal") &&
                    button?.closest('[aria-modal="true"], .ma-floating')) button.click();
            });
        },
        dispose() { listeners.abort(); }
    };
}
