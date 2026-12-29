// The button click owns selection in Blazor. Keep navigation and horizontal scrolling in the document.
customElements.define("mo-configuration-ruler", class extends HTMLElement {
    #target;
    #observer = new MutationObserver(() => this.#sync());

    connectedCallback() {
        this.addEventListener("keydown", this.#move);
        this.#observer.observe(this, { childList: true, subtree: true, attributeFilter: ["class"] });
        this.#sync();
    }

    disconnectedCallback() {
        this.#observer.disconnect();
        this.removeEventListener("keydown", this.#move);
        this.#target = null;
    }

    #sync() {
        const target = this.querySelector("button.is-target");
        if (target && target !== this.#target) this.#align(target);
        this.#target = target;
    }

    #align(button) {
        const track = this.getBoundingClientRect();
        const tick = button.getBoundingClientRect();
        if (tick.right > track.right - 4) this.scrollLeft += tick.right - track.right + 4;
        else if (tick.left < track.left + 4) this.scrollLeft += tick.left - track.left - 4;
    }

    #move = event => {
        if (event.isComposing || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
        const buttons = Array.from(this.querySelectorAll("button"));
        const index = buttons.indexOf(event.target);
        if (index < 0) return;
        let next;
        switch (event.key) {
            case "Home": next = buttons[0]; break;
            case "End": next = buttons.at(-1); break;
            case "ArrowLeft": next = buttons[index - 1]; break;
            case "ArrowRight": next = buttons[index + 1]; break;
            default: return;
        }
        event.preventDefault();
        if (!next || next === event.target) return;
        next.focus({ preventScroll: true });
        this.#align(next);
        next.click();
    };
});
