import * as d3 from "../../Monica.UI.Console/lib/d3.min.mjs";

// The topology is composed of hard dependencies. Depth is the longest prerequisite chain
// and orb size expresses direct dependent count. Visual treatment comes from the accepted workbench.
const ROLE_VAR = {
    primary: "var(--mo-color-accent)",
    info: "var(--mo-color-info)",
    third: "var(--mo-color-role-third)",
    success: "var(--mo-color-success)",
    warning: "var(--mo-color-warning)",
    error: "var(--mo-color-error)",
    neutral: "var(--mo-color-text-muted)"
};

/** Computes orb core radius from real fan-in centrality (directDependentCount). */
function orbRadius(node) {
    const dep = node.directDependentCount ?? 0;
    if (dep >= 10) return 27;
    if (dep >= 5) return 23;
    if (dep >= 2) return 19;
    return 15.5;
}

/** Outer clearance radius including host collar / dual-capability ring for crisp edge anchoring. */
function orbOuterRadius(node, isFocused = false) {
    const base = orbRadius(node) + (isFocused ? 3 : 0);
    const collar = node.requiresWebHost ? 6.5 : (node.isUiModule && node.isWebModule) ? 4.5 : 2.5;
    return base + collar;
}

function trimOrbLabel(text, max = 18) {
    if (!text) return "";
    const short = text.startsWith("Module") && text.length > 10 ? text.slice(6) : text;
    return short.length > max ? `${short.slice(0, max - 1)}…` : short;
}

function orbInnerText(node) {
    if (node.errorCount > 0) return "!";
    if ((node.directDependentCount ?? 0) >= 5) return `←${node.directDependentCount}`;
    if (node.isUiModule && node.isWebModule) return "UW";
    if (node.isUiModule) return "UI";
    if (node.isWebModule) return "W";
    return "C";
}

/** Computes exact semi-circle SVG arc path for dual-capability (Web + UI) orbital ring. */
function halfArcPath(r, topHalf = false) {
    const startAngle = topHalf ? -Math.PI * 0.85 : Math.PI * 0.15;
    const endAngle = topHalf ? -Math.PI * 0.15 : Math.PI * 0.85;
    const x1 = (Math.cos(startAngle) * r).toFixed(2);
    const y1 = (Math.sin(startAngle) * r).toFixed(2);
    const x2 = (Math.cos(endAngle) * r).toFixed(2);
    const y2 = (Math.sin(endAngle) * r).toFixed(2);
    return `M ${x1},${y1} A ${r.toFixed(2)},${r.toFixed(2)} 0 0,1 ${x2},${y2}`;
}

/** Elliptical separation solver guaranteeing zero orb OR pill-label collisions. */
function separateOrbs(simNodes, minDx = 112, minDy = 68, passes = 16) {
    for (let p = 0; p < passes; p++) {
        let moved = false;
        for (let i = 0; i < simNodes.length; i++) {
            for (let j = i + 1; j < simNodes.length; j++) {
                const a = simNodes[i];
                const b = simNodes[j];
                const reqX = Math.max(minDx, a.r + b.r + 56);
                const reqY = Math.max(minDy, a.r + b.r + 32);
                const dx = b.x - a.x;
                const dy = b.y - a.y;
                const nx = dx / reqX;
                const ny = dy / reqY;
                const distSq = nx * nx + ny * ny;
                if (distSq < 1) {
                    const dist = Math.sqrt(distSq) || 0.001;
                    const push = (1 - dist) * 0.54;
                    const ux = distSq < 0.0001 ? Math.cos(i * 1.7 + j) : nx / dist;
                    const uy = distSq < 0.0001 ? Math.sin(i * 1.7 + j) : ny / dist;
                    a.x -= ux * reqX * push;
                    a.y -= uy * reqY * push;
                    b.x += ux * reqX * push;
                    b.y += uy * reqY * push;
                    moved = true;
                }
            }
        }
        if (!moved) break;
    }
}

