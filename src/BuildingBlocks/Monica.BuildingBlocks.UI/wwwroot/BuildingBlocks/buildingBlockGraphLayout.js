// Pure scene geometry for the six Building Blocks views.
// The data and localized copy are supplied by the Blazor workbench.

import * as d3 from "../../Monica.UI.Console/lib/d3.min.mjs";
import { describeGroup, groupKeyForBlock, computeDimensionFlowMatrix } from "./buildingBlockGraphModel.js";
import { createSpatialGrid } from "../../Monica.UI.Console/js/graph/canvas-graph-index.js";

const RUNTIME_STATUS_ROLE = {
    Healthy: "success", Degraded: "warning", Unhealthy: "error", Inactive: "neutral",
    Shared: "third", HostActive: "primary", Initializing: "info", NotApplicable: "neutral"
};

const UNTAGGED_KEY = "__untagged__";
const UNASSIGNED_OWNER = "__unassigned__";
const blockTitle = record => record.title;
const domainLabel = (id, domains) => domains?.[id] ?? id;

const CARD_W = 224;
const FOCUS_CARD_W = 258;
const CARD_HEADER_H = 52;
const FOCUS_HEADER_H = 66;
const COMPACT_CARD_W = 188;
const COMPACT_FOCUS_W = 216;
const COMPACT_CARD_H = 38;
const COMPACT_FOCUS_H = 44;
const CARD_PAD_X = 11;
const PILL_H = 18;
const PILL_GAP_X = 5;
const PILL_GAP_Y = 5;
const FOOTER_PAD_Y = 8;
const FALLBACK_COLLAPSE_THRESHOLD = 24;

/* Precision notched chevron arrowhead in userSpaceOnUse coordinates:
   - Tip at x = 9.7, swept-back notch at x = 2.3, path endpoint (refX) at x = 2.8.
   - Stroke terminates 0.5px inside the solid arrow core (~5.0px thick vs max 2.35px active stroke),
     eliminating stroke overhang past the tip or sides at every zoom level.
   - Tip protrudes exactly ARROW_TIP_EXTEND = 6.9px forward along the final perpendicular lead-in. */
const MARKER_REF_X = 2.8;
const MARKER_TIP_X = 9.7;
const ARROW_TIP_EXTEND = MARKER_TIP_X - MARKER_REF_X;
const PORT_START_OFFSET = 3.0;
const PORT_END_GAP = 4.1 + ARROW_TIP_EXTEND;
const BOX_START_OFFSET = 1.0;
const BOX_END_GAP = 2.1 + ARROW_TIP_EXTEND;
const ORB_END_GAP = 2.4 + ARROW_TIP_EXTEND;

function nodeRadius(rec) {
    const deg = rec.totalDegree ?? 0;
    if (deg >= 7) return 22;
    if (deg >= 4) return 19;
    if (deg >= 2) return 16.5;
    return 14.5;
}

/** Builds structured metadata pills for a card's bottom compartment.
    - When `displayFields.health` is ON, every card explicitly displays its runtime/routing posture
      (`ActiveOwner → flash-integration`, `ActiveOwner · 熔断 503`, `远端 · flash-integration`, `正常`, `共享`, etc.).
    - When `displayFields.health` is OFF, all runtime/routing badges disappear cleanly for static architecture view.
    - `displayFields.owner` is strictly OFF by default. */
function buildCardMetaTokens(rec, displayFields, mode, groupBy, copy) {
    const tokens = [];

    if (displayFields?.health) {
        if (rec.requiredRole && rec.tier !== "platform") {
            if (!rec.runtime.isActiveOnCurrentHost) {
                tokens.push({
                    text: copy.routing.remoteActiveOwnerShort(rec.runtime.assignedAppId),
                    role: "primary",
                    kind: "routing",
                    dot: true,
                    emphasized: true
                });
            } else {
                const riskRole = rec.runtime.status === "Unhealthy"
                    ? "error"
                    : rec.runtime.status === "Degraded"
                        ? "warning"
                        : "info";
                tokens.push({
                    text: copy.routing.localActiveOwnerShort(rec.runtime.status),
                    role: riskRole,
                    kind: "routing",
                    dot: true,
                    emphasized: riskRole !== "info"
                });
            }
        } else if (rec.isLocallyAvailable === false) {
            tokens.push({
                text: copy.routing.remoteArtifactShort(rec.runtime.assignedAppId),
                role: "third",
                kind: "routing",
                dot: true,
                dashed: true
            });
        } else if (rec.runtime.status === "Inactive") {
            tokens.push({
                text: copy.routing.remoteInactiveCard(rec.runtime.assignedAppId),
                role: "neutral",
                kind: "health",
                dot: true,
                dashed: true
            });
        } else {
            tokens.push({
                text: copy.runtimeShort(rec.runtime.status),
                role: rec.runtime.role,
                kind: "health",
                dot: true,
                emphasized: rec.runtime.status === "Unhealthy" || rec.runtime.status === "Degraded"
            });
        }
    }

    if (displayFields?.role && mode !== "structure" && groupBy !== "role") {
        const label = rec.roleId
            ? rec.roleId
            : rec.tier === "domainCore"
                ? `Domains.${rec.domainId}`
                : rec.platformModule ?? rec.assemblyName;
        const role = displayFields.health ? rec.runtime.role : "neutral";
        tokens.push({ text: label, role, kind: "role", dot: false });
    }

    if (displayFields?.owner) {
        if (rec.owner) {
            tokens.push({ text: `@${rec.owner}`, role: "success", kind: "owner", dot: true });
        } else {
            tokens.push({ text: copy.unassignedCard, role: "warning", kind: "owner", dot: true });
        }
    }

    if (displayFields?.tags) {
        if (rec.tags.length > 0) {
            const first = rec.primaryTag && rec.primaryTag !== UNTAGGED_KEY ? rec.primaryTag : rec.tags[0];
            const extra = rec.tags.length > 1 ? ` +${rec.tags.length - 1}` : "";
            tokens.push({ text: `#${first}${extra}`, role: "info", kind: "tag", dot: false });
        }
    } else if (mode === "groups" && groupBy === "tag" && rec.secondaryTags.length > 0) {
        tokens.push({ text: copy.extraTags(rec.secondaryTags.length), role: "neutral", kind: "tag", dot: false });
    }

    return tokens.slice(0, 4);
}

/** Packs measured metadata into at most two rows. */
function measureMetaPills(rec, displayFields, mode, groupBy, copy, cardW, text) {
    const avail = cardW - CARD_PAD_X * 2;
    let x = 0, row = 0;
    const pills = [];
    for (const token of buildCardMetaTokens(rec, displayFields, mode, groupBy, copy)) {
        const pad = token.dot ? 20.5 : 14;
        const tokenLimit = token.kind === "role" ? 116 : token.kind === "owner" ? 110 : token.kind === "tag" ? 86 : avail;
        const label = text.truncate(token.text, text.pillFont, Math.min(tokenLimit, avail - pad));
        const w = Math.min(avail, Math.ceil(Math.max(36, text.measure(label, text.pillFont) + pad)));
        if (x > 0 && x + w > avail) {
            if (++row === 2) break;
            x = 0;
        }
        pills.push({ ...token, text: label, x: CARD_PAD_X + x, y: FOOTER_PAD_Y + row * (PILL_H + PILL_GAP_Y), w, h: PILL_H });
        x += w + PILL_GAP_X;
    }
    return { pills, metaRows: pills.length ? Math.min(row + 1, 2) : 0 };
}

function footerHeightForRows(rows) {
    if (rows <= 0) return 0;
    return FOOTER_PAD_Y * 2 + rows * PILL_H + (rows - 1) * PILL_GAP_Y;
}

/** Computes each card's own exact height so 1-row cards never inherit empty 2-row grey trays.
    In compact mode, collapses each card to a dense single-line spec pill (zero footer tray). */
function cardMetrics(rec, displayFields, mode, groupBy, copy, isFocus, isCompact, text) {
    if (isCompact) {
        const w = isFocus ? COMPACT_FOCUS_W : COMPACT_CARD_W;
        const h = isFocus ? COMPACT_FOCUS_H : COMPACT_CARD_H;
        return { w, h, headerH: h, metaRows: 0, pills: [], isCompact: true };
    }
    const w = isFocus ? FOCUS_CARD_W : CARD_W;
    const headerH = isFocus ? FOCUS_HEADER_H : CARD_HEADER_H;
    const { pills, metaRows } = measureMetaPills(rec, displayFields, mode, groupBy, copy, w, text);
    const h = headerH + footerHeightForRows(metaRows);
    return { w, h, headerH, metaRows, pills, isCompact: false };
}

/** Computes an aspect-balanced column count for `count` cards of size `cellW x cellH`. */
function dynamicCols(count, cellW, cellH, targetAspect = 1.35, maxCols = 12) {
    if (count <= 2) return 1;
    const cellAspect = cellW / Math.max(28, cellH);
    const ideal = Math.round(Math.sqrt((count * targetAspect) / cellAspect));
    return Math.max(1, Math.min(maxCols, count, ideal));
}

/** Computes a scale-adaptive horizontal packing budget matching total container area and viewport ratio. */
function computeDynamicRowWidth(boxes, gapX, vpAspect = 1.55) {
    const totalArea = boxes.reduce((acc, b) => acc + (b.w + gapX) * (b.h + 24), 0);
    const maxBoxW = boxes.reduce((m, b) => Math.max(m, b.w), 640);
    const ideal = Math.round(Math.sqrt(totalArea * Math.max(1.25, Math.min(2.1, vpAspect))) * 1.08);
    return Math.max(maxBoxW, Math.min(7600, Math.max(1680, ideal)));
}

/** Packs sized rectangular containers left-to-right into rows under `maxRowW`. */
function packBoxesIntoRows(boxes, gapX, maxRowW) {
    const rows = [];
    let cur = [];
    let curW = 0;
    for (const b of boxes) {
        const nextW = cur.length === 0 ? b.w : curW + gapX + b.w;
        if (cur.length > 0 && nextW > maxRowW) {
            rows.push(cur);
            cur = [b];
            curW = b.w;
        } else {
            cur.push(b);
            curW = nextW;
        }
    }
    if (cur.length > 0) rows.push(cur);
    return rows;
}

/** Equalizes sibling container heights only when heights are within 1.65x; never stretches a 1-card box to match a giant bucket. */
function balancedBoxHeight(ownH, rowMaxH) {
    return rowMaxH <= ownH * 1.65 ? rowMaxH : ownH;
}

