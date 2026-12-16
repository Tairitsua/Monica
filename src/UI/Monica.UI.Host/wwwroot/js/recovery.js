import "./drafts.js";
import { findMissedLocation } from "./document-navigation.js";

globalThis.MoHost = { findMissedLocation };

const panel = document.getElementById("components-reconnect-modal");
const retry = panel.querySelector("[data-retry]");

for (const button of document.querySelectorAll(".mo-host-recovery [data-reload]")) {
    button.addEventListener("click", () => location.reload());
}

function show(state) {
    panel.dataset.connection = state;
}

panel.addEventListener("components-reconnect-state-changed", event => {
    show(event.detail.state);
});

retry.addEventListener("click", async () => {
    const resume = panel.dataset.connection === "paused";
    retry.disabled = true;
    try {
        const restored = await (resume ? Blazor.resumeCircuit() : Blazor.reconnect());
        // Never reload a rejected circuit over local edits. The old DOM stays available for copying.
        show(restored ? "hide" : "rejected");
    } catch {
        show(resume ? "paused" : "failed");
    } finally {
        retry.disabled = false;
    }
});
