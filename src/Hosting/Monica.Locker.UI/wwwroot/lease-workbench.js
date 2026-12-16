import { onDetach } from "../Monica.UI.Primitives/element-lifetime.js";

export function watchVisibility(target, root) {
    if (!root?.isConnected) return;
    const changed = () => {
        if (root.isConnected) target.invokeMethodAsync("VisibilityChanged", !document.hidden).catch(() => {});
    };

    const events = new AbortController();
    const { signal } = events;
    let current;

    // Only the visible rows carry formatted times. A new snapshot can update or retire the focused row.
    function display(row) {
        current = row;
        const panel = root.querySelector("[data-lease-readout]");
        if (!panel) return;
        panel.toggleAttribute("data-active", !!row);
        if (!row) return;

        panel.querySelector("strong").textContent = row.dataset.leaseRow;
        for (const time of panel.querySelectorAll("time")) {
            const name = time.dataset.leaseTime;
            time.dateTime = row.dataset[name + "At"];
            time.textContent = row.dataset[name];
        }
    }

    const refresh = new MutationObserver(records => {
        if (!current) return;
        if (!current.isConnected) display(null);
        else if (records.some(record => record.target === current)) display(current);
    });
    refresh.observe(root, { subtree: true, childList: true, attributes: true, attributeFilter: ["data-observed-at"] });

    document.addEventListener("visibilitychange", changed, { signal });
    root.addEventListener("keydown", moveBetweenRows, { signal });
    root.addEventListener("focusin", event => display(event.target.closest("[data-lease-row]")), { signal });
    root.addEventListener("pointermove", event => {
        const row = event.target.closest("[data-lease-row]");
        if (row && row !== current) display(row);
    }, { signal });
    root.addEventListener("pointerout", event => {
        if (current && !event.relatedTarget?.closest?.(".lh-board"))
            display(root.querySelector("[data-lease-row]:focus-visible"));
    }, { signal });
    onDetach(root, () => {
        events.abort();
        refresh.disconnect();
    });
    changed();
}

function moveBetweenRows(event) {
    if (event.isComposing || event.altKey || event.ctrlKey || event.metaKey) return;
    if (!["ArrowDown", "ArrowUp", "Home", "End"].includes(event.key)) return;
    const row = event.target.closest?.("[data-lease-row]");
    if (!row) return;
    const rows = Array.from(row.closest(".lh-board").querySelectorAll("[data-lease-row]"));
    const index = rows.indexOf(row);
    const last = rows.length - 1;
    const next = {
        Home: 0,
        End: last,
        ArrowUp: index === 0 ? last : index - 1,
        ArrowDown: index === last ? 0 : index + 1
    };
    event.preventDefault();
    rows[next[event.key]].focus();
}
