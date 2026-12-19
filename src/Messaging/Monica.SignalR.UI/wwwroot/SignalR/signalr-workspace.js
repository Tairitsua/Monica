import { rovingIndex } from "../../Monica.UI.Console/js/roving-index.js";

// The browser session imports this definition before the first method list is rendered.
// The listener belongs to the element and needs no server round trip on mount or removal.
globalThis.customElements?.define("mo-signalr-keyboard", class extends HTMLElement {
    constructor() {
        super();
        this.addEventListener("keydown", navigate);
    }
});

function navigate(event) {
    if (event.isComposing || event.defaultPrevented || event.altKey || event.ctrlKey || event.metaKey) return;
    if (event.target.id === "sr-qs-msg" && event.key === "Enter" && !event.shiftKey) {
        event.preventDefault();
        return;
    }
    const target = event.target.closest(this.dataset.moTargets);
    if (!target) return;
    const choices = [...this.querySelectorAll(this.dataset.moTargets)].filter(element => !element.disabled);
    const index = choices.indexOf(target);
    if (index < 0) return;
    const next = rovingIndex(event.key, index, choices.length);
    if (next < 0) return;
    event.preventDefault();
    choices[next].focus();
}