/** Measures a 1..N-column card stack/grid using each card's tailored height. */
function measureCardGrid(list, innerCols, cardGapY, metricsFn) {
    const items = list.map(rec => ({ rec, m: metricsFn(rec) }));
    const innerRows = Math.ceil(items.length / innerCols);
    const rowHeights = [];
    for (let r = 0; r < innerRows; r++) {
        let rh = 0;
        for (let c = 0; c < innerCols; c++) {
            const it = items[r * innerCols + c];
            if (it) rh = Math.max(rh, it.m.h);
        }
        rowHeights.push(rh);
    }
    const rowTops = [];
    let acc = 0;
    for (let r = 0; r < innerRows; r++) {
        rowTops.push(acc);
        acc += rowHeights[r] + (r < innerRows - 1 ? cardGapY : 0);
    }
    return { items, innerCols, innerRows, rowHeights, rowTops, totalH: acc };
}

/** A curve stores its control hull, midpoint and exact landing tangent for both rendering backends. */
export function edgeGeometry(commands, midX, midY) {
    let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
    let endX = 0, endY = 0, endAngle = 0;
    for (const command of commands) {
        const n = command.length;
        for (let i = 1; i < n; i += 2) {
            minX = Math.min(minX, command[i]); maxX = Math.max(maxX, command[i]);
            minY = Math.min(minY, command[i + 1]); maxY = Math.max(maxY, command[i + 1]);
        }
        const prevX = n > 3 ? command[n - 4] : endX;
        const prevY = n > 3 ? command[n - 3] : endY;
        endX = command[n - 2]; endY = command[n - 1];
        if (command[0] !== "M" && (endX !== prevX || endY !== prevY))
            endAngle = Math.atan2(endY - prevY, endX - prevX);
    }
    return { commands, bbox: { minX, minY, maxX, maxY }, midX, midY, endX, endY, endAngle };
}

export function edgeGeometryToSvgPath(geometry) {
    return geometry.commands.map(([kind, ...points]) => kind + points.map(n => Number(n.toFixed(3))).join(" ")).join(" ");
}

function straightEdge(sx, sy, ex, ey) {
    return edgeGeometry([["M", sx, sy], ["L", ex, ey]], (sx + ex) / 2, (sy + ey) / 2);
}

function selfEdge(node, radiusX, radiusY) {
    const sx = node.x + radiusX + BOX_START_OFFSET, sy = node.y;
    const ex = node.x + radiusX + BOX_END_GAP, ey = node.y - Math.min(10, radiusY / 2);
    const bow = sx + 42;
    return edgeGeometry([["M", sx, sy], ["C", bow, sy + 24, bow, ey - 28, ex + 12, ey], ["L", ex, ey]], bow, ey - 8);
}

/** Horizontal card ports with a perpendicular landing stub. */
export function horizontalFlowGeometry(src, tgt) {
    if (src === tgt) return selfEdge(src, src.w / 2, src.h / 2);
    const sx = src.x + src.w / 2 + PORT_START_OFFSET, sy = src.y;
    const ex = tgt.x - tgt.w / 2 - PORT_END_GAP, ey = tgt.y;
    if (tgt.x > src.x + 24) {
        const dx = ex - sx;
        if (dx <= 10 || Math.abs(ey - sy) <= 1.5) return straightEdge(sx, sy, ex, ey);
        const lx = sx + Math.min(8, dx * 0.14);
        const rx = ex - Math.min(12, Math.max(6, dx * 0.18));
        const bend = Math.min(115, Math.max(0, rx - lx) * 0.48);
        return edgeGeometry([["M", sx, sy], ["L", lx, sy], ["C", lx + bend, sy, rx - bend, ey, rx, ey], ["L", ex, ey]],
            (lx + rx) / 2, (sy + ey) / 2);
    }
    if (Math.abs(src.x - tgt.x) <= 24) {
        const tx = tgt.x + tgt.w / 2 + PORT_END_GAP;
        const lx = sx + 8, rx = tx + 11;
        const mx = Math.max(lx, rx) + Math.max(26, Math.min(64, Math.abs(ey - sy) * 0.22 + 22));
        return edgeGeometry([["M", sx, sy], ["L", lx, sy], ["C", mx, sy, mx, ey, rx, ey], ["L", tx, ey]],
            0.125 * lx + 0.75 * mx + 0.125 * rx, (sy + ey) / 2);
    }
    const landX = ex - 12;
    const ctrlY = Math.min(sy, ey) - 52 - Math.min(82, Math.abs(src.x - tgt.x) * 0.12);
    const midX = (sx + landX) / 2;
    return edgeGeometry([["M", sx, sy], ["C", sx + 38, sy, sx + 38, ctrlY, midX, ctrlY],
        ["C", landX - 38, ctrlY, landX - 38, ey, landX, ey], ["L", ex, ey]], midX, ctrlY);
}

/** Perimeter connector for card grids and enclosures. */
export function boxEdgeGeometry(src, tgt) {
    if (src === tgt) return selfEdge(src, src.w / 2, src.h / 2);
    const dx = tgt.x - src.x, dy = tgt.y - src.y;
    const clearX = Math.abs(dx) - (src.w + tgt.w) / 2;
    const clearY = Math.abs(dy) - (src.h + tgt.h) / 2;
    const horizontal = (clearX >= 18 && (clearY < 14 || clearX >= clearY * 0.78)) || (clearY < 12 && clearX > clearY);
    if (horizontal) {
        const dir = dx >= 0 ? 1 : -1, lane = dir < 0 ? 8 : 0;
        const sx = src.x + dir * (src.w / 2 + BOX_START_OFFSET), sy = src.y + lane;
        const ex = tgt.x - dir * (tgt.w / 2 + BOX_END_GAP), ey = tgt.y + lane;
        const dist = Math.abs(ex - sx);
        if (Math.abs(ey - sy) <= 2 || dist <= 12) return straightEdge(sx, sy, ex, ey);
        const lx = sx + dir * Math.min(7, dist * 0.16);
        const rx = ex - dir * Math.min(11, Math.max(5, dist * 0.22));
        const bend = Math.min(96, Math.abs(rx - lx) * 0.48);
        return edgeGeometry([["M", sx, sy], ["L", lx, sy], ["C", lx + dir * bend, sy, rx - dir * bend, ey, rx, ey], ["L", ex, ey]],
            (lx + rx) / 2, (sy + ey) / 2);
    }
    const dir = dy >= 0 ? 1 : -1, lane = dir < 0 ? 14 : 0;
    const sx = src.x + lane, sy = src.y + dir * (src.h / 2 + BOX_START_OFFSET);
    const ex = tgt.x + lane, ey = tgt.y - dir * (tgt.h / 2 + BOX_END_GAP);
    const dist = Math.abs(ey - sy);
    if (Math.abs(ex - sx) <= 2 || dist <= 12) return straightEdge(sx, sy, ex, ey);
    const ly = sy + dir * Math.min(7, dist * 0.16);
    const ry = ey - dir * Math.min(11, Math.max(5, dist * 0.22));
    const bend = Math.min(96, Math.abs(ry - ly) * 0.48);
    return edgeGeometry([["M", sx, sy], ["L", sx, ly], ["C", sx, ly + dir * bend, ex, ry - dir * bend, ex, ry], ["L", ex, ey]],
        (sx + ex) / 2, (ly + ry) / 2);
}

export function constellationEdgeGeometry(src, tgt) {
    if (src === tgt) return selfEdge(src, src.outerR, src.outerR);
    const dx = tgt.x - src.x, dy = tgt.y - src.y;
    const dist = Math.hypot(dx, dy);
    const rStart = src.outerR + 2, rEnd = tgt.outerR + ORB_END_GAP;
    if (dist <= rStart + rEnd + 2) return straightEdge(src.x, src.y, tgt.x, tgt.y);
    const ux = dx / dist, uy = dy / dist;
    const sx = src.x + ux * rStart, sy = src.y + uy * rStart;
    const ex = tgt.x - ux * rEnd, ey = tgt.y - uy * rEnd;
    const curve = Math.min(34, dist * 0.11);
    const cx = (sx + ex) / 2 - uy * curve, cy = (sy + ey) / 2 + ux * curve;
    return edgeGeometry([["M", sx, sy], ["Q", cx, cy, ex, ey]], (sx + 2 * cx + ex) / 4, (sy + 2 * cy + ey) / 4);
}

/** Resolves directed edge visual styling & optional inline callout badge.
    When `displayFields.health` is ON, highlights Monica [ActiveOwner] remote HTTP, selective-artifact remote HTTP,
    co-located [ActiveOwner] fault/degraded risk, and dashed local-first ordinary cross-role calls.
    When OFF, renders plain compile-time structural edges. */
function resolveEdgeVisual(edge, defaultRole, isCross, displayFields, mode, copy) {
    const inv = edge.invocation;
    if (displayFields?.health && inv) {
        if (inv.routeKind === "remote-runonrole") {
            return {
                role: "primary",
                width: 2.3,
                dash: null,
                opacity: 0.94,
                isRouting: true,
                callout: copy.routing.remoteActiveOwnerShort(inv.targetAppId),
                tooltip: copy.routing.remoteActiveOwnerFull(inv.requiredRole, inv.targetAppId)
            };
        }
        if (inv.routeKind === "remote-artifact") {
            return {
                role: "third",
                width: 2.1,
                dash: null,
                opacity: 0.9,
                isRouting: true,
                callout: copy.routing.remoteArtifactShort(inv.targetAppId),
                tooltip: copy.routing.remoteArtifactFull(inv.targetAppId)
            };
        }
        if (inv.routeKind === "local-runonrole") {
            const role = inv.riskStatus === "Unhealthy" ? "error" : inv.riskStatus === "Degraded" ? "warning" : "info";
            return {
                role,
                width: 2.0,
                dash: null,
                opacity: 0.9,
                isRouting: true,
                callout: mode === "trace" ? copy.routing.localActiveOwnerShort(inv.riskStatus) : null,
                tooltip: copy.routing.localActiveOwnerFull(inv.requiredRole, inv.riskStatus)
            };
        }
        if (inv.routeKind === "local-ordinary") {
            return {
                role: "neutral",
                width: 1.45,
                dash: [5, 5],
                opacity: mode === "trace" ? 0.72 : 0.52,
                isRouting: false,
                callout: mode === "trace" ? copy.routing.localOrdinaryShort : null,
                tooltip: copy.routing.localOrdinary
            };
        }
    }

    const baseOpacity = mode === "trace" ? 0.85 : isCross ? 0.5 : 0.72;
    return {
        role: defaultRole,
        width: mode === "trace" ? 1.75 : isCross ? 1.45 : 1.65,
        dash: mode !== "trace" && isCross ? [5, 5] : null,
        opacity: baseOpacity,
        isRouting: false,
        callout: null,
        tooltip: null
    };
}

