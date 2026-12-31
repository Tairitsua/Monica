// Blazor owns the range and the trace. Only pointer feedback and focus move locally.
export function mount(root) {
    if (!root?.isConnected) return;
    const upper = root.querySelector(".ms-time-upper");
    const brush = upper.querySelector(".is-drag");
    const input = upper.querySelector("input");
    const controller = new AbortController();
    const { signal } = controller;
    let drag;
    let suppressClick = false;

    const stop = () => {
        const previous = drag;
        drag = undefined;
        brush.hidden = true;
        if (previous && upper.hasPointerCapture(previous.id)) upper.releasePointerCapture(previous.id);
    };

    const observer = new MutationObserver(() => {
        if (root.isConnected) return;
        observer.disconnect();
        controller.abort();
        stop();
    });
    observer.observe(root.ownerDocument, { childList: true, subtree: true });

    upper.addEventListener("pointerdown", event => {
        if (event.button !== 0 || !event.isPrimary || event.target.closest(".ms-track-label")) return;
        suppressClick = false;
        const rect = upper.getBoundingClientRect();
        if (rect.width <= 0) return;
        drag = { id: event.pointerId, x: event.clientX, rect, extent: upper.dataset.extent };
    }, { signal });

    function range(event) {
        if (!drag || drag.id !== event.pointerId) return;
        if (drag.extent !== upper.dataset.extent) {
            stop();
            return;
        }
        const { x, rect } = drag;
        const position = clientX => Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
        const start = position(Math.min(x, event.clientX));
        const end = position(Math.max(x, event.clientX));
        return (end - start) * rect.width > 5 ? { start, end } : null;
    }

    upper.addEventListener("pointermove", event => {
        const selection = range(event);
        if (selection === undefined) return;
        brush.hidden = !selection;
        if (!selection) return;
        if (!upper.hasPointerCapture(event.pointerId)) upper.setPointerCapture(event.pointerId);
        brush.style.left = selection.start * 100 + "%";
        brush.style.width = (selection.end - selection.start) * 100 + "%";
    }, { signal });

    upper.addEventListener("pointerup", event => {
        const selection = range(event);
        if (selection === undefined) return;
        const extent = Number(drag.extent);
        stop();
        if (!selection) return;
        suppressClick = true;
        input.value = [selection.start * extent, selection.end * extent].join(",");
        input.dispatchEvent(new Event("change", { bubbles: true }));
    }, { signal });

    upper.addEventListener("click", event => {
        if (!suppressClick || !event.detail) return;
        suppressClick = false;
        event.preventDefault();
        event.stopPropagation();
    }, { capture: true, signal });
    for (const name of ["pointercancel", "lostpointercapture", "pointerleave"]) {
        upper.addEventListener(name, event => {
            // A touch that starts on a bar transfers its implicit capture to the overview.
            if (name === "lostpointercapture" && event.target !== upper) return;
            if (drag?.id === event.pointerId && (name !== "pointerleave" || !upper.hasPointerCapture(event.pointerId)))
                stop();
        }, { signal });
    }

    root.addEventListener("keydown", event => {
        if (event.altKey || event.ctrlKey || event.metaKey || event.isComposing ||
            !event.target.matches("button[data-span-id]")) return;
        const group = event.target.closest(".ms-trackstack");
        const bars = [...group.querySelectorAll("button[data-span-id]")];
        const index = bars.indexOf(event.target);
        const next = {
            ArrowRight: index + 1, ArrowDown: index + 1, ArrowLeft: index - 1, ArrowUp: index - 1,
            Home: 0, End: bars.length - 1
        }[event.key];
        if (next === undefined) return;
        event.preventDefault();
        bars[Math.max(0, Math.min(next, bars.length - 1))].focus();
    }, { signal });
}
