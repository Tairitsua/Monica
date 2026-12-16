// A fragment change alone does not require new route data.
export function findMissedLocation(circuitUri) {
    const route = new URL(circuitUri);
    return route.origin === location.origin &&
        (route.pathname !== location.pathname || route.search !== location.search)
        ? location.href : null;
}

// Finish the render batch before unloading. A JS interop call that reloads its own document
// can strand its reply and fail the old circuit long after the next page is already working.
customElements.define("mo-document-reload", class extends HTMLElement {
    connectedCallback() {
        queueMicrotask(() => {
            if (this.isConnected && this.dataset.location === location.href) location.reload();
        });
    }
});
