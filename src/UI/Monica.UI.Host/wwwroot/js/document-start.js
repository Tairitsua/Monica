// Module scripts register the recovery handler before DOMContentLoaded. Give only the
// interactive router ownership of history, including a traversal during startup.
document.addEventListener("DOMContentLoaded", async () => {
    try {
        await MoHost.prepareModules();
        await Blazor.start({
            ssr: { disableDomPreservation: true },
            circuit: { reconnectionHandler: MoHost.reconnectionHandler }
        });
    } catch (error) {
        // A required module or Blazor itself failed to load. The static document can still offer a retry.
        const panel = document.getElementById("blazor-error-ui");
        panel.style.display = "block";
        if (!globalThis.MoHost) {
            panel.querySelector(".dismiss").addEventListener("click", () => panel.style.display = "none");
            panel.querySelector("[data-reload]").addEventListener("click", () => location.reload());
        }
        console.error(error);
    }
}, { once: true });

document.currentScript.removeAttribute("data-mo-pending-start");
