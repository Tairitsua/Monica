class GitChart extends HTMLElement {
    connectedCallback() {
        this.lifetime = new AbortController();
        const signal = this.lifetime.signal;
        this.addEventListener("pointermove", event => this.onPointer(event), { signal });
        this.addEventListener("pointerleave", () => this.reset(), { signal });
        this.addEventListener("keydown", event => this.onKey(event), { signal });
        this.addEventListener("focusout", event => {
            if (!this.contains(event.relatedTarget)) this.reset();
        }, { signal });
    }

    disconnectedCallback() {
        this.lifetime?.abort();
    }

    caption(text) {
        const output = this.querySelector("[data-readout]");
        if (!output) return;
        const caption = text || output.dataset.hint;
        if (output.textContent !== caption) output.textContent = caption;
        output.classList.toggle("git-active-caption", Boolean(text));
    }

    reset() {
        this.active?.classList.remove("git-plot-active");
        this.active = null;
        this.track?.style.removeProperty("--git-cursor");
        this.track = null;
        this.caption();
    }
}

class GitTimeline extends GitChart {
    connectedCallback() {
        super.connectedCallback();
        this.addEventListener("click", event => {
            const track = event.target.closest("[data-track]");
            if (track && this.track === track && this.active && !event.target.closest("a"))
                this.active.click();
        }, { signal: this.lifetime.signal });
    }

    setPoint(track, mark, position) {
        this.active?.classList.remove("git-plot-active");
        this.track?.style.removeProperty("--git-cursor");
        this.active = mark;
        this.track = track;
        track.style.setProperty("--git-cursor", position + "%");
        mark?.classList.add("git-plot-active");
        if (mark) {
            this.caption(mark.dataset.caption);
            return;
        }
        const timestamp = Number(this.dataset.start) + (Number(this.dataset.end) - Number(this.dataset.start)) * position / 100;
        const clock = new Intl.DateTimeFormat(this.dataset.language, {
            hour: "2-digit", minute: "2-digit", hourCycle: "h23", timeZone: this.dataset.zone
        });
        this.caption(this.dataset.empty.replace(/\{([01])\}/g, (_, index) =>
            index === "0" ? clock.format(timestamp) : track.dataset.repository));
    }

    onPointer(event) {
        const track = event.target.closest("[data-track]");
        if (!track) {
            if (this.track) this.reset();
            return;
        }
        const rect = track.getBoundingClientRect();
        const position = Math.max(0, Math.min(100, 100 * (event.clientX - rect.left) / rect.width));
        const marks = [...track.querySelectorAll("[data-mark]")];
        const nearest = marks.reduce((current, item) => !current ||
            Math.abs(Number(item.dataset.x) - position) <= Math.abs(Number(current.dataset.x) - position) ? item : current, null);
        const hit = event.target.closest("[data-mark]") ??
            (nearest && Math.abs(Number(nearest.dataset.x) - position) * rect.width / 100 <= 12 ? nearest : null);
        this.setPoint(track, hit, hit ? Number(hit.dataset.x) : position);
    }

    onKey(event) {
        const track = event.target.closest("[data-track]");
        if (!track) return;
        if (event.key === "Escape") {
            this.reset();
            return;
        }
        if (event.key === "ArrowDown" || event.key === "ArrowUp") {
            const tracks = [...this.querySelectorAll("[data-track]")];
            const next = tracks[tracks.indexOf(track) + (event.key === "ArrowDown" ? 1 : -1)];
            event.preventDefault();
            this.reset();
            next?.focus();
            return;
        }
        if (event.key === "Enter" || event.key === " ") {
            if (this.active && this.track === track) {
                event.preventDefault();
                this.active.click();
            }
            return;
        }
        if (event.key !== "ArrowLeft" && event.key !== "ArrowRight") return;
        event.preventDefault();
        const marks = [...track.querySelectorAll("[data-mark]")];
        if (!marks.length) {
            this.setPoint(track, null, 100);
            return;
        }
        const direction = event.key === "ArrowLeft" ? -1 : 1;
        const current = this.active && this.track === track ? marks.indexOf(this.active) : direction === -1 ? marks.length : -1;
        const mark = marks[Math.max(0, Math.min(marks.length - 1, current + direction))];
        this.setPoint(track, mark, Number(mark.dataset.x));
    }
}

class GitHours extends GitChart {
    connectedCallback() {
        super.connectedCallback();
        const signal = this.lifetime.signal;
        queueMicrotask(() => {
            if (signal.aborted) return;
            const plot = this.querySelector("[data-hour-plot]");
            if (!plot) return;
            const placeTicks = () => this.placeTicks(plot);
            const resize = new ResizeObserver(placeTicks);
            const changes = new MutationObserver(placeTicks);
            resize.observe(plot);
            changes.observe(plot, { childList: true });
            signal.addEventListener("abort", () => {
                resize.disconnect();
                changes.disconnect();
            }, { once: true });
        });
    }

    placeTicks(plot) {
        const ticks = [...plot.querySelectorAll("[data-hour-tick]")];
        if (!ticks.length) return;
        const width = plot.clientWidth;
        const slotWidth = width / ticks.length;
        const stride = Math.max(2, Math.ceil(56 / Math.max(1, slotWidth)));
        const position = index => Math.min(width - 22, Math.max(18, (index + 0.5) * slotWidth));
        const last = ticks.length - 1;
        const lastPosition = position(last);
        for (const [index, tick] of ticks.entries()) {
            const left = position(index);
            const spaced = index % stride === 0 && lastPosition - left >= 48;
            tick.hidden = width < 40 || (index !== last && !spaced);
            if (!tick.hidden) tick.style.setProperty("--git-hour-tick-offset", (left - (index + 0.5) * slotWidth) + "px");
        }
    }

    onPointer(event) {
        const hour = event.target.closest("[data-hour]");
        this.caption(hour?.dataset.caption);
    }

    onKey(event) {
        const hour = event.target.closest("[data-hour]");
        if (!hour) return;
        if (event.key === "Escape") {
            this.reset();
            return;
        }
        if (event.key !== "ArrowLeft" && event.key !== "ArrowRight") return;
        event.preventDefault();
        const slots = [...this.querySelectorAll("[data-hour]")];
        const current = slots.indexOf(hour);
        const next = slots[Math.max(0, Math.min(slots.length - 1, current + (event.key === "ArrowRight" ? 1 : -1)))];
        hour.tabIndex = -1;
        next.tabIndex = 0;
        next.focus();
        this.caption(next.dataset.caption);
    }
}

customElements.define("mo-git-timeline", GitTimeline);
customElements.define("mo-git-hours", GitHours);

export function resetEvidenceBody(body) {
    if (!body?.isConnected) return;
    body.closest(".mo-side-sheet-body")?.scrollTo({ top: 0 });
    body.closest(".mo-side-sheet")?.querySelector(".mo-side-sheet-close")?.focus({ preventScroll: true });
}
