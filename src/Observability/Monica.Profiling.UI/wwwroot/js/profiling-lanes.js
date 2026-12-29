function moveBetweenLanes(event) {
    const lane = event.target.closest("[data-lane]");
    const group = lane?.closest("[data-lanes]");
    if (!group || event.altKey || event.ctrlKey || event.metaKey) return;

    const lanes = Array.from(group.querySelectorAll("[data-lane]"));
    const current = lanes.indexOf(lane);
    const wrap = group.dataset.lanes === "wrap";
    let next;
    const horizontal = group.dataset.axis === "horizontal";
    switch (event.key) {
        case "ArrowLeft": if (!horizontal) return; next = current > 0 ? current - 1 : lanes.length - 1; break;
        case "ArrowRight": if (!horizontal) return; next = (current + 1) % lanes.length; break;
        case "ArrowUp": if (horizontal) return; next = current > 0 ? current - 1 : wrap ? lanes.length - 1 : 0; break;
        case "ArrowDown": if (horizontal) return; next = current < lanes.length - 1 ? current + 1 : wrap ? 0 : current; break;
        case "Home": next = 0; break;
        case "End": next = lanes.length - 1; break;
        default: return;
    }

    event.preventDefault();
    lanes[next].focus();
}

class ProfilingWorkbench extends HTMLElement {
    connectedCallback() {
        this.addEventListener("keydown", moveBetweenLanes);
    }

    disconnectedCallback() {
        this.removeEventListener("keydown", moveBetweenLanes);
    }
}

customElements.define("monica-profiling-workbench", ProfilingWorkbench);
