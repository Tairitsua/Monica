// A denied visit may focus its own heading only while the browser has no
// persistent control owning focus. The keyed element cannot target a newer visit.
export function focusDeniedHeading(heading) {
    if (!(heading instanceof HTMLElement) || !heading.isConnected) {
        return false;
    }

    const active = document.activeElement;
    if (document.querySelector('[role="dialog"][aria-modal="true"]') ||
        (active && active !== document.body && active !== document.documentElement && active !== heading)) {
        return false;
    }

    heading.focus();
    return document.activeElement === heading;
}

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
