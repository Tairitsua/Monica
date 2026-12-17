import { bind, composing, focus, request, unavailable } from './binding.js';
import { position, track } from './position.js';

function connect(root, signal, receiver) {
    const part = name => root.querySelector('[data-mo-' + name + ']');
    const input = part('input'), toggle = part('toggle'), list = part('list');
    const visible = () => list.matches(':popover-open');
    const entries = () => [...list.querySelectorAll('[data-mo-option]')];
    let options = entries(), rows = [], active = null, term = '';
    let key = root.dataset.moKey, label = root.dataset.moLabel, revision = Number(root.dataset.moRevision);
    let tracking, composingText = false, serial = Promise.resolve();
    let pending = 0, selecting = 0, committing = false, blocked = false;

    function place() {
        list.style.minWidth = input.getBoundingClientRect().width + 'px';
        position(list, input);
    }

    function activate(item) {
        if (active) active.setAttribute('aria-selected', 'false');
        active = item ?? null;
        if (!active) {
            input.removeAttribute('aria-activedescendant');
            return;
        }
        input.setAttribute('aria-activedescendant', active.id);
        active.setAttribute('aria-selected', 'true');
        active.scrollIntoView({ block: 'nearest' });
    }

    function expand(open) {
        input.setAttribute('aria-expanded', String(open));
        toggle?.setAttribute('aria-expanded', String(open));
    }

    function filter() {
        let matches = 0;
        rows = options.filter(item => {
            const text = item.dataset.moLabel + ' ' + item.dataset.moOption;
            item.hidden = !text.toLowerCase().includes(term);
            if (!item.hidden) matches++;
            return !item.hidden && item.getAttribute('aria-disabled') !== 'true';
        });
        const empty = part('empty');
        if (empty) empty.hidden = matches !== 0;
    }

    function hide() {
        if (!visible()) return;
        tracking.abort();
        list.hidePopover();
        expand(false);
        activate(null);
        input.value = label;
    }

    function show(query = '') {
        if (blocked || committing || unavailable(input)) return;
        term = query.trim().toLowerCase();
        filter();
        if (!visible()) {
            tracking = new AbortController();
            track(tracking, place, event => {
                if (list.contains(event.target) || input === event.target || toggle?.contains(event.target)) return;
                if (event.target instanceof HTMLDialogElement) event.preventDefault();
                hide();
            });
            list.showPopover();
        }
        expand(true);
        place();
        activate(term ? rows[0] : rows.find(row => row.dataset.moOption === key));
    }

    function validate(valid) {
        if (valid) input.removeAttribute('aria-invalid');
        else input.setAttribute('aria-invalid', 'true');
        const commit = part('commit');
        if (commit) commit.inert = blocked || !key || !valid;
    }

    function hold(reason) {
        blocked = !!reason;
        if (reason) root.dataset.moBlocked = reason;
        else delete root.dataset.moBlocked;
        const message = part('unconfirmed');
        if (message) message.hidden = !blocked;
        input.inert = blocked;
        if (toggle) toggle.inert = blocked;
        validate(root.dataset.moValid !== 'false');
        if (blocked) focus(part('review'));
    }

    // Capture the intended key now. Its accepted revision becomes known when earlier intents finish.
    function send(intent) {
        const intended = key || null;
        const commit = intent === 'commit' ? part('commit') : null;
        const order = intent === 'select' ? ++selecting : selecting;
        if (intent !== 'select') committing = true;
        pending++;
        root.dataset.moPending = 'true';
        serial = serial.then(async () => {
            try {
                if (signal.aborted || !root.isConnected || (blocked && intent !== 'review')) return;
                // A preceding selection may have removed or disabled the original action.
                if (intent === 'commit' && (!commit || commit !== part('commit') || unavailable(commit))) return;
                const reply = await request(signal, receiver, 'DispatchAsync', intent, intended, revision);
                if (signal.aborted || !root.isConnected) return;
                if (!reply?.accepted) {
                    hide();
                    hold(!reply || intent === 'review' ? 'unknown' : 'rejected');
                    return;
                }
                revision = reply.revision;
                if (order === selecting) {
                    key = reply.key ?? '';
                    label = reply.label;
                    if (!visible() && !composingText) input.value = label;
                }
                if (intent === 'review') { hold(null); focus(input); }
            } catch (error) {
                if (root.isConnected) {
                    hide();
                    hold('unknown');
                    console.error(error);
                }
            } finally {
                if (intent !== 'select') committing = false;
                if (--pending === 0) delete root.dataset.moPending;
            }
        });
    }

    function choose(item) {
        if (!item?.isConnected || !rows.includes(item) || blocked || committing || unavailable(input)) return;
        if (key !== item.dataset.moOption) {
            key = item.dataset.moOption;
            label = item.dataset.moLabel;
            validate(true);
            send('select');
        }
        hide();
        focus(input);
    }

    function sync() {
        const next = Number(root.dataset.moRevision);
        if (!pending && !blocked && next >= revision) {
            revision = next;
            key = root.dataset.moKey;
            label = root.dataset.moLabel;
            if (!visible() && !composingText) input.value = label;
        }
        validate(root.dataset.moValid !== 'false');
        if (!visible()) return;
        const highlighted = active?.dataset.moOption;
        filter();
        activate(rows.find(row => row.dataset.moOption === highlighted));
        place();
    }

    const observer = new MutationObserver(records => {
        if (records.some(record => list.contains(record.target))) options = entries();
        sync();
    });
    observer.observe(root, { attributes: true, attributeFilter: ['data-mo-revision'] });
    observer.observe(list, { childList: true, subtree: true, attributes: true,
        attributeFilter: ['id', 'data-mo-label', 'data-mo-option', 'aria-disabled'] });
    signal.addEventListener('abort', () => { observer.disconnect(); tracking?.abort(); });
    sync();

    input.addEventListener('compositionstart', () => composingText = true, { signal });
    input.addEventListener('compositionend', () => {
        composingText = false;
        show(input.value);
    }, { signal });
    input.addEventListener('input', event => {
        if (!composingText && !event.isComposing) show(input.value);
    }, { signal });
    input.addEventListener('keydown', event => {
        if (composingText || composing(event)) return;
        if (event.key === 'Escape' && visible()) {
            event.preventDefault();
            if (!event.repeat) hide();
        } else if (event.key === 'Tab') hide();
        else if (event.key === 'Enter' && visible()) {
            event.preventDefault();
            choose(active);
        } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
            event.preventDefault();
            if (!visible()) show();
            else if (rows.length) {
                const step = event.key === 'ArrowDown' ? 1 : -1;
                const start = active ? rows.indexOf(active) : (step > 0 ? -1 : 0);
                activate(rows[(start + step + rows.length) % rows.length]);
            }
        }
    }, { signal });
    list.addEventListener('pointerdown', event => {
        if (event.target.closest('[data-mo-option]')) event.preventDefault();
    }, { signal });
    root.addEventListener('click', event => {
        if (event.target.closest('[data-mo-combo]') !== root || committing) return;
        if (event.target.closest(':disabled, [inert], [aria-disabled="true"]')) return;
        if (blocked) {
            if (part('review')?.contains(event.target)) send('review');
            return;
        }
        if (toggle?.contains(event.target)) {
            focus(input);
            if (visible()) hide(); else show();
        } else if (event.target === input && !visible()) show();
        else if (list.contains(event.target)) choose(event.target.closest('[data-mo-option]'));
        else if (part('commit')?.contains(event.target)) { hide(); send('commit'); }
    }, { signal });
    root.removeAttribute('inert');
}

export function mount(id, receiver) {
    bind(id, (root, signal) => connect(root, signal, receiver));
}
