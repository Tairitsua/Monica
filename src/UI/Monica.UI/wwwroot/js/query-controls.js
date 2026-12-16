// Read the browser URL at the time of the action. Server-rendered controls may still
// describe an older URL when several filters change within one network round trip.
function applyQuery(control, value, replaceHistoryEntry) {
    const url = new URL(location.href);
    const key = control.dataset.moQueryKey;
    // A navigation guard can decline the previous request. Compare against the applied value.
    if (value === (url.searchParams.get(key) ?? "")) return false;
    if (value) url.searchParams.set(key, value);
    else url.searchParams.delete(key);
    for (const reset of control.dataset.moResetKeys?.split(/\s+/) ?? []) {
        if (reset) url.searchParams.delete(reset);
    }
    Blazor.navigateTo(url.href, { replaceHistoryEntry });
    return true;
}

document.addEventListener("change", event => {
    const field = event.target;
    if (!(field instanceof HTMLSelectElement) || !field.dataset.moQueryKey) return;
    const value = field.value === field.dataset.moDefault ? "" : field.value;
    applyQuery(field, value, field.hasAttribute("data-mo-replace"));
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
        const value = input.value.trim() ? input.value : "";
        if (this.#composing) return;
        if (applyQuery(this, value, true)) this.#requested = value;
    }

    #schedule(input) {
        clearTimeout(this.#timer);
        const path = location.pathname;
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
