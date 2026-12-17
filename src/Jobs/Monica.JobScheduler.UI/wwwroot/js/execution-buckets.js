// The element owns focus and pointer gestures. Only completed ranges cross the circuit.
customElements.define("mo-execution-buckets", class extends HTMLElement {
    constructor() {
        super();
        let anchor;
        const button = event => event.target.closest("[data-bucket]");
        const select = (from, to) => {
            this.value = Math.min(from, to) + ":" + Math.max(from, to);
            this.dispatchEvent(new Event("change", { bubbles: true }));
        };
        this.addEventListener("pointerdown", event => {
            if (this.hasAttribute("data-select-range") && event.button === 0) anchor = button(event)?.dataset.bucket;
        });
        this.addEventListener("pointercancel", () => anchor = undefined);
        this.addEventListener("pointerup", event => {
            const end = button(event)?.dataset.bucket;
            if (anchor != null && end != null && anchor !== end) select(anchor, end);
            anchor = undefined;
        });
        this.addEventListener("focusin", event => {
            const target = button(event);
            if (!target) return;
            this.querySelector('[tabindex="0"]').tabIndex = -1;
            target.tabIndex = 0;
        });
        this.addEventListener("keydown", event => {
            if (event.isComposing || event.ctrlKey || event.altKey || event.metaKey) return;
            const current = button(event);
            if (!current) return;
            const row = current.parentElement;
            const lane = row.parentElement;
            const atColumn = parent => parent?.querySelector('[data-bucket="' + current.dataset.bucket + '"]');
            let next;
            switch (event.key) {
                case "ArrowLeft": next = current.previousElementSibling; break;
                case "ArrowRight": next = current.nextElementSibling; break;
                case "ArrowUp": next = atColumn(lane.previousElementSibling); break;
                case "ArrowDown": next = atColumn(lane.nextElementSibling); break;
                case "Home": next = row.firstElementChild; break;
                case "End": next = row.lastElementChild; break;
                default: return;
            }
            event.preventDefault();
            if (!next) return;
            if (this.hasAttribute("data-select-range") && event.shiftKey) {
                anchor ??= current.dataset.bucket;
                select(anchor, next.dataset.bucket);
            } else {
                anchor = undefined;
            }
            next.focus({ preventScroll: true });
            next.scrollIntoView({ block: "nearest", inline: "nearest" });
        });
    }

    connectedCallback() {
        // The readout starts at the latest interval, at the end of the strip.
        requestAnimationFrame(() => this.scrollLeft = this.scrollWidth);
    }
});
