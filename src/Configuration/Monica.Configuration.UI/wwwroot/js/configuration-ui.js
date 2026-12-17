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
const catalogShortcutOwners = new Map();

export function releaseCatalogSlashShortcut(ownerId) {
    catalogShortcutOwners.get(ownerId)?.abort();
    catalogShortcutOwners.delete(ownerId);
}

export function registerCatalogSlashShortcut(ownerId, inputElement, results) {
    releaseCatalogSlashShortcut(ownerId);
    const controller = new AbortController();
    catalogShortcutOwners.set(ownerId, controller);
    const options = { signal: controller.signal };

    document.addEventListener("keydown", event => {
        if (event.key !== "/" || event.ctrlKey || event.altKey || event.metaKey || event.shiftKey ||
            event.defaultPrevented || !inputElement.isConnected) return;
        const active = document.activeElement;
        if (active?.matches("input, textarea, select") || active?.isContentEditable ||
            document.querySelector('dialog[open], [aria-modal="true"]')) return;
        event.preventDefault();
        inputElement.focus({ preventScroll: true });
        inputElement.select();
    }, options);

    // Keep keyboard movement local. Activate only a choice rendered for the current search.
    let cursor;
    let pending = [];
    const reset = () => {
        cursor?.removeAttribute("data-cfg-current");
        cursor = null;
        pending = [];
    };
    const move = key => {
        const choices = Array.from(results.querySelectorAll("button[data-cfg-choice]:enabled, a[data-cfg-choice][href]"));
        if (!choices.length) return;
        const index = choices.indexOf(cursor);
        if (key === "Enter") {
            choices[Math.max(index, 0)].click();
            return;
        }
        cursor?.removeAttribute("data-cfg-current");
        const next = key === "ArrowDown" ? (index + 1) % choices.length
            : index <= 0 ? choices.length - 1 : index - 1;
        cursor = choices[next];
        cursor.setAttribute("data-cfg-current", "");
        scrollCatalogElementIntoView(results, "[data-cfg-current]");
    };
    const query = () => inputElement.value.trim() ? inputElement.value : "";
    // A return to the same text can match old results while another URL is still in flight.
    const ready = () => results.dataset.cfgQuery === query()
        && (new URL(location.href).searchParams.get("q") ?? "") === query();
    const observer = new MutationObserver(() => {
        if (!ready()) return;
        const commands = pending;
        reset();
        for (const key of commands) move(key);
    });
    observer.observe(results, { attributes: true, attributeFilter: ["data-cfg-query"] });
    controller.signal.addEventListener("abort", () => observer.disconnect(), { once: true });

    inputElement.addEventListener("input", reset, options);
    inputElement.addEventListener("blur", () => { pending = []; }, options);
    inputElement.addEventListener("keydown", event => {
        if (event.isComposing || event.defaultPrevented ||
            !["ArrowUp", "ArrowDown", "Enter", "Escape"].includes(event.key)) return;
        event.preventDefault();
        if (event.key === "Escape") {
            reset();
            inputElement.value = "";
        } else if (ready()) {
            move(event.key);
            return;
        } else {
            pending.push(event.key);
        }
        inputElement.dispatchEvent(new Event("change", { bubbles: true }));
    }, options);

    inputElement.closest(".configuration-catalog-heading")?.addEventListener("click", event => {
        if (event.target.closest("[data-cfg-clear], mo-query-search button")) {
            reset();
            inputElement.focus({ preventScroll: true });
        }
    }, options);
}

export function scrollCatalogElementIntoView(scrollContainer, selector) {
    const item = scrollContainer.querySelector(selector);
    if (!item) return;
    const bounds = scrollContainer.getBoundingClientRect();
    const itemBounds = item.getBoundingClientRect();
    const top = bounds.top + 40;
    if (itemBounds.top < top) scrollContainer.scrollTop += itemBounds.top - top;
    else if (itemBounds.bottom > bounds.bottom - 8) scrollContainer.scrollTop += itemBounds.bottom - bounds.bottom + 8;
}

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
