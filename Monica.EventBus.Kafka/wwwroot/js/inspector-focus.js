const openers = new WeakMap();

export function watch(workbench) {
    if (openers.has(workbench)) return;
    openers.set(workbench, null);

    workbench.addEventListener("click", event => {
        if (event.button !== 0 || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
        const link = event.target.closest("a[href]");
        if (!link) return;
        const destination = new URL(link.href, location.href);
        const here = new URL(location.href);
        if (destination.origin === here.origin && destination.pathname === here.pathname &&
            destination.searchParams.has("inspect") && !here.searchParams.has("inspect")) {
            openers.set(workbench, link);
        }
    }, { capture: true });
}

export function restore(workbench) {
    const opener = openers.get(workbench);
    openers.set(workbench, null);

    const deadline = performance.now() + 500;
    const focus = () => {
        if (!workbench.isConnected || new URL(location.href).searchParams.has("inspect")) return;
        if (document.querySelector(".kf-evidence-sheet")) {
            if (performance.now() < deadline) requestAnimationFrame(focus);
            return;
        }
        const element = opener?.isConnected ? opener : workbench.querySelector("h1");
        if (element && element.tagName === "H1") element.setAttribute("tabindex", "-1");
        element?.focus({ preventScroll: true });
    };
    requestAnimationFrame(focus);
}
