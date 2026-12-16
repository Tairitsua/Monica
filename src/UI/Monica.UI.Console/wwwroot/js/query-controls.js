// Read the browser URL at the time of the action. Server-rendered controls may still
// describe an older URL when several filters change within one network round trip.
function applyQuery(control, value, replaceHistoryEntry) {
    const url = new URL(location.href);
    const key = control.dataset.moQueryKey;
    const params = url.searchParams;
    const previous = key && params.get(key);
    let changed = false;
    if (control.hasAttribute("data-mo-toggle") && previous === value) value = "";
    // A navigation guard can decline the previous request. Compare against the applied value.
    if (key && (value || null) !== previous) {
        if (value) params.set(key, value);
        else params.delete(key);
        changed = true;
    }
    for (const reset of control.dataset.moResetKeys?.split(/\s+/) ?? []) {
        if (!reset || !params.has(reset)) continue;
        params.delete(reset);
        changed = true;
    }
    if (changed) Blazor.navigateTo(url.href, { replaceHistoryEntry });
    return changed;
}

document.addEventListener("click", event => {
    const field = event.target.closest?.("button[data-mo-query-key], button[data-mo-reset-keys]");
    if (field && !event.defaultPrevented && !field.disabled)
        applyQuery(field, field.value, field.hasAttribute("data-mo-replace"));
});

document.addEventListener("change", event => {
    const field = event.target;
    if (!field.matches?.("select[data-mo-query-key], input[type=checkbox][data-mo-query-key]")) return;
    const value = field.type === "checkbox"
        ? (field.checked ? field.value : "")
        : (field.value === field.dataset.moDefault ? "" : field.value);
    applyQuery(field, value, field.hasAttribute("data-mo-replace"));
});

// A detail link can still describe old filters until the server renders the updated list.
// Run on the body before Blazor's document handler while respecting the link owner's veto.
document.body.addEventListener("click", event => {
    if (event.defaultPrevented || event.button !== 0 || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
    const link = event.target.closest?.("a[data-mo-preserve-query][href]:not([download]):not([target])");
    if (!link || link.closest('[data-enhance-nav="false"]')) return;
    const target = new URL(link.href);
    if (target.origin !== location.origin || target.pathname !== location.pathname) return;

    const current = new URLSearchParams(location.search);
    for (const key of link.dataset.moPreserveQuery.split(/\s+/)) {
        if (!key) continue;
        const values = current.getAll(key);
        const rendered = target.searchParams.getAll(key);
        if (values.length === rendered.length && values.every((value, i) => value === rendered[i])) continue;
        target.searchParams.delete(key);
        for (const value of values) target.searchParams.append(key, value);
    }
    if (target.href === link.href) return;
    event.preventDefault();
    Blazor.navigateTo(target.href);
});

// Applying a URL change must not replace a newer draft.
class QuerySearch extends HTMLElement {
    static observedAttributes = ["data-query"];
    #timer;
    #requested;
    #composing = false;

    constructor() {
        super();
        this.addEventListener("pointerdown", event => {
            // Do not blur and commit a draft just before the clear action discards it.
            if (event.target.closest("button")) event.preventDefault();
        });
        this.addEventListener("click", event => {
            if (!event.target.closest("button")) return;
            const input = this.querySelector("input");
            input.value = "";
            input.focus();
            this.#submit(input);
        });
        this.addEventListener("compositionstart", () => {
            this.#composing = true;
            clearTimeout(this.#timer);
        });
        this.addEventListener("compositionend", event => {
            this.#composing = false;
            this.#schedule(event.target);
        });
        this.addEventListener("input", event => {
            if (!event.isComposing && !this.#composing) this.#schedule(event.target);
        });
        this.addEventListener("change", event => {
            if (event.target.type === "search") this.#submit(event.target);
        });
    }

    #submit(input) {
        clearTimeout(this.#timer);
        // Navigation may already have changed the address while the previous page is still visible.
        if (this.#composing || !this.isConnected || this.dataset.moQueryPath !== location.pathname) return;
        const value = input.value.trim() ? input.value : "";
        if (applyQuery(this, value, true)) this.#requested = value;
    }

    #schedule(input) {
        clearTimeout(this.#timer);
        const path = this.dataset.moQueryPath;
        this.#timer = setTimeout(() => {
            if (path === location.pathname) this.#submit(input);
        }, 180);
    }

    attributeChangedCallback(_, previous, current) {
        if (previous === null) return;
        const value = current ?? "";
        const applied = new URL(location.href).searchParams.get(this.dataset.moQueryKey) ?? "";
        if (value !== applied) return;
        const acknowledged = value === this.#requested;
        this.#requested = undefined;
        if (acknowledged || this.#composing) return;

        // Clear filters and history navigation supply an independent query.
        const input = this.querySelector("input");
        if (!input) return;
        clearTimeout(this.#timer);
        input.value = value;
    }

    disconnectedCallback() {
        clearTimeout(this.#timer);
    }
}

customElements.define("mo-query-search", QuerySearch);
