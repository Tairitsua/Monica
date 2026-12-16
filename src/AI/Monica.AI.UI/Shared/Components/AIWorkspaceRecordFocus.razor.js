class RecordFocus extends HTMLElement {
    static observedAttributes = ["data-open"];

    connectedCallback() {
        this.tracker = track(this);
    }

    disconnectedCallback() {
        this.tracker?.shutdown();
        this.tracker = null;
    }

    attributeChangedCallback(name, previous, value) {
        if (previous !== null && value === null) this.tracker?.restore();
    }
}

customElements.define("mo-ai-record-focus", RecordFocus);

function track(marker) {
    const parent = marker.parentElement;
    const events = new AbortController();
    let opener = null;
    let observer = null;
    let frame = 0;

    function takeOpener(event) {
        if (event.ctrlKey || event.altKey || event.shiftKey || event.metaKey) return;
        const candidate = event.target.closest("a[href], [data-aiw-opener], [data-reference-action=inspect]");
        if (!candidate || !parent.contains(candidate)) return;
        if (candidate.matches("a[href]")) {
            const target = new URL(candidate.href);
            if (target.origin !== location.origin || target.pathname !== location.pathname ||
                !(target.searchParams.has("inspect") || target.searchParams.has("step"))) return;
        }
        opener = candidate;
    }

    parent.addEventListener("click", takeOpener, { capture: true, signal: events.signal });
    function stopWaiting() {
        observer?.disconnect();
        observer = null;
        cancelAnimationFrame(frame);
    }
    function waitUntilClosed() {
        stopWaiting();
        function restoreWhenReady() {
            if (!parent.isConnected) { stopWaiting(); return; }
            if (document.querySelector(".mo-side-sheet")) return;
            stopWaiting();
            frame = requestAnimationFrame(() => {
                if (!parent.isConnected || marker.hasAttribute("data-open")) return;
                const target = opener?.isConnected ? opener : parent.querySelector("[data-aiw-focus-home]");
                opener = null;
                target?.focus({ preventScroll: true });
            });
        }
        observer = new MutationObserver(restoreWhenReady);
        observer.observe(document.body, { childList: true, subtree: true });
        restoreWhenReady();
    }
    return {
        restore: waitUntilClosed,
        shutdown() { events.abort(); stopWaiting(); opener = null; }
    };
}
