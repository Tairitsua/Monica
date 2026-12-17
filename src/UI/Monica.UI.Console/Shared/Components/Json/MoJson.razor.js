// The textarea owns input, selection, undo and IME. Never cover a draft with an older render.
customElements.define("mo-json-editor", class extends HTMLElement {
    #observer = new MutationObserver(() => this.#synchronize());

    connectedCallback() {
        this.addEventListener("input", this.#synchronize);
        this.addEventListener("scroll", this.#onScroll, true);
        this.#observer.observe(this, { childList: true, subtree: true, characterData: true });
        this.#synchronize();
    }

    disconnectedCallback() {
        this.#observer.disconnect();
        this.removeEventListener("input", this.#synchronize);
        this.removeEventListener("scroll", this.#onScroll, true);
    }

    #synchronize = () => {
        const input = this.querySelector(".json-input");
        const highlight = this.querySelector(".json-highlight");
        if (!input || !highlight) return;
        this.toggleAttribute("data-editor-ready", highlight.textContent === `${input.value}\n`);
        this.#align(input, highlight);
    };

    #onScroll = event => {
        if (event.target.matches(".json-input")) this.#align(event.target, this.querySelector(".json-highlight"));
    };

    #align(input, highlight) {
        highlight.scrollTop = input.scrollTop;
        highlight.scrollLeft = input.scrollLeft;
        const gutter = this.querySelector(".json-gutter");
        if (gutter) gutter.scrollTop = input.scrollTop;
    }
});
