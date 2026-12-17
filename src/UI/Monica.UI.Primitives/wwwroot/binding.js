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
export const unavailable = node =>
    node.matches(':disabled, [disabled]') || !!node.closest('[inert], [aria-disabled="true"]');
export const focus = node => node?.focus({ preventScroll: true });

// The server can finish a call after the circuit loses its reply. Never replay that intent.
// Blazor's custom reconnect panel signals a disconnect. Standalone hosts also need a deadline.
export async function request(signal, receiver, method, ...args) {
    let interrupt;
    const interrupted = new Promise(resolve => { interrupt = () => resolve(undefined); });
    const reconnect = event => {
        if (event.detail.state === 'show' || event.detail.state === 'paused') interrupt();
    };
    const timer = setTimeout(interrupt, 15000);
    document.addEventListener('components-reconnect-state-changed', reconnect, true);
    signal.addEventListener('abort', interrupt);
    try {
        return await Promise.race([receiver.invokeMethodAsync(method, ...args), interrupted]);
    } finally {
        clearTimeout(timer);
        document.removeEventListener('components-reconnect-state-changed', reconnect, true);
        signal.removeEventListener('abort', interrupt);
    }
}
