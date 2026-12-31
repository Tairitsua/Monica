// Keep spatial focus changes local. Buttons retain native Enter and Space activation.
class PermissionAtlas extends HTMLElement {
    constructor() {
        super();
        this.addEventListener("focusin", event => {
            if (!event.target.matches(".az-token")) return;
            for (const button of this.querySelectorAll(".az-token[tabindex='0']")) button.tabIndex = -1;
            event.target.tabIndex = 0;
        });
        this.addEventListener("keydown", event => {
            if (!event.target.matches(".az-token") || event.altKey || event.ctrlKey || event.metaKey) return;
            const keys = ["ArrowRight", "ArrowLeft", "ArrowDown", "ArrowUp", "Home", "End"];
            if (!keys.includes(event.key)) return;
            event.preventDefault();
            const buttons = Array.from(this.querySelectorAll(".az-token"));
            const index = buttons.indexOf(event.target);
            const backwards = event.key === "ArrowLeft" || event.key === "ArrowUp";
            let next = buttons[(index + (backwards ? -1 : 1) + buttons.length) % buttons.length];
            if (event.key === "Home") next = buttons[0];
            else if (event.key === "End") next = buttons.at(-1);
            else if (this.hasAttribute("data-matrix") && ["ArrowUp", "ArrowDown"].includes(event.key)) {
                const row = event.target.closest(".az-matrix-row");
                const adjacent = backwards ? row.previousElementSibling : row.nextElementSibling;
                const x = event.target.getBoundingClientRect().left;
                const distance = el => Math.abs(el.getBoundingClientRect().left - x);
                next = Array.from(adjacent?.querySelectorAll(".az-token") ?? [])
                    .sort((a, b) => distance(a) - distance(b))[0];
            }
            next?.focus();
        });
    }
}
customElements.define("mo-permission-atlas", PermissionAtlas);
