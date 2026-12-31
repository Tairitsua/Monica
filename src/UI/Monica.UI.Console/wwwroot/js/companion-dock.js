// A user's width is local to this document. Only a change to the rail needs a server render.
let preferredWidth;

export function createCompanionDock(root, owner) {
    const shell = root.closest(".mo-layout");
    const handle = root.querySelector(".companion-resizer");
    const listeners = new AbortController();
    const { signal } = listeners;
    const inert = new Set();
    let compact = false;
    let overlay = false;
    let width = 0;
    let limit = 560;
    let pending = Promise.resolve();
    let start = null;

    function restoreSiblings() {
        for (const sibling of inert) sibling.inert = false;
        inert.clear();
    }

    function update() {
        if (!root.isConnected || signal.aborted) return;
        const viewport = shell.clientWidth;
        const sidebar = shell.dataset.layout === "sidebar" && shell.dataset.focusMode !== "true";
        const requested = preferredWidth ?? (viewport >= 1800 ? 416 : viewport >= 1400 ? 400 : viewport >= 1200 ? 380 : 360);
        const rail = sidebar && viewport >= 1114 && viewport - requested - 296 - 10 < 910;
        if (compact !== rail) {
            compact = rail;
            pending = pending.then(() => {
                if (!signal.aborted) return owner.invokeMethodAsync("SetCompactRail", rail);
            }).catch(() => {});
        }
        const navigation = !sidebar ? 8 : compact && shell.dataset.companionExpand === "true" ? 296 : 64;
        limit = Math.min(560, viewport - navigation - 690);
        overlay = limit < 360;
        width = overlay ? 0 : Math.min(limit, Math.max(360, requested));
        shell.style.setProperty("--mo-companion-width", width + "px");
        root.dataset.mode = overlay ? "overlay" : "docked";
        if (overlay) {
            root.setAttribute("role", "dialog");
            root.setAttribute("aria-modal", "true");
            for (const sibling of shell.children) {
                if (sibling === root || sibling.inert) continue;
                inert.add(sibling);
                sibling.inert = true;
            }
        } else {
            root.removeAttribute("role");
            root.removeAttribute("aria-modal");
            restoreSiblings();
            handle.setAttribute("aria-valuenow", String(width));
            handle.setAttribute("aria-valuemax", String(limit));
        }
    }

    function resize(value) {
        preferredWidth = Math.max(360, Math.min(limit, Math.round(value)));
        update();
    }

    handle.addEventListener("pointerdown", event => {
        if (event.button !== 0) return;
        handle.setPointerCapture(event.pointerId);
        start = { x: event.clientX, width };
        handle.dataset.dragging = "";
        event.preventDefault();
    }, { signal });
    handle.addEventListener("pointermove", event => {
        if (start && handle.hasPointerCapture(event.pointerId)) resize(start.width + start.x - event.clientX);
    }, { signal });
    handle.addEventListener("lostpointercapture", () => {
        start = null;
        delete handle.dataset.dragging;
    }, { signal });
    handle.addEventListener("dblclick", () => { preferredWidth = undefined; update(); }, { signal });
    handle.addEventListener("keydown", event => {
        const step = event.shiftKey ? 48 : 16;
        const value = { ArrowLeft: width + step, ArrowRight: width - step, Home: 360, End: limit }[event.key];
        if (value === undefined) return;
        event.preventDefault();
        resize(value);
    }, { signal });

    function dismiss() { root.querySelector("button[data-mo-companion-hide]:enabled")?.click(); }
    root.addEventListener("click", event => {
        if (overlay && event.target === root) dismiss();
    }, { signal });
    window.addEventListener("keydown", event => {
        if (!overlay || event.isComposing || event.keyCode === 229 || event.defaultPrevented ||
            document.querySelector("dialog:modal, [popover]:popover-open")) return;
        if (event.key === "Escape") {
            event.preventDefault();
            dismiss();
        } else if (event.key === "Tab") {
            const items = [...root.querySelectorAll(
                'button:enabled, a[href], summary, input:enabled, textarea:enabled, [contenteditable="true"], [tabindex="0"]'
            )].filter(el => el.tabIndex >= 0 && el.getClientRects().length && !el.closest("[inert]"));
            if (!items.length) return;
            if (!root.contains(document.activeElement) ||
                document.activeElement === (event.shiftKey ? items[0] : items.at(-1))) {
                event.preventDefault();
                (event.shiftKey ? items.at(-1) : items[0]).focus();
            }
        }
    }, { signal });

    const observer = new ResizeObserver(update);
    observer.observe(shell);
    const layout = new MutationObserver(update);
    layout.observe(shell, { childList: true, attributes: true,
        attributeFilter: ["data-layout", "data-focus-mode", "data-companion-expand"] });
    update();
    return {
        async dispose() {
            listeners.abort();
            observer.disconnect();
            layout.disconnect();
            restoreSiblings();
            const next = shell.querySelector(".mo-companion");
            if (!next || next === root) {
                shell.style.removeProperty("--mo-companion-width");
                if (root.contains(document.activeElement) || document.activeElement === document.body) {
                    shell.querySelector("[data-mo-companion]")?.focus({ preventScroll: true });
                }
            }
            await pending;
        }
    };
}
