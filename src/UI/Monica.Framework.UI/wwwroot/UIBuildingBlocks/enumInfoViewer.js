const prepared = new WeakSet();

export function attachSearchKeys(root) {
    if (!root?.isConnected || prepared.has(root)) return;
    prepared.add(root);
    // The listener lives on the component root and never calls a retained .NET object.
    root.addEventListener("keydown", event => {
        if (event.isComposing || !event.target.matches("[data-enum-search]") ||
            event.altKey || event.ctrlKey || event.metaKey) return;
        const key = event.key;
        if (key !== "Enter" && key !== "ArrowUp" && key !== "ArrowDown") return;
        const previous = key === "ArrowUp" || (key === "Enter" && event.shiftKey);
        const button = root.querySelector(previous ? "[data-enum-previous]" : "[data-enum-next]");
        if (!button || button.disabled) return;
        event.preventDefault();
        button.click();
    });
}

export function revealSelection(root, focus, searchText) {
    if (!root?.isConnected) return;
    const searchInput = root.querySelector("[data-enum-search]");
    if (searchInput && searchText !== null && searchInput.value !== searchText) {
        searchInput.value = searchText;
    }
    for (const list of root.querySelectorAll(".er-pane-list")) {
        if (!list.getClientRects().length) continue;
        const target = list.querySelector('[aria-current="true"]') ?? list.querySelector('[aria-pressed="true"]');
        if (!target) {
            list.scrollTop = 0;
            continue;
        }
        // Scroll the pane, keeping the page and its active search input in place.
        const listBounds = list.getBoundingClientRect();
        const targetBounds = target.getBoundingClientRect();
        if (targetBounds.top < listBounds.top) {
            list.scrollTop += targetBounds.top - listBounds.top;
        } else if (targetBounds.bottom > listBounds.top + list.clientHeight) {
            list.scrollTop += targetBounds.bottom - listBounds.top - list.clientHeight;
        }
    }

    if (focus === "search") {
        searchInput?.focus({ preventScroll: true });
    } else if (focus && root.querySelector(".er-stage-bar")?.getClientRects().length) {
        const pane = root.querySelector('[data-enum-pane="' + focus + '"] .er-pane-list');
        pane?.focus({ preventScroll: true });
        pane?.scrollIntoView({ block: "nearest" });
    }
}
