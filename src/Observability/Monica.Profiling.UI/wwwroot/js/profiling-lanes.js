function moveBetweenLanes(event) {
    const lane = event.target.closest("[data-lane]");
    const group = lane?.closest("[data-lanes]");
    if (!group || event.altKey || event.ctrlKey || event.metaKey) return;

    const lanes = Array.from(group.querySelectorAll("[data-lane]"));
    const current = lanes.indexOf(lane);
    const wrap = group.dataset.lanes === "wrap";
    let next;
    switch (event.key) {
        case "ArrowUp": next = current > 0 ? current - 1 : wrap ? lanes.length - 1 : 0; break;
        case "ArrowDown": next = current < lanes.length - 1 ? current + 1 : wrap ? 0 : current; break;
        case "Home": next = 0; break;
        case "End": next = lanes.length - 1; break;
        default: return;
    }

    event.preventDefault();
    lanes[next].focus();
}

class ProfilingWorkbench extends HTMLElement {
    connectedCallback() {
        this.addEventListener("keydown", moveBetweenLanes);
    }

    disconnectedCallback() {
        this.removeEventListener("keydown", moveBetweenLanes);
    }
}

customElements.define("monica-profiling-workbench", ProfilingWorkbench);

// Coalesce both registers locally. A late URL acknowledgement must never replace a newer draft.
class TimingSearch extends HTMLElement {
    static observedAttributes = ["data-query"];
    #timer;
    #sent = [];
    #composing = false;

    constructor() {
        super();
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
            clearTimeout(this.#timer);
            const value = event.target.value.trim() ? event.target.value : "";
            if (this.#composing || value === (this.#sent.at(-1) ?? this.dataset.query ?? "")) {
                event.stopPropagation();
                return;
            }
            this.#sent.push(value);
        });
    }

    #schedule(input) {
        clearTimeout(this.#timer);
        this.#timer = setTimeout(() => input.dispatchEvent(new Event("change", { bubbles: true })), 180);
    }

    attributeChangedCallback(_, previous, current) {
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

customElements.define("monica-timing-search", TimingSearch);
