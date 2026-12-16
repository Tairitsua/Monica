// Blazor owns every edit and domain decision. This single form owns rapid input and submit admission.
export function attach(form, actions, receiver) {
    const dialog = form.closest('dialog, [role=dialog]');
    const lock = actions.querySelector('[data-policy-lock]');
    const unconfirmed = actions.querySelector('[data-policy-unconfirmed]');
    let revision = Number(form.dataset.edit);
    let pending;
    let composing = false;
    let frame;

    function update() {
        if (pending && Number(form.dataset.receipt) === pending.request) {
            const previous = pending.focus;
            pending = undefined;
            freeze(false);
            unconfirmed.hidden = true;
            if (previous?.isConnected) previous.focus({ preventScroll: true });
        }
        lock.disabled = !!pending || composing || revision !== Number(form.dataset.edit);
        if (!lock.disabled) unconfirmed.hidden = true;
    }

    function freeze(busy) {
        dialog.toggleAttribute('data-mo-busy', busy);
        actions.inert = busy;
        form.inert = busy;
        form.setAttribute('aria-busy', String(busy));
    }

    function edit(event) {
        const source = event.target.closest('[data-policy-edit]');
        if (!source || source.dataset.policyEdit !== event.type) return;
        if (pending) {
            event.preventDefault();
            event.stopPropagation();
            if (pending.fields.has(source)) source.value = pending.fields.get(source);
            return;
        }
        revision++;
        update();
        // Order the acknowledgement after Blazor dispatches this frame's native editing events.
        if (frame) return;
        frame = requestAnimationFrame(() => {
            frame = undefined;
            if (!form.isConnected) return;
            const current = revision;
            receiver.invokeMethodAsync('AcknowledgeEdit', form.id, current).catch(() => {
                if (form.isConnected && revision === current) unconfirmed.hidden = false;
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
        const mode = form.querySelector('[data-policy-mode][aria-pressed=true]')?.dataset.policyMode ?? '';
        const request = Number(form.dataset.receipt) + 1;
        pending = { request, fields, focus: document.activeElement };
        freeze(true);
        update();
        const snapshot = Array.from(fields, ([el, value]) =>
            el.type === 'time' && value.length === 5 ? value + ':00' : value);
        receiver.invokeMethodAsync('SubmitAsync', form.id, request, revision, snapshot, mode).catch(() => {
            if (!form.isConnected || pending?.request !== request) return;
            // A lost reply is not a failed write. Keep retry disabled until an explicit receipt arrives.
            dialog.removeAttribute('data-mo-busy');
            actions.inert = false;
            unconfirmed.hidden = false;
        });
    }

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