/** Layout 1 (DEFAULT): Constellation Force — organic hub-centric constellation with gentle radial depth gravity. */
export function computeConstellationLayout(nodes, links) {
    const presentDepths = [...new Set(nodes.map(n => n.dependencyDepth))].sort((a, b) => a - b);
    const depthIndex = new Map(presentDepths.map((d, i) => [d, i]));
    const groups = new Map(presentDepths.map(d => [d, []]));
    for (const n of nodes) groups.get(n.dependencyDepth).push(n);
    for (const list of groups.values()) {
        list.sort((a, b) => (b.directDependentCount - a.directDependentCount) || a.assemblyName.localeCompare(b.assemblyName));
    }

    const cx = 640;
    const cy = 440;
    const ringStep = nodes.length <= 16 ? 128 : 112;
    const ringRadii = presentDepths.map((d, i) => {
        const count = groups.get(d).length;
        if (i === 0 && count === 1) return 0;
        const minArcR = (count * 108) / (Math.PI * 2);
        return Math.max(92 + i * ringStep, minArcR);
    });
    // Ensure rings strictly increase with clean breathing space
    for (let i = 1; i < ringRadii.length; i++) {
        ringRadii[i] = Math.max(ringRadii[i], ringRadii[i - 1] + 96);
    }

    const simNodes = [];
    presentDepths.forEach((d, rIdx) => {
        const list = groups.get(d);
        const rOrbit = ringRadii[rIdx];
        const offset = rIdx * 0.55 - Math.PI / 2;
        list.forEach((n, idx) => {
            const angle = offset + (idx / Math.max(1, list.length)) * Math.PI * 2;
            const r = orbRadius(n);
            simNodes.push({
                id: n.id,
                r,
                depth: n.dependencyDepth,
                orbitR: rOrbit,
                hubWeight: n.directDependentCount ?? 0,
                x: cx + Math.cos(angle) * rOrbit,
                y: cy + Math.sin(angle) * rOrbit
            });
        });
    });

    const simLinks = links.map(l => ({ source: l.source, target: l.target }));

    const sim = d3.forceSimulation(simNodes)
        .force("link", d3.forceLink(simLinks).id(d => d.id).distance(132).strength(0.24))
        .force("charge", d3.forceManyBody().strength(d => -460 - d.hubWeight * 22))
        .force("radial", d3.forceRadial(d => d.orbitR, cx, cy).strength(0.46))
        .force("collide", d3.forceCollide(d => d.r + 42).iterations(3))
        .stop();

    for (let i = 0; i < 220; i++) sim.tick();
    separateOrbs(simNodes, 114, 72, 22);

    const coords = new Map();
    let maxDist = 140;
    for (const s of simNodes) {
        coords.set(s.id, { x: s.x, y: s.y, depth: s.depth });
        maxDist = Math.max(maxDist, Math.hypot(s.x - cx, s.y - cy));
    }

    // Subtle decorative radar rings behind the constellation
    const radarStep = Math.max(120, Math.round(maxDist / 4));
    const radarRings = [1, 2, 3, 4].map(k => k * radarStep);

    return { coords, cx, cy, radarRings };
}

/** Layout 2: Concentric Orbital Depth Rings (D0 inner -> Dmax outer) with angular barycenter sorting. */
export function computeOrbitalRingsLayout(nodes, links) {
    const reqMap = new Map(nodes.map(n => [n.id, []]));
    for (const l of links) reqMap.get(l.source)?.push(l.target);

    const presentDepths = [...new Set(nodes.map(n => n.dependencyDepth))].sort((a, b) => a - b);
    const groups = new Map(presentDepths.map(d => [d, []]));
    for (const n of nodes) groups.get(n.dependencyDepth).push(n);

    // Order D0 by hub centrality; order deeper orbits by angular barycenter of their dependencies
    const angleById = new Map();
    const rings = [];
    let prevR = 0;

    presentDepths.forEach((d, idx) => {
        const list = groups.get(d);
        if (idx === 0) {
            list.sort((a, b) => (b.directDependentCount - a.directDependentCount) || a.typeName.localeCompare(b.typeName));
        } else {
            const avgAngle = node => {
                const reqs = reqMap.get(node.id) ?? [];
                let sx = 0, sy = 0, cnt = 0;
                for (const id of reqs) {
                    const a = angleById.get(id);
                    if (a != null) { sx += Math.cos(a); sy += Math.sin(a); cnt++; }
                }
                return cnt ? Math.atan2(sy, sx) : 0;
            };
            list.sort((a, b) => avgAngle(a) - avgAngle(b));
        }

        const count = list.length;
        if (idx === 0 && count === 1) {
            rings.push({ depth: d, r: 0 });
            angleById.set(list[0].id, 0);
            return;
        }
        const minCircumference = count * 88;
        const neededR = minCircumference / (Math.PI * 2);
        const r = Math.max(prevR + 78, idx === 0 ? 84 : 130, neededR);
        rings.push({ depth: d, r });
        prevR = r;

        const offset = idx * 0.24 - Math.PI / 2;
        list.forEach((n, i) => {
            angleById.set(n.id, offset + (i / count) * Math.PI * 2);
        });
    });

    const outerR = (rings[rings.length - 1]?.r ?? 180) + 64;
    const cx = outerR + 30;
    const cy = outerR + 30;
    const coords = new Map();

    rings.forEach(ring => {
        const list = groups.get(ring.depth);
        list.forEach(n => {
            if (ring.r === 0) {
                coords.set(n.id, { x: cx, y: cy, depth: n.dependencyDepth });
            } else {
                const a = angleById.get(n.id) ?? 0;
                coords.set(n.id, {
                    x: cx + Math.cos(a) * ring.r,
                    y: cy + Math.sin(a) * ring.r,
                    depth: n.dependencyDepth
                });
            }
        });
    });

    return { coords, cx, cy, rings };
}

