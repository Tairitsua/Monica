export function downloadText(fileName, contentType, content) {
    const blob = new Blob([content ?? ""], { type: contentType || "text/plain;charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement("a");
    anchor.href = url;
    anchor.download = fileName || "download.txt";
    anchor.rel = "noopener";
    anchor.style.display = "none";
    document.body.appendChild(anchor);
    anchor.click();
    anchor.remove();
    URL.revokeObjectURL(url);
}

export function scrollElementIntoView(elementId) {
    const element = document.getElementById(elementId);
    if (!element) {
        return;
    }

    const scroller = element.closest("[data-cfg-scroll]");
    if (scroller && !scroller.dataset.scrollSpy) {
        scroller.dataset.scrollSpy = "true";
        const updateRail = () => {
            const top = scroller.getBoundingClientRect().top;
            const cards = [...scroller.querySelectorAll("[data-cfg-entry]")];
            const active = cards.find(card => card.getBoundingClientRect().bottom > top + 8);
            if (!active) return;
            for (const anchor of scroller.closest(".mud-dialog")?.querySelectorAll("[data-cfg-anchor]") ?? []) {
                anchor.setAttribute("aria-current", String(anchor.dataset.cfgAnchor === active.dataset.cfgEntry));
            }
        };
        scroller.addEventListener("scroll", updateRail, { passive: true });
        updateRail();
    }
    const prefersReducedMotion = window.matchMedia?.("(prefers-reduced-motion: reduce)")?.matches ?? false;
    element.scrollIntoView({
        behavior: prefersReducedMotion ? "auto" : "smooth",
        block: "center",
        inline: "nearest"
    });
}
