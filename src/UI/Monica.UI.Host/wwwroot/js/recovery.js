import { hasDraft, reloadDocument } from "./drafts.js";
import { prepareModules, resolveModule } from "./document-modules.js";
import { positionRecovery } from "./recovery-position.js";
import { findMissedLocation, focusDeniedHeading } from "./document-navigation.js";

const panel = document.getElementById("components-reconnect-modal");
const retry = panel.querySelector("[data-retry]");
const attempt = panel.querySelector("[data-attempt]");
const errorPanel = document.getElementById("blazor-error-ui");
let recovery;

for (const button of document.querySelectorAll(".mo-host-recovery [data-reload]")) {
    button.addEventListener("click", reloadDocument);
}

// Blazor toggles the static error panel directly, including while an editor is modal.
new MutationObserver(() => positionRecovery(errorPanel, errorPanel.style.display === "block"))
    .observe(errorPanel, { attributeFilter: ["style"] });
errorPanel.querySelector(".dismiss").addEventListener("click", () => errorPanel.style.display = "none");

// This module runs after the parser-blocking startup script has had a chance to register.
if (document.querySelector("script[data-mo-pending-start]")) {
    errorPanel.style.display = "block";
}

function show(state, currentAttempt) {
    attempt.hidden = !currentAttempt;
    if (currentAttempt) attempt.textContent = attempt.dataset.attempt.replace("{0}", currentAttempt);
    panel.dataset.connection = state;
    positionRecovery(panel, state !== "hide");
}

panel.addEventListener("components-reconnect-state-changed", event => show(event.detail.state, event.detail.currentAttempt));

function notifyEditors(state) {
    for (const editor of document.querySelectorAll("[data-mo-draft]")) {
        editor.dispatchEvent(new CustomEvent("mo-draft-connection", { detail: state }));
    }
}

async function restore(resumeOnly) {
    if (!resumeOnly && await Blazor.reconnect()) return;

    // An expired circuit can resume as a different instance with only the last server snapshot.
    // Check after reconnect: the user may have started typing while the network was down.
    if (hasDraft()) {
        notifyEditors("expired");
        show("rejected");
        return;
    }

    // Prevent a first edit in the gap between accepting a new circuit and replacing its old DOM.
    const regions = document.querySelectorAll("[data-mo-draft]:not([inert])");
    for (const region of regions) region.inert = true;
    try {
        if (!await Blazor.resumeCircuit()) show("rejected");
    } catch {
        show("resume-failed");
    } finally {
        for (const region of regions) region.inert = false;
    }
}

function schedule(session, attempt) {
    const { maxRetries, retryIntervalMilliseconds: interval } = session.options;
    const delay = typeof interval === "function" ? interval(attempt, maxRetries) : interval;
    if (attempt >= maxRetries || delay == null) {
        show("failed");
        return;
    }
    show("retrying", attempt + 1);
    session.timer = setTimeout(async () => {
        try {
            await restore(false);
        } catch {
            if (session === recovery) schedule(session, attempt + 1);
        }
    }, delay);
}

const reconnectionHandler = {
    onConnectionDown(options, error, paused, remote) {
        if (recovery) return;
        if (paused || !document.querySelector("[data-mo-draft]")) {
            Blazor.defaultReconnectionHandler.onConnectionDown(options, error, paused, remote);
            return;
        }
        recovery = { options };
        notifyEditors("offline");
        schedule(recovery, 0);
    },
    onConnectionUp() {
        if (recovery) {
            clearTimeout(recovery.timer);
            recovery = undefined;
            show("hide");
            notifyEditors("restored");
        } else {
            Blazor.defaultReconnectionHandler.onConnectionUp();
        }
    }
};

retry.addEventListener("click", async () => {
    retry.disabled = true;
    try {
        await restore(panel.dataset.connection === "paused");
    } catch {
        show("failed");
    } finally {
        retry.disabled = false;
    }
});

globalThis.MoHost = { findMissedLocation, focusDeniedHeading, reconnectionHandler, prepareModules, module: resolveModule };
