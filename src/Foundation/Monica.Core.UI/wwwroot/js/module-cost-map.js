import { onDetach } from "../../Monica.UI.Primitives/element-lifetime.js";
import { rovingIndex } from "../../Monica.UI.Console/js/roving-index.js";

export function mount(canvas, receiver) {
    if (!canvas?.isConnected) return;
    const controller = new AbortController();
    const { signal } = controller;
    let frame;
    const resize = new ResizeObserver(([entry]) => {
        cancelAnimationFrame(frame);
        frame = requestAnimationFrame(() => {
            if (!canvas.isConnected || signal.aborted) return;
            const { width, height } = entry.contentRect;
            receiver.invokeMethodAsync("Resize", Math.round(width), Math.round(height))
                .catch(() => controller.abort());
        });
    });
    signal.addEventListener("abort", () => {
        cancelAnimationFrame(frame);
        resize.disconnect();
    }, { once: true });
    onDetach(canvas, () => controller.abort());
    resize.observe(canvas);
    canvas.addEventListener("keydown", event => {
        const tiles = Array.from(canvas.querySelectorAll("a.ms-cell"));
        const target = rovingIndex(event.key, tiles.indexOf(event.target), tiles.length);
        if (target < 0) return;
        event.preventDefault();
        tiles[target].focus();
    }, { signal });
}
