export function reveal(root, selector, block, focus = false) {
    const item = root?.querySelector(selector);
    item?.scrollIntoView({ behavior: "instant", block, inline: "nearest" });
    if (focus) item?.focus({ preventScroll: true });
}

customElements.define("mo-observable-workspace", class extends HTMLElement {
    static observedAttributes = ["data-registry"];
    #scope;

    connectedCallback() {
        this.#scope = new AbortController();
        initialize(this, this.#scope.signal);
    }

    disconnectedCallback() {
        this.#scope.abort();
    }

    attributeChangedCallback(name, previous, value) {
        if (value === null) return;
        // Wait for stable text metrics locally. A closed document cannot acknowledge a late interop reply.
        document.fonts.ready.then(() => {
            if (this.isConnected && this.hasAttribute("data-registry"))
                reveal(this, "#oi-registry", "start");
        });
    }
});

// Preserve filters that have changed in the browser since the last server render.
function navigate(changes, replaceHistoryEntry) {
    const url = new URL(location.href);
    for (const [key, value] of Object.entries(changes)) {
        if (value == null) url.searchParams.delete(key);
        else url.searchParams.set(key, value);
    }
    if (url.href !== location.href) Blazor.navigateTo(url.href, { replaceHistoryEntry });
}

function initialize(root, signal) {
    let pending;
    root.addEventListener("click", event => {
        const split = event.target.closest("[data-oi-split]");
        if (!split) return;
        const list = split.querySelector("[data-oi-list]");
        if (event.target.closest("[data-oi-back]")) {
            pending = null;
            reveal(list, "[aria-current=true]", "nearest", true);
            return;
        }
        const selected = event.target.closest("[data-oi-open]");
        if (!selected || list.clientWidth < split.clientWidth - 1) return;
        const detail = split.querySelector("[data-oi-detail]");
        pending = selected.value;
        if (detail.dataset.selected === pending) {
            pending = null;
            reveal(split, "[data-oi-detail]", "start", true);
        }
    }, { signal });

    const changed = new MutationObserver(records => {
        for (const { target } of records) {
            if (!pending || target.dataset.selected !== pending) continue;
            pending = null;
            reveal(root, "[data-oi-detail]", "start", true);
        }
    });
    changed.observe(root, { subtree: true, attributeFilter: ["data-selected"] });
    signal.addEventListener("abort", () => changed.disconnect(), { once: true });

    root.addEventListener("keydown", event => {
        if (event.isComposing || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
        const pick = event.target.closest("[data-oi-queue] button");
        if (!pick) return;
        const items = [...pick.parentElement.querySelectorAll("button")];
        const index = items.indexOf(pick);
        let next;
        switch (event.key) {
            case "ArrowLeft":
            case "ArrowUp": next = (index + items.length - 1) % items.length; break;
            case "ArrowRight":
            case "ArrowDown": next = (index + 1) % items.length; break;
            case "Home": next = 0; break;
            case "End": next = items.length - 1; break;
            default: return;
        }
        event.preventDefault();
        items[next].focus({ preventScroll: true });
        items[next].scrollIntoView({ block: "nearest" });
        items[next].click();
    }, { signal });
}

// The browser reports only changes in drawing capacity. Filtering and bucket membership
// stay on the server with the authorized, fixed capture.
customElements.define("mo-exception-plot", class extends HTMLElement {
    static observedAttributes = ["data-active"];
    #resize;
    #scope;

    connectedCallback() {
        this.#scope = new AbortController();
        const { signal } = this.#scope;
        let drag;
        const brush = () => this.querySelector(".oi-brush");
        const range = event => {
            const { left, width } = this.getBoundingClientRect();
            const index = Math.floor((event.clientX - left) * this.columns / Math.max(1, width));
            return Math.max(0, Math.min(this.columns - 1, index));
        };
        const cancel = () => {
            drag = null;
            brush().hidden = true;
        };
        const preview = target => {
            const output = this.closest(".oi-distribution").querySelector("[data-oi-preview]");
            output.textContent = target?.closest?.("[data-oi-cell]")?.dataset.hint ?? "";
        };

        // A cell can cycle through several records without losing hover or focus.
        // Let the selected record supply its updated caption after activation.
        this.addEventListener("click", () => preview(null), { signal });
        this.addEventListener("focusin", event => preview(event.target), { signal });
        this.addEventListener("focusout", () => preview(null), { signal });
        this.addEventListener("pointerover", event => preview(event.target), { signal });
        this.addEventListener("pointerleave", () => preview(this.querySelector(":focus")), { signal });
        this.addEventListener("keydown", event => {
            if (event.key === "Escape") {
                cancel();
                preview(null);
                return;
            }
            if (event.altKey || event.metaKey || event.shiftKey || event.ctrlKey || event.isComposing) return;
            const current = event.target.closest("[data-oi-cell]");
            if (!current) return;
            const cells = lane => [...lane.querySelectorAll("[data-oi-cell]")];
            const lane = current.closest("[data-oi-lane]");
            const options = cells(lane);
            let next;
            switch (event.key) {
                case "Home": next = options[0]; break;
                case "End": next = options.at(-1); break;
                case "ArrowLeft": next = options[options.indexOf(current) - 1]; break;
                case "ArrowRight": next = options[options.indexOf(current) + 1]; break;
                case "ArrowUp": case "ArrowDown": {
                    const neighbor = event.key === "ArrowUp" ? lane.previousElementSibling : lane.nextElementSibling;
                    if (neighbor?.matches("[data-oi-lane]")) {
                        const distance = node => Math.abs(Number(node.dataset.oiCell) - Number(current.dataset.oiCell));
                        next = cells(neighbor).reduce((a, b) => distance(b) < distance(a) ? b : a);
                    }
                    break;
                }
                default: return;
            }
            event.preventDefault();
            next?.focus({ preventScroll: true });
            next?.scrollIntoView({ block: "nearest", inline: "nearest" });
        }, { signal });

        this.addEventListener("pointerdown", event => {
            if (event.button !== 0 || event.pointerType === "touch" || event.target.closest("button")) return;
            drag = { id: event.pointerId, start: range(event) };
            this.setPointerCapture(event.pointerId);
        }, { signal });
        this.addEventListener("pointermove", event => {
            if (drag?.id !== event.pointerId) return;
            const end = range(event);
            const shade = brush();
            shade.hidden = false;
            shade.style.left = Math.min(drag.start, end) * 100 / this.columns + "%";
            shade.style.width = (Math.abs(drag.start - end) + 1) * 100 / this.columns + "%";
        }, { signal });
        this.addEventListener("pointerup", event => {
            if (drag?.id !== event.pointerId) return;
            const a = drag.start, b = range(event);
            cancel();
            if (a === b) return;
            const start = Number(this.dataset.from), end = Number(this.dataset.to);
            const boundary = i => start + Math.ceil(i * (end - start) / this.columns);
            navigate({ from: boundary(Math.min(a, b)), to: boundary(Math.max(a, b) + 1), range: null, record: null }, false);
        }, { signal });
        this.addEventListener("lostpointercapture", cancel, { signal });
        this.#observe();
    }

    get columns() { return Number(this.dataset.cols); }

    attributeChangedCallback() { this.#observe(); }

    #observe() {
        if (!this.isConnected || !this.hasAttribute("data-active") || this.#resize) return;
        let previous;
        this.#resize = new ResizeObserver(([entry]) => {
            const count = Math.min(42, Math.max(4, Math.floor(entry.contentRect.width / 26)));
            if (!this.isConnected || count === previous) return;
            previous = count;
            if (count === this.columns) return;
            const field = this.querySelector("[data-oi-columns]");
            field.value = String(count);
            field.dispatchEvent(new Event("change", { bubbles: true }));
        });
        this.#resize.observe(this);
    }

    disconnectedCallback() {
        this.#scope.abort();
        this.#resize?.disconnect();
        this.#resize = null;
    }
});
