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

const entryScrollOwners = new Map();

export function releaseEntryScroll(ownerId) {
    entryScrollOwners.get(ownerId)?.controller.abort();
    entryScrollOwners.delete(ownerId);
}

export function scrollElementIntoView(elementId, preferredElementId, ownerId, frame, observer) {
    const entry = document.getElementById(elementId);
    if (!entry) return;
    const scroller = entry.closest("[data-cfg-scroll]");
    const preferred = preferredElementId && document.getElementById(preferredElementId);
    const element = preferred || entry;

    if (scroller && observer) {
        releaseEntryScroll(ownerId);
        const controller = new AbortController();
        entryScrollOwners.set(ownerId, { controller });
        const options = { passive: true, signal: controller.signal };
        let lastKey = entry.dataset.cfgEntry;
        let manual = false;
        let scheduled = false;
        const track = () => { manual = true; };
        for (const event of ["wheel", "touchstart", "pointerdown", "keydown"]) {
            scroller.addEventListener(event, track, options);
        }
        scroller.addEventListener("scroll", () => {
            if (!manual || scheduled) return;
            scheduled = true;
            requestAnimationFrame(() => {
                scheduled = false;
                if (controller.signal.aborted) return;
                const cards = [...scroller.querySelectorAll("[data-cfg-entry]")];
                const end = scroller.scrollTop > 0 && scroller.scrollTop + scroller.clientHeight >= scroller.scrollHeight - 2;
                const top = scroller.getBoundingClientRect().top;
                const active = end ? cards.at(-1) : cards.find(card => card.getBoundingClientRect().bottom > top + 8);
                const key = active?.dataset.cfgEntry;
                if (!key || key === lastKey) return;
                lastKey = key;
                observer.invokeMethodAsync("OnEntryScrolled", frame, key).catch(() => {
                    if (entryScrollOwners.get(ownerId)?.controller === controller) releaseEntryScroll(ownerId);
                });
            });
        }, options);
    }

    const prefersReducedMotion = window.matchMedia?.("(prefers-reduced-motion: reduce)")?.matches ?? false;
    element.scrollIntoView({
        behavior: prefersReducedMotion ? "auto" : "smooth",
        block: scroller && !preferred ? "start" : "center",
        inline: "nearest"
    });
}
