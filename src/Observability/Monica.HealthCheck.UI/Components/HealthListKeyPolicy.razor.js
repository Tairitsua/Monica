import { onDetach } from "../../Monica.UI.Primitives/element-lifetime.js";

// Keyboard focus and the SVG's transient caption stay in the document. Activating a link
// follows the same URL as the directory, including any committed filters.
export function attach(id) {
    const group = document.getElementById(id);
    if (!group) return;

    const selector = "[data-health-item]";
    const controller = new AbortController();
    const { signal } = controller;
    const caption = group.querySelector("[data-health-caption]");
    let items, active;

    function sync() {
        items = Array.from(group.querySelectorAll(selector));
        active = items.find(item => item === document.activeElement)
            ?? items.find(item => item.getAttribute("aria-pressed") === "true")
            ?? items.find(item => item.dataset.healthItem === active?.dataset.healthItem)
            ?? items[0];
        for (const item of items) item.tabIndex = item === active ? 0 : -1;
        preview(group.querySelector(selector + ":hover") ?? group.querySelector(selector + ":focus"));
    }

    function preview(item) {
        if (!caption) return;
        caption.hidden = !item;
        if (item) {
            caption.querySelector("b").textContent = item.dataset.healthItem;
            caption.querySelector("small").textContent = item.dataset.state;
        }
    }

    group.addEventListener("keydown", event => {
        if (event.isComposing || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
        const index = items.indexOf(event.target.closest(selector));
        if (index < 0) return;
        let next;
        switch (event.key) {
            case "Home": next = 0; break;
            case "End": next = items.length - 1; break;
            case "ArrowRight":
            case "ArrowDown": next = (index + 1) % items.length; break;
            case "ArrowLeft":
            case "ArrowUp": next = (index + items.length - 1) % items.length; break;
            case "Escape": preview(null); return;
            default: return;
        }
        event.preventDefault();
        items[next].focus();
    }, { signal });

    group.addEventListener("focusin", event => {
        const item = event.target.closest(selector);
        if (!item) return;
        if (active !== item) {
            if (active) active.tabIndex = -1;
            active = item;
            item.tabIndex = 0;
        }
        preview(item);
    }, { signal });
    if (caption) {
        group.addEventListener("focusout", () => preview(null), { signal });
        group.addEventListener("pointerover", event => preview(event.target.closest(selector)), { signal });
        group.addEventListener("pointerleave", () => preview(group.querySelector(selector + ":focus")), { signal });
    }

    const updates = new MutationObserver(sync);
    updates.observe(group.querySelector("[data-health-list]") ?? group, {
        subtree: true, childList: true, attributeFilter: ["data-health-item", "data-state", "aria-pressed"]
    });
    onDetach(group, () => {
        controller.abort();
        updates.disconnect();
    });
    sync();
}