/** Layout 3: Topological Depth Flow (D0 left -> Dmax right) with 2-pass barycenter crossing reduction. */
export function computeDepthFlowLayout(nodes, links) {
    const reqMap = new Map(nodes.map(n => [n.id, []]));
    const depMap = new Map(nodes.map(n => [n.id, []]));
    for (const l of links) {
        reqMap.get(l.source)?.push(l.target);
        depMap.get(l.target)?.push(l.source);
    }

    const presentDepths = [...new Set(nodes.map(n => n.dependencyDepth))].sort((a, b) => a - b);
    const depthToCol = new Map(presentDepths.map((d, i) => [d, i]));
    const cols = presentDepths.map(() => []);

    for (const n of nodes) cols[depthToCol.get(n.dependencyDepth)].push(n);
    for (const col of cols) {
        col.sort((a, b) => (b.directDependentCount - a.directDependentCount) || (b.totalCostMs - a.totalCostMs) || a.typeName.localeCompare(b.typeName));
    }

    const indexMap = col => new Map(col.map((n, i) => [n.id, i]));
    const bary = (ids, map) => {
        const vals = ids.map(id => map.get(id)).filter(v => v !== undefined);
        return vals.length ? vals.reduce((a, b) => a + b, 0) / vals.length : 999;
    };

    for (let pass = 0; pass < 2; pass++) {
        for (let c = 1; c < cols.length; c++) {
            const leftIdx = indexMap(cols[c - 1]);
            cols[c].sort((a, b) => (bary(reqMap.get(a.id), leftIdx) - bary(reqMap.get(b.id), leftIdx)) || (b.directDependentCount - a.directDependentCount));
        }
        for (let c = cols.length - 2; c >= 0; c--) {
            const rightIdx = indexMap(cols[c + 1]);
            cols[c].sort((a, b) => (bary(depMap.get(a.id), rightIdx) - bary(depMap.get(b.id), rightIdx)) || (b.directDependentCount - a.directDependentCount));
        }
    }

    const maxRows = Math.max(1, ...cols.map(c => c.length));
    const colGap = 196;
    const rowGap = 78;
    const padX = 110;
    const padTop = 76;
    const padBottom = 56;
    const virtualW = padX * 2 + Math.max(0, cols.length - 1) * colGap;
    const virtualH = padTop + padBottom + Math.max(0, maxRows - 1) * rowGap;

    const colXs = cols.map((_, c) => cols.length === 1
        ? virtualW / 2
        : padX + (c / (cols.length - 1)) * (virtualW - padX * 2));

    const coords = new Map();
    cols.forEach((col, c) => {
        const span = Math.max(0, (col.length - 1) * rowGap);
        const startY = padTop + Math.max(0, (virtualH - padTop - padBottom - span) / 2);
        col.forEach((n, r) => {
            coords.set(n.id, { x: colXs[c], y: startY + r * rowGap, col: c, depth: n.dependencyDepth });
        });
    });

    return { coords, presentDepths, colXs, virtualW, virtualH };
}

/** Computes crisp curved edge path anchored cleanly to outer orb perimeters. */
export function computeOrbEdgePath(link, posMap, nodeById, focusId, layout, centerPt) {
    const sPos = posMap.get(link.source);
    const tPos = posMap.get(link.target);
    const sNode = nodeById.get(link.source);
    const tNode = nodeById.get(link.target);
    if (!sPos || !tPos || !sNode || !tNode) return "";

    const dx = tPos.x - sPos.x;
    const dy = tPos.y - sPos.y;
    const dist = Math.hypot(dx, dy);
    if (dist < 1) return "";

    const ux = dx / dist;
    const uy = dy / dist;
    const rStart = orbOuterRadius(sNode, sNode.id === focusId) + 2.5;
    const rEnd = orbOuterRadius(tNode, tNode.id === focusId) + 6.5;

    if (dist <= rStart + rEnd + 4) {
        return `M${sPos.x.toFixed(1)},${sPos.y.toFixed(1)} L${tPos.x.toFixed(1)},${tPos.y.toFixed(1)}`;
    }

    const sx = sPos.x + ux * rStart;
    const sy = sPos.y + uy * rStart;
    const ex = tPos.x - ux * rEnd;
    const ey = tPos.y - uy * rEnd;

    if (layout === "layered") {
        // Horizontal S-curve for Depth Flow (with graceful arc for same-depth edges)
        if (Math.abs(sPos.x - tPos.x) < 30) {
            const arc = 48 + Math.min(80, Math.abs(dy) * 0.25);
            const mx = (sx + ex) / 2 - arc;
            const my = (sy + ey) / 2;
            return `M${sx.toFixed(1)},${sy.toFixed(1)} Q${mx.toFixed(1)},${my.toFixed(1)} ${ex.toFixed(1)},${ey.toFixed(1)}`;
        }
        const bend = Math.max(44, Math.abs(ex - sx) * 0.42);
        const dir = ex >= sx ? 1 : -1;
        return `M${sx.toFixed(1)},${sy.toFixed(1)} C${(sx + dir * bend).toFixed(1)},${sy.toFixed(1)} ${(ex - dir * bend).toFixed(1)},${ey.toFixed(1)} ${ex.toFixed(1)},${ey.toFixed(1)}`;
    }

    // Smooth curved fiber arc for Constellation & Orbital Rings
    const mx = (sx + ex) / 2;
    const my = (sy + ey) / 2;
    if (layout === "radial" && centerPt) {
        const cx = mx * 0.8 + centerPt.cx * 0.2;
        const cy = my * 0.8 + centerPt.cy * 0.2;
        return `M${sx.toFixed(1)},${sy.toFixed(1)} Q${cx.toFixed(1)},${cy.toFixed(1)} ${ex.toFixed(1)},${ey.toFixed(1)}`;
    }

    // Perpendicular subtle arc scaled to distance
    const nx = -uy;
    const ny = ux;
    const curve = Math.min(42, dist * 0.13);
    return `M${sx.toFixed(1)},${sy.toFixed(1)} Q${(mx + nx * curve).toFixed(1)},${(my + ny * curve).toFixed(1)} ${ex.toFixed(1)},${ey.toFixed(1)}`;
}

