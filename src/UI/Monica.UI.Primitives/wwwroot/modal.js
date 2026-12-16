import { bind, composing, focus, request } from './binding.js';

// The stack only holds mounted native modals. An unexpected close must not bypass the owner's decision.
const stack = [];
let overflow;

function restoreFrom(index) {
    const affected = stack.slice(index).filter(item => item.node.isConnected);
    for (const { node } of affected.toReversed()) if (node.open) node.close();
    for (const { node } of affected) node.showModal();
    affected.at(-1)?.focusInitial();
}

function connect(node, signal, receiver) {
    const entry = {
        node,
        opener: document.activeElement,
        focusInitial() {
            const selector = node.dataset.moFocus;
            if (!selector) return;
            const target = node.querySelector(selector);
            const pending = target?.closest('[data-mo-combo][inert], [data-mo-trigger][inert]');
            if (!pending) return focus(target);

            // A nested control can finish loading later. Never take focus back from the user.
            const initial = document.activeElement;
            const ready = new MutationObserver(() => {
                ready.disconnect();
                if (document.activeElement === initial) focus(target);
            });
            ready.observe(pending, { attributes: true, attributeFilter: ['inert'] });
            signal.addEventListener('abort', () => ready.disconnect(), { once: true });
        }
    };
    if (!stack.length) {
        overflow = document.documentElement.style.overflow;
        document.documentElement.style.overflow = 'hidden';
    }
    stack.push(entry);
    signal.addEventListener('abort', () => {
        const index = stack.indexOf(entry);
        const active = index === stack.length - 1;
        stack.splice(index, 1);
        if (!stack.length) document.documentElement.style.overflow = overflow;
        if (!active) {
            // Removing an editor and its confirmation in one render must preserve the outer opener.
            if (!stack[index].opener?.isConnected) stack[index].opener = entry.opener;
            return;
        }
        if (entry.opener?.isConnected && !entry.opener.disabled) focus(entry.opener);
        if (document.activeElement === document.body) {
            const parent = stack.at(-1);
            if (parent) {
                focus(parent.node);
                parent.focusInitial();
            }
        }
    });

    let requesting = false;
    let inComposition = false;
    async function dismiss(fromBackdrop = false) {
        if (fromBackdrop && node.dataset.moDismissBackdrop !== 'true') return;
        if (inComposition || requesting || node.hasAttribute('data-mo-busy') || stack.at(-1) !== entry || node.dataset.moDismissible !== 'true') return;
        if (node.querySelector('[data-mo-combo][data-mo-pending], [data-mo-combo][data-mo-blocked]')) return;
        requesting = true;
        try { await request(signal, receiver, 'RequestDismissAsync', fromBackdrop); }
        catch (error) { if (node.isConnected) throw error; }
        finally { requesting = false; }
    }

    node.addEventListener('compositionstart', () => inComposition = true, { signal });
    node.addEventListener('compositionend', () => inComposition = false, { signal });
    // Disabling or removing the focused field can leave focus on the document body.
    document.addEventListener('keydown', event => {
        if (event.key !== 'Escape' || event.defaultPrevented || composing(event) || inComposition) return;
        if (stack.at(-1) !== entry || (event.target !== document.body && !node.contains(event.target))) return;
        event.preventDefault();
        if (!event.repeat) dismiss();
    }, { signal });
    node.addEventListener('cancel', event => {
        if (event.cancelable) event.preventDefault();
        dismiss();
    }, { signal });
    node.addEventListener('close', () => {
        if (node.open || !node.isConnected) return;
        restoreFrom(stack.indexOf(entry));
        dismiss();
    }, { signal });
    const outside = event => {
        if (event.target !== node) return false;
        const rect = node.getBoundingClientRect();
        return event.clientX < rect.left || event.clientX >= rect.right ||
               event.clientY < rect.top || event.clientY >= rect.bottom;
    };
    let backdrop = false;
    node.addEventListener('pointerdown', event => {
        backdrop = outside(event) && !event.defaultPrevented;
    }, { signal });
    node.addEventListener('click', event => {
        const close = event.target.closest('[data-mo-close]');
        if (close && close.closest('dialog') === node && !close.matches(':disabled, [aria-disabled="true"]')) dismiss();
        else if (backdrop && outside(event)) dismiss(true);
        backdrop = false;
    }, { signal });

    node.showModal();
    entry.focusInitial();
}

export function mount(id, receiver) {
    bind(id, (node, signal) => connect(node, signal, receiver));
}
