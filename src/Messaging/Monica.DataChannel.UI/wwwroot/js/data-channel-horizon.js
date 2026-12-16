import { bind } from "../../Monica.UI.Primitives/binding.js";

export function bindHorizonKeys(root) {
    if (!root?.isConnected) return;
    root.addEventListener("keydown", event => {
        const lane = event.target.closest(".dc-eh-lane");
        if (!lane || !["ArrowDown", "ArrowUp", "Home", "End"].includes(event.key)) return;
        const lanes = [...root.querySelectorAll(".dc-eh-lane")];
        const index = lanes.indexOf(lane);
        const next = {
            ArrowDown: Math.min(lanes.length - 1, index + 1),
            ArrowUp: Math.max(0, index - 1),
            Home: 0,
            End: lanes.length - 1
        }[event.key];
        event.preventDefault();
        lanes[next]?.focus();
    });
}

export function bindMap(root) {
    if (!root?.isConnected) return;
    root.addEventListener("keydown", event => {
        const label = event.target.closest(".dk-label");
        if (!label || !["ArrowDown", "ArrowUp", "Home", "End"].includes(event.key)) return;
        const labels = [...root.querySelectorAll(".dk-label")];
        const index = labels.indexOf(label);
        const next = { ArrowDown: index + 1, ArrowUp: index - 1, Home: 0, End: labels.length - 1 }[event.key];
        event.preventDefault();
        const choice = labels[(next + labels.length) % labels.length];
        choice.focus();
        choice.click();
    });
    const highlight = (event, enabled) => {
        const target = event.target.closest("[data-step], [data-route]");
        if (!target || target.contains(event.relatedTarget)) return;
        const attribute = target.hasAttribute("data-step") ? "data-step" : "data-route";
        const flag = attribute === "data-step" ? "data-highlight" : "data-hover";
        for (const element of root.querySelectorAll("[" + attribute + "]")) {
            if (element.getAttribute(attribute) === target.getAttribute(attribute)) element.toggleAttribute(flag, enabled);
        }
    };
    for (const type of ["pointerover", "focusin"]) root.addEventListener(type, event => highlight(event, true));
    for (const type of ["pointerout", "focusout"]) root.addEventListener(type, event => highlight(event, false));
}

export function observeTimeline(id, receiver) {
    bind(id, (root, signal) => {
        let previous = 30;
        const observer = new ResizeObserver(([entry]) => {
            if (signal.aborted || !root.isConnected) return;
            const width = entry.contentRect.width;
            const bins = width < 480 ? 10 : width < 1080 ? 20 : 30;
            if (previous === bins) return;
            previous = bins;
            receiver.invokeMethodAsync("Resize", bins).catch(error => {
                if (!signal.aborted) throw error;
            });
        });
        signal.addEventListener("abort", () => observer.disconnect(), { once: true });
        observer.observe(root);
        root.addEventListener("keydown", event => {
            if (event.target.closest(".dk-event") && ["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) {
                event.preventDefault();
            }
        }, { signal });
    });
}

export function focusSelection(id) {
    document.getElementById(id)?.querySelector('.dk-event[aria-pressed="true"]')?.focus();
}
