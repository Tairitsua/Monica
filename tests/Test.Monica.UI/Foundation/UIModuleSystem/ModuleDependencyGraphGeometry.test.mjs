import assert from "node:assert/strict";

const {
    computeConstellationLayout,
    computeDepthFlowLayout,
    computeOrbitalRingsLayout,
    computeOrbEdgePath
} = await import("../../../../src/UI/Monica.UI/wwwroot/js/module-dependency-graph.js");

const nodes = [
    { id: "root", typeName: "Root", dependencyDepth: 0, directDependentCount: 2 },
    { id: "first", typeName: "First", dependencyDepth: 1, directDependentCount: 1, requiresWebHost: true },
    { id: "second", typeName: "Second", dependencyDepth: 1, directDependentCount: 0 },
    { id: "leaf", typeName: "Leaf", dependencyDepth: 2, directDependentCount: 0 }
];
const links = [
    { source: "first", target: "root" },
    { source: "second", target: "root" },
    { source: "leaf", target: "first" }
];
const nodesById = new Map(nodes.map(node => [node.id, node]));

const layered = computeDepthFlowLayout(nodes, links).coords;
assert.ok(layered.get("root").x < layered.get("first").x);
assert.equal(layered.get("first").x, layered.get("second").x);
assert.notEqual(layered.get("first").y, layered.get("second").y);
assert.ok(layered.get("leaf").x > layered.get("first").x);

const radial = computeOrbitalRingsLayout(nodes, links);
const distanceFromCenter = id => Math.hypot(radial.coords.get(id).x - radial.cx, radial.coords.get(id).y - radial.cy);
assert.equal(distanceFromCenter("root"), 0);
assert.ok(distanceFromCenter("leaf") > distanceFromCenter("first"));

const constellation = computeConstellationLayout(nodes, links).coords;
assert.equal(constellation.size, nodes.length);
for (const left of nodes) {
    for (const right of nodes) {
        if (left.id === right.id) continue;
        assert.ok(Math.hypot(
            constellation.get(left.id).x - constellation.get(right.id).x,
            constellation.get(left.id).y - constellation.get(right.id).y) > 52);
    }
}

const positions = new Map([["first", { x: 0, y: 0 }], ["root", { x: 100, y: 0 }]]);
assert.match(computeOrbEdgePath(links[0], positions, nodesById, null, "constellation", null),
    /^M24\.5,0\.0 Q.+ 72\.0,0\.0$/);
assert.equal(computeOrbEdgePath(links[2], positions, nodesById, null, "constellation", null), "");
