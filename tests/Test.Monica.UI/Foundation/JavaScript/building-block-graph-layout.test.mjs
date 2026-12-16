import assert from "node:assert/strict";
import { registerHooks } from "node:module";
import test from "node:test";

// Razor static assets use sibling package URLs in the browser. Resolve these to the source tree in Node.
const assets = new URL("../../../../src/UI/Monica.UI.Console/wwwroot/", import.meta.url);
const hook = registerHooks({
    resolve(specifier, context, nextResolve) {
        if (specifier.startsWith("../../Monica.UI.Console/"))
            return nextResolve(new URL(specifier.slice("../../Monica.UI.Console/".length), assets).href, context);
        return nextResolve(specifier, context);
    }
});
test.after(() => hook.deregister());

const root = "../../../../src/BuildingBlocks/Monica.BuildingBlocks.UI/wwwroot/UIBuildingBlocks/";
const { computeDimensionFlowMatrix } = await import(root + "buildingBlockGraphModel.js");
const { computeGraphLayout, computeChordLayout, expandSelectedFallback, horizontalFlowGeometry, boxEdgeGeometry, edgeGeometryToSvgPath,
    createForceSeed, finalizeForceLayout, commitForceDrag } = await import(root + "buildingBlockGraphLayout.js");
const { indexGraphScene, computeGraphFocus, suppressRestingEdges, paintGraphStatic } = await import(root + "buildingBlockGraphCanvasRenderer.js");
const { serializeBuildingBlockGraphSvg } = await import(root + "buildingBlockGraphSvgExport.js");
const { createForceRun } = await import(root + "buildingBlockForceWorker.js");
const { createTextMeasurer } = await import(new URL("js/graph/canvas-graph-theme.js", assets).href);
const fonts = { body: "sans-serif", mono: "monospace" };
const text = createTextMeasurer();
const tagged = (key, tag, degree = 0) => ({
    key, title: key, kind: "Entity", groups: { kind: "Entity", tag, owner: tag, domain: "domain", role: "role:host", structure: "role:host" },
    stratum: 4, role: "third", tags: tag === "__untagged__" ? [] : [tag], secondaryTags: [], primaryTag: tag,
    totalDegree: degree, depCount: degree, dependedByCount: 0, isIsolated: degree === 0,
    runtime: { status: "NotApplicable", role: "neutral", isActiveOnCurrentHost: false }, assemblyName: "Example", alerts: []
});
const edge = (source, target) => ({ source, target });
const options = (mode, overrides = {}) => ({
    mode, groupBy: "tag", structureLayout: "nested", displayFields: { role: false, health: false, tags: false, owner: false },
    compactCards: false, focusEdgesOnly: false, highlightCross: false, selectedKey: null, selectedKind: "", fonts, ...overrides
});
const dataFor = (nodes, edges) => ({
    lang: "en-US", nodes, edges, hops: [],
    model: { recordByKey: new Map(nodes.map(record => [record.key, record])), groups: {}, domains: [], roleHealthMap: {} },
    icons: { Entity: '<g fill="none" stroke="currentColor"><circle cx="12" cy="12" r="8"/></g>' },
    t: { structure: { tiers: { host: "Host" }, platformShared: "Shared", foundationBand: "Foundation", subdomainsBand: "Domains" } },
    copy: { fallbackCollapsedHint: "Collapsed", expandFallback: count => "Expand " + count, collapseFallback: "Collapse",
        crossMatches: count => count + " matches", extraTags: count => "+" + count, kindLabel: kind => kind,
        chordCenterSub: "Dependencies", isolatedDockLabel: "Isolated", stratumTitle: s => "Stratum " + s,
        hopLaneTitle: hop => "Hop " + hop, focusBadge: "Focus", entryTag: "Entry" }
});

