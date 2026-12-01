const visits = new WeakMap();

function isCurrent(root, visit) {
    return root?.isConnected && visits.get(root)?.visit === visit;
}

export function connectNavigation(root) {
    const move = event => {
        const group = event.target.closest('[data-ss-roving]');
        if (!group || !event.target.matches('[data-ss-roving-item]')) return;
        const items = [...group.querySelectorAll('[data-ss-roving-item]')];
        const current = items.indexOf(event.target);
        const destinations = {
            ArrowLeft: current - 1, ArrowUp: current - 1, ArrowRight: current + 1,
            ArrowDown: current + 1, Home: 0, End: items.length - 1
        };
        if (!Object.hasOwn(destinations, event.key)) return;
        event.preventDefault();
        items[Math.max(0, Math.min(items.length - 1, destinations[event.key]))]?.focus();
    };
    const remember = event => {
        const group = event.target.closest('[data-ss-roving]');
        if (!group || !event.target.matches('[data-ss-roving-item]')) return;
        for (const item of group.querySelectorAll('[data-ss-roving-item]')) {
            item.tabIndex = item === event.target ? 0 : -1;
        }
    };
    root.addEventListener('keydown', move);
    root.addEventListener('focusin', remember);
}

export function sync(root, visit) {
    if (!isCurrent(root, visit)) return;
    const checkbox = root.querySelector('.select-all');
    if (checkbox) checkbox.indeterminate = checkbox.dataset.mixed === 'true';
}

export function observe(root, visit) {
    if (!root?.isConnected || visits.has(root)) return;
    let drag = null;

    const setWidth = (handle, value) => {
        const width = Math.max(30, Math.min(65, value));
        root.style.setProperty('--ss-list-w', width + '%');
        handle.setAttribute('aria-valuenow', String(Math.round(width)));
    };
    const down = event => {
        const handle = event.target.closest('.pane-resizer');
        if (!handle || event.button !== 0) return;
        event.preventDefault();
        handle.focus({ preventScroll: true });
        handle.setPointerCapture(event.pointerId);
        drag = { handle, id: event.pointerId };
    };
    const move = event => {
        if (!drag || event.pointerId !== drag.id) return;
        const rect = drag.handle.parentElement.getBoundingClientRect();
        setWidth(drag.handle, (event.clientX - rect.left) / rect.width * 100);
    };
    const up = event => { if (event.pointerId === drag?.id) drag = null; };
    const keydown = event => {
        const handle = event.target.closest('.pane-resizer');
        if (!handle) return;
        const current = Number(handle.getAttribute('aria-valuenow')) || 39;
        const destinations = { ArrowLeft: current - 2, ArrowRight: current + 2, Home: 39, End: 65 };
        if (!Object.hasOwn(destinations, event.key)) return;
        event.preventDefault();
        setWidth(handle, destinations[event.key]);
    };
    const events = { pointerdown: down, pointermove: move, pointerup: up, pointercancel: up, lostpointercapture: up, keydown };
    for (const [name, listener] of Object.entries(events)) root.addEventListener(name, listener);
    visits.set(root, { visit, events });
}

function matches(root, visit, provider, result, selection, focus, key) {
    return isCurrent(root, visit) && root.dataset.focusVersion === String(focus) && root.dataset.providerGeneration === String(provider)
        && root.dataset.resultGeneration === String(result) && root.dataset.selectionGeneration === String(selection) && root.dataset.selectedKey === key;
}

function focusElement(element) {
    if (!element) return;
    element.focus({ preventScroll: true });
    element.scrollIntoView({ block: 'nearest', inline: 'nearest' });
}

export function reveal(root, visit, provider, result, selection, focus, key) {
    if (!matches(root, visit, provider, result, selection, focus, key) || root.dataset.detailOpen !== 'true') return;
    const back = root.querySelector('.ss-back-btn');
    if (back?.getClientRects().length) focusElement(root.querySelector('.ss-detail-head h2'));
}

export function back(root, visit, provider, result, selection, focus, key) {
    if (!matches(root, visit, provider, result, selection, focus, key) || root.dataset.detailOpen === 'true') return;
    const selected = [...root.querySelectorAll('.ss-key-btn')].find(item => item.dataset.key === key);
    const group = selected?.closest('details');
    if (group) group.open = true;
    focusElement(selected ?? root.querySelector('.ss-inv-title h2'));
}

export function stop(root, visit) {
    const state = visits.get(root);
    if (!state || state.visit !== visit) return;
    for (const [name, listener] of Object.entries(state.events)) root.removeEventListener(name, listener);
    visits.delete(root);
}
