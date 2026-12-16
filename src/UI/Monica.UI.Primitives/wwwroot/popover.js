import { bind, composing, focus, request, unavailable } from './binding.js';
import { position, track } from './position.js';

function connect(root, signal, receiver) {
    const levels = [];
    const atCursor = root.hasAttribute('data-mo-x');
    const opener = document.activeElement;
    let tracking;
    let resizeObserver;

    function move() {
        for (const { popup, trigger } of levels) {
            const anchor = trigger ?? { left: Number(root.dataset.moX) - scrollX, top: Number(root.dataset.moY) - scrollY };
            if (!trigger) anchor.bottom = anchor.top;
            position(popup, anchor, !!trigger?.matches('[role^="menuitem"]'));
        }
    }

    function closeTo(length, restore) {
        let target;
        while (levels.length > length) {
            const { popup, trigger } = levels.pop();
            resizeObserver.unobserve(popup);
            if (popup.matches(':popover-open')) popup.hidePopover();
            trigger?.setAttribute('aria-expanded', 'false');
            target = trigger ?? opener;
        }
        if (!levels.length) tracking?.abort();
        if (restore) focus(target);
    }

    async function dismiss(restore) {
        if (!levels.length) return;
        closeTo(0, restore);
        if (!receiver) return;
        try { await request(signal, receiver, 'NotifyDismissedAsync'); }
        catch (error) { if (root.isConnected) throw error; }
    }

    function outside(event) {
        if (levels.some(level => level.popup.contains(event.target) || level.trigger?.contains(event.target))) return;
        // A backdrop click dismisses only this layer.
        if (event.target instanceof HTMLDialogElement) event.preventDefault();
        dismiss(false);
    }

    function items(popup) {
        return [...popup.querySelectorAll('[role^="menuitem"]')]
            .filter(node => node.closest('[role="menu"]') === popup && !unavailable(node) && node.getClientRects().length);
    }

    function show(trigger, end = false) {
        if (trigger && unavailable(trigger)) return;
        const id = trigger?.getAttribute('aria-controls') ?? root.dataset.moPopover;
        const popup = document.getElementById(id);
        if (!popup || !root.contains(popup)) return;
        const parent = trigger?.closest('[data-mo-popup]');
        closeTo(levels.findIndex(level => level.popup === parent) + 1, false);
        if (levels.length === 0) {
            tracking = new AbortController();
            track(tracking, move, outside);
            // A non-menu popup may stay open as Tab moves through its content.
            if (!atCursor && popup.getAttribute('role') !== 'menu') {
                document.addEventListener('focusin', outside, { signal: tracking.signal });
            }
            // Search results or expanded fields can change the height after placement.
            resizeObserver = new ResizeObserver(move);
            tracking.signal.addEventListener('abort', () => resizeObserver.disconnect(), { once: true });
        }
        levels.push({ popup, trigger });
        trigger?.setAttribute('aria-expanded', 'true');
        if (!popup.matches(':popover-open')) popup.showPopover();
        resizeObserver.observe(popup);
        move();
        if (popup.getAttribute('role') === 'menu') {
            focus(items(popup).at(end ? -1 : 0) ?? popup);
        }
    }

    root.addEventListener('click', event => {
        if (event.target.closest('[data-mo-popover]') !== root) return;
        const action = event.target.closest('[role^="menuitem"], [data-mo-trigger], [data-mo-popover-close]');
        if (!action || unavailable(action)) return;
        if (action.hasAttribute('data-mo-trigger')) {
            const index = levels.findIndex(level => level.trigger === action);
            if (index < 0) show(action);
            else if (index === 0) dismiss(true);
            else closeTo(index, true);
        } else if (action.hasAttribute('data-mo-popover-close')) {
            dismiss(true);
        } else if (!atCursor) {
            // Cursor menus retire through the action owner, which may reject a command.
            closeTo(0, true);
        }
    }, { signal });

    root.addEventListener('keydown', event => {
        if (event.defaultPrevented || composing(event) || event.target.closest('[data-mo-popover]') !== root) return;
        const key = event.key;
        const trigger = event.target.closest('[data-mo-trigger]');
        if (levels.length && key === 'Escape') {
            event.preventDefault();
            if (event.repeat) return;
            if (levels.length === 1) dismiss(true);
            else closeTo(levels.length - 1, true);
            return;
        }
        if (levels.length && key === 'Tab' && levels[0].popup.getAttribute('role') === 'menu') {
            dismiss(true);
            return;
        }
        const item = event.target.closest('[role^="menuitem"]');
        if (!item) {
            if (trigger?.getAttribute('aria-haspopup') === 'menu' && ['ArrowDown', 'ArrowUp'].includes(key)) {
                event.preventDefault();
                show(trigger, key === 'ArrowUp');
            }
            return;
        }
        const popup = item.closest('[role="menu"]');
        if (key === 'ArrowRight' && trigger) {
            event.preventDefault();
            show(trigger);
        } else if (key === 'ArrowLeft' && levels.length > 1) {
            event.preventDefault();
            closeTo(levels.length - 1, true);
        } else if (['ArrowDown','ArrowUp','Home','End'].includes(key)) {
            event.preventDefault();
            const rows = items(popup);
            const index = rows.indexOf(item);
            const next = (index + rows.length + (key === 'ArrowDown' ? 1 : -1)) % rows.length;
            focus(key === 'Home' ? rows[0] : key === 'End' ? rows.at(-1) : rows[next]);
            document.activeElement?.scrollIntoView({ block: 'nearest' });
        }
    }, { signal });
    signal.addEventListener('abort', () => {
        tracking?.abort();
        if (atCursor && levels.length && document.activeElement === document.body && opener?.isConnected) focus(opener);
    });
    if (atCursor) show(null);
    else document.getElementById(root.dataset.moPopover + '-trigger')?.removeAttribute('inert');
}

export function mount(id, receiver) {
    bind(id, (root, signal) => connect(root, signal, receiver));
}