test("chord allocates only active groups and preserves positive arcs above 126 groups", () => {
    const count = 140;
    const active = Array.from({ length: count }, (_, i) => tagged("a-" + i, "tag-" + i, 2));
    const isolated = Array.from({ length: 650 }, (_, i) => tagged("i-" + i, "isolated-" + i));
    const edges = active.map((node, i) => edge(node.key, active[(i + 1) % count].key));
    const data = dataFor([...active, ...isolated], edges);
    const flow = computeDimensionFlowMatrix(data.model, data.nodes, edges, "tag");
    assert.equal(flow.ids.length, count);
    assert.equal(flow.matrix.length, count);
    assert.ok(flow.matrix.every(row => row.length === count));
    assert.equal(flow.isolatedGroupCount, isolated.length);
    assert.equal(flow.matrix.flat().reduce((sum, value) => sum + value, 0), count);
    const scene = computeChordLayout(data, options("chord", { dimensionFlow: flow }), text);
    assert.equal(scene.chord.groups.length, count);
    assert.ok(scene.chord.groups.every(group => group.endAngle > group.startAngle));
    assert.ok(scene.chord.padAngle < 0.05);
    assert.equal(scene.chord.ribbons.length, count);
});

test("picking a hidden fallback node expands from cached data and retains the expansion", () => {
    const regular = tagged("regular", "orders");
    const fallback = Array.from({ length: 30 }, (_, i) => tagged("untagged-" + i, "__untagged__"));
    const data = dataFor([regular, ...fallback], []);
    const expandedFallbacks = new Set();
    const view = options("groups", { expandedFallbacks });
    const collapsed = computeGraphLayout(data, view, text);
    assert.equal(collapsed.pos.size, 1);
    assert.equal(collapsed.containers.find(c => c.id === "__untagged__").isCollapsed, true);
    const selected = { ...view, selectedKey: fallback[13].key };
    assert.equal(expandSelectedFallback(data, selected, expandedFallbacks), true);
    assert.equal(expandSelectedFallback(data, selected, expandedFallbacks), false);
    const opened = computeGraphLayout(data, selected, text);
    assert.equal(opened.pos.size, 31);
    assert.ok(opened.pos.has(selected.selectedKey));
    const retained = computeGraphLayout(data, { ...view, selectedKey: regular.key }, text);
    assert.equal(retained.containers.find(c => c.id === "__untagged__").isCollapsed, false);
    expandedFallbacks.clear();
    assert.equal(computeGraphLayout(data, view, text).pos.size, 1);
});

test("owner fallback, swimlane matrix, and flat role layouts retain the intended populations", () => {
    const regular = tagged("regular", "orders", 1);
    regular.groups.owner = "Orders Team";
    regular.stratum = 0;
    const fallback = Array.from({ length: 25 }, (_, i) => tagged("unassigned-" + i, "billing", i === 0 ? 1 : 0));
    for (const record of fallback) record.groups.owner = "__unassigned__";
    const data = dataFor([regular, ...fallback], [edge(regular.key, fallback[0].key)]);
    const ownerView = options("groups", { groupBy: "owner", expandedFallbacks: new Set() });
    assert.equal(computeGraphLayout(data, ownerView, text).pos.size, 1);
    assert.ok(expandSelectedFallback(data, { ...ownerView, selectedKey: fallback[0].key }, ownerView.expandedFallbacks));
    assert.equal(computeGraphLayout(data, ownerView, text).pos.size, 26);

    const matrix = computeGraphLayout(data, options("layered"), text);
    assert.equal(matrix.isMatrix, true);
    assert.equal(matrix.colHeaders.length, 2);
    assert.equal(matrix.rows.length, 2);
    assert.equal(matrix.pos.size, 26);
    const flatRole = computeGraphLayout(data, options("structure", { structureLayout: "flatRole" }), text);
    assert.equal(flatRole.containers.length, 1);
    assert.equal(flatRole.pos.size, 26);
    assert.equal(flatRole.edges.length, 1);
});