/* ---------- Layout 1: Trace Flow (signed-hop left-to-right causal flow) ---------- */
function computeTraceLayout(traceResult, lang, displayFields, copy, isCompact, text) {
    const colMap = new Map();
    for (const item of traceResult.nodes.values()) {
        if (!colMap.has(item.signedHop)) colMap.set(item.signedHop, []);
        colMap.get(item.signedHop).push(item);
    }

    const hops = [...colMap.keys()].sort((a, b) => a - b);
    const outAdj = new Map();
    const inAdj = new Map();
    for (const k of traceResult.nodes.keys()) {
        outAdj.set(k, []);
        inAdj.set(k, []);
    }
    for (const e of traceResult.edges) {
        outAdj.get(e.source)?.push(e.target);
        inAdj.get(e.target)?.push(e.source);
    }

    for (const list of colMap.values()) {
        list.sort((a, b) =>
            Number(b.isEntry) - Number(a.isEntry)
            || b.record.totalDegree - a.record.totalDegree
            || blockTitle(a.record, lang).localeCompare(blockTitle(b.record, lang))
        );
    }

    const posIndex = list => new Map(list.map((item, i) => [item.record.key, i]));
    const avgIdx = (keys, map) => {
        const vals = keys.map(k => map.get(k)).filter(v => v !== undefined);
        return vals.length ? vals.reduce((a, b) => a + b, 0) / vals.length : 999;
    };

    const centerColIdx = hops.indexOf(0);
    for (let pass = 0; pass < 2; pass++) {
        for (let ci = centerColIdx - 1; ci >= 0; ci--) {
            const rightMap = posIndex(colMap.get(hops[ci + 1]));
            colMap.get(hops[ci]).sort((a, b) =>
                avgIdx(outAdj.get(a.record.key) ?? [], rightMap) - avgIdx(outAdj.get(b.record.key) ?? [], rightMap)
                || Number(b.isEntry) - Number(a.isEntry)
            );
        }
        for (let ci = centerColIdx + 1; ci < hops.length; ci++) {
            const leftMap = posIndex(colMap.get(hops[ci - 1]));
            colMap.get(hops[ci]).sort((a, b) =>
                avgIdx(inAdj.get(a.record.key) ?? [], leftMap) - avgIdx(inAdj.get(b.record.key) ?? [], leftMap)
                || b.record.totalDegree - a.record.totalDegree
            );
        }
    }

    const cardW = isCompact ? COMPACT_CARD_W : CARD_W;
    const focusW = isCompact ? COMPACT_FOCUS_W : FOCUS_CARD_W;
    const cardGapY = isCompact ? 10 : 18;
    const subColGapX = isCompact ? 20 : 24;
    const lanePadX = isCompact ? 10 : 12;
    const hasRoutingCallout = Boolean(displayFields?.health && traceResult.edges.some(e => e.invocation && e.invocation.routeKind !== "local"));
    const corridorGap = hasRoutingCallout ? 190 : 88;
    const headerH = 44;
    const padY = 20;

    const colStacks = new Map();
    const minFocusH = isCompact ? COMPACT_FOCUS_H + 20 : FOCUS_HEADER_H + footerHeightForRows(1) + 24;
    let maxColH = minFocusH;
    for (const hop of hops) {
        const list = colMap.get(hop);
        const isFocus = hop === 0;
        const innerCols = !isFocus && list.length > 14 ? Math.min(4, Math.ceil(list.length / 12)) : 1;
        const grid = measureCardGrid(list, innerCols, cardGapY, item => cardMetrics(item.record, displayFields, "trace", "none", copy, isFocus, isCompact, text));
        const baseW = isFocus ? focusW : cardW;
        const laneW = lanePadX * 2 + innerCols * baseW + (innerCols - 1) * subColGapX + (isFocus ? 2 : 0);
        colStacks.set(hop, { grid, innerCols, laneW, baseW });
        maxColH = Math.max(maxColH, grid.totalH + 16);
    }

    const laneContentH = maxColH;
    const laneH = headerH + laneContentH + padY;

    const pos = new Map();
    const lanes = [];
    let xCursor = 0;

    hops.forEach((hop, ci) => {
        const list = colMap.get(hop);
        const { grid, innerCols, laneW, baseW } = colStacks.get(hop);
        const laneX = xCursor;
        const cx = laneX + laneW / 2;
        const startY = laneContentH > 920
            ? (headerH + padY)
            : (headerH + padY + Math.max(0, (laneContentH - grid.totalH) / 2));

        lanes.push({
            hop,
            cx,
            x: laneX,
            y: 0,
            w: laneW,
            h: laneH,
            count: list.length,
            side: hop < 0 ? "up" : hop > 0 ? "down" : "center"
        });

        grid.items.forEach(({ rec: item, m }, idx) => {
            const isFocus = hop === 0;
            const ic = idx % innerCols;
            const ir = Math.floor(idx / innerCols);
            const itemX = innerCols === 1
                ? cx
                : laneX + lanePadX + ic * (baseW + subColGapX) + m.w / 2;
            pos.set(item.record.key, {
                key: item.record.key,
                record: item.record,
                x: itemX,
                y: startY + grid.rowTops[ir] + m.h / 2,
                w: m.w,
                h: m.h,
                headerH: m.headerH,
                metaRows: m.metaRows, pills: m.pills,
                isCompact: m.isCompact,
                signedHop: hop,
                side: item.side,
                isFocus,
                isEntry: item.isEntry,
                col: ci,
                row: ir
            });
        });

        xCursor += laneW + corridorGap;
    });

    const minX = lanes.length ? lanes[0].x - 16 : -150;
    const maxX = lanes.length ? lanes[lanes.length - 1].x + lanes[lanes.length - 1].w + 16 : 150;
    const bounds = { minX, minY: -12, maxX, maxY: laneH + 12 };

    return { pos, lanes, hops, bounds };
}

/* ---------- Layout 2A: Flat Architectural Layers (5-strata left-to-right adaptive multi-column flow) ---------- */
function computeFlatLayeredLayout(nodes, edges, lang, displayFields, copy, isCompact, vpAspect, text) {
    const outAdj = new Map(nodes.map(n => [n.key, []]));
    const inAdj = new Map(nodes.map(n => [n.key, []]));
    for (const e of edges) {
        outAdj.get(e.source)?.push(e.target);
        inAdj.get(e.target)?.push(e.source);
    }

    const strataUsed = [...new Set(nodes.map(n => n.stratum))].sort((a, b) => a - b);
    const connCols = new Map(strataUsed.map(s => [s, []]));
    const isoCols = new Map(strataUsed.map(s => [s, []]));

    for (const n of nodes) {
        if (n.isIsolated) isoCols.get(n.stratum).push(n);
        else connCols.get(n.stratum).push(n);
    }

    for (const list of connCols.values()) {
        list.sort((a, b) => b.totalDegree - a.totalDegree || blockTitle(a, lang).localeCompare(blockTitle(b, lang)));
    }
    for (const list of isoCols.values()) {
        list.sort((a, b) => blockTitle(a, lang).localeCompare(blockTitle(b, lang)));
    }

    const idxMap = list => new Map(list.map((n, i) => [n.key, i]));
    const bary = (keys, map) => {
        const vals = keys.map(k => map.get(k)).filter(v => v !== undefined);
        return vals.length ? vals.reduce((a, b) => a + b, 0) / vals.length : 999;
    };

    for (let pass = 0; pass < 2; pass++) {
        for (let i = 1; i < strataUsed.length; i++) {
            const leftIdx = idxMap(connCols.get(strataUsed[i - 1]));
            connCols.get(strataUsed[i]).sort((a, b) =>
                bary(inAdj.get(a.key) ?? [], leftIdx) - bary(inAdj.get(b.key) ?? [], leftIdx)
                || b.totalDegree - a.totalDegree
            );
        }
        for (let i = strataUsed.length - 2; i >= 0; i--) {
            const rightIdx = idxMap(connCols.get(strataUsed[i + 1]));
            connCols.get(strataUsed[i]).sort((a, b) =>
                bary(outAdj.get(a.key) ?? [], rightIdx) - bary(outAdj.get(b.key) ?? [], rightIdx)
                || b.totalDegree - a.totalDegree
            );
        }
    }

    const metricsFn = rec => cardMetrics(rec, displayFields, "layered", "none", copy, false, isCompact, text);
    const cardW = isCompact ? COMPACT_CARD_W : CARD_W;
    const avgCardH = isCompact ? COMPACT_CARD_H : 88;
    const cardGapY = isCompact ? 9 : 14;
    const isoGapY = isCompact ? 8 : 12;
    const subColGapX = isCompact ? 24 : 28;
    const lanePadX = isCompact ? 10 : 12;
    const stratumGap = isCompact ? 76 : 88;
    const headerH = 44;
    const padY = 22;

    /* Preserve pure 1-column strata on small scopes; adaptively pack heavy strata into sub-columns at scale. */
    const maxLaneN = Math.max(0, ...strataUsed.map(s => Math.max(connCols.get(s).length, isoCols.get(s).length)));
    const singleColumnOnly = maxLaneN <= 14 && nodes.length <= 80;
    const targetAspect = Math.max(1.25, Math.min(1.85, vpAspect * 0.96));
    const targetRows = Math.max(12, Math.round(Math.sqrt((nodes.length * (cardW + subColGapX)) / ((avgCardH + cardGapY) * targetAspect))));

    const connStacks = new Map();
    const isoStacks = new Map();
    const laneMeta = new Map();
    let connBandH = 0;
    let isoBandH = 0;

    for (const s of strataUsed) {
        const connList = connCols.get(s);
        const isoList = isoCols.get(s);
        const laneCols = singleColumnOnly
            ? 1
            : Math.max(1, Math.min(12, Math.ceil(Math.max(connList.length, isoList.length) / targetRows)));
        const laneW = lanePadX * 2 + laneCols * cardW + (laneCols - 1) * subColGapX;
        const cg = measureCardGrid(connList, laneCols, cardGapY, metricsFn);
        const ig = measureCardGrid(isoList, laneCols, isoGapY, metricsFn);
        connStacks.set(s, cg);
        isoStacks.set(s, ig);
        laneMeta.set(s, { laneCols, laneW });
        connBandH = Math.max(connBandH, cg.totalH);
        isoBandH = Math.max(isoBandH, ig.totalH);
    }

    const isoSepY = connBandH > 0 && isoBandH > 0 ? headerH + padY + connBandH + 24 : null;
    const isoStartY = isoSepY != null ? isoSepY + 34 : headerH + padY;
    const laneH = Math.max(220, (isoSepY != null ? isoSepY + 34 + isoBandH : headerH + padY + Math.max(connBandH, isoBandH)) + 24);

    const pos = new Map();
    const lanes = [];
    let xCursor = 0;

    strataUsed.forEach((stratum, ci) => {
        const { laneCols, laneW } = laneMeta.get(stratum);
        const laneX = xCursor;
        const cx = laneX + laneW / 2;
        const connGrid = connStacks.get(stratum);
        const isoGrid = isoStacks.get(stratum);
        lanes.push({
            stratum,
            cx,
            x: laneX,
            y: 0,
            w: laneW,
            h: laneH,
            laneCols,
            count: connGrid.items.length + isoGrid.items.length
        });

        /* Top-align tall views so shorter strata never sink thousands of pixels below their own header. */
        const cStartY = connBandH > 920
            ? (headerH + padY)
            : (headerH + padY + Math.max(0, (connBandH - connGrid.totalH) / 2));

        connGrid.items.forEach(({ rec, m }, idx) => {
            const ic = idx % laneCols;
            const ir = Math.floor(idx / laneCols);
            pos.set(rec.key, {
                key: rec.key,
                record: rec,
                x: laneX + lanePadX + ic * (cardW + subColGapX) + m.w / 2,
                y: cStartY + connGrid.rowTops[ir] + m.h / 2,
                w: m.w,
                h: m.h,
                headerH: m.headerH,
                metaRows: m.metaRows, pills: m.pills,
                isCompact: m.isCompact,
                col: ci,
                subCol: ic,
                row: ir,
                groupKey: "all"
            });
        });

        isoGrid.items.forEach(({ rec, m }, idx) => {
            const ic = idx % laneCols;
            const ir = Math.floor(idx / laneCols);
            pos.set(rec.key, {
                key: rec.key,
                record: rec,
                x: laneX + lanePadX + ic * (cardW + subColGapX) + m.w / 2,
                y: isoStartY + isoGrid.rowTops[ir] + m.h / 2,
                w: m.w,
                h: m.h,
                headerH: m.headerH,
                metaRows: m.metaRows, pills: m.pills,
                isCompact: m.isCompact,
                col: ci,
                subCol: ic,
                row: connGrid.innerRows + ir,
                isIsolatedPos: true,
                groupKey: "all"
            });
        });

        xCursor += laneW + stratumGap;
    });

    const minX = lanes.length ? lanes[0].x - 16 : -140;
    const maxX = lanes.length ? lanes[lanes.length - 1].x + lanes[lanes.length - 1].w + 16 : 140;
    const bounds = { minX, minY: -12, maxX, maxY: laneH + 14 };

    return { isMatrix: false, pos, lanes, isoSepY, bounds };
}

