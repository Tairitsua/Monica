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
    if (!["ArrowDown", "ArrowUp", "ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
    const choices = [...this.querySelectorAll(this.dataset.moTargets)].filter(element => !element.disabled);
    const index = choices.indexOf(event.target.closest(this.dataset.moTargets));
    if (index < 0) return;
    const next = event.key === "Home" ? 0 : event.key === "End" ? choices.length - 1
        : Math.max(0, Math.min(choices.length - 1, index + (["ArrowDown", "ArrowRight"].includes(event.key) ? 1 : -1)));
    event.preventDefault();
    choices[next]?.focus();
}