test("curve geometry retains every control point and exact landing angle", () => {
    const source = { x: 0, y: 100, w: 180, h: 50 };
    const target = { x: 600, y: 210, w: 180, h: 50 };
    const geom = horizontalFlowGeometry(source, target);
    assert.ok(geom.commands.some(command => command[0] === "C"));
    assert.equal(geom.endAngle, 0);
    assert.equal(geom.endX, geom.commands.at(-1)[1]);
    for (const command of geom.commands)
        for (let i = 1; i < command.length; i += 2) {
            assert.ok(command[i] >= geom.bbox.minX && command[i] <= geom.bbox.maxX);
            assert.ok(command[i + 1] >= geom.bbox.minY && command[i + 1] <= geom.bbox.maxY);
        }
    assert.match(edgeGeometryToSvgPath(geom), /^M[\d. -]+ L[\d. -]+ C[\d. -]+ L[\d. -]+$/);
    const vertical = boxEdgeGeometry(source, { ...target, x: 10, y: 440 });
    assert.equal(vertical.endAngle, Math.PI / 2);
});

test("all card modes share precomputed neighborhoods and isolate overlay focus", () => {
    const a = tagged("A & <One>", "orders", 1), b = tagged("B", "billing", 1);
    a.tags.push("billing");
    a.stratum = 0; b.stratum = 4;
    const data = dataFor([a, b], [edge(a.key, b.key)]);
    data.hops = [{ key: a.key, signedHop: 0 }, { key: b.key, signedHop: 1 }];
    for (const mode of ["trace", "layered", "structure", "groups"]) {
        const view = options(mode, { groupBy: mode === "layered" ? "none" : "tag", focusEdgesOnly: mode !== "trace" });
        const scene = computeGraphLayout(data, view, text);
        assert.equal(scene.nodes.length, 2);
        assert.equal(scene.edges.length, 1);
        assert.equal(scene.incidentEdgesByKey.get(a.key)[0], scene.edges[0]);
        assert.deepEqual(scene.outAdj.get(a.key), [b.key]);
        assert.deepEqual(scene.inAdj.get(b.key), [a.key]);
        assert.ok(scene.tagIndex.get("billing").has(a.key));
        const focus = computeGraphFocus(scene, { ...view, selectedKey: a.key }, { type: "node", item: scene.pos.get(a.key) });
        assert.equal(focus.edges.size, 1);
        assert.equal(focus.nodes.size, 2);
        assert.equal(suppressRestingEdges(view, focus), mode !== "trace");
    }
});

