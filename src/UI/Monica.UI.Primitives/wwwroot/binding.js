// One removal observer per document. No JS call is needed from a disposed Blazor renderer.
const owners = new Map();
const retire = new MutationObserver(records => {
    if (!records.some(record => record.removedNodes.length)) return;
    for (const [element, controller] of owners) {
        if (!element.isConnected) controller.abort();
    }
});

export function bind(id, connect) {
    const root = document.getElementById(id);
    if (!root?.isConnected || owners.has(root)) return;
    if (!owners.size) retire.observe(document.body, { childList: true, subtree: true });
    const lifetime = new AbortController();
    const signal = lifetime.signal;
    owners.set(root, lifetime);
    signal.addEventListener('abort', () => {
        owners.delete(root);
        if (!owners.size) retire.disconnect();
    });
    try {
        connect(root, signal);
        root.dataset.moReady = 'true';
    } catch (error) {
        lifetime.abort();
        throw error;
    }
}

export const composing = event => event.isComposing || event.keyCode === 229;
export const focus = node => node?.focus({ preventScroll: true });
