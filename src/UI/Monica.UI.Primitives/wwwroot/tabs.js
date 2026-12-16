import { bind, composing } from './binding.js';

export function mount(id) {
    bind(id, (root, signal) => {
        root.addEventListener('focusout', event => {
            if (root.contains(event.relatedTarget)) return;
            const selected = root.querySelector('[role="tab"][aria-selected="true"]');
            if (!selected) return;
            for (const tab of root.querySelectorAll('[role="tab"]')) tab.tabIndex = tab === selected ? 0 : -1;
        }, { signal });
        root.addEventListener('keydown', event => {
            if (composing(event) || event.altKey || event.ctrlKey || event.metaKey) return;
            const current = event.target.closest('[role="tab"]');
            if (!current || current.closest('[role="tablist"]') !== root) return;
            const vertical = root.getAttribute('aria-orientation') === 'vertical';
            const forward = vertical ? 'ArrowDown' : 'ArrowRight';
            const back = vertical ? 'ArrowUp' : 'ArrowLeft';
            if (![forward, back, 'Home', 'End'].includes(event.key)) return;
            const available = [...root.querySelectorAll('[role="tab"]:not([disabled]):not([aria-disabled="true"])')]
                .filter(tab => tab.closest('[role="tablist"]') === root && tab.getClientRects().length);
            if (!available.length) return;
            event.preventDefault();
            let step = event.key === forward ? 1 : -1;
            if (!vertical && getComputedStyle(root).direction === 'rtl') step = -step;
            const i = (available.indexOf(current) + available.length + step) % available.length;
            const next = event.key === 'Home' ? available[0] : event.key === 'End' ? available.at(-1) : available[i];
            for (const tab of available) tab.tabIndex = tab === next ? 0 : -1;
            next.focus({ preventScroll: true });
            next.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        }, { signal });
    });
}
