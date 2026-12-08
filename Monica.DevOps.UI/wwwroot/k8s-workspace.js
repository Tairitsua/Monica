const wired = new WeakSet();
const moves = new Set(["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "Home", "End"]);

function nextTile(items, current, key) {
    const index = items.indexOf(current);
    if (key === "Home") return items[0];
    if (key === "End") return items.at(-1);
    if (key === "ArrowLeft") return items[(index + items.length - 1) % items.length];
    if (key === "ArrowRight") return items[(index + 1) % items.length];

    const from = current.getBoundingClientRect();
    const direction = key === "ArrowUp" ? -1 : 1;
    return items.map(tile => {
        const box = tile.getBoundingClientRect();
        return { tile, vertical: (box.y - from.y) * direction,
            horizontal: Math.abs(box.x + box.width / 2 - from.x - from.width / 2) };
    }).filter(tile => tile.vertical > 4)
        .sort((a, b) => a.vertical - b.vertical || a.horizontal - b.horizontal)[0]?.tile ??
        items[(index + direction + items.length) % items.length];
}

function onKeyDown(event) {
    if (!moves.has(event.key) || event.altKey || event.ctrlKey || event.metaKey) return;
    const current = event.target.closest("[data-k8-tile]");
    const group = current?.closest("[data-k8-roving]");
    if (!group) return;
    const items = [...group.querySelectorAll("[data-k8-tile]")];
    event.preventDefault();
    nextTile(items, current, event.key).focus();
}

function onFocus(event) {
    const current = event.target.closest("[data-k8-tile]");
    const group = current?.closest("[data-k8-roving]");
    if (!group) return;
    group.querySelectorAll("[data-k8-tile]").forEach(tile => { tile.tabIndex = tile === current ? 0 : -1; });
}

export function connect(root) {
    if (!root) return;
    if (!wired.has(root)) {
        wired.add(root);
        root.addEventListener("keydown", onKeyDown);
        root.addEventListener("focusin", onFocus);
    }
    for (const checkbox of root.querySelectorAll("input[data-k8-check]")) {
        checkbox.indeterminate = checkbox.getAttribute("aria-checked") === "mixed";
    }
}

export function focusReviewCancel(action) {
    const trap = action?.closest(".mud-focus-trap");
    if (!trap) return;

    // MudBlazor saves the opener before moving to its fallback. Let the trap capture it first.
    const focusCancel = target => {
        if (target?.parentElement === trap && target.tabIndex === -1) {
            action.querySelector("button")?.focus({ preventScroll: true });
        }
    };
    if (trap.contains(document.activeElement)) focusCancel(document.activeElement);
    else trap.addEventListener("focusin", event => focusCancel(event.target), { once: true });
}