/* ---------- Layout 2B: 2D Architectural Swimlane Matrix (Strata columns × Group By rows) ---------- */
function computeSwimlaneLayeredLayout(model, nodes, groupBy, lang, t, displayFields, copy, isCompact, text) {
    const strataUsed = [0, 1, 2, 3, 4].filter(s => nodes.some(n => n.stratum === s));
    if (strataUsed.length === 0) {
        return { isMatrix: true, pos: new Map(), colHeaders: [], rows: [], bounds: { minX: -120, minY: -80, maxX: 120, maxY: 80 } };
    }

    const groupBuckets = new Map();
    for (const rec of nodes) {
        const gk = groupKeyForBlock(rec, groupBy);
        if (!groupBuckets.has(gk)) groupBuckets.set(gk, []);
        groupBuckets.get(gk).push(rec);
    }

    const orderedGroups = [...groupBuckets.entries()]
        .map(([key, list]) => ({
            key,
            list,
            meta: describeGroup(model, groupBy, key, lang, t)
        }))
        .sort((a, b) =>
            (a.meta.sortOrder - b.meta.sortOrder)
            || (b.list.length - a.list.length)
            || a.meta.label.localeCompare(b.meta.label)
        );

    const metricsFn = rec => cardMetrics(rec, displayFields, "layered", groupBy, copy, false, isCompact, text);
    const cardW = isCompact ? COMPACT_CARD_W : CARD_W;
    const avgCardH = isCompact ? COMPACT_CARD_H : 88;
    const cardGapY = isCompact ? 9 : 12;
    const subColGapX = isCompact ? 20 : 24;
    const lanePadX = isCompact ? 10 : 12;
    const railW = 204;
    const colGap = isCompact ? 42 : 48;
    const headerH = 44;
    const rowPadY = 14;
    const rowGapY = 14;

    /* Compute each stratum column's sub-column count from its heaviest row cell. */
    const maxCellByStratum = new Map(strataUsed.map(s => [s, 0]));
    for (const g of orderedGroups) {
        const counts = new Map();
        for (const rec of g.list) counts.set(rec.stratum, (counts.get(rec.stratum) ?? 0) + 1);
        for (const [s, cnt] of counts.entries()) {
            maxCellByStratum.set(s, Math.max(maxCellByStratum.get(s) ?? 0, cnt));
        }
    }

    let xCursor = railW + 16;
    const colHeaders = strataUsed.map(stratum => {
        const maxCellN = maxCellByStratum.get(stratum) ?? 0;
        const subCols = maxCellN <= 8 ? 1 : dynamicCols(maxCellN, cardW + subColGapX, avgCardH + cardGapY, 1.15, 6);
        const colW = lanePadX * 2 + subCols * cardW + (subCols - 1) * subColGapX;
        const col = {
            stratum,
            x: xCursor,
            cx: xCursor + colW / 2,
            w: colW,
            subCols,
            count: nodes.filter(n => n.stratum === stratum).length
        };
        xCursor += colW + colGap;
        return col;
    });

    const totalW = Math.max(railW + 120, xCursor - colGap + 14);

    const pos = new Map();
    const rows = [];
    let curY = headerH + 12;

    for (const g of orderedGroups) {
        const cells = new Map(strataUsed.map(s => [s, []]));
        for (const rec of g.list) {
            cells.get(rec.stratum)?.push(rec);
        }
        const cellGrids = new Map();
        let maxCellH = 0;
        strataUsed.forEach((stratum, ci) => {
            const list = cells.get(stratum);
            list.sort((a, b) => b.totalDegree - a.totalDegree || blockTitle(a, lang).localeCompare(blockTitle(b, lang)));
            const cg = measureCardGrid(list, colHeaders[ci].subCols, cardGapY, metricsFn);
            cellGrids.set(stratum, cg);
            maxCellH = Math.max(maxCellH, cg.totalH);
        });

        const rowH = Math.max(84, rowPadY * 2 + maxCellH);

        rows.push({
            key: g.key,
            meta: g.meta,
            count: g.list.length,
            x: 0,
            y: curY,
            w: totalW,
            h: rowH,
            railW
        });

        strataUsed.forEach((stratum, ci) => {
            const col = colHeaders[ci];
            const cg = cellGrids.get(stratum);
            const startY = rowH > 720
                ? (curY + rowPadY)
                : (curY + rowPadY + Math.max(0, (rowH - rowPadY * 2 - cg.totalH) / 2));

            cg.items.forEach(({ rec, m }, idx) => {
                const ic = idx % col.subCols;
                const ir = Math.floor(idx / col.subCols);
                pos.set(rec.key, {
                    key: rec.key,
                    record: rec,
                    x: col.x + lanePadX + ic * (cardW + subColGapX) + m.w / 2,
                    y: startY + cg.rowTops[ir] + m.h / 2,
                    w: m.w,
                    h: m.h,
                    headerH: m.headerH,
                    metaRows: m.metaRows, pills: m.pills,
                    isCompact: m.isCompact,
                    groupKey: g.key,
                    col: ci,
                    subCol: ic,
                    row: ir
                });
            });
        });

        curY += rowH + rowGapY;
    }

    const totalH = Math.max(220, curY + 6);
    const bounds = { minX: -14, minY: -10, maxX: totalW + 14, maxY: totalH + 10 };
    return { isMatrix: true, pos, colHeaders, rows, totalW, totalH, bounds };
}

