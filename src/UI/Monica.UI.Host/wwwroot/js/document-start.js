// Module scripts register the recovery handler before DOMContentLoaded. Give only the
// interactive router ownership of history, including a traversal during startup.
document.addEventListener("DOMContentLoaded", () => {
    Blazor.start({
        ssr: { disableDomPreservation: true },
        circuit: { reconnectionHandler: MoHost.reconnectionHandler }
    });
}, { once: true });
