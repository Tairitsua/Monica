const stageKeys = new Set(["ArrowRight", "ArrowDown", "ArrowLeft", "ArrowUp", "Home", "End", "Escape"]);

export function enableKeyboard(trace) {
    if (!trace?.isConnected) return;
    trace.addEventListener("keydown", event => {
        if (event.target.closest("button[data-ut-stage]") && stageKeys.has(event.key)) {
            event.preventDefault();
        }
    });
}

export function revealEvidence(trace, stage) {
    if (!trace?.isConnected) return;
    const behavior = matchMedia("(prefers-reduced-motion: reduce)").matches ? "instant" : "smooth";
    document.getElementById("ut-evidence-" + stage)?.scrollIntoView({ block: "nearest", behavior });
}
