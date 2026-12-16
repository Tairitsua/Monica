// Keep this guard independent of circuit availability and the order of server navigation handlers.
const dirty = new Set();

function beforeUnload(event) {
    if (![...dirty].some(owner => owner.isConnected)) return;
    event.preventDefault();
    event.returnValue = true;
}

const removals = new MutationObserver(() => {
    for (const owner of dirty) {
        if (!owner.isConnected) dirty.delete(owner);
    }
    if (!dirty.size) {
        window.removeEventListener("beforeunload", beforeUnload);
        removals.disconnect();
    }
});

document.addEventListener("input", event => {
    const owner = event.target.closest("[data-mo-draft]");
    if (!owner || dirty.has(owner)) return;
    if (!dirty.size) {
        window.addEventListener("beforeunload", beforeUnload);
        removals.observe(document.body, { childList: true, subtree: true });
    }
    dirty.add(owner);
}, true);

export function confirmDeparture(current, target) {
    const previous = new URL(current, document.baseURI);
    const next = new URL(target, document.baseURI);
    if (next.pathname === previous.pathname && next.search === previous.search && next.hash !== previous.hash) return true;
    const messages = new Set();
    for (const owner of dirty) {
        if (owner.isConnected) messages.add(owner.dataset.moDraft);
    }
    return !messages.size || window.confirm([...messages].join("\n"));
}
