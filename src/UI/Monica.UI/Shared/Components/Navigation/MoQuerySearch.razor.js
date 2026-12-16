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
        // Update history before the next click. A delayed server navigation could undo that click.
        const url = new URL(location.href);
        const key = this.dataset.queryKey;
        // Location-changing handlers may decline a visit. A rejected value may be tried again.
        if (value === (url.searchParams.get(key) ?? "")) return;
        this.#requested = value;
        if (value) url.searchParams.set(key, value);
        else url.searchParams.delete(key);
        for (const reset of this.dataset.resetKeys?.split(/\s+/) ?? []) {
            if (reset) url.searchParams.delete(reset);
        }
        Blazor.navigateTo(url.href, { replaceHistoryEntry: true });
    }

    connectedCallback() {
        // The first keystrokes can precede an on-demand import on a slow connection.
        const input = this.querySelector("input");
        if (input && input.value !== this.dataset.query) this.#schedule(input);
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
        const applied = new URL(location.href).searchParams.get(this.dataset.queryKey) ?? "";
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
