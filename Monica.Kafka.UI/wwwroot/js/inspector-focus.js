const openers = new WeakMap();

function linkName(link) {
    return link.getAttribute("aria-label") ?? link.textContent.trim();
}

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
            openers.set(workbench, { element: link, href: link.href, name: linkName(link) });
        }
    }, { capture: true });
}

export function restore(workbench) {
    const opener = openers.get(workbench);
    openers.set(workbench, null);

    const deadline = performance.now() + 750;
    const focus = () => {
        if (!workbench.isConnected || new URL(location.href).searchParams.has("inspect")) return;
        if (document.querySelector(".kf-evidence-sheet")) {
            if (performance.now() < deadline) requestAnimationFrame(focus);
            return;
        }

        // The row can be rendered again while a tab reloads. Resolve the same command on the new row.
        const link = opener?.element.isConnected ? opener.element
            : opener && Array.from(workbench.querySelectorAll("a[href]"))
                .find(candidate => candidate.href === opener.href && linkName(candidate) === opener.name);
        const enabled = link && link.getAttribute("aria-disabled") !== "true";
        if (opener && !enabled && performance.now() < deadline) {
            requestAnimationFrame(focus);
            return;
        }

        const element = enabled ? link : workbench.querySelector("h1");
        if (element?.tagName === "H1") element.setAttribute("tabindex", "-1");
        element?.focus({ preventScroll: true });
    };
    requestAnimationFrame(focus);
}
