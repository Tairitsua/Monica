const workspaceFocus = new WeakMap();

export function bindRoving(root) {
    if (!root?.isConnected) return;
    const state = { last: null, opener: null, generation: 0 };
    workspaceFocus.set(root, state);
    root.addEventListener("focusin", event => { state.last = event.target; });
    root.addEventListener("keydown", event => {
        const active = event.target.closest("[data-kr-item]");
        const group = active?.closest("[data-kr-roving]");
        if (!group) return;

        if (event.key === " " && active.dataset.krQuick) {
            const alternate = document.getElementById(active.dataset.krQuick);
            if (!alternate) return;
            event.preventDefault();
            alternate.click();
            return;
        }

        const directions = { ArrowLeft: -1, ArrowUp: -1, ArrowRight: 1, ArrowDown: 1 };
        if (!(event.key in directions) && event.key !== "Home" && event.key !== "End") return;
        const rows = [...group.querySelectorAll("[data-kr-item]")].filter(row => !row.disabled);
        const index = rows.indexOf(active);
        const next = event.key === "Home" ? 0 : event.key === "End" ? rows.length - 1
            : Math.max(0, Math.min(rows.length - 1, index + directions[event.key]));
        if (!rows[next]) return;
        event.preventDefault();
        rows.forEach((row, i) => row.tabIndex = i === next ? 0 : -1);
        rows[next].focus();
    });
}

export function reveal(element) {
    element?.scrollIntoView({ block: "nearest", inline: "nearest" });
}

export function trackEvidenceFocus(root, open) {
    const state = workspaceFocus.get(root);
    if (!state) return;
    const generation = ++state.generation;
    if (open) {
        const active = root.contains(document.activeElement) ? document.activeElement : state.last;
        state.opener = active?.closest("dialog") ? null : active;
        return;
    }

    const started = performance.now();
    const restore = () => {
        if (!root.isConnected || generation !== state.generation) return;
        if (document.querySelector(".mo-side-sheet")) {
            if (performance.now() - started < 1000) requestAnimationFrame(restore);
            return;
        }

        const opener = state.opener;
        state.opener = null;
        // The native modal usually restored the opener already. Never take focus back from the user.
        if (document.activeElement && document.activeElement !== document.body) return;
        if (root.contains(opener) && opener.getClientRects().length && !opener.disabled) {
            opener.focus({ preventScroll: true });
        } else {
            const heading = root.querySelector("h1");
            if (!heading) return;
            heading.tabIndex = -1;
            heading.focus({ preventScroll: true });
        }
    };
    requestAnimationFrame(restore);
}

// Server-side edits can arrive after browser history has moved to another queue or selection.
customElements.define("mo-knowledge-query", class extends HTMLElement {
    connectedCallback() {
        queueMicrotask(() => {
            const current = new URL(location.href);
            current.hash = "";
            if (!this.isConnected || current.href !== new URL(this.dataset.from).href) return;
            Blazor.navigateTo(this.dataset.to + location.hash, {
                replaceHistoryEntry: true,
                historyEntryState: this.dataset.state
            });
            // Undo still supersedes an earlier request. A same-URL replacement need not notify the router.
            if (this.dataset.from === this.dataset.to) this.dispatchEvent(new Event("change", { bubbles: true }));
        });
    }
});
