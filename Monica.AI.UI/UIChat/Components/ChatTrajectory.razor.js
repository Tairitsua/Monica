export function initialize(root, ledger, timeline) {
    const rowHeight = Number(root.dataset.rowHeight);
    let focusRecordId = null;
    let disposed = false;
    let follow = false;
    let frame = null;
    const events = new AbortController();
    let resizing = null;
    const options = { signal: events.signal };
    const width = () => parseFloat(getComputedStyle(root).getPropertyValue("--trajectory-dock-width")) || 440;
    const applyWidth = value => root.style.setProperty("--trajectory-dock-width",
        `${Math.round(Math.max(280, Math.min(Math.max(280, root.clientWidth - 290), value)))}px`);
    root.addEventListener("pointerdown", event => {
        const handle = event.target.closest("[data-dock-resize]");
        if (!handle || event.button !== 0) return;
        resizing = { pointer: event.pointerId, x: event.clientX, width: width() };
        handle.setPointerCapture(event.pointerId);
        event.preventDefault();
    }, options);
    root.addEventListener("pointermove", event => {
        if (event.pointerId === resizing?.pointer) applyWidth(resizing.width + resizing.x - event.clientX);
    }, options);
    root.addEventListener("lostpointercapture", () => { resizing = null; }, options);
    root.addEventListener("pointercancel", () => { resizing = null; }, options);
    root.addEventListener("keydown", event => {
        if (resizing && event.key === "Escape") {
            applyWidth(resizing.width);
            resizing = null;
            event.stopPropagation();
            return;
        }
        if (!event.target.matches("[data-dock-resize]")) return;
        if (event.key === "ArrowLeft") applyWidth(width() + 24);
        else if (event.key === "ArrowRight") applyWidth(width() - 24);
        else if (event.key === "Home") applyWidth(440);
        else return;
        event.preventDefault();
    }, options);
    const schedule = () => {
        if (disposed || !follow || frame !== null) return;
        frame = requestAnimationFrame(() => {
            frame = null;
            if (!disposed && follow) ledger.scrollTop = ledger.scrollHeight;
        });
    };
    const onScroll = () => {
        follow = ledger.scrollHeight - ledger.scrollTop - ledger.clientHeight <= 40;
    };
    const restoreFocus = () => {
        if (!focusRecordId || disposed) return;
        const row = Array.from(ledger.querySelectorAll('[data-record-id]')).find(element => element.dataset.recordId === focusRecordId);
        if (row) { row.focus({ preventScroll: true }); focusRecordId = null; }
    };
    const changes = new MutationObserver(() => { schedule(); restoreFocus(); });
    const size = new ResizeObserver(schedule);
    changes.observe(ledger, { childList: true, subtree: true, characterData: true });
    size.observe(ledger);
    ledger.addEventListener('scroll', onScroll, { passive: true });
    const removal = new MutationObserver(() => { if (!root.isConnected) shutdown(); });
    removal.observe(root.ownerDocument.body, { childList: true, subtree: true });
    function shutdown() {
        if (disposed) return;
        disposed = true;
        events.abort();
        if (frame !== null) cancelAnimationFrame(frame);
        frame = null;
        changes.disconnect(); size.disconnect(); removal.disconnect();
        ledger.removeEventListener('scroll', onScroll);
    }
    return {
        follow() { if (!disposed) { follow = true; schedule(); } },
        reveal(index, recordId) {
            if (disposed) return;
            follow = false;
            focusRecordId = recordId;
            ledger.scrollTop = Math.max(0, index * rowHeight - ledger.clientHeight / 3);
            restoreFocus();
        },
        interval(from, to) {
            if (disposed) return null;
            const plot = root.querySelector('.timeline-plot');
            if (!plot) return null;
            const bounds = plot.getBoundingClientRect();
            if (bounds.width <= 0) return null;
            const fraction = value => Math.max(0, Math.min(1, (value - bounds.left) / bounds.width));
            return [fraction(Math.min(from, to)), fraction(Math.max(from, to))];
        },
        shutdown
    };
}
