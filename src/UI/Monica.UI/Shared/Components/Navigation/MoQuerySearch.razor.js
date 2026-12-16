// Applying a URL change must not replace a newer draft.
class QuerySearch extends HTMLElement {
    static observedAttributes = ["data-query"];
    #timer;
    #sent = [];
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
        if (this.#composing || value === (this.#sent.at(-1) ?? this.dataset.query ?? "")) return;
        this.#sent.push(value);
        const commit = this.querySelector("input[type=hidden]");
        commit.value = value;
        commit.dispatchEvent(new Event("change", { bubbles: true }));
    }

    connectedCallback() {
        // The first keystrokes can precede an on-demand import on a slow connection.
        const input = this.querySelector("input");
        if (input && input.value !== this.dataset.query) this.#schedule(input);
    }

    #schedule(input) {
        clearTimeout(this.#timer);
        this.#timer = setTimeout(() => this.#submit(input), 180);
    }

    attributeChangedCallback(_, previous, current) {
        if (previous === null) return;
        const value = current ?? "";
        const index = this.#sent.indexOf(value);
        if (index >= 0) {
            this.#sent.splice(0, index + 1);
            return;
        }

        // Clear filters and history navigation supply an independent query.
        const input = this.querySelector("input");
        if (!input) return;
        clearTimeout(this.#timer);
        this.#sent.length = 0;
        input.value = value;
    }

    disconnectedCallback() {
        clearTimeout(this.#timer);
    }
}

customElements.define("mo-query-search", QuerySearch);
