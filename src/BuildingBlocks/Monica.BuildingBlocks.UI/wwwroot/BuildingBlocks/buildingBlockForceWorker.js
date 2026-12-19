import * as d3 from "../../Monica.UI.Console/lib/d3.min.mjs";

/** A manually ticked simulation shared by the module worker and the cancellable browser fallback. */
export function createForceRun(job) {
    const { seed, links, distance, strength, useGroups, groupCentroids, ticks, stratumSpacing } = job;
    const nodes = [];
    for (let i = 0; i < seed.length; i += 5) {
        nodes.push({ x: seed[i], y: seed[i + 1], r: seed[i + 2], groupIndex: seed[i + 3], stratum: seed[i + 4] });
    }
    const edges = [];
    for (let i = 0; i < links.length; i += 2) edges.push({ source: links[i], target: links[i + 1] });
    const collidePad = nodes.length > 350 ? 34 : 48;
    const sim = d3.forceSimulation(nodes)
        .force("link", d3.forceLink(edges).distance(distance).strength(useGroups ? 0.32 : 0.45))
        .force("charge", d3.forceManyBody().strength(strength).distanceMax(660))
        .force("collide", d3.forceCollide().radius(d => d.r + collidePad).iterations(nodes.length > 350 ? 2 : 4))
        .force("x", d3.forceX(d => useGroups ? groupCentroids[2 * d.groupIndex] : (d.stratum - 2) * stratumSpacing).strength(useGroups ? 0.28 : 0.14))
        .force("y", d3.forceY(d => useGroups ? groupCentroids[2 * d.groupIndex + 1] : 0).strength(useGroups ? 0.28 : 0.16))
        .force("center", d3.forceCenter(0, 0).strength(0.03))
        .stop();

    let remaining = nodes.length ? ticks : 0;
    let separation = nodes.length <= 350 ? 10 : 0;

    function separateOnce() {
        const rx = 78, ry = 50;
        let moved = false;
        for (let i = 0; i < nodes.length; i++) {
            for (let j = i + 1; j < nodes.length; j++) {
                const a = nodes[i], b = nodes[j];
                const dx = (b.x - a.x) || 0.5, dy = (b.y - a.y) || 0.5;
                const d = Math.hypot(dx / (rx * 2), dy / (ry * 2));
                if (d >= 1 || d <= 0.0001) continue;
                const push = (1 - d) * 0.55 / Math.hypot(dx, dy);
                const x = dx * push * rx, y = dy * push * ry;
                a.x -= x; a.y -= y;
                b.x += x; b.y += y;
                moved = true;
            }
        }
        return moved;
    }

    return {
        /** Run at least one tick/iteration, stopping between them when the time budget expires. */
        step(budget = Infinity) {
            const deadline = performance.now() + budget;
            do {
                if (remaining > 0) {
                    sim.tick();
                    remaining--;
                } else if (separation > 0) {
                    separation = separateOnce() ? separation - 1 : 0;
                } else return true;
            } while (performance.now() < deadline);
            return remaining === 0 && separation === 0;
        },
        coordinates() {
            const result = new Float64Array(nodes.length * 2);
            nodes.forEach((n, i) => { result[2 * i] = n.x; result[2 * i + 1] = n.y; });
            return result;
        }
    };
}

if (typeof WorkerGlobalScope !== "undefined" && self instanceof WorkerGlobalScope) {
    self.onmessage = ({ data }) => {
        const run = createForceRun(data);
        run.step();
        const coordinates = run.coordinates();
        self.postMessage(coordinates, [coordinates.buffer]);
    };
}
