export function createReadingWidth(root, callback, initialWidth, minWidth, maxWidth, defaultWidth) {
    const handles = [...root.querySelectorAll('[data-reading-resize]')].map(element => ({
        element,
        badge: element.querySelector('.reading-resize-badge'),
        direction: element.dataset.readingResize === 'left' ? -1 : 1
    }));
    const events = new AbortController();
    const options = { signal: events.signal };
    let preferred = initialWidth;
    let preview = null;
    let drag = null;
    let disposed = false;
    let pending = Promise.resolve();
    let limits;

    function clampVisible(width) {
        return Math.round(Math.min(limits.max, Math.max(limits.min, width)));
    }

    function draw(value = preview ?? preferred) {
        if (disposed) return;
        const width = clampVisible(value);
        root.style.setProperty('--mo-chat-reading-width', `${width}px`);
        for (const { element, badge } of handles) {
            element.setAttribute('aria-valuenow', width);
            element.setAttribute('aria-valuemin', limits.min);
            element.setAttribute('aria-valuemax', limits.max);
            badge.textContent = `${width} px`;
        }
    }

    function commit(value) {
        const width = Math.round(Math.min(maxWidth, Math.max(minWidth, value)));
        if (width !== preferred) {
            preferred = width;
            pending = pending.then(() => disposed ? undefined : callback.invokeMethodAsync('CommitWidthAsync', width)).catch(() => {});
        }
        draw();
    }

    function trackPointer(element, event) {
        const offset = event.clientY - element.getBoundingClientRect().top;
        element.style.setProperty('--mo-chat-reading-pointer-y', `${Math.round(offset)}px`);
    }

    function endDrag() {
        const active = drag;
        if (!active) return null;
        drag = null;
        active.element.removeAttribute('data-dragging');
        if (active.element.hasPointerCapture(active.pointerId)) active.element.releasePointerCapture(active.pointerId);
        return active;
    }

    function cancelDrag() {
        if (endDrag()) draw();
    }

    // The pointer leaves keyboard focus in the composer.
    root.ownerDocument.addEventListener('keydown', event => {
        if (event.key !== 'Escape' || !drag) return;
        event.preventDefault();
        event.stopPropagation();
        cancelDrag();
    }, { ...options, capture: true });

    for (const { element, direction } of handles) {
        const matchesDrag = event => drag?.element === element && drag.pointerId === event.pointerId;
        element.addEventListener('pointerenter', event => trackPointer(element, event), options);
        element.addEventListener('pointerdown', event => {
            if (disposed || preview !== null || event.button !== 0 || limits.min === limits.max) return;
            cancelDrag();
            trackPointer(element, event);
            element.setPointerCapture(event.pointerId);
            drag = { element, pointerId: event.pointerId, x: event.clientX, width: clampVisible(preferred) };
            element.setAttribute('data-dragging', '');
            event.preventDefault();
        }, options);
        element.addEventListener('pointermove', event => {
            trackPointer(element, event);
            if (matchesDrag(event)) draw(drag.width + (event.clientX - drag.x) * direction * 2);
        }, options);
        element.addEventListener('pointerup', event => {
            if (!matchesDrag(event)) return;
            const active = endDrag();
            const travel = event.clientX - active.x;
            const width = clampVisible(active.width + travel * direction * 2);
            if (Math.abs(travel) >= 3 && width !== active.width) commit(width);
            else draw();
        }, options);
        const abandon = event => { if (matchesDrag(event)) cancelDrag(); };
        element.addEventListener('pointercancel', abandon, options);
        element.addEventListener('lostpointercapture', abandon, options);
        element.addEventListener('dblclick', () => {
            cancelDrag();
            commit(defaultWidth);
        }, options);
        element.addEventListener('keydown', event => {
            if (preview !== null) return;
            const step = event.shiftKey ? 128 : 32;
            const shown = clampVisible(preferred);
            let next;
            if (event.key === 'ArrowLeft') next = clampVisible(shown - step * direction);
            else if (event.key === 'ArrowRight') next = clampVisible(shown + step * direction);
            else if (event.key === 'Home' || event.key === 'Enter' || event.key === ' ') next = defaultWidth;
            else if (event.key === 'End') next = maxWidth;
            else return;
            event.preventDefault();
            cancelDrag();
            if (!(event.key.startsWith('Arrow') && shown === next)) commit(next);
        }, options);
    }

    function resizeSurface() {
        const gutter = parseFloat(getComputedStyle(root).getPropertyValue('--mo-chat-reading-gutter')) || 24;
        const max = Math.min(maxWidth, Math.max(0, root.clientWidth - gutter * 2));
        limits = { min: Math.min(minWidth, max), max };
        endDrag();
        draw();
    }

    resizeSurface();
    const resize = new ResizeObserver(resizeSurface);
    resize.observe(root);
    const removal = new MutationObserver(() => { if (!root.isConnected) shutdown(); });
    removal.observe(root.ownerDocument.body, { childList: true, subtree: true });

    function shutdown() {
        if (!disposed) {
            disposed = true;
            events.abort();
            resize.disconnect();
            removal.disconnect();
            if (!root.isConnected) drag = null;
            else endDrag();
        }
        return pending;
    }

    return {
        shutdown,
        getPreferred: () => preferred,
        setPreview(width) {
            if (disposed) return;
            endDrag();
            preview = width;
            draw();
        },
        async setPreferred(width) {
            await pending;
            if (disposed) return;
            endDrag();
            preview = null;
            preferred = width;
            draw();
        }
    };
}
