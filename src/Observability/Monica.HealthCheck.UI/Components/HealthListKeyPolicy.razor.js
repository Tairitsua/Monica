import { onDetach } from "../../Monica.UI.Primitives/element-lifetime.js";

// Both instruments use a single tab stop. Arrow navigation selects a timing row immediately,
// while role links only open their evidence sheet on activation.
export function attach(id) {
    const group = document.getElementById(id);
    if (!group) return;

    const selector = "[data-health-item]";
    const controller = new AbortController();
    const { signal } = controller;
    let items, active;

    function sync() {
        items = Array.from(group.querySelectorAll(selector));
        active = items.find(item => item === document.activeElement)
            ?? items.find(item => item.getAttribute("aria-pressed") === "true")
            ?? items.find(item => item.dataset.healthItem === active?.dataset.healthItem)
            ?? items[0];
        for (const item of items) item.tabIndex = item === active ? 0 : -1;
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
            default: return;
        }
        event.preventDefault();
        const target = items[next];
        target.focus();
        if (target instanceof HTMLButtonElement) target.click();
    }, { signal });

    group.addEventListener("focusin", event => {
        const item = event.target.closest(selector);
        if (!item || active === item) return;
        if (active) active.tabIndex = -1;
        active = item;
        item.tabIndex = 0;
    }, { signal });

    const updates = new MutationObserver(sync);
    updates.observe(group, { subtree: true, childList: true, attributeFilter: ["data-health-item", "aria-pressed"] });
    onDetach(group, () => {
        controller.abort();
        updates.disconnect();
    });
    sync();
}