/** Origin and capability highlight the existing topology without removing any links. */
export function graphFilters(capability, origin) {
    const matchesOrigin = node => !origin || node.origin === origin;
    const matchesCapability = node => {
        if (capability === "ui") return Boolean(node.isUiModule);
        if (capability === "web") return Boolean(node.isWebModule);
        if (capability === "core") return !node.isUiModule && !node.isWebModule;
        return true;
    };
    return {
        node: node => matchesOrigin(node) && matchesCapability(node),
        edge: (source, target) => (matchesOrigin(source) || matchesOrigin(target))
            && (matchesCapability(source) || matchesCapability(target))
    };
}

/** Own the zoom listeners, transitions and resize callbacks for one mounted SVG. */
export function createGraphViewport(container, svg, onZoom, onResize) {
    const reducedMotion = globalThis.matchMedia?.("(prefers-reduced-motion: reduce)");
    let retired = false;
    const connected = () => !retired && container.isConnected;
    const size = () => {
        const rect = container.getBoundingClientRect();
        return { width: Math.max(320, rect.width || 900), height: Math.max(360, rect.height || 550) };
    };
    const zoom = d3.zoom()
        .extent(() => {
            // A transition can run after the browser removes the SVG and its viewBox.
            const { width, height } = size();
            return [[0, 0], [width, height]];
        })
        .scaleExtent([0.2, 3.0])
        .on("zoom", event => { if (connected()) onZoom(event.transform); });
    svg.call(zoom).on("dblclick.zoom", null);

    const observer = typeof ResizeObserver === "undefined" ? null
        : new ResizeObserver(() => { if (connected()) onResize(); });
    observer?.observe(container);

    function apply(command, value, duration) {
        if (!connected()) return;
        const selection = !duration || reducedMotion?.matches ? svg : svg.transition().duration(duration);
        selection.call(command, value);
    }

    return {
        connected, size,
        scaleBy: factor => apply(zoom.scaleBy, factor, 200),
        transform: (value, animate) => apply(zoom.transform, value, animate ? 320 : 0),
        destroy() {
            retired = true;
            observer?.disconnect();
            svg.interrupt().on(".zoom", null);
        }
    };
}

let graphSequence = 0;