/* ---------- Layout 3: Project Structure Map (Nested Subdomain->Role/Core + Platform/Host OR Flat Role) ---------- */
function computeStructureLayout(model, nodes, structureLayout, lang, t, displayFields, copy, isCompact, vpAspect, text) {
    const metricsFn = rec => cardMetrics(rec, displayFields, "structure", "structure", copy, false, isCompact, text);
    const cardW = isCompact ? COMPACT_CARD_W : CARD_W;
    const avgCardH = isCompact ? COMPACT_CARD_H : 88;
    const cardGapY = isCompact ? 12 : 18;
    const cardGapX = isCompact ? 14 : 18;
    const pos = new Map();
    const bands = [];
    const containers = [];
    const subBoxes = [];

    if (structureLayout === "flatRole") {
        const bucketMap = new Map();
        for (const rec of nodes) {
            const gk = groupKeyForBlock(rec, "role");
            if (!bucketMap.has(gk)) bucketMap.set(gk, []);
            bucketMap.get(gk).push(rec);
        }
        const entries = [...bucketMap.entries()]
            .map(([key, list]) => ({ key, list, meta: describeGroup(model, "role", key, lang, t) }))
            .sort((a, b) => (a.meta.sortOrder - b.meta.sortOrder) || (b.list.length - a.list.length) || a.meta.label.localeCompare(b.meta.label));

        const boxPadX = 14;
        const boxHeaderH = 44;
        const boxPadTop = 12;
        const boxPadBottom = 14;
        const boxGapX = 24;
        const boxGapY = 24;

        const boxMetrics = entries.map(ent => {
            const sorted = [...ent.list].sort((a, b) => a.stratum - b.stratum || b.totalDegree - a.totalDegree || blockTitle(a, lang).localeCompare(blockTitle(b, lang)));
            const innerCols = dynamicCols(sorted.length, cardW + cardGapX, avgCardH + cardGapY, 1.35, 10);
            const grid = measureCardGrid(sorted, innerCols, cardGapY, metricsFn);
            const w = boxPadX * 2 + innerCols * cardW + (innerCols - 1) * cardGapX;
            const h = boxHeaderH + boxPadTop + boxPadBottom + grid.totalH;
            return { ...ent, sorted, grid, innerCols, w, h };
        });

        const maxRowW = computeDynamicRowWidth(boxMetrics, boxGapX, vpAspect);
        const packedRows = packBoxesIntoRows(boxMetrics, boxGapX, maxRowW);

        let curY = 16;
        let maxRight = 400;
        for (const slice of packedRows) {
            const rowMaxH = Math.max(...slice.map(b => b.h));
            let curX = 0;
            for (const b of slice) {
                const boxH = balancedBoxHeight(b.h, rowMaxH);
                containers.push({
                    id: b.key,
                    title: b.meta.label,
                    sub: b.meta.sub,
                    role: b.meta.role,
                    icon: b.meta.icon,
                    runtimeStatus: b.meta.runtimeStatus,
                    count: b.sorted.length,
                    headerH: boxHeaderH,
                    x: curX,
                    y: curY,
                    w: b.w,
                    h: boxH,
                    isDashed: Boolean(displayFields?.health && b.meta.runtimeStatus === "Inactive")
                });
                b.grid.items.forEach(({ rec, m }, idx) => {
                    const ic = idx % b.innerCols;
                    const ir = Math.floor(idx / b.innerCols);
                    pos.set(rec.key, {
                        key: rec.key,
                        record: rec,
                        x: curX + boxPadX + ic * (cardW + cardGapX) + m.w / 2,
                        y: curY + boxHeaderH + boxPadTop + b.grid.rowTops[ir] + m.h / 2,
                        w: m.w,
                        h: m.h,
                        headerH: m.headerH,
                        metaRows: m.metaRows, pills: m.pills,
                        isCompact: m.isCompact,
                        groupKey: b.key
                    });
                });
                curX += b.w + boxGapX;
            }
            maxRight = Math.max(maxRight, curX - boxGapX);
            curY += rowMaxH + boxGapY;
        }

        const bounds = { minX: -18, minY: -8, maxX: maxRight + 18, maxY: curY + 10 };
        return { pos, bands, containers, subBoxes, bounds };
    }

    /* Nested mode (Default): Top Band = Business Subdomains (Role sub-zone + Domain Core sub-zone);
       Bottom Band = Shared Foundation (Platform.Protocol, Platform.Infrastructure, __host__). */
    const domainBlocks = new Map();
    const foundationBlocks = new Map();

    for (const rec of nodes) {
        if (rec.domainId) {
            if (!domainBlocks.has(rec.domainId)) domainBlocks.set(rec.domainId, []);
            domainBlocks.get(rec.domainId).push(rec);
        } else {
            const fk = rec.tier === "platform" ? (rec.platformModule ?? "Platform") : "__host__";
            if (!foundationBlocks.has(fk)) foundationBlocks.set(fk, []);
            foundationBlocks.get(fk).push(rec);
        }
    }

    const domEntries = [...domainBlocks.entries()]
        .map(([domId, list]) => {
            const roleBuckets = new Map();
            const coreList = [];
            for (const rec of list) {
                if (rec.tier === "role" && rec.roleId) {
                    if (!roleBuckets.has(rec.roleId)) roleBuckets.set(rec.roleId, []);
                    roleBuckets.get(rec.roleId).push(rec);
                } else {
                    coreList.push(rec);
                }
            }
            const zones = [];
            for (const [roleId, rList] of roleBuckets.entries()) {
                const rh = model.roleHealthMap?.[roleId];
                rList.sort((a, b) => a.stratum - b.stratum || b.totalDegree - a.totalDegree || blockTitle(a, lang).localeCompare(blockTitle(b, lang)));
                const remoteBadge = rh && !rh.isActiveOnCurrentHost
                    ? `${t.structure.runtimeShort.Inactive} · ${rh.assignedAppId}`
                    : (rh ? (t.structure.runtimeShort[rh.status] ?? rh.status) : t.structure.tierShort.role);
                zones.push({
                    id: `role:${roleId}`,
                    kind: "role",
                    title: roleId,
                    badge: displayFields?.health ? remoteBadge : t.structure.tierShort.role,
                    role: displayFields?.health && rh ? (RUNTIME_STATUS_ROLE[rh.status] ?? "primary") : "primary",
                    runtimeStatus: rh?.status ?? "Healthy",
                    isDashed: Boolean(displayFields?.health && rh?.isActiveOnCurrentHost === false),
                    list: rList
                });
            }
            if (coreList.length > 0) {
                coreList.sort((a, b) => a.stratum - b.stratum || b.totalDegree - a.totalDegree || blockTitle(a, lang).localeCompare(blockTitle(b, lang)));
                zones.push({
                    id: `core:${domId}`,
                    kind: "domainCore",
                    title: `Domains.${domId}`,
                    badge: t.structure.tierShort.domainCore,
                    role: "third",
                    runtimeStatus: null,
                    isDashed: false,
                    list: coreList
                });
            }

            const domMeta = model.domains.find(d => d.id === domId);
            const statusOrder = { Unhealthy: 0, Degraded: 1, Healthy: 2, Inactive: 3 };
            return {
                domId,
                label: domainLabel(domId, model.domainCatalog, lang),
                count: list.length,
                runtimeStatus: domMeta?.runtimeStatus ?? "Healthy",
                runtimeRole: domMeta?.runtimeRole ?? "primary",
                priority: statusOrder[domMeta?.runtimeStatus ?? "Healthy"] ?? 5,
                zones
            };
        })
        .sort((a, b) => (a.priority - b.priority) || (b.count - a.count) || a.domId.localeCompare(b.domId));

    const padOuter = 14;
    const domHeaderH = 40;
    const zoneHeaderH = 30;
    const zonePad = 11;
    const zoneGapX = 14;
    const zoneGapY = 14;
    const domGapX = 26;
    const domGapY = 24;

    const sizedDoms = domEntries.map(d => {
        const sizedZones = d.zones.map(z => {
            const innerCols = dynamicCols(z.list.length, cardW + cardGapX, avgCardH + cardGapY, 1.32, 10);
            const grid = measureCardGrid(z.list, innerCols, cardGapY, metricsFn);
            const zw = zonePad * 2 + innerCols * cardW + (innerCols - 1) * cardGapX;
            const zh = zoneHeaderH + zonePad * 2 + grid.totalH;
            return { ...z, grid, innerCols, w: zw, h: zh };
        });
        const zoneRowBudget = computeDynamicRowWidth(sizedZones, zoneGapX, Math.max(1.35, vpAspect));
        const zoneRows = sizedZones.length <= 2 ? [sizedZones] : packBoxesIntoRows(sizedZones, zoneGapX, zoneRowBudget);
        const maxZoneRowW = Math.max(0, ...zoneRows.map(r => r.reduce((s, z) => s + z.w, 0) + Math.max(0, r.length - 1) * zoneGapX));
        const totalZoneH = zoneRows.reduce((s, r) => s + Math.max(...r.map(z => z.h)), 0) + Math.max(0, zoneRows.length - 1) * zoneGapY;
        return {
            ...d,
            zoneRows,
            w: Math.max(272, padOuter * 2 + maxZoneRowW),
            h: domHeaderH + padOuter * 2 + Math.max(88, totalZoneH)
        };
    });

    const maxRowWidth = computeDynamicRowWidth(sizedDoms, domGapX, vpAspect);
    const packedRows = packBoxesIntoRows(sizedDoms, domGapX, maxRowWidth);

    let curY = 40;
    let maxCanvasW = 680;

    if (packedRows.length > 0) {
        const bandTopY = 0;
        for (const row of packedRows) {
            const rowH = Math.max(...row.map(d => d.h));
            let curX = 16;
            for (const d of row) {
                const domH = balancedBoxHeight(d.h, rowH);
                const domRole = displayFields?.health
                    ? (d.runtimeStatus === "Unhealthy" ? "error" : d.runtimeStatus === "Degraded" ? "warning" : d.runtimeStatus === "Inactive" ? "neutral" : "primary")
                    : "primary";
                containers.push({
                    id: `dom:${d.domId}`,
                    title: d.label,
                    sub: d.domId,
                    role: domRole,
                    icon: "Workspace",
                    runtimeStatus: d.runtimeStatus,
                    count: d.count,
                    headerH: domHeaderH,
                    x: curX,
                    y: curY,
                    w: d.w,
                    h: domH,
                    isDashed: Boolean(displayFields?.health && d.runtimeStatus === "Inactive")
                });

                let zy = curY + domHeaderH + padOuter;
                const singleZoneRow = d.zoneRows.length === 1;
                const availSingleZoneH = domH - domHeaderH - padOuter * 2;
                for (const zRow of d.zoneRows) {
                    const zRowMaxH = singleZoneRow ? availSingleZoneH : Math.max(...zRow.map(z => z.h));
                    let zx = curX + padOuter;
                    for (const z of zRow) {
                        const zh = balancedBoxHeight(z.h, zRowMaxH);
                        subBoxes.push({
                            id: z.id,
                            title: z.title,
                            badge: z.badge,
                            role: z.role,
                            kind: z.kind,
                            headerH: zoneHeaderH,
                            isDashed: z.isDashed,
                            x: zx,
                            y: zy,
                            w: z.w,
                            h: zh
                        });
                        z.grid.items.forEach(({ rec, m }, idx) => {
                            const ic = idx % z.innerCols;
                            const ir = Math.floor(idx / z.innerCols);
                            pos.set(rec.key, {
                                key: rec.key,
                                record: rec,
                                x: zx + zonePad + ic * (cardW + cardGapX) + m.w / 2,
                                y: zy + zoneHeaderH + zonePad + z.grid.rowTops[ir] + m.h / 2,
                                w: m.w,
                                h: m.h,
                                headerH: m.headerH,
                                metaRows: m.metaRows, pills: m.pills,
                                isCompact: m.isCompact,
                                groupKey: `dom:${d.domId}`
                            });
                        });
                        zx += z.w + zoneGapX;
                    }
                    zy += zRowMaxH + zoneGapY;
                }
                curX += d.w + domGapX;
            }
            maxCanvasW = Math.max(maxCanvasW, curX - domGapX + 16);
            curY += rowH + domGapY;
        }
        bands.push({
            id: "subdomains",
            title: t.structure.subdomainsBand,
            role: "primary",
            x: 0,
            y: bandTopY,
            w: maxCanvasW,
            h: curY - domGapY + 16
        });
    }

    /* Bottom Shared Foundation Band: Platform.Protocol, Platform.Infrastructure, __host__ */
    const foundEntries = [...foundationBlocks.entries()]
        .map(([key, list]) => {
            const sorted = [...list].sort((a, b) => a.stratum - b.stratum || b.totalDegree - a.totalDegree || blockTitle(a, lang).localeCompare(blockTitle(b, lang)));
            const isHost = key === "__host__";
            const innerCols = dynamicCols(sorted.length, cardW + cardGapX, avgCardH + cardGapY, 2.2, 12);
            const grid = measureCardGrid(sorted, innerCols, cardGapY, metricsFn);
            const w = padOuter * 2 + innerCols * cardW + (innerCols - 1) * cardGapX;
            const h = domHeaderH + padOuter * 2 + grid.totalH;
            return {
                key,
                title: key,
                sub: isHost ? t.structure.tiers.host : t.structure.platformShared,
                role: isHost ? "neutral" : "info",
                icon: isHost ? "Server" : "Package",
                runtimeStatus: isHost ? "HostActive" : "Shared",
                sorted,
                grid,
                innerCols,
                w,
                h
            };
        })
        .sort((a, b) => (a.key === "__host__" ? 1 : b.key === "__host__" ? -1 : b.sorted.length - a.sorted.length));

    if (foundEntries.length > 0) {
        const bandTopY = curY + 10;
        const foundBudget = Math.max(maxCanvasW - 32, computeDynamicRowWidth(foundEntries, domGapX, vpAspect));
        const foundRows = packBoxesIntoRows(foundEntries, domGapX, foundBudget);
        let fy = bandTopY + 40;
        for (const fRow of foundRows) {
            const rowH = Math.max(...fRow.map(f => f.h));
            let fx = 16;
            for (const f of fRow) {
                const boxH = balancedBoxHeight(f.h, rowH);
                containers.push({
                    id: `found:${f.key}`,
                    title: f.title,
                    sub: f.sub,
                    role: f.role,
                    icon: f.icon,
                    runtimeStatus: f.runtimeStatus,
                    count: f.sorted.length,
                    headerH: domHeaderH,
                    x: fx,
                    y: fy,
                    w: f.w,
                    h: boxH,
                    isDashed: false
                });
                f.grid.items.forEach(({ rec, m }, idx) => {
                    const ic = idx % f.innerCols;
                    const ir = Math.floor(idx / f.innerCols);
                    pos.set(rec.key, {
                        key: rec.key,
                        record: rec,
                        x: fx + padOuter + ic * (cardW + cardGapX) + m.w / 2,
                        y: fy + domHeaderH + padOuter + f.grid.rowTops[ir] + m.h / 2,
                        w: m.w,
                        h: m.h,
                        headerH: m.headerH,
                        metaRows: m.metaRows, pills: m.pills,
                        isCompact: m.isCompact,
                        groupKey: `found:${f.key}`
                    });
                });
                fx += f.w + domGapX;
            }
            maxCanvasW = Math.max(maxCanvasW, fx - domGapX + 16);
            fy += rowH + domGapY;
        }
        const bandH = (fy - domGapY) - bandTopY + 16;
        bands.push({
            id: "foundation",
            title: t.structure.foundationBand,
            role: "info",
            x: 0,
            y: bandTopY,
            w: maxCanvasW,
            h: bandH
        });
        for (const b of bands) b.w = maxCanvasW;
        curY = bandTopY + bandH + 14;
    }

    const bounds = { minX: -16, minY: -12, maxX: maxCanvasW + 16, maxY: Math.max(220, curY + 6) };
    return { pos, bands, containers, subBoxes, bounds };
}

