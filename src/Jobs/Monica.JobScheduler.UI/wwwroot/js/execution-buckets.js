// Keep each chart at one tab stop. The analytics matrix uses native links and the ledger pins whole intervals.
customElements.define("mo-execution-buckets", class extends HTMLElement {
    constructor() {
        super();
        this.addEventListener("keydown", event => this.move(event));
        this.addEventListener("pointerover", event => {
            const cell = event.target.closest("[data-count]");
            if (cell && !this.row && event.pointerType !== "touch") this.read(cell.getAttribute("aria-label"));
        });
        this.addEventListener("pointerout", event => {
            if (!this.row && event.target.closest("[data-count]")) this.read("");
        });
        this.addEventListener("pointerdown", event => this.begin(event));
        this.addEventListener("pointermove", event => this.preview(event));
        this.addEventListener("pointerup", event => this.end(event));
        this.addEventListener("pointercancel", () => this.clearDrag());
        this.addEventListener("lostpointercapture", () => this.clearDrag());
        this.addEventListener("click", event => {
            if (!this.suppressClick || event.detail === 0) return;
            this.suppressClick = false;
            event.preventDefault();
            event.stopPropagation();
        }, true);
    }

    move(event) {
        if (event.isComposing || event.ctrlKey || event.altKey || event.metaKey) return;
        const cell = event.target.closest("[data-bucket]");
        if (!cell) return;
        const strip = this.hasAttribute("data-select-range");
        const row = cell.parentElement;
        const cells = row.children;
        const column = Number(cell.dataset.bucket);
        const step = strip && event.shiftKey ? 10 : 1;
        let next;
        switch (event.key) {
            case "ArrowLeft": next = cells[Math.max(0, column - step)]; break;
            case "ArrowRight": next = cells[Math.min(cells.length - 1, column + step)]; break;
            case "Home": next = row.querySelector("[data-bucket]"); break;
            case "End": next = row.querySelector("[data-bucket]:last-of-type") ?? cells[cells.length - 1]; break;
            case "Escape":
                if (!strip) return;
                next = row.querySelector("[data-initial]");
                break;
            case "ArrowUp":
            case "ArrowDown": {
                const delta = event.key === "ArrowUp" ? -1 : 1;
                if (strip) {
                    for (let i = column + delta; cells[i]; i += delta) {
                        if (cells[i].hasAttribute("data-failure")) { next = cells[i]; break; }
                    }
                } else {
                    const lanes = Array.from(this.querySelectorAll("[data-lane]"))
                        .filter(lane => lane.querySelector("[data-bucket]"));
                    const neighbor = lanes[lanes.indexOf(row) + delta];
                    next = neighbor?.querySelector('[data-bucket="' + column + '"]') ?? neighbor?.querySelector("[data-bucket]");
                }
                break;
            }
            default: return;
        }
        event.preventDefault();
        if (!next?.hasAttribute("data-bucket") || next === cell) return;
        next.focus({ preventScroll: true });
        next.scrollIntoView({ block: "nearest", inline: "nearest" });
        if (strip) {
            this.read("");
            if (!next.hasAttribute("aria-current")) next.click();
        }
    }

    begin(event) {
        if (!this.hasAttribute("data-select-range") || event.button !== 0 || !event.isPrimary) return;
        const cell = event.target.closest("[data-bucket]");
        if (!cell) return;
        this.suppressClick = false;
        this.row = cell.parentElement;
        this.anchor = this.position(event);
        cell.setPointerCapture(event.pointerId);
    }

    position(event) {
        const box = this.row.getBoundingClientRect();
        return Math.min(1, Math.max(0, (event.clientX - box.left) / box.width));
    }

    // Pointer previews are local. Only a pin or a completed range changes the Blazor selection.
    read(text) {
        const output = this.querySelector("[data-preview]");
        if (output) output.textContent = text;
    }

    preview(event) {
        if (!this.row || !event.isPrimary) return;
        const current = this.position(event);
        const count = this.row.children.length;
        const bucket = fraction => Math.min(count - 1, Math.floor(fraction * count));
        const first = bucket(Math.min(this.anchor, current));
        const last = bucket(Math.max(this.anchor, current));
        const active = Math.abs(current - this.anchor) * this.row.clientWidth > 5 && first !== last;
        if (active && this.selection?.[0] === first && this.selection[1] === last) return;
        this.selection = active ? [first, last] : null;
        const output = this.querySelector("[data-preview]");
        if (active && output) {
            const cells = this.row.children;
            const interval = cells[first].dataset.start + " → " + cells[last].dataset.end;
            let total = 0;
            for (let i = first; i <= last; ++i) total += Number(cells[i].dataset.count);
            output.textContent = output.dataset.preview.replace("{0}", interval)
                .replace("{1}", total.toLocaleString(document.documentElement.lang));
        } else this.read("");
        this.row.style.setProperty("--brush-left", first * 100 / count + "%");
        this.row.style.setProperty("--brush-width", active ? (last - first + 1) * 100 / count + "%" : "0");
    }

    clearDrag() {
        if (!this.row) return;
        this.read("");
        this.row.style.removeProperty("--brush-left");
        this.row.style.removeProperty("--brush-width");
        this.selection = this.row = null;
    }

    end(event) {
        if (!this.row || !event.isPrimary) return;
        this.preview(event);
        const selection = this.selection;
        this.clearDrag();
        if (!selection) return;
        this.suppressClick = true;
        this.value = selection.join(":");
        this.dispatchEvent(new Event("change", { bubbles: true }));
    }
});
