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
    const interaction = { plot: null, bucket: 0, drag: null };
    const targetOf = event => event.target instanceof Element ? event.target : null;
    const chartBuckets = plot => [...plot.querySelectorAll("[data-oi-bucket]")];
    const clamp = (number, low, high) => Math.max(low, Math.min(number, high));

    function readout(chart, text) {
        const status = chart?.querySelector("[data-oi-status]");
        if (!status) return;
        const next = text || status.dataset.default;
        if (status.textContent !== next) status.textContent = next;
        status.closest(".oi-caption")?.classList.toggle("is-active", Boolean(text));
    }

    function plotPosition(event, plot) {
        const rect = plot.getBoundingClientRect();
        const pixel = clamp(event.clientX - rect.left, 0, rect.width);
        return { pixel, index: Math.min(chartBuckets(plot).length - 1, Math.floor(pixel / Math.max(1, rect.width) * chartBuckets(plot).length)) };
    }

    function showBuckets(plot, first, last = first, brushing = false) {
        const buckets = chartBuckets(plot);
        const scale = 100 / buckets.length;
        plot.style.setProperty("--oi-brush-start", first * scale + "%");
        plot.style.setProperty("--oi-brush-width", (last - first + 1) * scale + "%");
        plot.classList.add("oi-plot-active");
        plot.classList.toggle("oi-plot-brushing", brushing);
        plot.setAttribute("aria-valuenow", String(last + 1));
        plot.setAttribute("aria-valuetext", buckets[last].dataset.hint);
        readout(plot.closest("[data-oi-exceptions]"), buckets[last].dataset.hint);
    }

    function clearPlot(plot) {
        plot.classList.remove("oi-plot-active", "oi-plot-brushing");
        readout(plot.closest("[data-oi-exceptions]"));
    }

    function zoom(plot, first, last) {
        const buckets = chartBuckets(plot);
        if (first < 0 || last >= buckets.length) return;
        navigate({ from: buckets[first].dataset.from, to: buckets[last].dataset.to, section: null }, true);
        clearPlot(plot);
    }

    function plotKey(event, plot) {
        if (interaction.plot !== plot) {
            interaction.plot = plot;
            interaction.bucket = 0;
        }
        const end = chartBuckets(plot).length - 1;
        switch (event.key) {
            case "ArrowLeft": case "ArrowDown": interaction.bucket = Math.max(0, interaction.bucket - 1); break;
            case "ArrowRight": case "ArrowUp": interaction.bucket = Math.min(end, interaction.bucket + 1); break;
            case "Home": interaction.bucket = 0; break;
            case "End": interaction.bucket = end; break;
            case "Enter": case " ":
                zoom(plot, interaction.bucket, interaction.bucket);
                event.preventDefault();
                return;
            case "Escape":
                navigate({ from: null, to: null, section: null }, true);
                clearPlot(plot);
                event.preventDefault();
                return;
            default: return;
        }
        showBuckets(plot, interaction.bucket);
        event.preventDefault();
    }

    function matrixKey(event, mark) {
        const matrix = mark.closest("[data-oi-matrix]");
        const marks = [...matrix.querySelectorAll("[data-oi-mark]")];
        let next;
        switch (event.key) {
            case "Home": next = marks[0]; break;
            case "End": next = marks.at(-1); break;
            case "ArrowLeft": next = marks[marks.indexOf(mark) - 1]; break;
            case "ArrowRight": next = marks[marks.indexOf(mark) + 1]; break;
            case "ArrowUp": case "ArrowDown": {
                const row = mark.closest("tr");
                const neighbor = event.key === "ArrowDown" ? row.nextElementSibling : row.previousElementSibling;
                const column = mark.closest("td").cellIndex;
                const choices = [...(neighbor?.querySelectorAll("[data-oi-mark]") ?? [])];
                next = choices.reduce((best, item) => !best || Math.abs(item.closest("td").cellIndex - column) <
                    Math.abs(best.closest("td").cellIndex - column) ? item : best, null);
                break;
            }
            default: return;
        }
        event.preventDefault();
        if (!next) return;
        mark.tabIndex = -1;
        next.tabIndex = 0;
        next.focus();
    }

    root.addEventListener("keydown", event => {
        const element = targetOf(event);
        if (element?.hasAttribute("data-oi-plot")) plotKey(event, element);
        else if (element?.hasAttribute("data-oi-mark")) matrixKey(event, element);
    }, { signal });

    root.addEventListener("focusin", event => {
        const element = targetOf(event);
        if (element?.hasAttribute("data-oi-plot")) {
            interaction.plot = element;
            interaction.bucket = 0;
            showBuckets(element, 0);
        }
    }, { signal });

    root.addEventListener("focusout", event => {
        const element = targetOf(event);
        if (element?.hasAttribute("data-oi-plot") && !interaction.drag) clearPlot(element);
    }, { signal });

    root.addEventListener("pointermove", event => {
        const element = targetOf(event);
        const plot = element?.closest("[data-oi-plot]");
        if (plot) {
            const position = plotPosition(event, plot);
            const start = interaction.drag?.start;
            interaction.plot = plot;
            interaction.bucket = position.index;
            if (start && Math.abs(start.pixel - position.pixel) > 6)
                showBuckets(plot, Math.min(start.index, position.index), Math.max(start.index, position.index), true);
            else showBuckets(plot, position.index);
        }
    }, { signal });

    root.addEventListener("pointerout", event => {
        const element = targetOf(event);
        const related = event.relatedTarget;
        const plot = element?.closest("[data-oi-plot]");
        if (plot && !plot.contains(related) && !interaction.drag && document.activeElement !== plot) clearPlot(plot);
    }, { signal });

    root.addEventListener("pointerdown", event => {
        const plot = targetOf(event)?.closest("[data-oi-plot]");
        if (!plot || event.button !== 0) return;
        plot.focus({ preventScroll: true });
        plot.setPointerCapture(event.pointerId);
        interaction.drag = { id: event.pointerId, start: plotPosition(event, plot) };
    }, { signal });

    root.addEventListener("pointerup", event => {
        const plot = targetOf(event)?.closest("[data-oi-plot]");
        if (!plot || interaction.drag?.id !== event.pointerId) return;
        const start = interaction.drag.start;
        const end = plotPosition(event, plot);
        interaction.drag = null;
        zoom(plot, Math.min(start.index, end.index), Math.max(start.index, end.index));
    }, { signal });

    root.addEventListener("lostpointercapture", event => {
        if (interaction.drag?.id !== event.pointerId) return;
        interaction.drag = null;
        const plot = targetOf(event)?.closest("[data-oi-plot]");
        if (plot) clearPlot(plot);
    }, { signal });
}
