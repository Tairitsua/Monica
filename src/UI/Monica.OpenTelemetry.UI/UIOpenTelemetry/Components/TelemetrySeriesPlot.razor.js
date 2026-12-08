export function observePlot(plot, callback) {
    let stopped = false;
    let lastWidth = 0;
    const resize = new ResizeObserver(([entry]) => {
        const width = Math.round(entry.contentRect.width);
        if (stopped || width === lastWidth) return;
        lastWidth = width;
        callback.invokeMethodAsync("SetPlotWidth", width).catch(() => {});
    });
    resize.observe(plot);

    const host = plot.closest(".telemetry-series-plot");
    const scrub = event => {
        const input = event.target;
        if (!input.matches('input[type=range]') || !event.shiftKey) return;
        const direction = {ArrowLeft: -1, ArrowDown: -1, ArrowRight: 1, ArrowUp: 1}[event.key];
        if (direction === undefined) return;
        event.preventDefault();
        input.valueAsNumber = Math.max(Number(input.min), Math.min(Number(input.max), input.valueAsNumber + 10 * direction));
        input.dispatchEvent(new Event("input", { bubbles: true }));
    };
    host.addEventListener("keydown", scrub);
    let lastPointerAt = -Infinity;
    const moveProbe = event => {
        if (stopped || event.pointerType !== "mouse" || event.timeStamp - lastPointerAt < 60 ||
            host.contains(document.activeElement) && document.activeElement.matches('input[type=range]')) return;
        lastPointerAt = event.timeStamp;
        const x = event.clientX - plot.querySelector("svg").getBoundingClientRect().left;
        callback.invokeMethodAsync("SetPlotProbe", x).catch(() => {});
    };
    plot.addEventListener("pointermove", moveProbe);
    return {
        disconnect() {
            stopped = true;
            resize.disconnect();
            host.removeEventListener("keydown", scrub);
            plot.removeEventListener("pointermove", moveProbe);
        }
    };
}
