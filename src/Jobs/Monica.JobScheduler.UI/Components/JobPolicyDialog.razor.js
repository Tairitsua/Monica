// Blazor owns every edit and domain decision. This single form owns rapid input and submit admission.
export function attach(form, actions, receiver) {
    const dialog = form.closest('dialog');
    const lock = actions.querySelector('[data-policy-lock]');
    const unconfirmed = form.querySelector('[data-policy-unconfirmed]');
    const unsynced = form.querySelector('[data-policy-unsynced]');
    // A later edit can advance the counter without resending a field lost during disconnection.
    const fieldEdits = new Map();
    let revision = Number(form.dataset.edit);
    let pending;
    let composing = false;
    let connection = 'online';
    let frame;

    function update() {
        if (pending && Number(form.dataset.receipt) === pending.request) {
            const previous = pending.focus;
            pending = undefined;
            if (!unconfirmed.hidden) reviewOnly(false);
            freeze(false);
            unconfirmed.hidden = true;
            if (previous?.isConnected) previous.focus({ preventScroll: true });
        }
        const acknowledged = Number(form.dataset.edit);
        for (const [field, changedAt] of fieldEdits) {
            if (!field.isConnected || (changedAt !== null && changedAt <= acknowledged)) fieldEdits.delete(field);
        }
        const synced = revision === acknowledged && fieldEdits.size === 0;
        lock.disabled = connection !== 'online' || !!pending || composing || !synced;
        if (synced) unsynced.hidden = true;
        else if (!unsynced.hidden) labelUnsentFields();
    }

    function freeze(busy) {
        dialog.toggleAttribute('data-mo-busy', busy);
        actions.inert = busy;
        form.inert = busy;
        form.setAttribute('aria-busy', String(busy));
    }

    function reviewOnly(value) {
        for (const field of form.querySelectorAll('input')) {
            field.readOnly = value;
            // A save may have disabled the text fields just before the response was interrupted.
            if (value) field.disabled = false;
        }
        for (const control of form.querySelectorAll('button, select')) control.inert = value;
    }

    function labelUnsentFields() {
        unsynced.querySelector('strong').textContent = [...fieldEdits.keys()]
            .map(field => field.getAttribute('aria-label')).filter(Boolean).join(' · ');
    }

    function showNotice(notice) {
        if (notice === unsynced) labelUnsentFields();
        notice.hidden = false;
        notice.scrollIntoView({ block: 'nearest' });
    }

    // A missing reply proves neither success nor failure. Only a matching receipt can release the save lock.
    function reviewSubmission() {
        freeze(false);
        reviewOnly(true);
        showNotice(unconfirmed);
    }

    function edit(event) {
        const source = event.target.closest('[data-policy-edit]');
        if (!source || source.dataset.policyEdit !== event.type) return;
        if (pending || connection === 'expired' || (connection === 'offline' && event.type === 'click')) {
            event.preventDefault();
            event.stopPropagation();
            if (pending?.fields.has(source)) source.value = pending.fields.get(source);
            return;
        }
        if (event.type !== 'input') form.dispatchEvent(new Event('mo-draft-edit', { bubbles: true }));
        revision++;
        if (event.type !== 'click') fieldEdits.set(source, revision);
        update();
        if (connection === 'offline') {
            event.stopPropagation();
            return;
        }
        // Order the acknowledgement after Blazor dispatches this frame's native editing events.
        if (frame) return;
        frame = requestAnimationFrame(() => {
            frame = undefined;
            if (!form.isConnected || connection !== 'online') return;
            const current = revision;
            receiver.invokeMethodAsync('AcknowledgeEdit', form.id, current).catch(() => {
                if (form.isConnected && revision === current && Number(form.dataset.edit) !== current) showNotice(unsynced);
            });
        });
    }

    function submit(event) {
        event.preventDefault();
        event.stopPropagation();
        update();
        const save = lock.querySelector('[type=submit]');
        if (!save || pending || save.matches(':disabled')) return;
        const fields = new Map(Array.from(form.querySelectorAll('[data-policy-field]'), el => [el, el.value]));
        const snapshot = {};
        for (const [el, value] of fields) {
            const key = el.dataset.policyField;
            if (!key || Object.hasOwn(snapshot, key)) return;
            snapshot[key] = el.type === 'time' && value.length === 5 ? value + ':00' : value;
        }
        const mode = form.querySelector('[data-policy-mode][aria-pressed=true]')?.dataset.policyMode ?? '';
        const request = Number(form.dataset.receipt) + 1;
        pending = { request, fields, focus: document.activeElement };
        freeze(true);
        update();
        receiver.invokeMethodAsync('SubmitAsync', form.id, request, revision, snapshot, mode).catch(() => {
            if (form.isConnected && connection === 'online' && pending?.request === request) reviewSubmission();
        });
    }

    form.addEventListener('mo-draft-connection', ({ detail }) => {
        if (detail === 'offline' && frame) {
            cancelAnimationFrame(frame);
            frame = undefined;
        }
        connection = detail === 'restored' ? 'online' : detail;
        update();
        if (pending) reviewSubmission();
        const offline = connection !== 'online';
        dialog.toggleAttribute('data-mo-busy', offline);
        actions.inert = offline;
        if (detail === 'expired') {
            observer.disconnect();
            reviewOnly(true);
        }
        if (!offline && revision !== Number(form.dataset.edit)) {
            // A fresh edit of this field can acknowledge it again. Never replay edits or submits.
            for (const field of fieldEdits.keys()) fieldEdits.set(field, null);
            showNotice(unsynced);
        }
    });

    const observer = new MutationObserver(update);
    observer.observe(form, { attributes: true, attributeFilter: ['data-edit', 'data-receipt'] });
    for (const type of ['input', 'change', 'click']) form.addEventListener(type, edit, true);
    form.addEventListener('compositionstart', () => { composing = true; update(); });
    form.addEventListener('compositionend', () => { composing = false; update(); });
    form.addEventListener('submit', submit);
    dialog.addEventListener('close', () => {
        observer.disconnect();
        if (frame) cancelAnimationFrame(frame);
    }, { once: true });
    form.inert = false;
    form.querySelector('[autofocus]')?.focus({ preventScroll: true });
    update();
}
