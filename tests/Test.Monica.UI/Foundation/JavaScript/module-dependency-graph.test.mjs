import assert from "node:assert/strict";
import test from "node:test";

import graph from "./module-dependency-graph.fixture.mjs";

const { createDotNetCallbackGate } = graph;

test("origin and capability dim unrelated nodes and edges while retaining cross-origin links", () => {
    const ui = { origin: "Custom", isUiModule: true, isWebModule: true };
    const core = { origin: "Framework" };
    const web = { origin: "Ecosystem", isWebModule: true };
    const filters = graph.graphFilters("all", "Custom");
    assert.equal(filters.node(ui), true);
    assert.equal(filters.node(core), false);
    assert.equal(filters.edge(core, ui), true);
    assert.equal(filters.edge(web, core), false);
    const cleared = graph.graphFilters("all", null);
    assert.equal(cleared.node(core), true);
    assert.equal(cleared.edge(web, core), true);
    assert.equal(graph.graphFilters("web", "Custom").node(ui), true);
    assert.equal(graph.graphFilters("core", "Custom").node(ui), false);
    assert.equal(graph.graphFilters("ui", null).edge(core, web), false);
});

test("zoom uses the live stage extent and retires transitions and queued resize callbacks", t => {
    const events = [];
    let resize;
    const original = globalThis.ResizeObserver;
    t.after(() => {
        if (original === undefined) delete globalThis.ResizeObserver;
        else globalThis.ResizeObserver = original;
    });
    globalThis.ResizeObserver = class {
        constructor(callback) { resize = callback; }
        observe() {}
        disconnect() { events.push("disconnect"); }
    };
    const stage = { isConnected: true, getBoundingClientRect: () => ({ width: 760, height: 560 }) };
    let zoom;
    const svg = {
        call(command) {
            if (!zoom) zoom = command;
            else events.push("command");
            return this;
        },
        on() { return this; },
        transition() { return this; },
        duration() { return this; },
        interrupt() { events.push("interrupt"); return this; }
    };
    const camera = graph.createGraphViewport(stage, svg, () => events.push("zoom"), () => events.push("resize"));
    assert.deepEqual(zoom.extent()(), [[0, 0], [760, 560]]);
    camera.scaleBy(1.28);
    resize();
    stage.isConnected = false;
    stage.getBoundingClientRect = () => ({ width: 0, height: 0 });
    assert.deepEqual(zoom.extent()(), [[0, 0], [900, 550]]);
    camera.scaleBy(1.28);
    camera.transform({}, false);
    zoom.on("zoom")({ transform: {} });
    resize();
    camera.destroy();
    stage.isConnected = true;
    camera.scaleBy(1.28);
    resize();
    assert.deepEqual(events, ["command", "resize", "disconnect", "interrupt"]);
});

function deferred() {
    let resolve;
    let reject;
    const promise = new Promise((resolvePromise, rejectPromise) => {
        resolve = resolvePromise;
        reject = rejectPromise;
    });
    return { promise, resolve, reject };
}

test("dispose drains an admitted callback and rejects stale callback admission", async () => {
    const callback = deferred();
    const calls = [];
    const gate = createDotNetCallbackGate({
        invokeMethodAsync(methodName, ...args) {
            calls.push([methodName, ...args]);
            return callback.promise;
        }
    });

    const admitted = gate.invoke("OnNodeSelected", "module-a");
    const disposal = gate.dispose();
    let disposalCompleted = false;
    disposal.then(() => disposalCompleted = true);

    assert.equal(gate.invoke("OnNodeSelected", "stale-module"), undefined);
    await Promise.resolve();
    assert.equal(disposalCompleted, false);
    assert.deepEqual(calls, [["OnNodeSelected", "module-a"]]);

    callback.resolve();
    await Promise.all([admitted, disposal]);
    assert.equal(disposalCompleted, true);
    assert.equal(gate.invoke("OnGraphRenderFailed"), undefined);
    assert.deepEqual(calls, [["OnNodeSelected", "module-a"]]);
});

test("repeated dispose shares one drain and tolerates a rejected callback", async () => {
    const callback = deferred();
    let callCount = 0;
    const gate = createDotNetCallbackGate({
        invokeMethodAsync() {
            callCount++;
            return callback.promise;
        }
    });

    gate.invoke("OnGraphRenderFailed");
    const firstDisposal = gate.dispose();
    const secondDisposal = gate.dispose();

    assert.strictEqual(secondDisposal, firstDisposal);
    assert.equal(gate.invoke("OnNodeSelected", "stale-module"), undefined);
    callback.reject(new Error("circuit disconnected"));
    await assert.doesNotReject(firstDisposal);
    await assert.doesNotReject(gate.dispose());
    assert.equal(callCount, 1);
});