/* ---------- Layout 4: Tag & Dimension Cluster Atlas (groups mode with collapsible fallback band) ---------- */
function computeGroupsLayout(model, nodes, groupBy, lang, t, displayFields, copy, isCompact, vpAspect, expandedFallbacks, selectedKey, text) {
    const dim = ["tag", "owner", "domain", "role", "structure"].includes(groupBy) ? groupBy : "tag";
    const bucketMap = new Map();
    for (const rec of nodes) {
        const gk = groupKeyForBlock(rec, dim);
        if (!bucketMap.has(gk)) bucketMap.set(gk, []);
        bucketMap.get(gk).push(rec);
    }

    const metricsFn = rec => cardMetrics(rec, displayFields, "groups", dim, copy, false, isCompact, text);
    const cardW = isCompact ? COMPACT_CARD_W : CARD_W;
    const avgCardH = isCompact ? COMPACT_CARD_H : 88;
    const cardGapY = isCompact ? 12 : 18;
    const cardGapX = isCompact ? 14 : 18;
    const boxPad = 14;
    const boxHeaderH = 46;
    const boxGapX = 24;
    const boxGapY = 24;

    const secondaryCounts = new Map();
    if (dim === "tag") {
        for (const record of nodes) {
            const primary = groupKeyForBlock(record, dim).toLowerCase();
            for (const tag of new Set(record.tags.map(tag => tag.toLowerCase()))) {
                if (tag !== primary) secondaryCounts.set(tag, (secondaryCounts.get(tag) ?? 0) + 1);
            }
        }
    }

    const allBuckets = [...bucketMap.entries()]
        .map(([key, list]) => {
            const meta = describeGroup(model, dim, key, lang, t);
            const sorted = [...list].sort((a, b) => a.stratum - b.stratum || b.totalDegree - a.totalDegree || blockTitle(a, lang).localeCompare(blockTitle(b, lang)));
            const secondaryMatches = dim === "tag" && key !== UNTAGGED_KEY
                ? (secondaryCounts.get(key.toLowerCase()) ?? 0)
                : 0;
            const isMuted = key === UNTAGGED_KEY || key === UNASSIGNED_OWNER;
            return { key, meta, sorted, secondaryMatches, isMuted };
        })
        .sort((a, b) =>
            (Number(a.isMuted) - Number(b.isMuted))
            || (a.meta.sortOrder - b.meta.sortOrder)
            || (b.sorted.length - a.sorted.length)
            || a.meta.label.localeCompare(b.meta.label)
        );

    const regularRaw = allBuckets.filter(b => !b.isMuted);
    const fallbackRaw = regularRaw.length > 0 ? allBuckets.filter(b => b.isMuted) : [];
    const primaryRaw = regularRaw.length > 0 ? regularRaw : allBuckets;

    const sizedPrimary = primaryRaw.map(c => {
        const innerCols = dynamicCols(c.sorted.length, cardW + cardGapX, avgCardH + cardGapY, regularRaw.length === 0 ? 1.85 : 1.35, regularRaw.length === 0 ? 14 : 10);
        const grid = measureCardGrid(c.sorted, innerCols, cardGapY, metricsFn);
        const w = boxPad * 2 + innerCols * cardW + (innerCols - 1) * cardGapX;
        const h = boxHeaderH + boxPad * 2 + grid.totalH;
        return { ...c, grid, innerCols, w, h };
    });

    const maxRowWidth = computeDynamicRowWidth(sizedPrimary, boxGapX, vpAspect);
    const rows = packBoxesIntoRows(sizedPrimary, boxGapX, maxRowWidth);

    const pos = new Map();
    const containers = [];
    let curY = 12;
    let maxRight = 460;

    for (const row of rows) {
        const rowH = Math.max(...row.map(c => c.h));
        let curX = 12;
        for (const c of row) {
            const boxH = balancedBoxHeight(c.h, rowH);
            containers.push({
                id: c.key,
                title: c.meta.label,
                sub: c.secondaryMatches > 0 ? `${c.meta.sub} · ${copy.crossMatches(c.secondaryMatches)}` : c.meta.sub,
                role: c.meta.role,
                icon: c.meta.icon,
                runtimeStatus: c.meta.runtimeStatus,
                count: c.sorted.length,
                secondaryMatches: c.secondaryMatches,
                headerH: boxHeaderH,
                x: curX,
                y: curY,
                w: c.w,
                h: boxH,
                isDashed: c.isMuted || Boolean(displayFields?.health && c.meta.runtimeStatus === "Inactive"),
                collapsible: false,
                isCollapsed: false
            });
            c.grid.items.forEach(({ rec, m }, idx) => {
                const ic = idx % c.innerCols;
                const ir = Math.floor(idx / c.innerCols);
                pos.set(rec.key, {
                    key: rec.key,
                    record: rec,
                    x: curX + boxPad + ic * (cardW + cardGapX) + m.w / 2,
                    y: curY + boxHeaderH + boxPad + c.grid.rowTops[ir] + m.h / 2,
                    w: m.w,
                    h: m.h,
                    headerH: m.headerH,
                    metaRows: m.metaRows, pills: m.pills,
                    isCompact: m.isCompact,
                    groupKey: c.key
                });
            });
            curX += c.w + boxGapX;
        }
        maxRight = Math.max(maxRight, curX - boxGapX + 12);
        curY += rowH + boxGapY;
    }

    /* Dedicated full-width bottom band for fallback buckets (Untagged / Unassigned Owner) so giant fallback sets
       never stretch compact labeled clusters and can fold cleanly on real-scale catalogs. */
    const topContentW = Math.max(580, maxRight - 24);
    for (const fb of fallbackRaw) {
        const collapsible = fb.sorted.length >= FALLBACK_COLLAPSE_THRESHOLD;
        const hasSelectedInside = Boolean(selectedKey && fb.sorted.some(r => r.key === selectedKey));
        const isCollapsed = collapsible && !expandedFallbacks.has(fb.key) && !hasSelectedInside;

        if (isCollapsed) {
            const barH = 54;
            const barW = Math.max(580, topContentW);
            containers.push({
                id: fb.key,
                title: fb.meta.label,
                sub: copy.fallbackCollapsedHint,
                role: fb.meta.role,
                icon: fb.meta.icon,
                runtimeStatus: fb.meta.runtimeStatus,
                count: fb.sorted.length,
                secondaryMatches: 0,
                headerH: barH,
                x: 12,
                y: curY,
                w: barW,
                h: barH,
                isDashed: true,
                isFallbackBand: true,
                collapsible: true,
                isCollapsed: true
            });
            maxRight = Math.max(maxRight, 12 + barW + 12);
            curY += barH + boxGapY;
            continue;
        }

        const idealCols = dynamicCols(fb.sorted.length, cardW + cardGapX, avgCardH + cardGapY, 2.5, 14);
        const fitCols = Math.max(1, Math.floor((topContentW - boxPad * 2 + cardGapX) / (cardW + cardGapX)));
        const innerCols = Math.min(fb.sorted.length, Math.max(idealCols, Math.min(14, fitCols)));
        const grid = measureCardGrid(fb.sorted, innerCols, cardGapY, metricsFn);
        const w = Math.max(topContentW, boxPad * 2 + innerCols * cardW + (innerCols - 1) * cardGapX);
        const h = boxHeaderH + boxPad * 2 + grid.totalH;

        containers.push({
            id: fb.key,
            title: fb.meta.label,
            sub: fb.meta.sub,
            role: fb.meta.role,
            icon: fb.meta.icon,
            runtimeStatus: fb.meta.runtimeStatus,
            count: fb.sorted.length,
            secondaryMatches: 0,
            headerH: boxHeaderH,
            x: 12,
            y: curY,
            w,
            h,
            isDashed: true,
            isFallbackBand: true,
            collapsible,
            isCollapsed: false
        });
        grid.items.forEach(({ rec, m }, idx) => {
            const ic = idx % innerCols;
            const ir = Math.floor(idx / innerCols);
            pos.set(rec.key, {
                key: rec.key,
                record: rec,
                x: 12 + boxPad + ic * (cardW + cardGapX) + m.w / 2,
                y: curY + boxHeaderH + boxPad + grid.rowTops[ir] + m.h / 2,
                w: m.w,
                h: m.h,
                headerH: m.headerH,
                metaRows: m.metaRows, pills: m.pills,
                isCompact: m.isCompact,
                groupKey: fb.key
            });
        });
        maxRight = Math.max(maxRight, 12 + w + 12);
        curY += h + boxGapY;
    }

    const bounds = { minX: -12, minY: -8, maxX: maxRight + 12, maxY: Math.max(220, curY + 6) };
    return { dim, pos, containers, bounds };
}