function mountGraph(container, callbacks) {
    const uid = `ms-orb-${++graphSequence}`;
    const root = d3.select(container);
    root.selectAll("*").remove();

    const svg = root.append("svg")
        .attr("class", "ms-d3-svg")
        .attr("role", "group");

    const defs = svg.append("defs");

    // Precision coordinate micro-dot pattern
    const dots = defs.append("pattern")
        .attr("id", `${uid}-dots`)
        .attr("width", 24)
        .attr("height", 24)
        .attr("patternUnits", "userSpaceOnUse");
    dots.append("circle").attr("cx", 1.5).attr("cy", 1.5).attr("r", 0.95).attr("class", "ms-d3-grid-dot");

    // Sleek tapered chevron arrowheads (flat 2D vector style)
    for (const role of ["primary", "info", "third", "warning", "error", "neutral"]) {
        defs.append("marker")
            .attr("id", `${uid}-arr-${role}`)
            .attr("viewBox", "0 0 10 10")
            .attr("refX", 7.8)
            .attr("refY", 5)
            .attr("markerWidth", 7.5)
            .attr("markerHeight", 7.5)
            .attr("markerUnits", "userSpaceOnUse")
            .attr("orient", "auto")
            .append("path")
            .attr("d", "M 0,1.2 L 8.8,5 L 0,8.8 L 2.2,5 Z")
            .attr("fill", ROLE_VAR[role]);
    }

    svg.append("rect")
        .attr("width", "100%")
        .attr("height", "100%")
        .attr("fill", `url(#${uid}-dots)`)
        .on("click", () => callbacks.onClearFocus?.());

    const viewport = svg.append("g").attr("class", "ms-d3-viewport");
    const guideLayer = viewport.append("g").attr("class", "ms-d3-guides");
    const edgeLayer = viewport.append("g").attr("class", "ms-d3-edges");
    const nodeLayer = viewport.append("g").attr("class", "ms-d3-nodes");

    let currentTransform = d3.zoomIdentity;
    const camera = createGraphViewport(container, svg, transform => {
        currentTransform = transform;
        viewport.attr("transform", transform);
        callbacks.onZoomChange?.(Math.round(transform.k * 100));
    }, () => fitView(false));

    let lastLayoutSig = "";
    let posMap = new Map();
    let nodeById = new Map();
    let centerPt = null;
    let layoutMeta = null;
    let hoveredId = null;
    let latestState = null;

    function fitView(animate = true) {
        if (!camera.connected() || posMap.size === 0) return;
        const { width, height } = camera.size();
        let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
        for (const [id, p] of posMap) {
            const n = nodeById.get(id);
            const padX = Math.max(66, (n ? orbRadius(n) : 18) + 48);
            const padTop = (n ? orbRadius(n) : 18) + 28;
            const padBot = (n ? orbRadius(n) : 18) + 36;
            minX = Math.min(minX, p.x - padX);
            maxX = Math.max(maxX, p.x + padX);
            minY = Math.min(minY, p.y - padTop);
            maxY = Math.max(maxY, p.y + padBot);
        }
        if (latestState?.layout === "layered") minY -= 32;
        if (latestState?.layout === "radial" && layoutMeta?.rings?.length) {
            const outerR = layoutMeta.rings[layoutMeta.rings.length - 1].r + 74;
            minX = Math.min(minX, layoutMeta.cx - outerR);
            maxX = Math.max(maxX, layoutMeta.cx + outerR);
            minY = Math.min(minY, layoutMeta.cy - outerR);
            maxY = Math.max(maxY, layoutMeta.cy + outerR);
        }

        const bw = Math.max(120, maxX - minX);
        const bh = Math.max(120, maxY - minY);
        const padX = 24;
        const padTop = 58; // Clear space for top-left floating Telemetry HUD
        const padBottom = 26;
        const availW = Math.max(180, width - padX * 2);
        const availH = Math.max(180, height - padTop - padBottom);
        const scale = Math.min(1.22, Math.max(0.28, Math.min(availW / bw, availH / bh)));
        const tx = padX + (availW - bw * scale) / 2 - minX * scale;
        const ty = padTop + (availH - bh * scale) / 2 - minY * scale;
        const t = d3.zoomIdentity.translate(tx, ty).scale(scale);
        camera.transform(t, animate);
    }

    function centerFocus(id, animate = true) {
        const targetId = id ?? latestState?.focusId;
        if (!camera.connected() || !targetId || !posMap.has(targetId)) return;
        const p = posMap.get(targetId);
        const { width, height } = camera.size();
        const scale = Math.max(currentTransform.k, 1.08);
        const t = d3.zoomIdentity.translate(width / 2 - p.x * scale, height / 2 - p.y * scale).scale(scale);
        camera.transform(t, animate);
    }

    function drawGuides(layout, depthGuide) {
        guideLayer.selectAll("*").remove();

        if (layout === "constellation" && layoutMeta?.radarRings) {
            const { cx, cy, radarRings } = layoutMeta;
            const g = guideLayer.append("g").attr("class", "ms-orb-radar");
            // Subtle crosshair axes
            const maxR = radarRings[radarRings.length - 1] + 24;
            g.append("line").attr("x1", cx - maxR).attr("y1", cy).attr("x2", cx + maxR).attr("y2", cy).attr("class", "ms-orb-axis");
            g.append("line").attr("x1", cx).attr("y1", cy - maxR).attr("x2", cx).attr("y2", cy + maxR).attr("class", "ms-orb-axis");
            radarRings.forEach((r, idx) => {
                g.append("circle")
                    .attr("cx", cx).attr("cy", cy).attr("r", r)
                    .attr("class", idx % 2 === 0 ? "ms-orb-radar-ring is-major" : "ms-orb-radar-ring");
            });
            return;
        }

        if (layout === "radial" && layoutMeta?.rings) {
            const { cx, cy, rings } = layoutMeta;
            const g = guideLayer.append("g").attr("class", "ms-orb-rings");
            const outerR = (rings[rings.length - 1]?.r ?? 180) + 30;
            g.append("line").attr("x1", cx - outerR).attr("y1", cy).attr("x2", cx + outerR).attr("y2", cy).attr("class", "ms-orb-axis");
            g.append("line").attr("x1", cx).attr("y1", cy - outerR).attr("x2", cx).attr("y2", cy + outerR).attr("class", "ms-orb-axis");

            rings.forEach(ring => {
                if (ring.r <= 0) return;
                g.append("circle")
                    .attr("cx", cx).attr("cy", cy).attr("r", ring.r)
                    .attr("class", "ms-d3-radial-ring");
                const lbl = depthGuide ? depthGuide(ring.depth) : `D${ring.depth}`;
                g.append("text")
                    .attr("x", cx + 8)
                    .attr("y", cy - ring.r + 14)
                    .attr("class", "ms-d3-layer-title")
                    .text(lbl);
            });
            return;
        }

        if (layout === "layered" && layoutMeta?.colXs) {
            const { presentDepths, colXs, virtualH } = layoutMeta;
            const bandW = 148;
            presentDepths.forEach((d, idx) => {
                const x = colXs[idx] - bandW / 2;
                const g = guideLayer.append("g").attr("class", "ms-d3-layer-guide");
                g.append("rect")
                    .attr("x", x).attr("y", 14)
                    .attr("width", bandW).attr("height", Math.max(220, virtualH - 12))
                    .attr("rx", 16)
                    .attr("class", "ms-d3-layer-band");
                g.append("text")
                    .attr("x", colXs[idx]).attr("y", 36)
                    .attr("text-anchor", "middle")
                    .attr("class", "ms-d3-layer-title")
                    .text(depthGuide ? depthGuide(d) : `D${d}`);
            });
        }
    }

    function applyHighlightState() {
        if (!latestState) return;
        const { nodes, links, focusId, impactMode, upstreamSet, downstreamSet, searchText, capFilter, originFilter } = latestState;
        const activeId = hoveredId ?? focusId;
        const needle = (searchText ?? "").trim().toLowerCase();
        const searchHits = needle
            ? new Set(nodes.filter(n => n.typeName.toLowerCase().includes(needle) || n.assemblyName.toLowerCase().includes(needle)).map(n => n.id))
            : null;

        const filters = graphFilters(capFilter, originFilter);

        let relatedNodes = null;
        let upEdgeKeys = new Set();
        let downEdgeKeys = new Set();

        if (activeId) {
            relatedNodes = new Set([activeId]);
            const isHoverOnly = Boolean(hoveredId && hoveredId !== focusId);
            const effMode = isHoverOnly ? "direct" : (impactMode ?? "direct");

            if (effMode === "direct") {
                for (const l of links) {
                    if (l.source === activeId) { relatedNodes.add(l.target); upEdgeKeys.add(l.key); }
                    if (l.target === activeId) { relatedNodes.add(l.source); downEdgeKeys.add(l.key); }
                }
            } else if (effMode === "upstream") {
                const upSet = new Set([activeId, ...(upstreamSet ?? [])]);
                for (const id of upSet) relatedNodes.add(id);
                for (const l of links) {
                    if (upSet.has(l.source) && upSet.has(l.target)) upEdgeKeys.add(l.key);
                }
            } else if (effMode === "downstream") {
                const downSet = new Set([activeId, ...(downstreamSet ?? [])]);
                for (const id of downSet) relatedNodes.add(id);
                for (const l of links) {
                    if (downSet.has(l.source) && downSet.has(l.target)) downEdgeKeys.add(l.key);
                }
            }
        }

        // Style nodes
        nodeLayer.selectAll("g.ms-orb-node").each(function (d) {
            const isFocused = d.id === focusId;
            const isHovered = d.id === hoveredId;
            const isHub = (d.directDependentCount ?? 0) >= 5;
            const hitSearch = searchHits ? searchHits.has(d.id) : false;
            const matchesFilters = filters.node(d);
            const inRelation = relatedNodes ? relatedNodes.has(d.id) : true;
            const dimmed = !matchesFilters || (searchHits && !hitSearch) || (relatedNodes && !inRelation);
            const elevated = isFocused || isHovered || hitSearch || (relatedNodes && inRelation);

            const g = d3.select(this);
            g.attr("aria-pressed", String(isFocused)).classed("is-focused", isFocused)
                .classed("is-hovered", isHovered)
                .classed("is-hub", isHub)
                .classed("is-dim", dimmed)
                .classed("is-elevated", elevated)
                .classed("is-search-hit", hitSearch)
                .classed("is-error", d.errorCount > 0);

            const r = orbRadius(d) + (isFocused ? 3 : 0);
            g.select(".ms-orb-core").attr("r", r);
            g.select(".ms-orb-inner-ring").attr("r", Math.max(4, r - 3.5));
            g.select(".ms-orb-aura").attr("r", r + (isFocused ? 10 : isHub ? 7 : 5));
            g.select(".ms-orb-host-collar").attr("r", r + 5.5);
            g.select(".ms-orb-dual-arc").attr("d", halfArcPath(r + 3.2, false));
            g.select(".ms-orb-reticle-ring").attr("r", r + 10);
            g.select(".ms-orb-label").attr("y", r + 18);
            g.select(".ms-orb-depth-badge")
                .attr("transform", `translate(${(r * 0.78).toFixed(1)},${(-r * 0.78).toFixed(1)})`)
                .classed("is-visible", isFocused || isHovered || isHub);
        });

        // Style edges & animated fiber flow overlays
        edgeLayer.selectAll("g.ms-orb-edge").each(function (l) {
            const isUp = upEdgeKeys.has(l.key);
            const isDown = downEdgeKeys.has(l.key);
            const highlighted = isUp || isDown;
            const dimmed = !filters.edge(nodeById.get(l.source), nodeById.get(l.target))
                || Boolean(activeId && !highlighted) || Boolean(searchHits && !searchHits.has(l.source) && !searchHits.has(l.target));
            const role = isDown ? "info" : isUp ? "primary" : "neutral";
            const g = d3.select(this);

            g.classed("is-highlighted", highlighted)
                .classed("is-upstream", isUp)
                .classed("is-downstream", isDown)
                .classed("is-dim", dimmed);

            g.select(".ms-orb-edge-base")
                .attr("stroke", ROLE_VAR[role])
                .attr("stroke-width", highlighted ? 2.2 : 1.15)
                .attr("marker-end", `url(#${uid}-arr-${role})`);

            g.select(".ms-orb-edge-flow")
                .attr("stroke", highlighted ? `color-mix(in srgb, var(--mo-color-text) 52%, ${ROLE_VAR[role]})` : "none")
                .style("display", highlighted ? null : "none");
        });
    }

    function updateEdgePaths() {
        if (!latestState) return;
        const { layout, focusId } = latestState;
        edgeLayer.selectAll("g.ms-orb-edge").each(function (l) {
            const d = computeOrbEdgePath(l, posMap, nodeById, focusId, layout, centerPt);
            const g = d3.select(this);
            g.select(".ms-orb-edge-base").attr("d", d);
            g.select(".ms-orb-edge-flow").attr("d", d);
        });
    }

    function update(state) {
        if (!camera.connected()) return;
        latestState = state;
        const { nodes, links, layout, ariaLabel } = state;
        const depthGuide = depth => state.depthLabels[depth] ?? `D${depth}`;
        svg.attr("aria-label", ariaLabel);
        nodeById = new Map(nodes.map(n => [n.id, n]));

        const sig = JSON.stringify([layout, nodes.map(n => [n.id, n.dependencyDepth, n.role, n.origin, n.ariaLabel]), links.map(l => l.key)]);
        const layoutChanged = sig !== lastLayoutSig;

        if (layoutChanged) {
            lastLayoutSig = sig;
            const previousKeyboardFocus = document.activeElement?.dataset?.msNode;
            hoveredId = null;
            if (layout === "radial") {
                layoutMeta = computeOrbitalRingsLayout(nodes, links);
                posMap = layoutMeta.coords;
                centerPt = { cx: layoutMeta.cx, cy: layoutMeta.cy };
            } else if (layout === "layered") {
                layoutMeta = computeDepthFlowLayout(nodes, links);
                posMap = layoutMeta.coords;
                centerPt = null;
            } else {
                layoutMeta = computeConstellationLayout(nodes, links);
                posMap = layoutMeta.coords;
                centerPt = { cx: layoutMeta.cx, cy: layoutMeta.cy };
            }

            drawGuides(layout, depthGuide);

            // Render curved fiber-optic edges (base path + animated highlight flow overlay)
            edgeLayer.selectAll("*").remove();
            const edgeGroups = edgeLayer.selectAll("g.ms-orb-edge")
                .data(links, l => l.key)
                .join("g")
                .attr("class", "ms-orb-edge");

            edgeGroups.append("path")
                .attr("class", "ms-orb-edge-base")
                .attr("fill", "none")
                .attr("stroke", ROLE_VAR.neutral)
                .attr("stroke-width", 1.15)
                .attr("marker-end", `url(#${uid}-arr-neutral)`);

            edgeGroups.append("path")
                .attr("class", "ms-orb-edge-flow")
                .attr("fill", "none")
                .attr("stroke-width", 1.8)
                .style("display", "none");

            // Render sculptural orbs
            nodeLayer.selectAll("*").remove();
            const nodeGroups = nodeLayer.selectAll("g.ms-orb-node")
                .data(nodes, n => n.id)
                .join("g")
                .attr("class", n => `ms-orb-node mo-vl-role--${n.role}`)
                .attr("tabindex", 0)
                .attr("role", "button")
                .attr("data-ms-node", n => n.id)
                .attr("aria-label", n => n.ariaLabel)
                .attr("transform", n => {
                    const p = posMap.get(n.id) ?? { x: 0, y: 0 };
                    return `translate(${p.x.toFixed(1)},${p.y.toFixed(1)})`;
                });

            // 1. Crisp flat 2D outer halo disc (no 3D blur)
            nodeGroups.append("circle")
                .attr("class", "ms-orb-aura")
                .attr("r", n => orbRadius(n) + 6);

            // 2. Precision focus targeting reticle (4 cardinal crosshair ticks + lock ring)
            const reticle = nodeGroups.append("g").attr("class", "ms-orb-reticle");
            reticle.append("circle")
                .attr("class", "ms-orb-reticle-ring")
                .attr("r", n => orbRadius(n) + 12);
            reticle.each(function (n) {
                const rr = orbRadius(n) + 13;
                const g = d3.select(this);
                [0, 90, 180, 270].forEach(deg => {
                    const rad = (deg * Math.PI) / 180;
                    const x1 = Math.cos(rad) * (rr - 3.5);
                    const y1 = Math.sin(rad) * (rr - 3.5);
                    const x2 = Math.cos(rad) * (rr + 3.5);
                    const y2 = Math.sin(rad) * (rr + 3.5);
                    g.append("line").attr("class", "ms-orb-reticle-tick")
                        .attr("x1", x1.toFixed(1)).attr("y1", y1.toFixed(1))
                        .attr("x2", x2.toFixed(1)).attr("y2", y2.toFixed(1));
                });
            });

            // 3. RequiresWebHost outer ticked collar
            nodeGroups.filter(n => n.requiresWebHost)
                .append("circle")
                .attr("class", "ms-orb-host-collar")
                .attr("r", n => orbRadius(n) + 5.5);

            // 4. Dual-capability split arc (UI + Web modules)
            nodeGroups.filter(n => n.isUiModule && n.isWebModule)
                .append("path")
                .attr("class", "ms-orb-dual-arc")
                .attr("d", n => halfArcPath(orbRadius(n) + 3.2, false));

            // 5. Crisp flat 2D core disc + subtle concentric precision hairline on hubs/focused
            nodeGroups.append("circle")
                .attr("class", "ms-orb-core")
                .attr("r", n => orbRadius(n));

            nodeGroups.append("circle")
                .attr("class", "ms-orb-inner-ring")
                .attr("r", n => Math.max(4, orbRadius(n) - 3.5));

            // 6. Crisp inner telemetry mark (hub fan-in count or capability glyph)
            nodeGroups.append("text")
                .attr("class", "ms-orb-glyph")
                .attr("text-anchor", "middle")
                .attr("dy", "0.35em")
                .text(n => orbInnerText(n));

            // 7. Tiny satellite depth pill (D0..D5) on hubs & hovered/focused orbs
            const depthBadge = nodeGroups.append("g")
                .attr("class", "ms-orb-depth-badge")
                .attr("transform", n => {
                    const r = orbRadius(n);
                    return `translate(${(r * 0.78).toFixed(1)},${(-r * 0.78).toFixed(1)})`;
                });
            depthBadge.append("rect")
                .attr("x", -11).attr("y", -7.5)
                .attr("width", 22).attr("height", 15)
                .attr("rx", 7.5)
                .attr("class", "ms-orb-depth-pill");
            depthBadge.append("text")
                .attr("text-anchor", "middle")
                .attr("dy", "0.35em")
                .attr("class", "ms-orb-depth-txt")
                .text(n => `D${n.dependencyDepth}`);

            // 8. Crisp halo-backed label below orb
            nodeGroups.append("text")
                .attr("class", "ms-orb-label")
                .attr("x", 0)
                .attr("y", n => orbRadius(n) + 18)
                .attr("text-anchor", "middle")
                .text(n => trimOrbLabel(n.typeName, 18));

            // Native hover/click/keyboard + D3 drag interaction
            const drag = d3.drag()
                .on("start", ev => {
                    ev.sourceEvent?.stopPropagation();
                })
                .on("drag", function (ev, n) {
                    const cur = posMap.get(n.id) ?? { x: 0, y: 0 };
                    cur.x = ev.x;
                    cur.y = ev.y;
                    posMap.set(n.id, cur);
                    d3.select(this).attr("transform", `translate(${cur.x.toFixed(1)},${cur.y.toFixed(1)})`);
                    updateEdgePaths();
                });

            nodeGroups
                .call(drag)
                .on("mouseenter", (_, n) => {
                    hoveredId = n.id;
                    callbacks.onHoverNode?.(n.id);
                    applyHighlightState();
                })
                .on("mouseleave", () => {
                    hoveredId = null;
                    callbacks.onHoverNode?.(null);
                    applyHighlightState();
                })
                .on("click", (ev, n) => {
                    ev.stopPropagation();
                    callbacks.onSelectNode?.(n.id);
                })
                .on("dblclick", (ev, n) => {
                    ev.stopPropagation();
                    callbacks.onInspectNode?.(n.id);
                })
                .on("focus", (ev, n) => {
                    // Keyboard focus can land on a node outside the current zoomed viewport.
                    if (ev.currentTarget.matches(":focus-visible")) {
                        svg.interrupt();
                        centerFocus(n.id, false);
                        container.scrollIntoView({ block: "center", inline: "nearest", behavior: "instant" });
                    }
                    hoveredId = n.id;
                    callbacks.onHoverNode(n.id);
                    applyHighlightState();
                })
                .on("blur", () => {
                    hoveredId = null;
                    callbacks.onHoverNode(null);
                    applyHighlightState();
                })
                .on("keydown", (ev, n) => {
                    if (ev.key === "Enter" || ev.key === " ") {
                        ev.preventDefault();
                        if (ev.shiftKey) callbacks.onInspectNode(n.id);
                        else callbacks.onSelectNode(n.id);
                    }
                });

            updateEdgePaths();
            fitView(false);
            if (previousKeyboardFocus) {
                nodeGroups.filter(n => n.id === previousKeyboardFocus).node()?.focus({ preventScroll: true });
            }
        } else {
            // Re-render guides if language changed
            drawGuides(layout, depthGuide);
            updateEdgePaths();
        }

        applyHighlightState();
    }

    return {
        update,
        zoomIn() { camera.scaleBy(1.28); },
        zoomOut() { camera.scaleBy(1 / 1.28); },
        fitView() { fitView(true); },
        centerFocus(id) { centerFocus(id, true); },
        destroy() {
            camera.destroy();
            root.selectAll("*").remove();
        }
    };
}

