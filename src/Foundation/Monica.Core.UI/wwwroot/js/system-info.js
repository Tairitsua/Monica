// Native ranges still support drag, touch and keyboard inspection without hover enhancement.
export function bindLifeline(root) {
    if (!root.isConnected) return;

    let pending;
    root.addEventListener("pointermove", event => {
        const input = event.target;
        if (input.type !== "range" || event.pointerType !== "mouse" || event.buttons) return;
        const x = event.clientX;
        cancelAnimationFrame(pending);
        pending = requestAnimationFrame(() => {
            if (!input.isConnected || !input.matches(":hover")) return;
            const bounds = input.getBoundingClientRect();
            const position = Math.round(1000 * (x - bounds.left) / bounds.width);
            if (position === input.valueAsNumber && input.dataset.active) return;
            input.valueAsNumber = position;
            input.dispatchEvent(new Event("input", { bubbles: true }));
        });
    });

    root.addEventListener("keydown", event => {
        const input = event.target;
        if (input.type !== "range") return;
        if (event.key === "Escape") {
            input.blur();
            return;
        }
        if (event.key !== "ArrowLeft" && event.key !== "ArrowRight") return;
        event.preventDefault();
        input.valueAsNumber += (event.key === "ArrowRight" ? 1 : -1) * (event.shiftKey ? 100 : 20);
        input.dispatchEvent(new Event("input", { bubbles: true }));
    });
}