/* ---------- Layout 5: Force Constellation (scale-adaptive ticks, spacing & wide isolated dock) ---------- */
export function createForceSeed(data, options) {
    const { nodes, edges } = data;
    const { groupBy, forceDistance: distance, forceStrength: strength } = options;
    const connected = nodes.filter(n => !n.isIsolated);
    const isolated = nodes.filter(n => n.isIsolated);
    const useGroups = groupBy && groupBy !== "none";
    const scaleSpread = Math.max(1, Math.sqrt(Math.max(1, connected.length) / 42));

    const groupCentroids = new Map();
    if (useGroups && connected.length > 0) {
        const gKeys = [...new Set(connected.map(n => groupKeyForBlock(n, groupBy)))];
        const cols = Math.ceil(Math.sqrt(gKeys.length * 1.45));
        const gxGap = Math.round(360 * Math.min(2.4, scaleSpread));
        const gyGap = Math.round(270 * Math.min(2.4, scaleSpread));
        const rows = Math.ceil(gKeys.length / cols);
        gKeys.forEach((gk, idx) => {
            const c = idx % cols;
            const r = Math.floor(idx / cols);
            groupCentroids.set(gk, {
                x: (c - (cols - 1) / 2) * gxGap,
                y: (r - (rows - 1) / 2) * gyGap
            });
        });
    }

    const stratumSpacing = Math.round(305 * Math.min(2.6, scaleSpread));
    const simNodes = connected.map((rec, i) => {
        const r = nodeRadius(rec);
        const gk = useGroups ? groupKeyForBlock(rec, groupBy) : "all";
        const cent = useGroups ? (groupCentroids.get(gk) ?? { x: 0, y: 0 }) : { x: (rec.stratum - 2) * stratumSpacing, y: 0 };
        const angle = (i * 2.399963) % (Math.PI * 2);
        const spread = (32 + (i % 8) * 20) * Math.min(2.2, scaleSpread);
        return {
            key: rec.key,
            record: rec,
            groupKey: gk,
            r,
            outerR: rec.isEntry ? r + 5 : r,
            x: cent.x + Math.cos(angle) * spread,
            y: cent.y + Math.sin(angle) * spread
        };
    });

    const nodeIndex = new Map(simNodes.map((n, i) => [n.key, i]));
    const groupIndex = new Map([...groupCentroids.keys()].map((key, i) => [key, i]));
    const seed = Float64Array.from(simNodes.flatMap(n => [n.x, n.y, n.r, groupIndex.get(n.groupKey) ?? 0, n.record.stratum]));
    const links = Uint32Array.from(edges.filter(e => nodeIndex.has(e.source) && nodeIndex.has(e.target))
        .flatMap(e => [nodeIndex.get(e.source), nodeIndex.get(e.target)]));
    const centroids = Float64Array.from([...groupCentroids.values()].flatMap(p => [p.x, p.y]));
    const ticks = simNodes.length > 500 ? 110 : simNodes.length > 200 ? 160 : 230;
    return { simNodes, isolated, useGroups, job: { seed, links, groupCentroids: centroids, stratumSpacing, ticks, distance, strength, useGroups } };
}

export function finalizeForceLayout(data, options, textMeasurer, seed, coordinates) {
    const { model, lang, t } = data;
    const { groupBy } = options;
    const { isolated, useGroups } = seed;
    const simNodes = seed.simNodes.map((n, i) => ({ ...n, x: coordinates[2 * i], y: coordinates[2 * i + 1] }));
    const pos = new Map();
    let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
    for (const n of simNodes) {
        pos.set(n.key, n);
        minX = Math.min(minX, n.x - 86);
        maxX = Math.max(maxX, n.x + 86);
        minY = Math.min(minY, n.y - 46);
        maxY = Math.max(maxY, n.y + 66);
    }

    const clusterHulls = [];
    if (useGroups && simNodes.length > 0) {
        const byGroup = new Map();
        for (const n of simNodes) {
            if (!byGroup.has(n.groupKey)) byGroup.set(n.groupKey, []);
            byGroup.get(n.groupKey).push(n);
        }
        for (const [gk, list] of byGroup.entries()) {
            const gMinX = Math.min(...list.map(n => n.x - n.r - 48));
            const gMaxX = Math.max(...list.map(n => n.x + n.r + 48));
            const gMinY = Math.min(...list.map(n => n.y - n.r - 36));
            const gMaxY = Math.max(...list.map(n => n.y + n.r + 46));
            const meta = describeGroup(model, groupBy, gk, lang, t);
            clusterHulls.push({
                key: gk,
                meta,
                count: list.length,
                x: gMinX,
                y: gMinY,
                w: gMaxX - gMinX,
                h: gMaxY - gMinY
            });
            minX = Math.min(minX, gMinX - 8);
            maxX = Math.max(maxX, gMaxX + 8);
            minY = Math.min(minY, gMinY - 12);
            maxY = Math.max(maxY, gMaxY + 8);
        }
    }

    if (!Number.isFinite(minX)) {
        minX = -320; maxX = 320; minY = -120; maxY = 120;
    }

    let isoTray = null;
    if (isolated.length > 0) {
        const stepX = 168;
        const perRow = Math.min(18, Math.max(4, Math.floor((maxX - minX) / stepX), Math.ceil(Math.sqrt(isolated.length * 2.4))));
        const rows = Math.ceil(isolated.length / perRow);
        const trayW = Math.max(420, Math.min(perRow, isolated.length) * stepX + 40);
        const centerX = (minX + maxX) / 2;
        const trayX = centerX - trayW / 2;
        const trayY = maxY + 38;
        const trayH = 38 + rows * 88;
        isoTray = { x: trayX, y: trayY, w: trayW, h: trayH, count: isolated.length };

        isolated.forEach((rec, i) => {
            const col = i % perRow;
            const row = Math.floor(i / perRow);
            const rowCount = Math.min(perRow, isolated.length - row * perRow);
            const rowSpan = (rowCount - 1) * stepX;
            const rx = centerX - rowSpan / 2 + col * stepX;
            const ry = trayY + 56 + row * 88;
            const r = 15;
            pos.set(rec.key, {
                key: rec.key,
                record: rec,
                groupKey: useGroups ? groupKeyForBlock(rec, groupBy) : "all",
                r,
                outerR: rec.isEntry ? r + 5 : r,
                x: rx,
                y: ry,
                isIsolatedPos: true
            });
        });

        minX = Math.min(minX, trayX - 18);
        maxX = Math.max(maxX, trayX + trayW + 18);
        maxY = Math.max(maxY, trayY + trayH + 18);
    }

    return populateScene(data, options, textMeasurer, { pos, isoTray, clusterHulls, bounds: { minX, minY, maxX, maxY } });
}

/* ---------- Layout 6: Chord Callout Labels (collision-free two-side vertical sweep) ---------- */
function computeChordLabelLayout(groups, ids, meta, radius, text) {
    const labelOuter = radius + 24;
    const elbowR = radius + 40;
    const colOffsetX = radius + 60;
    const minDy = 23;

    const raw = groups.map(g => {
        const mid = (g.startAngle + g.endAngle) / 2 - Math.PI / 2;
        const cos = Math.cos(mid);
        const sin = Math.sin(mid);
        const side = cos >= 0 ? "right" : "left";
        const m = meta[g.index];
        return {
            index: g.index,
            id: ids[g.index],
            meta: m,
            side,
            mid,
            anchorX: cos * labelOuter,
            anchorY: sin * labelOuter,
            elbowX: cos * elbowR,
            elbowY: sin * elbowR,
            labelX: side === "right" ? colOffsetX : -colOffsetX,
            labelY: sin * (radius + 48),
            text: `${text.truncate(m.label ?? ids[g.index], text.chordFont, 134)} (${m.count})`
        };
    });

    const resolveSide = list => {
        list.sort((a, b) => a.labelY - b.labelY);
        for (let i = 1; i < list.length; i++) {
            if (list[i].labelY - list[i - 1].labelY < minDy) {
                list[i].labelY = list[i - 1].labelY + minDy;
            }
        }
        const limit = radius + 82;
        if (list.length > 0 && list[list.length - 1].labelY > limit) {
            const shift = list[list.length - 1].labelY - limit;
            list[list.length - 1].labelY -= shift;
            for (let i = list.length - 2; i >= 0; i--) {
                if (list[i + 1].labelY - list[i].labelY < minDy) {
                    list[i].labelY = list[i + 1].labelY - minDy;
                }
            }
        }
    };

    const left = raw.filter(r => r.side === "left");
    const right = raw.filter(r => r.side === "right");
    resolveSide(left);
    resolveSide(right);

    const all = [...left, ...right];
    const estTextW = item => text.measure(item.text, text.chordFont) + 16;
    let minX = -(radius + 54), maxX = radius + 54, minY = -(radius + 54), maxY = radius + 54;
    for (const item of all) {
        const w = estTextW(item);
        item.textWidth = w - 16;
        if (item.side === "left") minX = Math.min(minX, item.labelX - w);
        else maxX = Math.max(maxX, item.labelX + w);
        minY = Math.min(minY, item.labelY - 14);
        maxY = Math.max(maxY, item.labelY + 14);
    }

    return { items: all, bounds: { minX: minX - 10, minY: minY - 10, maxX: maxX + 10, maxY: maxY + 10 } };
}


function layoutText(measurer, options) {
    return { ...measurer, pillFont: `600 10px ${options.fonts?.body ?? "sans-serif"}`,
        chordFont: `550 11.5px ${options.fonts?.body ?? "sans-serif"}` };
}

