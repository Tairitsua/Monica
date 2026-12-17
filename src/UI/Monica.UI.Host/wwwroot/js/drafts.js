// Keep this guard independent of circuit availability and the order of server navigation handlers.
const dirty = new Set();
let confirmedReload = false;
let reloadAttempted = false;

export function hasDraft() {
    for (const owner of dirty) {
        if (owner.isConnected) return true;
    }
    return false;
}

function beforeUnload(event) {
    reloadAttempted = true;
    if (confirmedReload) {
        confirmedReload = false;
        return;
    }
    if (!hasDraft()) return;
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

function markEdited(event) {
    const owner = event.target.closest("[data-mo-draft]");
    if (!owner || dirty.has(owner)) return;
    if (!dirty.size) {
        window.addEventListener("beforeunload", beforeUnload);
        removals.observe(document.body, { childList: true, subtree: true });
    }
    dirty.add(owner);
}

document.addEventListener("input", markEdited, true);
document.addEventListener("mo-draft-edit", markEdited, true);

export function confirmDeparture(current, target) {
    const previous = new URL(current, document.baseURI);
    const next = new URL(target, document.baseURI);
    if (next.pathname === previous.pathname && next.search === previous.search && next.hash !== previous.hash) return true;
    return confirmDiscard();
}

export function reloadDocument() {
    if (!confirmDiscard()) return;
    // The recovery action already asked once. An unrelated beforeunload listener still gets its vote.
    confirmedReload = hasDraft();
    try {
        if (reloadAttempted) {
            replaceDocument();
        } else {
            reloadAttempted = true;
            location.reload();
        }
    } finally {
        // A prior handler can cancel and stop propagation before our listener runs.
        confirmedReload = false;
    }
}

function replaceDocument() {
    // Firefox can ignore reload() after a canceled native reload. Replace the same history
    // entry and force a document request even when the original URL has a fragment.
    const target = location.href;
    const temporary = new URL(target);
    temporary.search += "&";
    history.replaceState(history.state, "", temporary);
    try {
        location.replace(target);
    } finally {
        // Leave the URL intact if another beforeunload handler cancels the replacement.
        history.replaceState(history.state, "", target);
    }
}

function confirmDiscard() {
    const messages = new Set();
    for (const owner of dirty) {
        if (owner.isConnected) messages.add(owner.dataset.moDraft);
    }
    return !messages.size || window.confirm([...messages].join("\n"));
}
