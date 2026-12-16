const lists = new Map();

// Focus, hover and the live readout belong to the current document. Only activating an
// option opens a workbench route. The server supplies labels with its redaction policy.
export function attach(id, horizontal) {
    const list = document.getElementById(id);
    if (!list) return;
    const readout = list.nextElementSibling;
    const text = readout.querySelector("[data-health-text]");
    const mark = readout.querySelector("[data-health-mark]");
    const lifetime = new AbortController();
    const { signal } = lifetime;
    const option = target => target.closest("button[role=option]");
    let rows = [];
    let active;
    let preview;

    function show(row) {
        if (!row) return;
        if (text.textContent !== row.dataset.summary) text.textContent = row.dataset.summary;
        mark.className = mark.dataset.healthMark + " " + row.dataset.tone;
    }

    function select(row) {
        if (!row) return;
        if (active && active !== row) active.tabIndex = -1;
        active = row;
        row.tabIndex = 0;
        preview = null;
        show(row);
    }

    function sync() {
        rows = Array.from(list.querySelectorAll('button[role="option"]'));
        active = rows.find(row => row === document.activeElement)
            ?? rows.find(row => row.dataset.item === active?.dataset.item)
            ?? rows[0];
        for (const row of rows) row.tabIndex = row === active ? 0 : -1;
        if (!rows.includes(preview)) preview = null;
        show(preview ?? active);
    }

    list.addEventListener("keydown", event => {
        if (event.isComposing || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
        const index = rows.indexOf(option(event.target));
        if (index < 0) return;

        let next;
        if (event.key === "Home") next = 0;
        else if (event.key === "End") next = rows.length - 1;
        else if (event.key === "ArrowDown" || horizontal && event.key === "ArrowRight") next = index + 1;
        else if (event.key === "ArrowUp" || horizontal && event.key === "ArrowLeft") next = index - 1;
        else return;

        event.preventDefault();
        rows[next]?.focus();
    }, { signal });
    list.addEventListener("focusin", event => select(option(event.target)), { signal });
    list.addEventListener("pointerover", event => {
        preview = option(event.target);
        show(preview ?? active);
    }, { signal });
    list.addEventListener("pointerleave", () => {
        preview = null;
        show(active);
    }, { signal });

    const updates = new MutationObserver(sync);
    updates.observe(list, { subtree: true, childList: true, attributeFilter: ["data-item", "data-summary", "data-tone"] });
    signal.addEventListener("abort", () => updates.disconnect());
    lists.set(id, lifetime);
    sync();
}

export function detach(id) {
    lists.get(id)?.abort();
    lists.delete(id);
}
