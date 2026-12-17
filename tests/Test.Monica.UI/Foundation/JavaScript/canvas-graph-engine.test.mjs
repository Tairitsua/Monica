import assert from "node:assert/strict";
import test from "node:test";
import { createSpatialGrid } from "../../../../src/UI/Monica.UI.Console/wwwroot/js/graph/canvas-graph-index.js";
import { createTextMeasurer, traceEdgeGeometry, chevronPoints } from "../../../../src/UI/Monica.UI.Console/wwwroot/js/graph/canvas-graph-theme.js";
import { createCanvasGraphStage } from "../../../../src/UI/Monica.UI.Console/wwwroot/js/graph/canvas-graph-stage.js";

test("spatial grid queries exact bounds across negative and positive cells without duplicate items", () => {
    const grid = createSpatialGrid(100);
    const spanning = { id: "spanning" }, corner = { id: "corner" }, distant = { id: "distant" };
    grid.insert(spanning, -110, -30, 220, 105);
    grid.insert(corner, 20, 20, 25, 25);
    grid.insert(distant, 75, 75, 80, 80);
    assert.deepEqual(grid.queryPoint(-90, 0), [spanning]);
    assert.deepEqual(grid.queryPoint(23, 23), [spanning, corner]);
    assert.deepEqual(grid.queryPoint(40, 40), [spanning]);
    assert.deepEqual(grid.queryRect(-400, -400, 400, 400), [spanning, corner, distant]);
    assert.deepEqual(grid.queryRect(-400, -400, 400, 400), [spanning, corner, distant]);
    assert.deepEqual(grid.queryPoint(500, 500), []);
    grid.clear();
    assert.deepEqual(grid.queryRect(-400, -400, 400, 400), []);
});

test("an edge control hull intersects a viewport even when both endpoints are outside", () => {
    const grid = createSpatialGrid(80);
    const edge = { commands: [["M", -300, 50], ["Q", 0, -200, 300, 50]] };
    grid.insert(edge, -300, -200, 300, 50);
    assert.deepEqual(grid.queryRect(-25, -100, 25, 0), [edge]);
    assert.deepEqual(grid.queryRect(-25, 60, 25, 100), []);
});

test("fallback text measurements are bounded and preserve complete CJK glyphs", () => {
    const text = createTextMeasurer(4);
    const font = "600 12px sans-serif";
    assert.ok(text.measure("中文", font) > text.measure("ab", font));
    assert.equal(text.truncate("short", font, 200), "short");
    const max = text.measure("你好…", font);
    assert.equal(text.truncate("你好世界", font, max), "你好…");
    assert.ok(text.measure(text.truncate("A very long title", font, 35), font) <= 35);
    assert.equal(text.truncate("hello", font, 0), "");
    assert.equal(text.truncate("😀😀😀😀", font, text.measure("😀…", font)), "😀…");
    for (let i = 0; i < 12; i++) text.measure(String(i), font);
    assert.equal(text.measure("中文", font), text.measure("中文", font));
});

test("structured curves are drawn directly and chevrons align to their final tangent", () => {
    const calls = [];
    const context = {
        moveTo: (...p) => calls.push(["M", ...p]), lineTo: (...p) => calls.push(["L", ...p]),
        quadraticCurveTo: (...p) => calls.push(["Q", ...p]), bezierCurveTo: (...p) => calls.push(["C", ...p])
    };
    const commands = [["M", 0, 0], ["L", 5, 0], ["Q", 10, 0, 10, 10], ["C", 10, 20, 0, 30, 20, 30]];
    traceEdgeGeometry(context, { commands });
    assert.deepEqual(calls, commands);
    const tip = chevronPoints(10, 20, Math.PI / 2)[1];
    assert.ok(Math.abs(tip[0] - 10) < 1e-9);
    assert.ok(Math.abs(tip[1] - 26.9) < 1e-9);
});

test("the stage measures a newly visible host before size, fit and focus without waiting for ResizeObserver", t => {
    class Canvas extends EventTarget {
        dataset = {};
        style = { setProperty() {} };
        setAttribute() {}
        getContext() { return { canvas: this }; }
        remove() {}
    }
    const motion = new EventTarget();
    motion.matches = true;
    const globals = {
        document: { createElement: () => new Canvas() },
        window: { devicePixelRatio: 2 },
        navigator: { maxTouchPoints: 0 },
        matchMedia: () => motion,
        ResizeObserver: class { observe() {} disconnect() {} },
        requestAnimationFrame: () => 1,
        cancelAnimationFrame() {}
    };
    for (const [key, value] of Object.entries(globals)) {
        const previous = Object.getOwnPropertyDescriptor(globalThis, key);
        Object.defineProperty(globalThis, key, { configurable: true, writable: true, value });
        t.after(() => previous ? Object.defineProperty(globalThis, key, previous) : Reflect.deleteProperty(globalThis, key));
    }
    let rect = { width: 0, height: 0 };
    const stage = createCanvasGraphStage({ append() {}, getBoundingClientRect: () => rect }, {});
    try {
        assert.deepEqual(stage.getSize(), { w: 1, h: 1, dpr: 1 });

        rect = { width: 640, height: 480 };
        assert.deepEqual(stage.getSize(), { w: 640, h: 480, dpr: 2 });
        assert.equal(stage.staticCanvas.width, 1280);

        rect = { width: 1000, height: 800 };
        stage.fitToBounds({ minX: 0, minY: 0, maxX: 500, maxY: 250 }, { padding: 0, maxScale: 3 });
        assert.equal(stage.getTransform().k, 2);
        assert.deepEqual(stage.worldToScreen(250, 125), { x: 500, y: 400 });

        rect = { width: 1200, height: 900 };
        stage.focusPoint(100, 200, { duration: 0 });
        assert.deepEqual(stage.worldToScreen(100, 200), { x: 600, y: 450 });
        rect = { width: 0, height: 0 };
        assert.deepEqual(stage.getSize(), { w: 1200, h: 900, dpr: 2 });
    } finally {
        stage.destroy();
    }
});
