function moveBetweenLanes(event) {
    const lane = event.target.closest("[data-memory-lane]");
    const group = lane?.closest("[data-memory-lanes]");
    if (!group || event.altKey || event.ctrlKey || event.metaKey) return;

    const lanes = Array.from(group.querySelectorAll("[data-memory-lane]"));
    const current = lanes.indexOf(lane);
    let next;
    switch (event.key) {
        case "ArrowUp": next = (current + lanes.length - 1) % lanes.length; break;
        case "ArrowDown": next = (current + 1) % lanes.length; break;
        case "Home": next = 0; break;
        case "End": next = lanes.length - 1; break;
        default: return;
    }

    event.preventDefault();
    lanes[next].focus();
}

class MemoryAnalysisWorkbench extends HTMLElement {
    connectedCallback() {
        this.addEventListener("keydown", moveBetweenLanes);
    }

    disconnectedCallback() {
        this.removeEventListener("keydown", moveBetweenLanes);
    }
}

customElements.define("monica-memory-workbench", MemoryAnalysisWorkbench);
