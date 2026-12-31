import assert from "node:assert/strict";
import test from "node:test";
import { mount } from "../../../../src/Foundation/Monica.Core.UI/wwwroot/js/module-timeline-brush.js";

function timeline(t) {
    let onMutation;
    let disconnected = false;
    const original = globalThis.MutationObserver;
    globalThis.MutationObserver = class {
        constructor(callback) { onMutation = callback; }
        observe() {}
        disconnect() { disconnected = true; }
    };
    t.after(() => {
        if (original === undefined) delete globalThis.MutationObserver;
        else globalThis.MutationObserver = original;
    });

    const changes = [];
    const input = new EventTarget();
    input.addEventListener("change", () => changes.push(input.value));
    const brush = { hidden: true, style: {} };
    const upper = Object.assign(new EventTarget(), {
        dataset: { extent: "200" },
        querySelector: selector => selector === "input" ? input : brush,
        getBoundingClientRect: () => ({ left: 100, width: 400 }),
        closest: () => null,
        hasPointerCapture(id) { return this.capture === id; },
        setPointerCapture(id) { this.capture = id; },
        releasePointerCapture() { this.capture = null; }
    });
    const root = Object.assign(new EventTarget(), { isConnected: true, querySelector: () => upper });
    mount(root);
    function fire(type, clientX, pointerId = 1) {
        return upper.dispatchEvent(Object.assign(new Event(type, { cancelable: true }), {
            button: 0, isPrimary: true, pointerId, clientX, detail: 1
        }));
    }
    function detach() {
        root.isConnected = false;
        onMutation();
        assert.ok(disconnected);
    }
    return { changes, fire, brush, upper, detach };
}

test("reverse brushing clamps to the full clock and consumes only the drag's click", t => {
    const { changes, fire, brush, upper } = timeline(t);
    fire("pointerdown", 400);
    fire("pointermove", 200);
    assert.equal(brush.style.left, "25%");
    assert.equal(brush.style.width, "50%");
    assert.equal(upper.capture, 1);
    fire("pointerup", 50);
    assert.deepEqual(changes, ["0,150"]);
    assert.ok(brush.hidden);
    assert.equal(upper.capture, null);
    assert.equal(fire("click", 50), false);
    fire("pointerdown", 150);
    fire("pointerup", 153);
    assert.equal(fire("click", 153), true);
    assert.deepEqual(changes, ["0,150"]);
});

test("cancellation, a changed clock, and a detached root cannot commit stale gestures", t => {
    const { changes, fire, upper, detach } = timeline(t);
    fire("pointerdown", 200);
    fire("pointerup", 400, 2);
    fire("pointercancel", 300);
    fire("pointerup", 350);
    fire("pointerdown", 200);
    upper.dataset.extent = "400";
    fire("pointerup", 450);
    fire("pointerdown", 100);
    fire("pointermove", 300);
    detach();
    assert.equal(upper.capture, null);
    fire("pointerup", 450);
    fire("pointerdown", 100);
    fire("pointerup", 300);
    assert.deepEqual(changes, []);
});