test("on-demand vector export describes camera, selection, icons and escaped labels", () => {
    const nodes = [tagged("A & <One>", "a", 1), tagged("B", "b", 1)];
    const data = dataFor(nodes, [edge(nodes[0].key, nodes[1].key)]);
    const view = options("groups", { selectedKey: nodes[0].key, focusEdgesOnly: true, displayFields: { tags: true } });
    const scene = computeGraphLayout(data, view, text);
    const makeExport = (scene, view, k = 1.2) => serializeBuildingBlockGraphSvg({
        scene, view, index: indexGraphScene(scene, view, data), data, measurer: text, fonts,
        palette: { color: () => "currentColor" }, size: { w: 960, h: 580 }, transform: { x: 15, y: 25, k },
        viewport: { minX: -2000, maxX: 2200, minY: -2000, maxY: 2000 }
    });
    const svg = makeExport(scene, view);
    assert.match(svg, /^<svg xmlns="http:\/\/www.w3.org\/2000\/svg"[^>]*viewBox="0 0 960 580"/);
    assert.match(svg, /transform="translate\(15 25\) scale\(1.2\)"/);
    assert.match(svg, /A &amp; &lt;One&gt;/);
    assert.equal((svg.match(/<symbol /g) ?? []).length, 1);
    assert.ok((svg.match(/<use /g) ?? []).length >= 2);
    assert.match(svg, /<polygon /);
    assert.ok(!/NaN|undefined|var\(--/.test(svg));
    assert.ok(svg.endsWith("</svg>"));
    const zoomedOut = makeExport(scene, view, 0.16);
    assert.equal(zoomedOut, svg.replace('scale(1.2)', 'scale(0.16)'));
    assert.match(zoomedOut, /#a<\/text>/);
    const chordView = options("chord", { selectedKind: "a" });
    const chord = makeExport(computeChordLayout(data, chordView, text), chordView);
    assert.match(chord, /<path d="M[^"]+A[^"]+/);
    assert.ok(chord.endsWith("</svg>"));
});

test("mid-detail cards keep the metadata tray and near-detail cards restore its pills", () => {
    const data = dataFor([tagged("A", "orders")], []);
    const view = options("groups", { displayFields: { tags: true } });
    const scene = computeGraphLayout(data, view, text);
    const index = indexGraphScene(scene, view, data);
    const paint = k => {
        const details = { trays: 0, pills: [] };
        const painter = {
            box(_x, _y, _w, _h, _r, _style, corner) { if (corner === "bottom") details.trays++; },
            pill(_x, _y, _w, _h, opts) { details.pills.push(opts.text); },
            text() {}, circle() {}, line() {}, icon() {}, edge() {}
        };
        paintGraphStatic(painter, scene, index, data, view, text, fonts, scene.bounds, k, false);
        return details;
    };
    assert.deepEqual(paint(0.27), { trays: 0, pills: [] });
    assert.deepEqual(paint(0.35), { trays: 1, pills: [] });
    assert.deepEqual(paint(0.42), { trays: 1, pills: ["#orders"] });
});

test("the layered isolation separator spans the lane columns rather than edge-expanded camera bounds", () => {
    const data = dataFor([tagged("Loop", "a", 1), tagged("Isolated", "b")], [edge("Loop", "Loop")]);
    const view = options("layered", { groupBy: "none" });
    const scene = computeGraphLayout(data, view, text);
    const left = scene.lanes[0].x, last = scene.lanes.at(-1), right = last.x + last.w;
    assert.ok(scene.bounds.maxX > right);
    const lines = [], labels = [];
    const painter = {
        line(points) { lines.push(points); },
        text(label, x, y) { labels.push({ label, x, y }); },
        box() {}, circle() {}, icon() {}, edge() {}, pill() {}
    };
    paintGraphStatic(painter, scene, indexGraphScene(scene, view, data), data, view, text, fonts, scene.bounds, 1, false);
    assert.ok(lines.some(points => points[0][0] === left && points[1][0] === right &&
        points[0][1] === scene.isoSepY && points[1][1] === scene.isoSepY));
    assert.ok(labels.some(label => label.label === data.copy.isolatedDockLabel &&
        label.x === left + 2 && label.y === scene.isoSepY + 16));
});

test("numeric force simulation finalizes coordinates and drag commits incident geometry and hull bounds", () => {
    const a = tagged("A", "a", 1), b = tagged("B", "a", 1), c = tagged("isolated", "c");
    const data = dataFor([a, b, c], [edge(a.key, b.key)]);
    const view = options("force", { forceDistance: 145, forceStrength: -380 });
    const seed = createForceSeed(data, view);
    assert.equal(seed.job.seed.length, 10);
    assert.deepEqual([...seed.job.links], [0, 1]);
    const run = createForceRun(seed.job);
    assert.equal(run.step(0), false);
    assert.ok(run.step());
    const coordinates = run.coordinates();
    assert.equal(coordinates.length, 4);
    assert.ok(coordinates.every(Number.isFinite));
    const scene = finalizeForceLayout(data, view, text, seed, coordinates);
    assert.ok(scene.isoTray);
    assert.equal(scene.clusterHulls.length, 1);
    const node = scene.pos.get("A");
    const old = scene.edges[0].geometry;
    node.x += 1000;
    commitForceDrag(scene, node, text, view);
    assert.notEqual(scene.edges[0].geometry, old);
    assert.ok(scene.bounds.maxX >= node.x);
    assert.ok(scene.clusterHulls[0].x + scene.clusterHulls[0].w >= node.x);
});