export function createDotNetCallbackGate(initialReference) {
    let reference = initialReference;
    let acceptingCallbacks = true;
    let disposePromise;
    const pendingCallbacks = new Set();

    const invoke = (methodName, ...args) => {
        const admittedReference = acceptingCallbacks ? reference : null;
        if (!admittedReference) return undefined;

        let callback;
        try {
            callback = Promise.resolve(admittedReference.invokeMethodAsync(methodName, ...args));
        } catch (error) {
            callback = Promise.reject(error);
        }

        pendingCallbacks.add(callback);
        const removeCallback = () => pendingCallbacks.delete(callback);
        callback.then(removeCallback, removeCallback);
        return callback;
    };

    const dispose = () => disposePromise ??= disposeCore();
    const disposeCore = async () => {
        acceptingCallbacks = false;
        await Promise.allSettled([...pendingCallbacks]);
        reference = null;
    };

    return { invoke, dispose };
}

export function createGraph(element, model, dotNetReference) {
    if (!element?.isConnected) return null;
    const bridge = createDotNetCallbackGate(dotNetReference);
    const zoomLabel = element.parentElement.querySelector("[data-ms-zoom]");
    const graph = mountGraph(element, {
        onSelectNode: id => bridge.invoke("OnNodeSelected", id),
        onHoverNode: id => bridge.invoke("OnNodeHovered", id),
        onInspectNode: id => bridge.invoke("OnNodeInspected", id),
        onClearFocus: () => bridge.invoke("OnNodeSelected", null),
        onZoomChange: percentage => { if (zoomLabel) zoomLabel.textContent = `${percentage}%`; }
    });

    let disposal;
    const observer = new MutationObserver(() => {
        if (!element.isConnected) void dispose();
    });
    const dispose = () => disposal ??= disposeCore();
    async function disposeCore() {
        observer.disconnect();
        const drain = bridge.dispose();
        graph.destroy();
        await drain;
    }
    try {
        graph.update(model);
        observer.observe(document.body, { childList: true, subtree: true });
    } catch (error) {
        void dispose();
        throw error;
    }

    return {
        update: graph.update,
        zoomIn: graph.zoomIn,
        zoomOut: graph.zoomOut,
        fit: graph.fitView,
        focus: graph.centerFocus,
        dispose
    };
}