const emptyBounds = () => ({ minX: -200, minY: -120, maxX: 200, maxY: 120 });

/** Return a scene without touching the DOM. Force uses createForceSeed/finalizeForceLayout instead. */
export function computeGraphLayout(data, options, textMeasurer) {
    const { model, nodes, edges, lang, copy, t } = data;
    const { mode, groupBy, displayFields, compactCards, structureLayout, vpAspect = 1.55,
        expandedFallbacks = new Set(), selectedKey } = options;
    const text = layoutText(textMeasurer, options);
    if (!nodes.length) return populateScene(data, options, textMeasurer, { pos: new Map(), bounds: emptyBounds() });
    let layout;
    switch (mode) {
        case "trace": {
            const traceResult = { nodes: new Map(data.hops.map(hop => {
                const record = model.recordByKey.get(hop.key);
                return [hop.key, { ...hop, record, isEntry: record.isEntry }];
            })), edges };
            layout = computeTraceLayout(traceResult, lang, displayFields, copy, compactCards, text);
            break;
        }
        case "layered":
            layout = groupBy === "none"
                ? computeFlatLayeredLayout(nodes, edges, lang, displayFields, copy, compactCards, vpAspect, text)
                : computeSwimlaneLayeredLayout(model, nodes, groupBy, lang, t, displayFields, copy, compactCards, text);
            break;
        case "structure":
            layout = computeStructureLayout(model, nodes, structureLayout, lang, t, displayFields, copy, compactCards, vpAspect, text);
            break;
        case "groups":
            layout = computeGroupsLayout(model, nodes, groupBy, lang, t, displayFields, copy, compactCards, vpAspect,
                expandedFallbacks, selectedKey, text);
            break;
        case "chord": return computeChordLayout(data, options, textMeasurer);
        default: throw new Error("Force scenes require finalized simulation coordinates.");
    }
    return populateScene(data, options, textMeasurer, layout);
}

/** Persist selection-driven fallback expansion across subsequent view-only updates. */
export function expandSelectedFallback(data, view, expandedFallbacks) {
    if (view.mode !== "groups" || !view.selectedKey) return false;
    const record = data.model.recordByKey.get(view.selectedKey);
    if (!record) return false;
    const key = groupKeyForBlock(record, view.groupBy);
    if (key !== UNTAGGED_KEY && key !== UNASSIGNED_OWNER || expandedFallbacks.has(key)) return false;
    expandedFallbacks.add(key);
    return true;
}

export function computeChordLayout(data, options, textMeasurer) {
    const flow = options.dimensionFlow ?? computeDimensionFlowMatrix(data.model, data.nodes, data.edges, options.groupBy);
    const { ids, meta, matrix, edgeTotal } = flow;
    const activeCount = ids.length;
    const padAngle = activeCount > 1 ? Math.min(0.05, (0.25 * Math.PI * 2) / activeCount) : 0;
    const radius = Math.max(186, activeCount * 3);
    const arcWidth = 18;
    const chords = d3.chordDirected().padAngle(padAngle).sortSubgroups(d3.descending).sortChords(d3.descending)(matrix);
    const neighbors = new Map(ids.map(key => [key, new Set()]));
    const ribbons = chords.map(chord => {
        const source = ids[chord.source.index], target = ids[chord.target.index];
        neighbors.get(source).add(target);
        neighbors.get(target).add(source);
        return { ...chord, sourceKey: source, targetKey: target, role: meta[chord.source.index].role,
            sourceLabel: meta[chord.source.index].label, targetLabel: meta[chord.target.index].label };
    });
    const groups = chords.groups.map(group => ({ ...group, id: ids[group.index], meta: meta[group.index], neighbors: neighbors.get(ids[group.index]) }));
    const labels = computeChordLabelLayout(groups, ids, meta, radius, layoutText(textMeasurer, options));
    const chordsByGroup = new Map(ids.map(id => [id, []]));
    for (const ribbon of ribbons) {
        chordsByGroup.get(ribbon.sourceKey).push(ribbon);
        if (ribbon.targetKey !== ribbon.sourceKey) chordsByGroup.get(ribbon.targetKey).push(ribbon);
    }
    const scene = populateScene(data, options, textMeasurer, { pos: new Map(), bounds: activeCount ? labels.bounds : emptyBounds() });
    return { ...scene, chord: { groups, ribbons, chordsByGroup, radius, arcWidth, edgeTotal, padAngle, ids },
        chordCallouts: labels.items };
}

function addToIndex(index, key, value) {
    let list = index.get(key);
    if (!list) index.set(key, list = []);
    list.push(value);
}

/** Precompute all indices once; interaction never scans the source snapshot or constructs link geometry. */
function populateScene(data, options, textMeasurer, layout) {
    const { pos } = layout;
    const { mode, displayFields } = options;
    const nodes = [...pos.values()];
    const outAdj = new Map(), inAdj = new Map(), incidentEdgesByKey = new Map();
    const tagIndex = new Map(), groupIndex = new Map();
    for (const node of nodes) {
        outAdj.set(node.key, []);
        inAdj.set(node.key, []);
        incidentEdgesByKey.set(node.key, []);
        addToIndex(groupIndex, node.groupKey, node.key);
        for (const tag of node.record.tags) {
            const normalized = tag.toLowerCase();
            let members = tagIndex.get(normalized);
            if (!members) tagIndex.set(normalized, members = new Set());
            members.add(node.key);
        }
    }

    const edges = [], crossEdges = [], routingEdges = [];
    const domainCross = mode === "trace" || mode === "layered" && !layout.isMatrix;
    const geometryFor = mode === "force" ? constellationEdgeGeometry
        : mode === "trace" || mode === "layered" ? horizontalFlowGeometry : boxEdgeGeometry;
    for (const reference of data.edges) {
        const src = pos.get(reference.source), tgt = pos.get(reference.target);
        if (!src || !tgt) continue;
        const isCross = domainCross ? src.record.domainId !== tgt.record.domainId : src.groupKey !== tgt.groupKey;
        const role = mode === "trace" ? (src.signedHop < 0 ? "success" : "info") : src.record.role;
        const visual = resolveEdgeVisual(reference, role, isCross, displayFields, mode, data.copy);
        if (mode === "force" && !visual.isRouting) visual.opacity = Math.min(0.6, visual.opacity);
        const edge = { ...reference, src, tgt, isCross, visual, geometry: geometryFor(src, tgt) };
        edges.push(edge);
        outAdj.get(edge.source).push(edge.target);
        inAdj.get(edge.target).push(edge.source);
        incidentEdgesByKey.get(edge.source).push(edge);
        if (edge.source !== edge.target) incidentEdgesByKey.get(edge.target).push(edge);
        if (isCross) crossEdges.push(edge);
        if (visual.isRouting) routingEdges.push(edge);
    }
    const scene = { ...layout, mode, nodes, edges, outAdj, inAdj, incidentEdgesByKey, tagIndex, groupIndex, crossEdges, routingEdges };
    scene.callouts = placeEdgeCallouts(edges, textMeasurer, options);
    includeEdgeBounds(scene);
    return scene;
}

function placeEdgeCallouts(edges, textMeasurer, options) {
    const font = layoutText(textMeasurer, options).pillFont;
    const grid = createSpatialGrid(120);
    const callouts = [];
    for (const edge of edges) {
        if (!edge.visual.callout) continue;
        const x = edge.geometry.midX;
        let y = edge.geometry.midY;
        const w = Math.ceil(textMeasurer.measure(edge.visual.callout, font) + 16);
        while (true) {
            const neighbors = grid.queryRect(x - w / 2 - 5, y - 11, x + w / 2 + 5, y + 11);
            if (!neighbors.length) break;
            y = Math.max(...neighbors.map(item => item.y + 22), y + 22);
        }
        const callout = { edge, x, y, w, h: 18 };
        edge.callout = callout;
        callouts.push(callout);
        grid.insert(callout, x - w / 2, y - 9, x + w / 2, y + 9);
    }
    return callouts;
}

function includeEdgeBounds(scene) {
    const bounds = scene.bounds;
    for (const { geometry: { bbox } } of scene.edges) {
        bounds.minX = Math.min(bounds.minX, bbox.minX - 8);
        bounds.minY = Math.min(bounds.minY, bbox.minY - 8);
        bounds.maxX = Math.max(bounds.maxX, bbox.maxX + 8);
        bounds.maxY = Math.max(bounds.maxY, bbox.maxY + 8);
    }
    for (const { x, y, w, h } of scene.callouts) {
        bounds.minX = Math.min(bounds.minX, x - w / 2);
        bounds.maxX = Math.max(bounds.maxX, x + w / 2);
        bounds.minY = Math.min(bounds.minY, y - h / 2);
        bounds.maxY = Math.max(bounds.maxY, y + h / 2);
    }
}

/** Commit the moved force node without running another simulation or disturbing other coordinates. */
export function commitForceDrag(scene, node, textMeasurer, options) {
    for (const edge of scene.incidentEdgesByKey.get(node.key)) {
        edge.geometry = constellationEdgeGeometry(edge.src, edge.tgt);
    }
    if (!node.isIsolatedPos) {
        const hull = scene.clusterHulls.find(h => h.key === node.groupKey);
        if (hull) {
            const members = scene.groupIndex.get(node.groupKey).map(key => scene.pos.get(key)).filter(n => !n.isIsolatedPos);
            hull.x = Math.min(...members.map(n => n.x - n.r - 48));
            hull.y = Math.min(...members.map(n => n.y - n.r - 36));
            hull.w = Math.max(...members.map(n => n.x + n.r + 48)) - hull.x;
            hull.h = Math.max(...members.map(n => n.y + n.r + 46)) - hull.y;
        }
    }
    const bounds = { minX: Infinity, minY: Infinity, maxX: -Infinity, maxY: -Infinity };
    const include = (x, y, w, h) => {
        bounds.minX = Math.min(bounds.minX, x); bounds.minY = Math.min(bounds.minY, y);
        bounds.maxX = Math.max(bounds.maxX, x + w); bounds.maxY = Math.max(bounds.maxY, y + h);
    };
    for (const n of scene.nodes) include(n.x - 86, n.y - 46, 172, 112);
    for (const h of scene.clusterHulls) include(h.x - 8, h.y - 12, h.w + 16, h.h + 20);
    if (scene.isoTray) {
        const { x, y, w, h } = scene.isoTray;
        include(x - 18, y, w + 36, h + 18);
    }
    scene.bounds = bounds;
    scene.callouts = placeEdgeCallouts(scene.edges, textMeasurer, options);
    includeEdgeBounds(scene);
}
