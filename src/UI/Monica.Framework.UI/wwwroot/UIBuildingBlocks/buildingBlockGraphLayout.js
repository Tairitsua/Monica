// Geometry and SVG rendering for the six Building Blocks views.
// The data and localized copy are supplied by the Blazor workbench.

import { describeGroup, groupKeyForBlock } from "./buildingBlockGraphModel.js";

const RUNTIME_STATUS_ROLE = {
    Healthy: "success", Degraded: "warning", Faulted: "error", Inactive: "neutral",
    Shared: "third", HostActive: "primary", Initializing: "info", NotApplicable: "neutral"
};

const UNTAGGED_KEY = "__untagged__";
const UNASSIGNED_OWNER = "__unassigned__";
const blockTitle = record => record.title;
const domainLabel = (id, domains) => domains?.[id] ?? id;

const MIN_SCALE = 0.16;
const MAX_SCALE = 3.2;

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

const ROLE_COLOR = {
    primary: "var(--mud-palette-primary)",
    info: "var(--mud-palette-info)",
    third: "var(--mo-color-role-third)",
    success: "var(--mud-palette-success)",
    warning: "var(--mud-palette-warning)",
    error: "var(--mud-palette-error)",
    neutral: "var(--mud-palette-text-secondary)"
};

const reducedMotion = () => globalThis.matchMedia?.("(prefers-reduced-motion: reduce)").matches ?? false;

function roleColor(role) {
    return ROLE_COLOR[role] ?? ROLE_COLOR.neutral;
}

/* CJK-aware visual glyph width units (1.0 ≈ average lowercase Latin glyph; CJK fullwidth ≈ 1.82). */
function charVisualUnits(ch) {
    const code = ch.charCodeAt(0);
    if (
        (code >= 0x2e80 && code <= 0x9fff)
        || (code >= 0xf900 && code <= 0xfaff)
        || (code >= 0xff00 && code <= 0xffef)
    ) {
        return 1.82;
    }
    if (ch === "M" || ch === "W" || ch === "@") return 1.28;
    if (code >= 65 && code <= 90) return 1.08;
    if ("ilIj1.,:;| -/()".includes(ch)) return 0.56;
    return 0.94;
}

function visualUnits(str) {
    let total = 0;
    for (const ch of String(str ?? "")) total += charVisualUnits(ch);
    return total;
}

function truncateVisual(text, maxUnits) {
    const str = String(text ?? "");
    if (visualUnits(str) <= maxUnits) return str;
    let acc = 0;
    let out = "";
    const limit = Math.max(2, maxUnits - 1.2);
    for (const ch of str) {
        const u = charVisualUnits(ch);
        if (acc + u > limit) break;
        out += ch;
        acc += u;
    }
    return `${out}…`;
}

function estimatePillPx(tok) {
    const textPx = visualUnits(tok.text) * 6.2;
    const pad = tok.dot ? 22 : 15;
    return Math.ceil(Math.max(36, textPx + pad));
}

function nodeRadius(rec) {
    const deg = rec.totalDegree ?? 0;
    if (deg >= 7) return 22;
    if (deg >= 4) return 19;
    if (deg >= 2) return 16.5;
    return 14.5;
}

/** Builds structured metadata pills for a card's bottom compartment.
    - When `displayFields.health` is ON, every card explicitly displays its runtime/routing posture
      (`RunOnRole → flash-integration`, `RunOnRole · 熔断 503`, `远端 · flash-integration`, `正常`, `共享`, etc.).
    - When `displayFields.health` is OFF, all runtime/routing badges disappear cleanly for static architecture view.
    - `displayFields.owner` is strictly OFF by default. */
function buildCardMetaTokens(rec, displayFields, mode, groupBy, copy) {
    const tokens = [];

    if (displayFields?.health) {
        if (rec.requiredRole && rec.tier !== "platform") {
            if (!rec.runtime.isActiveOnCurrentHost) {
                tokens.push({
                    text: copy.routing.remoteRunOnRoleShort(rec.runtime.assignedAppId),
                    role: "primary",
                    kind: "routing",
                    dot: true,
                    emphasized: true
                });
            } else {
                const riskRole = rec.runtime.status === "Faulted"
                    ? "error"
                    : rec.runtime.status === "Degraded"
                        ? "warning"
                        : "info";
                tokens.push({
                    text: copy.routing.localRunOnRoleShort(rec.runtime.status),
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
                emphasized: rec.runtime.status === "Faulted" || rec.runtime.status === "Degraded"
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
        tokens.push({ text: truncateVisual(label, 19), role, kind: "role", dot: false });
    }

    if (displayFields?.owner) {
        if (rec.owner) {
            tokens.push({ text: `@${truncateVisual(rec.owner, 18)}`, role: "success", kind: "owner", dot: true });
        } else {
            tokens.push({ text: copy.unassignedCard, role: "warning", kind: "owner", dot: true });
        }
    }

    if (displayFields?.tags) {
        if (rec.tags.length > 0) {
            const first = rec.primaryTag && rec.primaryTag !== UNTAGGED_KEY ? rec.primaryTag : rec.tags[0];
            const extra = rec.tags.length > 1 ? ` +${rec.tags.length - 1}` : "";
            tokens.push({ text: `#${truncateVisual(first, 12)}${extra}`, role: "info", kind: "tag", dot: false });
        }
    } else if (mode === "groups" && groupBy === "tag" && rec.secondaryTags.length > 0) {
        tokens.push({ text: copy.extraTags(rec.secondaryTags.length), role: "neutral", kind: "tag", dot: false });
    }

    return tokens.slice(0, 4);
}

/** Predicts how many footer pill rows (0, 1, or 2) a card needs inside `cardW`. */
function estimateMetaRowCount(rec, displayFields, mode, groupBy, copy, cardW) {
    const tokens = buildCardMetaTokens(rec, displayFields, mode, groupBy, copy);
    if (tokens.length === 0) return 0;
    const availW = cardW - CARD_PAD_X * 2;
    let row = 1;
    let x = 0;
    for (const tok of tokens) {
        const pw = Math.min(availW, estimatePillPx(tok));
        if (x > 0 && x + PILL_GAP_X + pw > availW) {
            row += 1;
            if (row >= 2) return 2;
            x = pw;
        } else {
            x = x === 0 ? pw : x + PILL_GAP_X + pw;
        }
    }
    return row;
}

function footerHeightForRows(rows) {
    if (rows <= 0) return 0;
    return FOOTER_PAD_Y * 2 + rows * PILL_H + (rows - 1) * PILL_GAP_Y;
}

/** Computes each card's own exact height so 1-row cards never inherit empty 2-row grey trays.
    In compact mode, collapses each card to a dense single-line spec pill (zero footer tray). */
function cardMetrics(rec, displayFields, mode, groupBy, copy, isFocus = false, isCompact = false) {
    if (isCompact) {
        const w = isFocus ? COMPACT_FOCUS_W : COMPACT_CARD_W;
        const h = isFocus ? COMPACT_FOCUS_H : COMPACT_CARD_H;
        return { w, h, headerH: h, metaRows: 0, isCompact: true };
    }
    const w = isFocus ? FOCUS_CARD_W : CARD_W;
    const headerH = isFocus ? FOCUS_HEADER_H : CARD_HEADER_H;
    const metaRows = estimateMetaRowCount(rec, displayFields, mode, groupBy, copy, w);
    const h = headerH + footerHeightForRows(metaRows);
    return { w, h, headerH, metaRows, isCompact: false };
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

/** Draws a bottom-rounded SVG path for the tinted card footer compartment (flush inside card border). */
function bottomTrayPath(x, y, w, h, r) {
    const rr = Math.min(r, h / 2, w / 2);
    return [
        `M${x.toFixed(1)},${y.toFixed(1)}`,
        `L${(x + w).toFixed(1)},${y.toFixed(1)}`,
        `L${(x + w).toFixed(1)},${(y + h - rr).toFixed(1)}`,
        `Q${(x + w).toFixed(1)},${(y + h).toFixed(1)} ${(x + w - rr).toFixed(1)},${(y + h).toFixed(1)}`,
        `L${(x + rr).toFixed(1)},${(y + h).toFixed(1)}`,
        `Q${x.toFixed(1)},${(y + h).toFixed(1)} ${x.toFixed(1)},${(y + h - rr).toFixed(1)}`,
        "Z"
    ].join(" ");
}

/** Draws a top-rounded SVG path for opaque enclosure header strips (prevents resting edges cutting titles). */
function topHeaderPath(x, y, w, h, r) {
    const rr = Math.min(r, h, w / 2);
    return [
        `M${(x + rr).toFixed(1)},${y.toFixed(1)}`,
        `L${(x + w - rr).toFixed(1)},${y.toFixed(1)}`,
        `Q${(x + w).toFixed(1)},${y.toFixed(1)} ${(x + w).toFixed(1)},${(y + rr).toFixed(1)}`,
        `L${(x + w).toFixed(1)},${(y + h).toFixed(1)}`,
        `L${x.toFixed(1)},${(y + h).toFixed(1)}`,
        `L${x.toFixed(1)},${(y + rr).toFixed(1)}`,
        `Q${x.toFixed(1)},${y.toFixed(1)} ${(x + rr).toFixed(1)},${y.toFixed(1)}`,
        "Z"
    ].join(" ");
}

/** Measures rendered SVG text width accurately (works identically for CJK, Latin, and monospace). */
function measureSvgText(textSel, fallbackStr, pxPerUnit = 6.0) {
    try {
        const len = textSel.node()?.getComputedTextLength?.();
        if (Number.isFinite(len) && len > 0) return len;
    } catch { /* detached fallback */ }
    return visualUnits(fallbackStr) * pxPerUnit;
}

/** Smooth cubic S-curve between horizontal card ports with a dead-horizontal landing lead-in (`L ex,ey`)
    so SVG `orient="auto"` arrowheads always enter ports at an exact 0deg / 180deg angle. */
function horizontalFlowGeometry(src, tgt) {
    const sx = src.x + src.w / 2 + PORT_START_OFFSET;
    const sy = src.y;
    const ex = tgt.x - tgt.w / 2 - PORT_END_GAP;
    const ey = tgt.y;

    if (tgt.x > src.x + 24) {
        const dx = ex - sx;
        if (dx <= 10 || Math.abs(ey - sy) <= 1.5) {
            return {
                d: `M${sx.toFixed(1)},${sy.toFixed(1)} L${ex.toFixed(1)},${ey.toFixed(1)}`,
                midX: (sx + ex) / 2,
                midY: (sy + ey) / 2
            };
        }
        const launchStub = Math.min(8, dx * 0.14);
        const landStub = Math.min(12, Math.max(6, dx * 0.18));
        const lx = sx + launchStub;
        const rx = ex - landStub;
        const span = Math.max(0, rx - lx);
        const bend = Math.min(115, span * 0.48);
        const c1x = lx + bend;
        const c2x = rx - bend;
        return {
            d: `M${sx.toFixed(1)},${sy.toFixed(1)} L${lx.toFixed(1)},${sy.toFixed(1)} C${c1x.toFixed(1)},${sy.toFixed(1)} ${c2x.toFixed(1)},${ey.toFixed(1)} ${rx.toFixed(1)},${ey.toFixed(1)} L${ex.toFixed(1)},${ey.toFixed(1)}`,
            midX: (lx + rx) / 2,
            midY: (sy + ey) / 2
        };
    }

    if (Math.abs(src.x - tgt.x) <= 24) {
        const rx = src.x + src.w / 2 + PORT_START_OFFSET;
        const tx = tgt.x + tgt.w / 2 + PORT_END_GAP;
        const launchX = rx + 8;
        const landX = tx + 11;
        const bow = Math.max(26, Math.min(64, Math.abs(tgt.y - src.y) * 0.22 + 22));
        const mx = Math.max(launchX, landX) + bow;
        const midX = 0.125 * launchX + 0.75 * mx + 0.125 * landX;
        return {
            d: `M${rx.toFixed(1)},${sy.toFixed(1)} L${launchX.toFixed(1)},${sy.toFixed(1)} C${mx.toFixed(1)},${sy.toFixed(1)} ${mx.toFixed(1)},${ey.toFixed(1)} ${landX.toFixed(1)},${ey.toFixed(1)} L${tx.toFixed(1)},${ey.toFixed(1)}`,
            midX,
            midY: (sy + ey) / 2
        };
    }

    const landX = ex - 12;
    const lift = 52 + Math.min(82, Math.abs(src.x - tgt.x) * 0.12);
    const ctrlY = Math.min(sy, ey) - lift;
    const midX = (sx + landX) / 2;
    return {
        d: `M${sx.toFixed(1)},${sy.toFixed(1)} C${(sx + 38).toFixed(1)},${sy.toFixed(1)} ${(sx + 38).toFixed(1)},${ctrlY.toFixed(1)} ${midX.toFixed(1)},${ctrlY.toFixed(1)} C${(landX - 38).toFixed(1)},${ctrlY.toFixed(1)} ${(landX - 38).toFixed(1)},${ey.toFixed(1)} ${landX.toFixed(1)},${ey.toFixed(1)} L${ex.toFixed(1)},${ey.toFixed(1)}`,
        midX,
        midY: ctrlY
    };
}

/** Smooth card-to-card perimeter connector for 2D grid/enclosure layouts (Structure & Groups).
    Chooses horizontal vs vertical port side from real inter-box clearance and ends with an explicit
    perpendicular lead-in (`L ex,ey`) so arrowheads always arrive square to the target card border. */
function boxEdgeGeometry(src, tgt) {
    const dx = tgt.x - src.x;
    const dy = tgt.y - src.y;
    if (Math.hypot(dx, dy) < 4) return { d: "", midX: src.x, midY: src.y };

    const clearX = Math.abs(dx) - (src.w + tgt.w) / 2;
    const clearY = Math.abs(dy) - (src.h + tgt.h) / 2;
    const useHorizontal = (clearX >= 18 && (clearY < 14 || clearX >= clearY * 0.78))
        || (clearY < 12 && clearX > clearY);

    if (useHorizontal) {
        const dir = dx >= 0 ? 1 : -1;
        /* Keep forward (rightward) edges centered; gently offset return (leftward) edges so opposing arrows never collide. */
        const laneY = dir < 0 ? 8 : 0;
        const sx = src.x + dir * (src.w / 2 + BOX_START_OFFSET);
        const sy = src.y + laneY;
        const ex = tgt.x - dir * (tgt.w / 2 + BOX_END_GAP);
        const ey = tgt.y + laneY;
        const distX = Math.abs(ex - sx);
        if (Math.abs(ey - sy) <= 2 || distX <= 12) {
            return {
                d: `M${sx.toFixed(1)},${sy.toFixed(1)} L${ex.toFixed(1)},${ey.toFixed(1)}`,
                midX: (sx + ex) / 2,
                midY: (sy + ey) / 2
            };
        }
        const launchStub = Math.min(7, distX * 0.16);
        const landStub = Math.min(11, Math.max(5, distX * 0.22));
        const lx = sx + dir * launchStub;
        const rx = ex - dir * landStub;
        const span = Math.max(0, Math.abs(rx - lx));
        const bend = Math.min(96, span * 0.48);
        return {
            d: `M${sx.toFixed(1)},${sy.toFixed(1)} L${lx.toFixed(1)},${sy.toFixed(1)} C${(lx + dir * bend).toFixed(1)},${sy.toFixed(1)} ${(rx - dir * bend).toFixed(1)},${ey.toFixed(1)} ${rx.toFixed(1)},${ey.toFixed(1)} L${ex.toFixed(1)},${ey.toFixed(1)}`,
            midX: (lx + rx) / 2,
            midY: (sy + ey) / 2
        };
    }

    const dir = dy >= 0 ? 1 : -1;
    /* Keep downward edges centered; offset upward return edges by +14px so incoming bottom arrows clear outgoing bottom stems. */
    const laneX = dir < 0 ? 14 : 0;
    const sx = src.x + laneX;
    const sy = src.y + dir * (src.h / 2 + BOX_START_OFFSET);
    const ex = tgt.x + laneX;
    const ey = tgt.y - dir * (tgt.h / 2 + BOX_END_GAP);
    const distY = Math.abs(ey - sy);
    if (Math.abs(ex - sx) <= 2 || distY <= 12) {
        return {
            d: `M${sx.toFixed(1)},${sy.toFixed(1)} L${ex.toFixed(1)},${ey.toFixed(1)}`,
            midX: (sx + ex) / 2,
            midY: (sy + ey) / 2
        };
    }
    const launchStub = Math.min(7, distY * 0.16);
    const landStub = Math.min(11, Math.max(5, distY * 0.22));
    const ly = sy + dir * launchStub;
    const ry = ey - dir * landStub;
    const span = Math.max(0, Math.abs(ry - ly));
    const bend = Math.min(96, span * 0.48);
    return {
        d: `M${sx.toFixed(1)},${sy.toFixed(1)} L${sx.toFixed(1)},${ly.toFixed(1)} C${sx.toFixed(1)},${(ly + dir * bend).toFixed(1)} ${ex.toFixed(1)},${(ry - dir * bend).toFixed(1)} ${ex.toFixed(1)},${ry.toFixed(1)} L${ex.toFixed(1)},${ey.toFixed(1)}`,
        midX: (sx + ex) / 2,
        midY: (ly + ry) / 2
    };
}

/** Curved perimeter-anchored arc between two constellation nodes. */
function constellationEdgePath(src, tgt) {
    const dx = tgt.x - src.x;
    const dy = tgt.y - src.y;
    const dist = Math.hypot(dx, dy);
    if (dist < 2) return "";
    const ux = dx / dist;
    const uy = dy / dist;
    const rStart = (src.outerR ?? src.r ?? 18) + 2;
    const rEnd = (tgt.outerR ?? tgt.r ?? 18) + ORB_END_GAP;
    if (dist <= rStart + rEnd + 2) {
        return `M${src.x.toFixed(1)},${src.y.toFixed(1)} L${tgt.x.toFixed(1)},${tgt.y.toFixed(1)}`;
    }
    const sx = src.x + ux * rStart;
    const sy = src.y + uy * rStart;
    const ex = tgt.x - ux * rEnd;
    const ey = tgt.y - uy * rEnd;
    const nx = -uy;
    const ny = ux;
    const curve = Math.min(34, dist * 0.11);
    const cx = (sx + ex) / 2 + nx * curve;
    const cy = (sy + ey) / 2 + ny * curve;
    return `M${sx.toFixed(1)},${sy.toFixed(1)} Q${cx.toFixed(1)},${cy.toFixed(1)} ${ex.toFixed(1)},${ey.toFixed(1)}`;
}

/** Resolves directed edge visual styling & optional inline callout badge.
    When `displayFields.health` is ON, highlights Monica [RunOnRole] remote HTTP, selective-artifact remote HTTP,
    co-located [RunOnRole] fault/degraded risk, and dashed local-first ordinary cross-role calls.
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
                callout: copy.routing.remoteRunOnRoleShort(inv.targetAppId),
                tooltip: copy.routing.remoteRunOnRoleFull(inv.requiredRole, inv.targetAppId)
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
            const role = inv.riskStatus === "Faulted" ? "error" : inv.riskStatus === "Degraded" ? "warning" : "info";
            return {
                role,
                width: 2.0,
                dash: null,
                opacity: 0.9,
                isRouting: true,
                callout: mode === "trace" ? copy.routing.localRunOnRoleShort(inv.riskStatus) : null,
                tooltip: copy.routing.localRunOnRoleFull(inv.requiredRole, inv.riskStatus)
            };
        }
        if (inv.routeKind === "local-ordinary") {
            return {
                role: "neutral",
                width: 1.45,
                dash: "5 5",
                opacity: mode === "trace" ? 0.72 : 0.52,
                isRouting: false,
                callout: mode === "trace" ? copy.routing.localOrdinaryShort : null,
                tooltip: copy.routing.localOrdinary
            };
        }
        if (inv.routeKind === "remote-peer-local") {
            return {
                role: "neutral",
                width: 1.5,
                dash: "3 4",
                opacity: 0.64,
                isRouting: false,
                callout: null,
                tooltip: copy.routing.remotePeerLocal(inv.targetAppId)
            };
        }
    }

    const baseOpacity = mode === "trace" ? 0.85 : isCross ? 0.5 : 0.72;
    return {
        role: defaultRole,
        width: mode === "trace" ? 1.75 : isCross ? 1.45 : 1.65,
        dash: mode !== "trace" && isCross ? "5 5" : null,
        opacity: baseOpacity,
        isRouting: false,
        callout: null,
        tooltip: null
    };
}

/* ---------- Layout 1: Trace Flow (signed-hop left-to-right causal flow) ---------- */
function computeTraceLayout(traceResult, lang, displayFields, copy, isCompact = false) {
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
        const grid = measureCardGrid(list, innerCols, cardGapY, item => cardMetrics(item.record, displayFields, "trace", "none", copy, isFocus, isCompact));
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
                metaRows: m.metaRows,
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

    return { pos, lanes, hops, bounds, outAdj, inAdj };
}

/* ---------- Layout 2A: Flat Architectural Layers (5-strata left-to-right adaptive multi-column flow) ---------- */
function computeFlatLayeredLayout(nodes, edges, lang, displayFields, copy, isCompact = false, vpAspect = 1.55) {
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

    const metricsFn = rec => cardMetrics(rec, displayFields, "layered", "none", copy, false, isCompact);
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
    const laneH = Math.max(220, (isoSepY != null ? isoSepY + 34 + isoBandH : headerH + padY + connBandH) + 24);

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
                metaRows: m.metaRows,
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
                metaRows: m.metaRows,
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

    return { isMatrix: false, pos, lanes, isoSepY, bounds, outAdj, inAdj };
}

/* ---------- Layout 2B: 2D Architectural Swimlane Matrix (Strata columns × Group By rows) ---------- */
function computeSwimlaneLayeredLayout(model, nodes, edges, groupBy, lang, t, displayFields, copy, isCompact = false) {
    const outAdj = new Map(nodes.map(n => [n.key, []]));
    const inAdj = new Map(nodes.map(n => [n.key, []]));
    for (const e of edges) {
        outAdj.get(e.source)?.push(e.target);
        inAdj.get(e.target)?.push(e.source);
    }

    const strataUsed = [0, 1, 2, 3, 4].filter(s => nodes.some(n => n.stratum === s));
    if (strataUsed.length === 0) {
        return { isMatrix: true, pos: new Map(), colHeaders: [], rows: [], bounds: { minX: -120, minY: -80, maxX: 120, maxY: 80 }, outAdj, inAdj };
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

    const metricsFn = rec => cardMetrics(rec, displayFields, "layered", groupBy, copy, false, isCompact);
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
                    metaRows: m.metaRows,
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
    return { isMatrix: true, pos, colHeaders, rows, totalW, totalH, bounds, outAdj, inAdj };
}

/* ---------- Layout 3: Project Structure Map (Nested Subdomain->Role/Core + Platform/Host OR Flat Role) ---------- */
function computeStructureLayout(model, nodes, edges, structureLayout, lang, t, displayFields, copy, isCompact = false, vpAspect = 1.55) {
    const outAdj = new Map(nodes.map(n => [n.key, []]));
    const inAdj = new Map(nodes.map(n => [n.key, []]));
    for (const e of edges) {
        outAdj.get(e.source)?.push(e.target);
        inAdj.get(e.target)?.push(e.source);
    }

    const metricsFn = rec => cardMetrics(rec, displayFields, "structure", "structure", copy, false, isCompact);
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
                        metaRows: m.metaRows,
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
        return { pos, bands, containers, subBoxes, bounds, outAdj, inAdj };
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
            const statusOrder = { Faulted: 0, Degraded: 1, Healthy: 2, Inactive: 3 };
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
                    ? (d.runtimeStatus === "Faulted" ? "error" : d.runtimeStatus === "Degraded" ? "warning" : d.runtimeStatus === "Inactive" ? "neutral" : "primary")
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
                                metaRows: m.metaRows,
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
                        metaRows: m.metaRows,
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
    return { pos, bands, containers, subBoxes, bounds, outAdj, inAdj };
}

/* ---------- Layout 4: Tag & Dimension Cluster Atlas (groups mode with collapsible fallback band) ---------- */
function computeGroupsLayout(model, nodes, edges, groupBy, lang, t, displayFields, copy, isCompact = false, vpAspect = 1.55, expandedFallbacks = new Set(), selectedKey = null) {
    const dim = ["tag", "owner", "domain", "role", "structure"].includes(groupBy) ? groupBy : "tag";
    const outAdj = new Map(nodes.map(n => [n.key, []]));
    const inAdj = new Map(nodes.map(n => [n.key, []]));
    for (const e of edges) {
        outAdj.get(e.source)?.push(e.target);
        inAdj.get(e.target)?.push(e.source);
    }

    const bucketMap = new Map();
    for (const rec of nodes) {
        const gk = groupKeyForBlock(rec, dim);
        if (!bucketMap.has(gk)) bucketMap.set(gk, []);
        bucketMap.get(gk).push(rec);
    }

    const metricsFn = rec => cardMetrics(rec, displayFields, "groups", dim, copy, false, isCompact);
    const cardW = isCompact ? COMPACT_CARD_W : CARD_W;
    const avgCardH = isCompact ? COMPACT_CARD_H : 88;
    const cardGapY = isCompact ? 12 : 18;
    const cardGapX = isCompact ? 14 : 18;
    const boxPad = 14;
    const boxHeaderH = 46;
    const boxGapX = 24;
    const boxGapY = 24;

    const allBuckets = [...bucketMap.entries()]
        .map(([key, list]) => {
            const meta = describeGroup(model, dim, key, lang, t);
            const sorted = [...list].sort((a, b) => a.stratum - b.stratum || b.totalDegree - a.totalDegree || blockTitle(a, lang).localeCompare(blockTitle(b, lang)));
            const secondaryMatches = dim === "tag" && key !== UNTAGGED_KEY
                ? nodes.filter(r => r.primaryTag !== key && r.tags.some(tg => tg.toLowerCase() === key.toLowerCase())).length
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
                    metaRows: m.metaRows,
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
                metaRows: m.metaRows,
                isCompact: m.isCompact,
                groupKey: fb.key
            });
        });
        maxRight = Math.max(maxRight, 12 + w + 12);
        curY += h + boxGapY;
    }

    const bounds = { minX: -12, minY: -8, maxX: maxRight + 12, maxY: Math.max(220, curY + 6) };
    return { dim, pos, containers, bounds, outAdj, inAdj };
}

/* ---------- Layout 5: Force Constellation (scale-adaptive ticks, spacing & wide isolated dock) ---------- */
function computeForceLayout(d3, model, nodes, edges, distance, strength, groupBy, lang, t) {
    const outAdj = new Map(nodes.map(n => [n.key, []]));
    const inAdj = new Map(nodes.map(n => [n.key, []]));
    for (const e of edges) {
        outAdj.get(e.source)?.push(e.target);
        inAdj.get(e.target)?.push(e.source);
    }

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

    const nodeByKey = new Map(simNodes.map(n => [n.key, n]));
    const simLinks = edges
        .filter(e => nodeByKey.has(e.source) && nodeByKey.has(e.target))
        .map(e => ({ source: e.source, target: e.target }));

    if (simNodes.length > 0) {
        const ticks = simNodes.length > 500 ? 110 : simNodes.length > 200 ? 160 : 230;
        const collidePad = simNodes.length > 350 ? 34 : 48;
        const sim = d3.forceSimulation(simNodes)
            .force("link", d3.forceLink(simLinks).id(d => d.key).distance(distance).strength(useGroups ? 0.32 : 0.45))
            .force("charge", d3.forceManyBody().strength(strength).distanceMax(660))
            .force("collide", d3.forceCollide().radius(d => d.r + collidePad).iterations(simNodes.length > 350 ? 2 : 4))
            .force("x", d3.forceX(d => useGroups ? (groupCentroids.get(d.groupKey)?.x ?? 0) : (d.record.stratum - 2) * stratumSpacing).strength(useGroups ? 0.28 : 0.14))
            .force("y", d3.forceY(d => useGroups ? (groupCentroids.get(d.groupKey)?.y ?? 0) : 0).strength(useGroups ? 0.28 : 0.16))
            .force("center", d3.forceCenter(0, 0).strength(0.03))
            .stop();

        for (let tick = 0; tick < ticks; tick++) sim.tick();

        /* Elliptical label-safe separation runs only at interactive sizes; quadtree forceCollide governs large graphs. */
        if (simNodes.length <= 350) {
            const rxPad = 78;
            const ryPad = 50;
            for (let iter = 0; iter < 10; iter++) {
                let moved = false;
                for (let i = 0; i < simNodes.length; i++) {
                    for (let j = i + 1; j < simNodes.length; j++) {
                        const a = simNodes[i];
                        const b = simNodes[j];
                        const dx = (b.x - a.x) || 0.5;
                        const dy = (b.y - a.y) || 0.5;
                        const nx = dx / (rxPad * 2);
                        const ny = dy / (ryPad * 2);
                        const d = Math.hypot(nx, ny);
                        if (d < 1 && d > 0.0001) {
                            const push = (1 - d) * 0.55;
                            const ux = (dx / Math.hypot(dx, dy)) * push * rxPad;
                            const uy = (dy / Math.hypot(dx, dy)) * push * ryPad;
                            a.x -= ux; a.y -= uy;
                            b.x += ux; b.y += uy;
                            moved = true;
                        }
                    }
                }
                if (!moved) break;
            }
        }
    }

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

    return { pos, isoTray, clusterHulls, bounds: { minX, minY, maxX, maxY }, outAdj, inAdj };
}

/* ---------- Layout 6: Chord Callout Labels (collision-free two-side vertical sweep) ---------- */
function computeChordLabelLayout(groups, ids, meta, radius) {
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
            text: `${truncateVisual(m.label ?? ids[g.index], 20)} (${m.count})`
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
    const estTextW = item => Math.max(88, visualUnits(item.text) * 7.2 + 16);
    let minX = -(radius + 54), maxX = radius + 54, minY = -(radius + 54), maxY = radius + 54;
    for (const item of all) {
        const w = estTextW(item);
        if (item.side === "left") minX = Math.min(minX, item.labelX - w);
        else maxX = Math.max(maxX, item.labelX + w);
        minY = Math.min(minY, item.labelY - 14);
        maxY = Math.max(maxY, item.labelY + 14);
    }

    return { items: all, bounds: { minX: minX - 10, minY: minY - 10, maxX: maxX + 10, maxY: maxY + 10 } };
}

/* ---------- Main D3.js v7.9.2 Graph Controller ---------- */
export function createBuildingBlockD3Graph(d3, hostEl, callbacks = {}) {
    const uid = `bbg${Math.random().toString(36).slice(2, 8)}`;

    const svg = d3.select(hostEl)
        .append("svg")
        .attr("class", "bb-d3-svg")
        .attr("width", "100%")
        .attr("height", "100%")
        .attr("role", "img");

    const defs = svg.append("defs");

    for (const [role, color] of Object.entries(ROLE_COLOR)) {
        defs.append("marker")
            .attr("id", `${uid}-arr-${role}`)
            .attr("markerUnits", "userSpaceOnUse")
            .attr("viewBox", "0 -4.5 11 9")
            .attr("refX", MARKER_REF_X)
            .attr("refY", 0)
            .attr("markerWidth", 11)
            .attr("markerHeight", 9)
            .attr("orient", "auto")
            .append("path")
            .attr("d", "M0.5,-3.6 L9.7,0 L0.5,3.6 L2.3,0 Z")
            .attr("fill", color);
    }

    /* Layered Z-order:
       1. bandLayer       — macro bands & Force cluster hulls
       2. laneBgLayer     — container/swimlane/subzone backgrounds
       3. edgeLayer       — resting directed edges & chord ribbons (tucked behind container headers and cards)
       4. laneHeaderLayer — opaque container/subzone/swimlane headers + measured status pills
       5. nodeLayer       — building-block spec cards, orbs, chord arcs & callouts
       6. activeEdgeLayer — focused/hovered active flow edges elevated cleanly above dimmed cards
       7. edgeCalloutLayer— [RunOnRole] / remote HTTP callout pills always legible on top */
    const viewport = svg.append("g").attr("class", "bb-d3-viewport");
    const bandLayer = viewport.append("g").attr("class", "bb-d3-bands");
    const laneBgLayer = viewport.append("g").attr("class", "bb-d3-lanes-bg");
    const edgeLayer = viewport.append("g").attr("class", "bb-d3-edges");
    const laneHeaderLayer = viewport.append("g").attr("class", "bb-d3-lanes-head");
    const nodeLayer = viewport.append("g").attr("class", "bb-d3-nodes");
    const activeEdgeLayer = viewport.append("g").attr("class", "bb-d3-edges-active");
    const edgeCalloutLayer = viewport.append("g").attr("class", "bb-d3-edge-callouts");

    let lastState = null;
    let lastGeometrySig = "";
    let currentBounds = { minX: -300, minY: -200, maxX: 300, maxY: 200 };
    let activePosMap = new Map();
    let activeOutAdj = new Map();
    let activeInAdj = new Map();
    let hoveredKey = null;
    let hoveredKind = null;
    let hoveredClusterKey = null;
    const expandedFallbacks = new Set();

    const zoom = d3.zoom()
        .scaleExtent([MIN_SCALE, MAX_SCALE])
        .filter(ev => {
            if (ev.type === "wheel") {
                if (lastState?.isFullscreen) return true;
                return ev.ctrlKey || ev.metaKey;
            }
            return !ev.button;
        })
        .on("zoom", ev => {
            viewport.attr("transform", ev.transform);
            callbacks.onZoomChange?.(Math.round(ev.transform.k * 100));
        });

    svg.call(zoom).on("dblclick.zoom", null);

    svg.on("click", ev => {
        if (ev.target === svg.node()) {
            callbacks.onBackgroundClick?.();
        }
    });

    function getSize() {
        const r = hostEl.getBoundingClientRect();
        return { w: Math.max(320, r.width || 960), h: Math.max(280, r.height || 580) };
    }

    function getViewportAspect() {
        const { w, h } = getSize();
        return Math.max(1.15, Math.min(2.1, w / Math.max(280, h)));
    }

    function fit(duration = 260) {
        if (!lastState?.nodes.length) return;
        const { w, h } = getSize();
        const bw = Math.max(120, currentBounds.maxX - currentBounds.minX);
        const bh = Math.max(120, currentBounds.maxY - currentBounds.minY);
        const leftInset = Math.min(w * 0.42, lastState?.dockOffsetLeft ?? 0);
        const pad = lastState?.isFullscreen ? 36 : 20;
        const availW = Math.max(240, w - leftInset - pad * 2);
        const availH = Math.max(220, h - pad * 2 - (lastState?.isFullscreen ? 36 : 0));
        const maxInitScale = lastState?.mode === "trace" ? 1.12 : 1.08;
        const rawFitScale = Math.min(availW / bw, availH / bh);
        const effectiveMinScale = Math.min(MIN_SCALE, Math.max(0.04, rawFitScale * 0.72));
        zoom.scaleExtent([effectiveMinScale, MAX_SCALE]);
        const k = Math.max(effectiveMinScale, Math.min(maxInitScale, rawFitScale));
        const cx = (currentBounds.minX + currentBounds.maxX) / 2;
        const cy = (currentBounds.minY + currentBounds.maxY) / 2;
        const tx = leftInset + pad + availW / 2 - cx * k;
        const ty = pad + availH / 2 - cy * k;
        const transform = d3.zoomIdentity.translate(tx, ty).scale(k);
        const ms = reducedMotion() ? 0 : duration;
        if (ms > 0) svg.transition().duration(ms).ease(d3.easeCubicOut).call(zoom.transform, transform);
        else svg.call(zoom.transform, transform);
    }

    function zoomBy(factor) {
        const ms = reducedMotion() ? 0 : 180;
        if (ms > 0) svg.transition().duration(ms).ease(d3.easeCubicOut).call(zoom.scaleBy, factor);
        else svg.call(zoom.scaleBy, factor);
    }

    function focusKeyInCamera(key) {
        const p = activePosMap.get(key);
        if (!p) return;
        const { w, h } = getSize();
        const cur = d3.zoomTransform(svg.node());
        const targetK = Math.max(cur.k, 0.92);
        const t = d3.zoomIdentity.translate(w / 2 - p.x * targetK, h / 2 - p.y * targetK).scale(targetK);
        const ms = reducedMotion() ? 0 : 280;
        if (ms > 0) svg.transition().duration(ms).ease(d3.easeCubicOut).call(zoom.transform, t);
        else svg.call(zoom.transform, t);
    }

    let resizeTimer = null;
    const ro = new ResizeObserver(() => {
        clearTimeout(resizeTimer);
        resizeTimer = setTimeout(() => {
            if (lastState?.nodes.length) fit(140);
        }, 120);
    });
    ro.observe(hostEl);

    /* ---------- Helper: Exact-Measured SVG Status Pill (never overflows CJK or Latin) ---------- */
    function appendMeasuredStatusPill(parentG, { rightX, leftX = null, y, label, role, h = 18, hasDot = true }) {
        const pillG = parentG.append("g")
            .attr("class", `bb-d3-status-pill role-${role}`);
        const rect = pillG.append("rect")
            .attr("height", h)
            .attr("rx", 5);
        if (hasDot) {
            pillG.append("circle")
                .attr("class", "bb-d3-pill-dot")
                .attr("cx", 7.5)
                .attr("cy", h / 2)
                .attr("r", 2.4);
        }
        const padLeft = hasDot ? 13.5 : 7;
        const padRight = 7;
        const textSel = pillG.append("text")
            .attr("x", padLeft)
            .attr("y", h / 2 + 3.4)
            .text(label);
        const textW = measureSvgText(textSel, label, 6.0);
        const pw = Math.ceil(Math.max(36, textW + padLeft + padRight));
        rect.attr("width", pw);
        const px = leftX != null ? leftX : (rightX - pw);
        pillG.attr("transform", `translate(${px.toFixed(1)},${y.toFixed(1)})`);
        return pw;
    }

    /* ---------- Helper: Edge Callout Pills (for [RunOnRole] / Remote HTTP / Local-first) ---------- */
    function renderEdgeCallouts(edgeData) {
        const callouts = edgeData.filter(e => e._visual?.callout);
        if (callouts.length === 0) return;

        /* Nudge vertically if two callouts share very close midpoints. */
        const placed = [];
        for (const e of callouts) {
            let cy = e._geom.midY;
            const cx = e._geom.midX;
            for (const p of placed) {
                if (Math.abs(p.cx - cx) < 120 && Math.abs(p.cy - cy) < 22) {
                    cy = p.cy + 22;
                }
            }
            placed.push({ cx, cy });
            e._calloutX = cx;
            e._calloutY = cy;
        }

        const cg = edgeCalloutLayer.selectAll("g.bb-d3-edge-pill")
            .data(callouts, d => `${d.source}->${d.target}`)
            .join("g")
            .attr("class", d => `bb-d3-edge-pill role-${d._visual.role}`)
            .attr("transform", d => `translate(${d._calloutX.toFixed(1)},${d._calloutY.toFixed(1)})`);

        cg.each(function (d) {
            const g = d3.select(this);
            const rect = g.append("rect").attr("y", -9).attr("height", 18).attr("rx", 9);
            const textSel = g.append("text").attr("y", 3.4).attr("text-anchor", "middle").text(d._visual.callout);
            const tw = measureSvgText(textSel, d._visual.callout, 5.8);
            const pw = Math.ceil(tw + 16);
            rect.attr("x", (-pw / 2).toFixed(1)).attr("width", pw);
        });
    }

    /* ---------- Interactive Highlighting ---------- */
    function computeTraceChain(startKey) {
        const set = new Set([startKey]);
        const walk = adj => {
            const q = [startKey];
            while (q.length) {
                const cur = q.shift();
                for (const next of adj.get(cur) ?? []) {
                    if (!set.has(next)) { set.add(next); q.push(next); }
                }
            }
        };
        walk(activeOutAdj);
        walk(activeInAdj);
        return set;
    }

    function applyInteractiveHighlight() {
        if (!lastState) return;
        const { mode, selectedKey, selectedKind, groupBy, highlightCross, focusEdgesOnly } = lastState;
        const edgeHost = edgeLayer.node();
        const activeHost = activeEdgeLayer.node();
        const allEdges = viewport.selectAll("path.bb-d3-edge");
        const allPulses = viewport.selectAll("path.bb-d3-edge-pulse");

        if (mode === "chord") {
            const active = hoveredKind || selectedKind || null;
            nodeLayer.selectAll("g.bb-d3-arc-group")
                .classed("is-selected", d => d._kind === selectedKind)
                .classed("is-active", d => !active || d._kind === active)
                .classed("is-dim", d => Boolean(active && d._kind !== active && !d._neighbors?.has(active)));
            nodeLayer.selectAll("g.bb-d3-chord-callout")
                .classed("is-selected", d => d.id === selectedKind)
                .classed("is-dim", d => Boolean(active && d.id !== active && !(d.meta && d.id === active)));
            edgeLayer.selectAll("path.bb-d3-ribbon")
                .classed("is-active", d => Boolean(active && (d._srcKind === active || d._tgtKind === active)))
                .classed("is-dim", d => Boolean(active && d._srcKind !== active && d._tgtKind !== active));
            return;
        }

        /* Secondary-tag cross-cluster hover highlight in Groups (Tag) mode */
        if (mode === "groups" && (groupBy === "tag" || !groupBy || groupBy === "none") && hoveredClusterKey && hoveredClusterKey !== UNTAGGED_KEY) {
            const targetTag = hoveredClusterKey.toLowerCase();
            const allowMotion = !reducedMotion();
            nodeLayer.selectAll("g.bb-d3-node")
                .classed("is-tag-peer", d => d.groupKey !== hoveredClusterKey && d.record.tags.some(tg => tg.toLowerCase() === targetTag))
                .classed("is-dim", d => d.groupKey !== hoveredClusterKey && !d.record.tags.some(tg => tg.toLowerCase() === targetTag))
                .classed("is-active", d => d.groupKey === hoveredClusterKey || d.record.tags.some(tg => tg.toLowerCase() === targetTag));
            const isClusterEdge = e => e._src.groupKey === hoveredClusterKey || e._tgt.groupKey === hoveredClusterKey;
            allEdges
                .classed("is-suppressed", e => Boolean(focusEdgesOnly && !isClusterEdge(e)))
                .classed("is-dim", e => !isClusterEdge(e))
                .classed("is-active", isClusterEdge)
                .classed("is-flow", e => allowMotion && isClusterEdge(e))
                .classed("is-flow-gentle", false)
                .each(function (e) {
                    const targetParent = isClusterEdge(e) ? activeHost : edgeHost;
                    if (this.parentNode !== targetParent) targetParent.appendChild(this);
                });
            allPulses
                .classed("is-dim", e => !isClusterEdge(e))
                .classed("is-pulsing", false);
            return;
        }

        nodeLayer.selectAll("g.bb-d3-node").classed("is-tag-peer", false);

        const activeKey = hoveredKey || (mode !== "trace" ? selectedKey : null);
        let focusSet = null;

        if (activeKey && activePosMap.has(activeKey)) {
            if (mode === "trace") {
                focusSet = computeTraceChain(activeKey);
            } else {
                focusSet = new Set([activeKey]);
                for (const n of activeOutAdj.get(activeKey) ?? []) focusSet.add(n);
                for (const n of activeInAdj.get(activeKey) ?? []) focusSet.add(n);
            }
        }

        nodeLayer.selectAll("g.bb-d3-node")
            .classed("is-selected", d => d.key === selectedKey)
            .classed("is-hovered", d => d.key === hoveredKey)
            .classed("is-dim", d => Boolean(focusSet && !focusSet.has(d.key)))
            .classed("is-neighbor", d => Boolean(focusSet && d.key !== activeKey && focusSet.has(d.key)));

        const isEdgeActive = e => {
            if (focusSet) {
                return mode === "trace"
                    ? (focusSet.has(e.source) && focusSet.has(e.target))
                    : (e.source === activeKey || e.target === activeKey);
            }
            return Boolean(highlightCross && e._isCross);
        };
        const isEdgeDim = e => {
            if (focusSet) {
                return mode === "trace"
                    ? !(focusSet.has(e.source) && focusSet.has(e.target))
                    : !(e.source === activeKey || e.target === activeKey);
            }
            return Boolean(highlightCross && !e._isCross);
        };
        /* In focus-edges mode (auto on large graphs), suppress ordinary static edges at rest while keeping
           cross-host [RunOnRole] routing edges visible and immediately revealing active call chains on focus. */
        const isEdgeSuppressed = e => {
            if (!focusEdgesOnly || mode === "trace") return false;
            if (isEdgeActive(e)) return false;
            if (focusSet || highlightCross) return true;
            return !e._visual?.isRouting;
        };

        const allowMotion = !reducedMotion();
        const elevateActive = Boolean(focusSet || highlightCross);
        allEdges
            .classed("is-suppressed", isEdgeSuppressed)
            .classed("is-active", isEdgeActive)
            .classed("is-dim", isEdgeDim)
            .classed("is-flow", e => allowMotion && isEdgeActive(e))
            .classed("is-flow-gentle", e => allowMotion && mode === "trace" && !focusSet && !e._visual?.isRouting)
            .each(function (e) {
                const targetParent = elevateActive && isEdgeActive(e) ? activeHost : edgeHost;
                if (this.parentNode !== targetParent) targetParent.appendChild(this);
            });

        allPulses
            .classed("is-dim", isEdgeDim)
            .classed("is-pulsing", e => allowMotion && !isEdgeDim(e) && !isEdgeActive(e) && Boolean(e._visual?.isRouting));

        edgeCalloutLayer.selectAll("g.bb-d3-edge-pill")
            .classed("is-active", isEdgeActive)
            .classed("is-dim", isEdgeDim);
    }

    function bindNodeEvents(sel) {
        sel.on("pointerenter", (ev, d) => {
            hoveredKey = d.key;
            applyInteractiveHighlight();
        }).on("pointerleave", () => {
            hoveredKey = null;
            applyInteractiveHighlight();
        }).on("click", (ev, d) => {
            ev.stopPropagation();
            callbacks.onSelectNode?.(d.key);
        }).on("dblclick", (ev, d) => {
            ev.stopPropagation();
            callbacks.onTraceNode?.(d.key);
        }).on("contextmenu", (ev, d) => {
            ev.preventDefault();
            ev.stopPropagation();
            callbacks.onContextMenu?.(d.key, ev.clientX, ev.clientY);
        });
    }

    /** Shared Architectural Spec-Card Renderer (Trace, Layers, Structure, Groups).
        - Standard mode: symmetric 11px header inset + bottom-rounded tinted metadata footer tray with exact
          live SVG `getComputedTextLength()` pill sizing.
        - Compact mode: dense 188x38 single-line spec pill-card (22x22 icon tile + live-fit title + right
          degree badge + posture dot) cutting large-graph canvas area by ~65% without losing readability. */
    function renderCardNodes(nodeData, state, { showEntryBadge = false, showFocusCaption = false, showSidePorts = true } = {}) {
        const { lang, copy, displayFields, mode, groupBy } = state;

        const nodeG = nodeLayer.selectAll("g.bb-d3-node")
            .data(nodeData, d => d.key)
            .join("g")
            .attr("class", d => [
                "bb-d3-node bb-d3-card",
                d.isCompact ? "is-compact" : "",
                `role-${d.record.role}`,
                d.isFocus ? "is-focus" : "",
                d.isEntry ? "is-entry" : "",
                d.record.topAlert ? `has-alert is-alert-${d.record.topAlert.toLowerCase()}` : "",
                displayFields?.health && d.record.runtime.status === "Faulted" ? "is-role-faulted" : "",
                displayFields?.health && d.record.runtime.status === "Degraded" ? "is-role-degraded" : "",
                displayFields?.health && d.record.runtime.status === "Inactive" ? "is-role-inactive" : "",
                displayFields?.health && d.record.requiredRole && !d.record.runtime.isActiveOnCurrentHost ? "is-role-remote-ror" : ""
            ].filter(Boolean).join(" "))
            .attr("transform", d => `translate(${d.x.toFixed(1)},${d.y.toFixed(1)})`);

        /* Outer card frame */
        nodeG.append("rect")
            .attr("class", "bb-d3-card-bg")
            .attr("x", d => -d.w / 2)
            .attr("y", d => -d.h / 2)
            .attr("width", d => d.w)
            .attr("height", d => d.h)
            .attr("rx", d => d.isCompact ? 8 : 10);

        const compactG = nodeG.filter(d => d.isCompact);
        const standardG = nodeG.filter(d => !d.isCompact);

        /* ---- Compact single-line spec pill-card ---- */
        if (!compactG.empty()) {
            const cTile = compactG.append("g")
                .attr("class", "bb-d3-card-tile")
                .attr("transform", d => `translate(${(-d.w / 2 + 8).toFixed(1)},-11)`);
            cTile.append("rect").attr("width", 22).attr("height", 22).attr("rx", 5.5);
            cTile.append("g")
                .attr("transform", "translate(5,5)")
                .html(d => `<svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${d.record.icon}</svg>`);

            compactG.each(function (d) {
                const g = d3.select(this);
                const degText = (d.record.depCount + d.record.dependedByCount) > 0
                    ? `${d.record.depCount}↗${d.record.dependedByCount}↙`
                    : "0";
                const degSel = g.append("text")
                    .attr("class", "bb-d3-card-deg")
                    .attr("x", d.w / 2 - 8)
                    .attr("y", 3.4)
                    .attr("text-anchor", "end")
                    .text(degText);
                const degW = measureSvgText(degSel, degText, 5.4);
                const availPx = Math.max(48, d.w - 37 - degW - 14);
                const tSel = g.append("text")
                    .attr("class", "bb-d3-card-title")
                    .attr("x", -d.w / 2 + 37)
                    .attr("y", 3.8);
                let str = blockTitle(d.record, lang);
                tSel.text(str);
                let len = measureSvgText(tSel, str, 6.4);
                if (len > availPx) {
                    str = truncateVisual(str, availPx / 6.3);
                    tSel.text(str);
                    len = measureSvgText(tSel, str, 6.4);
                    while (len > availPx && str.length > 4) {
                        str = `${str.slice(0, -2)}…`;
                        tSel.text(str);
                        len = measureSvgText(tSel, str, 6.4);
                    }
                }
            });

            if (displayFields?.health) {
                compactG.filter(d => ["Faulted", "Degraded", "Inactive"].includes(d.record.runtime.status) || Boolean(d.record.requiredRole))
                    .append("circle")
                    .attr("class", d => {
                        const dotRole = d.record.requiredRole && !d.record.runtime.isActiveOnCurrentHost
                            ? "primary"
                            : d.record.runtime.role;
                        return `bb-d3-health-dot role-${dotRole}`;
                    })
                    .attr("cx", d => d.w / 2 - 5)
                    .attr("cy", d => -d.h / 2 + 5)
                    .attr("r", 3.5);
            }
        }

        /* ---- Standard two-zone spec card ---- */
        if (!standardG.empty()) {
            /* Tinted bottom metadata tray (rendered strictly inside card border when card has footer rows) */
            standardG.filter(d => d.metaRows > 0).each(function (d) {
                const g = d3.select(this);
                const trayY = -d.h / 2 + d.headerH;
                const trayH = d.h - d.headerH;
                g.append("path")
                    .attr("class", "bb-d3-card-tray")
                    .attr("d", bottomTrayPath(-d.w / 2 + 0.9, trayY, d.w - 1.8, trayH - 0.9, 9.2));
                g.append("line")
                    .attr("class", "bb-d3-card-divider")
                    .attr("x1", -d.w / 2 + 0.9)
                    .attr("x2", d.w / 2 - 0.9)
                    .attr("y1", trayY)
                    .attr("y2", trayY);
            });

            /* Left 30x30 icon squircle tile (exact 11px top/left/bottom symmetry in 52px header) */
            const tileG = standardG.append("g")
                .attr("class", "bb-d3-card-tile")
                .attr("transform", d => {
                    const ty = -d.h / 2 + (d.isFocus && showFocusCaption ? 18 : 11);
                    return `translate(${(-d.w / 2 + CARD_PAD_X).toFixed(1)},${ty.toFixed(1)})`;
                });
            tileG.append("rect").attr("width", 30).attr("height", 30).attr("rx", 7);
            tileG.append("g")
                .attr("transform", "translate(7.5,7.5)")
                .html(d => `<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${d.record.icon}</svg>`);

            /* Trace focus eyebrow caption */
            if (showFocusCaption) {
                standardG.filter(d => d.isFocus)
                    .append("text")
                    .attr("class", "bb-d3-focus-caption")
                    .attr("x", d => -d.w / 2 + 49)
                    .attr("y", d => -d.h / 2 + 17)
                    .text(copy.focusBadge);
            }

            /* Title — exact live SVG getComputedTextLength() fit so no title ever touches card right border */
            standardG.append("text")
                .attr("class", "bb-d3-card-title")
                .attr("x", d => -d.w / 2 + 49)
                .attr("y", d => -d.h / 2 + (d.isFocus && showFocusCaption ? 35 : 24))
                .each(function (d) {
                    const tSel = d3.select(this);
                    const reserveRight = showEntryBadge && d.isEntry && !d.isFocus ? 48 : 13;
                    const availPx = d.w - 49 - reserveRight;
                    let str = blockTitle(d.record, lang);
                    tSel.text(str);
                    let len = measureSvgText(tSel, str, 6.8);
                    if (len > availPx) {
                        str = truncateVisual(str, availPx / 6.7);
                        tSel.text(str);
                        len = measureSvgText(tSel, str, 6.8);
                        while (len > availPx && str.length > 4) {
                            str = `${str.slice(0, -2)}…`;
                            tSel.text(str);
                            len = measureSvgText(tSel, str, 6.8);
                        }
                    }
                });

            /* Subtitle (Kind + degrees) — exact SVG width fit */
            standardG.append("text")
                .attr("class", "bb-d3-card-sub")
                .attr("x", d => -d.w / 2 + 49)
                .attr("y", d => -d.h / 2 + (d.isFocus && showFocusCaption ? 51 : 40))
                .each(function (d) {
                    const tSel = d3.select(this);
                    const availPx = d.w - 49 - 12;
                    const suffix = ` · ${d.record.depCount}↗ ${d.record.dependedByCount}↙`;
                    let kLabel = copy.kindLabel(d.record.kind);
                    tSel.text(`${kLabel}${suffix}`);
                    let len = measureSvgText(tSel, `${kLabel}${suffix}`, 5.8);
                    while (len > availPx && kLabel.length > 4) {
                        kLabel = `${kLabel.slice(0, -2)}…`;
                        tSel.text(`${kLabel}${suffix}`);
                        len = measureSvgText(tSel, `${kLabel}${suffix}`, 5.8);
                    }
                });

            /* Structured metadata footer pills — live getComputedTextLength() sizing prevents ALL CJK/Latin overflow! */
            standardG.filter(d => d.metaRows > 0).each(function (d) {
                const tokens = buildCardMetaTokens(d.record, displayFields, mode, groupBy, copy);
                if (tokens.length === 0) return;

                const g = d3.select(this);
                const trayY = -d.h / 2 + d.headerH;
                const leftX = -d.w / 2 + CARD_PAD_X;
                const maxRight = d.w / 2 - CARD_PAD_X;
                const maxRowW = maxRight - leftX;

                let rowIdx = 0;
                let tx = leftX;

                for (const tok of tokens) {
                    const padLeft = tok.dot ? 13.5 : 7;
                    const padRight = 7;

                    const pill = g.append("g")
                        .attr("class", [
                            "bb-d3-meta-pill",
                            `role-${tok.role}`,
                            tok.dashed ? "is-dashed" : "",
                            tok.emphasized ? "is-emph" : ""
                        ].filter(Boolean).join(" "));

                    const rect = pill.append("rect")
                        .attr("height", PILL_H)
                        .attr("rx", 5);

                    if (tok.dot) {
                        pill.append("circle")
                            .attr("class", "bb-d3-pill-dot")
                            .attr("cx", 7.2)
                            .attr("cy", PILL_H / 2)
                            .attr("r", 2.3);
                    }

                    let label = tok.text;
                    const textSel = pill.append("text")
                        .attr("x", padLeft)
                        .attr("y", PILL_H / 2 + 3.4)
                        .text(label);

                    let textW = measureSvgText(textSel, label, 5.9);
                    let pw = Math.ceil(Math.max(36, textW + padLeft + padRight));

                    /* Guarantee a single long pill never exceeds card interior width. */
                    while (pw > maxRowW && label.length > 4) {
                        label = `${label.slice(0, -2)}…`;
                        textSel.text(label);
                        textW = measureSvgText(textSel, label, 5.9);
                        pw = Math.ceil(Math.max(36, textW + padLeft + padRight));
                    }

                    /* Wrap to Row 2 if current row has insufficient space. */
                    if (tx > leftX && tx + pw > maxRight + 0.5) {
                        rowIdx += 1;
                        if (rowIdx >= d.metaRows) {
                            pill.remove();
                            break;
                        }
                        tx = leftX;
                    }

                    const py = trayY + FOOTER_PAD_Y + rowIdx * (PILL_H + PILL_GAP_Y);
                    rect.attr("width", Math.min(maxRowW, pw).toFixed(1));
                    pill.attr("transform", `translate(${tx.toFixed(1)},${py.toFixed(1)})`);
                    tx += Math.min(maxRowW, pw) + PILL_GAP_X;
                }
            });

            /* Entry badge (Trace mode — measured pill width) */
            if (showEntryBadge) {
                standardG.filter(d => d.isEntry && !d.isFocus)
                    .each(function (d) {
                        const g = d3.select(this);
                        const ep = g.append("g").attr("class", "bb-d3-entry-pill");
                        const rect = ep.append("rect").attr("height", 16).attr("rx", 4.5);
                        const tSel = ep.append("text").attr("x", 6).attr("y", 11.4).text(copy.entryTag);
                        const pw = Math.ceil(measureSvgText(tSel, copy.entryTag, 5.8) + 12);
                        rect.attr("width", pw);
                        ep.attr("transform", `translate(${(d.w / 2 - pw - 9).toFixed(1)},${(-d.h / 2 + 8).toFixed(1)})`);
                    });
            }
        }

        /* Catalog Alert dot (top-left corner for static naming/association diagnostics) */
        nodeG.filter(d => d.record.alerts.length > 0)
            .append("circle")
            .attr("class", d => `bb-d3-alert-dot role-${d.record.topAlert === "Error" ? "error" : "warning"}`)
            .attr("cx", d => -d.w / 2 + (d.isCompact ? 5 : 6))
            .attr("cy", d => -d.h / 2 + (d.isCompact ? 5 : 6))
            .attr("r", d => d.isCompact ? 3.6 : 4.4);

        /* Horizontal ports ONLY on horizontal-flow layouts (Trace / Layers) — avoids dangling dots in 2D grids! */
        if (showSidePorts) {
            nodeG.append("circle").attr("class", "bb-d3-port").attr("cx", d => -d.w / 2).attr("cy", 0).attr("r", d => d.isCompact ? 2.1 : 2.5);
            nodeG.append("circle").attr("class", "bb-d3-port").attr("cx", d => d.w / 2).attr("cy", 0).attr("r", d => d.isCompact ? 2.1 : 2.5);
        }

        nodeG.append("title").text(d => {
            const r = d.record;
            const lines = [
                blockTitle(r, lang),
                `${copy.kindLabel(r.kind)} · ${r.assemblyName} · ${copy.runtimeLabel(r.runtime.status)} (${r.runtime.assignedAppId})`,
                `${r.depCount}↗ ${r.dependedByCount}↙`
            ];
            if (r.requiredRole) lines.push(`[RunOnRole("${r.requiredRole}")]`);
            if (r.isLocallyAvailable === false) lines.push(`Remote artifact → ${r.runtime.assignedAppId}`);
            if (displayFields?.owner && r.owner) lines.push(`Owner: ${r.owner}`);
            if (r.tags.length > 0) lines.push(`Tags: ${r.tags.join(", ")}`);
            lines.push(r.key);
            return lines.join("\n");
        });

        bindNodeEvents(nodeG);
        return nodeG;
    }

    function clearLayers() {
        bandLayer.selectAll("*").remove();
        laneBgLayer.selectAll("*").remove();
        edgeLayer.selectAll("*").remove();
        laneHeaderLayer.selectAll("*").remove();
        nodeLayer.selectAll("*").remove();
        activeEdgeLayer.selectAll("*").remove();
        edgeCalloutLayer.selectAll("*").remove();
    }

    function renderEdgesWithVisual(edgeData) {
        const edgeSel = edgeLayer.selectAll("path.bb-d3-edge")
            .data(edgeData, d => `${d.source}->${d.target}`)
            .join("path")
            .attr("class", d => [
                "bb-d3-edge",
                `role-${d._visual.role}`,
                d._isCross ? "is-cross" : "",
                d._visual.isRouting ? "is-routing" : ""
            ].filter(Boolean).join(" "))
            .attr("fill", "none")
            .attr("stroke", d => roleColor(d._visual.role))
            .attr("stroke-width", d => d._visual.width)
            .attr("stroke-dasharray", d => d._visual.dash)
            .attr("marker-end", d => `url(#${uid}-arr-${d._visual.role})`)
            .attr("d", d => d._geom.d)
            .style("opacity", d => d._visual.opacity);

        edgeSel.append("title").text(d => {
            const base = `${d._src.record.title} → ${d._tgt.record.title}`;
            return d._visual.tooltip ? `${base}\n${d._visual.tooltip}` : base;
        });

        /* Subtle gliding pulse overlay on solid [RunOnRole] / remote HTTP routing edges so directional flow
           is visible at rest without turning solid routing strokes into dashed lines. */
        const routingEdges = edgeData.filter(d => d._visual.isRouting);
        edgeLayer.selectAll("path.bb-d3-edge-pulse")
            .data(routingEdges, d => `${d.source}->${d.target}`)
            .join("path")
            .attr("class", d => `bb-d3-edge-pulse role-${d._visual.role}`)
            .attr("d", d => d._geom.d);

        return edgeSel;
    }

    /* ---------- Render 1: Trace Flow ---------- */
    function renderTrace(state) {
        const { traceResult, lang, copy, displayFields, compactCards } = state;
        const layout = computeTraceLayout(traceResult, lang, displayFields, copy, Boolean(compactCards));
        activePosMap = layout.pos;
        activeOutAdj = layout.outAdj;
        activeInAdj = layout.inAdj;
        currentBounds = layout.bounds;

        clearLayers();

        /* Lane backgrounds (below edges) */
        const laneBgG = laneBgLayer.selectAll("g.bb-d3-lane")
            .data(layout.lanes, d => d.hop)
            .join("g")
            .attr("class", d => `bb-d3-lane is-${d.side}`);

        laneBgG.append("rect")
            .attr("class", "bb-d3-lane-bg")
            .attr("x", d => d.x).attr("y", d => d.y)
            .attr("width", d => d.w).attr("height", d => d.h)
            .attr("rx", 12);

        /* Opaque lane headers (above resting edges) */
        const laneHdG = laneHeaderLayer.selectAll("g.bb-d3-lane-head")
            .data(layout.lanes, d => d.hop)
            .join("g")
            .attr("class", d => `bb-d3-lane-head is-${d.side}`);

        laneHdG.append("path")
            .attr("class", "bb-d3-lane-head-bg")
            .attr("d", d => topHeaderPath(d.x + 0.6, d.y + 0.6, d.w - 1.2, 36, 11.4));

        laneHdG.append("text")
            .attr("class", "bb-d3-lane-title")
            .attr("x", d => d.x + 12).attr("y", d => d.y + 23)
            .text(d => copy.hopLaneTitle(d.hop));

        laneHdG.append("text")
            .attr("class", "bb-d3-lane-count")
            .attr("x", d => d.x + d.w - 12).attr("y", d => d.y + 23)
            .attr("text-anchor", "end")
            .text(d => String(d.count));

        laneHdG.append("line")
            .attr("class", "bb-d3-lane-rule")
            .attr("x1", d => d.x + 0.6).attr("x2", d => d.x + d.w - 0.6)
            .attr("y1", d => d.y + 36.6).attr("y2", d => d.y + 36.6);

        const edgeData = traceResult.edges.map(e => {
            const s = layout.pos.get(e.source);
            const tgt = layout.pos.get(e.target);
            if (!s || !tgt) return null;
            const defaultRole = s.signedHop < 0 ? "success" : "info";
            const isCross = s.record.domainId !== tgt.record.domainId;
            return {
                ...e,
                _src: s,
                _tgt: tgt,
                _isCross: isCross,
                _geom: horizontalFlowGeometry(s, tgt),
                _visual: resolveEdgeVisual(e, defaultRole, isCross, displayFields, "trace", copy)
            };
        }).filter(Boolean);

        renderEdgesWithVisual(edgeData);
        renderEdgeCallouts(edgeData);
        renderCardNodes([...layout.pos.values()], state, { showEntryBadge: true, showFocusCaption: true, showSidePorts: true });
    }

    /* ---------- Render 2: Architectural Layers (Flat 5-strata OR 2D Swimlane Matrix) ---------- */
    function renderLayered(state) {
        const { model, nodes, edges, groupBy, lang, copy, t, displayFields, compactCards } = state;
        const useMatrix = groupBy && groupBy !== "none";
        const isCompact = Boolean(compactCards);
        const vpAspect = getViewportAspect();

        clearLayers();

        if (!useMatrix) {
            const layout = computeFlatLayeredLayout(nodes, edges, lang, displayFields, copy, isCompact, vpAspect);
            activePosMap = layout.pos;
            activeOutAdj = layout.outAdj;
            activeInAdj = layout.inAdj;
            currentBounds = layout.bounds;

            const laneBgG = laneBgLayer.selectAll("g.bb-d3-lane")
                .data(layout.lanes, d => d.stratum)
                .join("g")
                .attr("class", "bb-d3-lane is-stratum");

            laneBgG.append("rect")
                .attr("class", "bb-d3-lane-bg")
                .attr("x", d => d.x).attr("y", d => d.y)
                .attr("width", d => d.w).attr("height", d => d.h)
                .attr("rx", 12);

            const laneHdG = laneHeaderLayer.selectAll("g.bb-d3-lane-head")
                .data(layout.lanes, d => d.stratum)
                .join("g")
                .attr("class", "bb-d3-lane-head is-stratum");

            laneHdG.append("path")
                .attr("class", "bb-d3-lane-head-bg")
                .attr("d", d => topHeaderPath(d.x + 0.6, d.y + 0.6, d.w - 1.2, 36, 11.4));

            laneHdG.append("text")
                .attr("class", "bb-d3-lane-title")
                .attr("x", d => d.x + 12).attr("y", d => d.y + 23)
                .text(d => copy.stratumTitle(d.stratum));

            laneHdG.append("text")
                .attr("class", "bb-d3-lane-count")
                .attr("x", d => d.x + d.w - 12).attr("y", d => d.y + 23)
                .attr("text-anchor", "end")
                .text(d => String(d.count));

            laneHdG.append("line")
                .attr("class", "bb-d3-lane-rule")
                .attr("x1", d => d.x + 0.6).attr("x2", d => d.x + d.w - 0.6)
                .attr("y1", d => d.y + 36.6).attr("y2", d => d.y + 36.6);

            if (layout.isoSepY != null && layout.lanes.length > 0) {
                const left = layout.lanes[0].x;
                const right = layout.lanes[layout.lanes.length - 1].x + layout.lanes[layout.lanes.length - 1].w;
                laneBgLayer.append("line")
                    .attr("class", "bb-d3-iso-sep")
                    .attr("x1", left).attr("x2", right)
                    .attr("y1", layout.isoSepY).attr("y2", layout.isoSepY);
                laneHeaderLayer.append("text")
                    .attr("class", "bb-d3-iso-caption")
                    .attr("x", left + 10).attr("y", layout.isoSepY + 18)
                    .text(copy.isolatedDockLabel);
            }

            const edgeData = edges.map(e => {
                const s = layout.pos.get(e.source);
                const tgt = layout.pos.get(e.target);
                if (!s || !tgt) return null;
                const isCross = s.record.domainId !== tgt.record.domainId;
                return {
                    ...e,
                    _src: s,
                    _tgt: tgt,
                    _isCross: isCross,
                    _geom: horizontalFlowGeometry(s, tgt),
                    _visual: resolveEdgeVisual(e, s.record.role ?? "neutral", isCross, displayFields, "layered", copy)
                };
            }).filter(Boolean);

            renderEdgesWithVisual(edgeData);
            renderCardNodes([...layout.pos.values()], state, { showSidePorts: true });
            return;
        }

        /* 2D Swimlane Matrix: Stratum Columns × Group By Rows */
        const layout = computeSwimlaneLayeredLayout(model, nodes, edges, groupBy, lang, t, displayFields, copy, isCompact);
        activePosMap = layout.pos;
        activeOutAdj = layout.outAdj;
        activeInAdj = layout.inAdj;
        currentBounds = layout.bounds;

        const colG = laneHeaderLayer.selectAll("g.bb-d3-col-guide")
            .data(layout.colHeaders, d => d.stratum)
            .join("g")
            .attr("class", "bb-d3-col-guide");

        colG.append("rect")
            .attr("class", "bb-d3-col-head-bg")
            .attr("x", d => d.x).attr("y", 0)
            .attr("width", d => d.w).attr("height", 36)
            .attr("rx", 8);

        colG.append("text")
            .attr("class", "bb-d3-lane-title")
            .attr("x", d => d.x + 12).attr("y", 22)
            .text(d => copy.stratumTitle(d.stratum));

        colG.append("text")
            .attr("class", "bb-d3-lane-count")
            .attr("x", d => d.x + d.w - 12).attr("y", 22)
            .attr("text-anchor", "end")
            .text(d => String(d.count));

        const rowBgG = laneBgLayer.selectAll("g.bb-d3-swimlane")
            .data(layout.rows, d => d.key)
            .join("g")
            .attr("class", d => `bb-d3-swimlane role-${displayFields?.health ? d.meta.role : "primary"}${displayFields?.health && d.meta.runtimeStatus === "Inactive" ? " is-dashed" : ""}`);

        rowBgG.append("rect")
            .attr("class", "bb-d3-swimlane-bg")
            .attr("x", d => d.x).attr("y", d => d.y)
            .attr("width", d => d.w).attr("height", d => d.h)
            .attr("rx", 12);

        rowBgG.append("line")
            .attr("class", "bb-d3-swimlane-divider")
            .attr("x1", d => d.railW).attr("x2", d => d.railW)
            .attr("y1", d => d.y + 8).attr("y2", d => d.y + d.h - 8);

        /* Swimlane left-rail headers on laneHeaderLayer so edges never slice across labels! */
        const rowHdG = laneHeaderLayer.selectAll("g.bb-d3-swimlane-head")
            .data(layout.rows, d => d.key)
            .join("g")
            .attr("class", d => `bb-d3-swimlane-head role-${displayFields?.health ? d.meta.role : "primary"}`);

        rowHdG.append("rect")
            .attr("class", "bb-d3-swimlane-rail-bg")
            .attr("x", d => d.x + 1).attr("y", d => d.y + 1)
            .attr("width", d => d.railW - 2).attr("height", d => d.h - 2)
            .attr("rx", 11);

        rowHdG.append("text")
            .attr("class", "bb-d3-swimlane-title")
            .attr("x", d => d.x + 14).attr("y", d => d.y + 26)
            .text(d => truncateVisual(d.meta.label, 19));

        rowHdG.append("text")
            .attr("class", "bb-d3-swimlane-sub")
            .attr("x", d => d.x + 14).attr("y", d => d.y + 43)
            .text(d => `${truncateVisual(d.meta.sub || "", 18)} · ${d.count}`);

        if (displayFields?.health) {
            rowHdG.filter(d => d.meta.runtimeStatus).each(function (d) {
                appendMeasuredStatusPill(d3.select(this), {
                    leftX: d.x + 14,
                    y: d.y + 52,
                    label: copy.runtimeShort(d.meta.runtimeStatus),
                    role: RUNTIME_STATUS_ROLE[d.meta.runtimeStatus] ?? "neutral"
                });
            });
        }

        const edgeData = edges.map(e => {
            const s = layout.pos.get(e.source);
            const tgt = layout.pos.get(e.target);
            if (!s || !tgt) return null;
            const isCross = s.groupKey !== tgt.groupKey;
            return {
                ...e,
                _src: s,
                _tgt: tgt,
                _isCross: isCross,
                _geom: horizontalFlowGeometry(s, tgt),
                _visual: resolveEdgeVisual(e, s.record.role ?? "neutral", isCross, displayFields, "layered", copy)
            };
        }).filter(Boolean);

        renderEdgesWithVisual(edgeData);
        renderCardNodes([...layout.pos.values()], state, { showSidePorts: true });
    }

    /* ---------- Render 3: Project Structure Map ---------- */
    function renderStructure(state) {
        const { model, nodes, edges, structureLayout, lang, copy, t, displayFields, compactCards } = state;
        const layout = computeStructureLayout(model, nodes, edges, structureLayout, lang, t, displayFields, copy, Boolean(compactCards), getViewportAspect());
        activePosMap = layout.pos;
        activeOutAdj = layout.outAdj;
        activeInAdj = layout.inAdj;
        currentBounds = layout.bounds;

        clearLayers();

        /* Macro bands (Subdomains vs Shared Foundation) */
        const bandG = bandLayer.selectAll("g.bb-d3-macro-band")
            .data(layout.bands, d => d.id)
            .join("g")
            .attr("class", d => `bb-d3-macro-band role-${d.role}`);

        bandG.append("rect")
            .attr("class", "bb-d3-macro-band-bg")
            .attr("x", d => d.x).attr("y", d => d.y)
            .attr("width", d => d.w).attr("height", d => d.h)
            .attr("rx", 16);

        bandG.append("text")
            .attr("class", "bb-d3-macro-band-title")
            .attr("x", d => d.x + 18).attr("y", d => d.y + 24)
            .text(d => d.title);

        /* Enclosure & subzone backgrounds (rendered BELOW edgeLayer) */
        const boxBgG = laneBgLayer.selectAll("g.bb-d3-enclosure")
            .data(layout.containers, d => d.id)
            .join("g")
            .attr("class", d => `bb-d3-enclosure role-${d.role}${d.isDashed ? " is-dashed" : ""}`);

        boxBgG.append("rect")
            .attr("class", "bb-d3-enclosure-bg")
            .attr("x", d => d.x).attr("y", d => d.y)
            .attr("width", d => d.w).attr("height", d => d.h)
            .attr("rx", 12);

        const subBgG = laneBgLayer.selectAll("g.bb-d3-subzone")
            .data(layout.subBoxes, d => d.id)
            .join("g")
            .attr("class", d => `bb-d3-subzone role-${d.role}${d.isDashed ? " is-dashed" : ""}`);

        subBgG.append("rect")
            .attr("class", "bb-d3-subzone-bg")
            .attr("x", d => d.x).attr("y", d => d.y)
            .attr("width", d => d.w).attr("height", d => d.h)
            .attr("rx", 9);

        /* Opaque Enclosure & Subzone Headers (rendered ABOVE edgeLayer so edges NEVER cut across titles!) */
        const boxHdG = laneHeaderLayer.selectAll("g.bb-d3-enclosure-head")
            .data(layout.containers, d => d.id)
            .join("g")
            .attr("class", d => `bb-d3-enclosure-head role-${d.role}`);

        boxHdG.append("path")
            .attr("class", "bb-d3-enclosure-head-bg")
            .attr("d", d => topHeaderPath(d.x + 0.8, d.y + 0.8, d.w - 1.6, d.headerH - 0.8, 11.2));

        boxHdG.append("line")
            .attr("class", "bb-d3-enclosure-head-rule")
            .attr("x1", d => d.x + 0.8).attr("x2", d => d.x + d.w - 0.8)
            .attr("y1", d => d.y + d.headerH).attr("y2", d => d.y + d.headerH);

        boxHdG.each(function (d) {
            const g = d3.select(this);
            const countX = d.x + d.w - 13;
            g.append("text")
                .attr("class", "bb-d3-enclosure-count")
                .attr("x", countX)
                .attr("y", d.y + 24)
                .attr("text-anchor", "end")
                .text(String(d.count));

            let reservedRight = 32;
            if (displayFields?.health && d.runtimeStatus) {
                const pw = appendMeasuredStatusPill(g, {
                    rightX: countX - 18,
                    y: d.y + 11,
                    label: copy.runtimeShort(d.runtimeStatus),
                    role: RUNTIME_STATUS_ROLE[d.runtimeStatus] ?? "neutral"
                });
                reservedRight = 32 + pw + 12;
            }

            const titleAvailPx = Math.max(70, d.w - 14 - reservedRight);
            g.append("text")
                .attr("class", "bb-d3-enclosure-title")
                .attr("x", d.x + 14)
                .attr("y", d.y + 24)
                .text(truncateVisual(d.title, titleAvailPx / 7.2));
        });

        const subHdG = laneHeaderLayer.selectAll("g.bb-d3-subzone-head")
            .data(layout.subBoxes, d => d.id)
            .join("g")
            .attr("class", d => `bb-d3-subzone-head role-${d.role}`);

        subHdG.append("path")
            .attr("class", "bb-d3-subzone-head-bg")
            .attr("d", d => topHeaderPath(d.x + 0.7, d.y + 0.7, d.w - 1.4, d.headerH - 0.7, 8.3));

        subHdG.append("line")
            .attr("class", "bb-d3-subzone-head-rule")
            .attr("x1", d => d.x + 0.7).attr("x2", d => d.x + d.w - 0.7)
            .attr("y1", d => d.y + d.headerH).attr("y2", d => d.y + d.headerH);

        subHdG.each(function (d) {
            const g = d3.select(this);
            let badgeText = d.badge;
            const badgeSel = g.append("text")
                .attr("class", "bb-d3-subzone-badge")
                .attr("x", d.x + d.w - 10)
                .attr("y", d.y + 19)
                .attr("text-anchor", "end")
                .text(badgeText);
            const maxBadgePx = Math.max(54, d.w * 0.52);
            let badgeW = measureSvgText(badgeSel, badgeText, 5.6);
            while (badgeW > maxBadgePx && badgeText.length > 5) {
                badgeText = `${badgeText.slice(0, -2)}…`;
                badgeSel.text(badgeText);
                badgeW = measureSvgText(badgeSel, badgeText, 5.6);
            }
            const availPx = Math.max(40, d.w - 28 - badgeW);
            let titleText = d.title;
            const titleSel = g.append("text")
                .attr("class", "bb-d3-subzone-title")
                .attr("x", d.x + 10)
                .attr("y", d.y + 19)
                .text(titleText);
            let titleW = measureSvgText(titleSel, titleText, 6.4);
            while (titleW > availPx && titleText.length > 4) {
                titleText = `${titleText.slice(0, -2)}…`;
                titleSel.text(titleText);
                titleW = measureSvgText(titleSel, titleText, 6.4);
            }
        });

        const edgeData = edges.map(e => {
            const s = layout.pos.get(e.source);
            const tgt = layout.pos.get(e.target);
            if (!s || !tgt) return null;
            const isCross = s.groupKey !== tgt.groupKey;
            return {
                ...e,
                _src: s,
                _tgt: tgt,
                _isCross: isCross,
                _geom: boxEdgeGeometry(s, tgt),
                _visual: resolveEdgeVisual(e, s.record.role ?? "neutral", isCross, displayFields, "structure", copy)
            };
        }).filter(Boolean);

        renderEdgesWithVisual(edgeData);
        renderCardNodes([...layout.pos.values()], state, { showSidePorts: false });
    }

    /* ---------- Render 4: Tag & Dimension Cluster Atlas (groups mode) ---------- */
    function renderGroups(state) {
        const { model, nodes, edges, groupBy, lang, copy, t, displayFields, compactCards, selectedKey } = state;
        const dim = ["tag", "owner", "domain", "role", "structure"].includes(groupBy) ? groupBy : "tag";
        const layout = computeGroupsLayout(
            model, nodes, edges, dim, lang, t, displayFields, copy,
            Boolean(compactCards), getViewportAspect(), expandedFallbacks, selectedKey
        );
        activePosMap = layout.pos;
        activeOutAdj = layout.outAdj;
        activeInAdj = layout.inAdj;
        currentBounds = layout.bounds;

        clearLayers();

        const toggleFallback = (ev, d) => {
            if (!d.collapsible) return;
            ev.stopPropagation();
            if (expandedFallbacks.has(d.id)) expandedFallbacks.delete(d.id);
            else expandedFallbacks.add(d.id);
            if (lastState) update(lastState);
        };

        const boxBgG = laneBgLayer.selectAll("g.bb-d3-enclosure")
            .data(layout.containers, d => d.id)
            .join("g")
            .attr("class", d => `bb-d3-enclosure is-cluster role-${d.role}${d.isDashed ? " is-dashed" : ""}${d.isCollapsed ? " is-collapsed" : ""}`)
            .on("pointerenter", (ev, d) => {
                if (dim === "tag" && !d.isFallbackBand) {
                    hoveredClusterKey = d.id;
                    applyInteractiveHighlight();
                }
            })
            .on("pointerleave", () => {
                if (hoveredClusterKey) {
                    hoveredClusterKey = null;
                    applyInteractiveHighlight();
                }
            })
            .on("click", toggleFallback);

        boxBgG.append("rect")
            .attr("class", "bb-d3-enclosure-bg")
            .attr("x", d => d.x).attr("y", d => d.y)
            .attr("width", d => d.w).attr("height", d => d.h)
            .attr("rx", 12);

        /* Opaque Cluster Headers (above resting edges) */
        const boxHdG = laneHeaderLayer.selectAll("g.bb-d3-enclosure-head")
            .data(layout.containers, d => d.id)
            .join("g")
            .attr("class", d => `bb-d3-enclosure-head is-cluster role-${d.role}${d.collapsible ? " is-collapsible" : ""}`)
            .on("pointerenter", (ev, d) => {
                if (dim === "tag" && !d.isFallbackBand) {
                    hoveredClusterKey = d.id;
                    applyInteractiveHighlight();
                }
            })
            .on("pointerleave", () => {
                if (hoveredClusterKey) {
                    hoveredClusterKey = null;
                    applyInteractiveHighlight();
                }
            })
            .on("click", toggleFallback);

        boxHdG.append("path")
            .attr("class", "bb-d3-enclosure-head-bg")
            .attr("d", d => d.isCollapsed
                ? `M${(d.x + 12).toFixed(1)},${(d.y + 0.8).toFixed(1)} H${(d.x + d.w - 12).toFixed(1)} Q${(d.x + d.w - 0.8).toFixed(1)},${(d.y + 0.8).toFixed(1)} ${(d.x + d.w - 0.8).toFixed(1)},${(d.y + 12).toFixed(1)} V${(d.y + d.h - 12).toFixed(1)} Q${(d.x + d.w - 0.8).toFixed(1)},${(d.y + d.h - 0.8).toFixed(1)} ${(d.x + d.w - 12).toFixed(1)},${(d.y + d.h - 0.8).toFixed(1)} H${(d.x + 12).toFixed(1)} Q${(d.x + 0.8).toFixed(1)},${(d.y + d.h - 0.8).toFixed(1)} ${(d.x + 0.8).toFixed(1)},${(d.y + d.h - 12).toFixed(1)} V${(d.y + 12).toFixed(1)} Q${(d.x + 0.8).toFixed(1)},${(d.y + 0.8).toFixed(1)} ${(d.x + 12).toFixed(1)},${(d.y + 0.8).toFixed(1)} Z`
                : topHeaderPath(d.x + 0.8, d.y + 0.8, d.w - 1.6, d.headerH - 0.8, 11.2));

        boxHdG.filter(d => !d.isCollapsed)
            .append("line")
            .attr("class", "bb-d3-enclosure-head-rule")
            .attr("x1", d => d.x + 0.8).attr("x2", d => d.x + d.w - 0.8)
            .attr("y1", d => d.y + d.headerH).attr("y2", d => d.y + d.headerH);

        boxHdG.each(function (d) {
            const g = d3.select(this);
            const countX = d.x + d.w - 13;
            let reservedRight = 32;

            if (d.collapsible) {
                const actionLabel = d.isCollapsed
                    ? `${copy.expandFallback(d.count)} ▾`
                    : `${copy.collapseFallback} ▴`;
                const btnG = g.append("g")
                    .attr("class", `bb-d3-fallback-toggle role-${d.isCollapsed ? "primary" : "neutral"}`);
                const rect = btnG.append("rect").attr("height", 24).attr("rx", 6);
                const tSel = btnG.append("text").attr("x", 10).attr("y", 15.6).text(actionLabel);
                const pw = Math.ceil(measureSvgText(tSel, actionLabel, 6.2) + 20);
                rect.attr("width", pw);
                const bx = d.x + d.w - pw - 12;
                const by = d.y + (d.headerH - 24) / 2;
                btnG.attr("transform", `translate(${bx.toFixed(1)},${by.toFixed(1)})`);
                reservedRight = pw + 26;
                if (!d.isCollapsed) {
                    g.append("text")
                        .attr("class", "bb-d3-enclosure-count")
                        .attr("x", bx - 10)
                        .attr("y", d.y + 22)
                        .attr("text-anchor", "end")
                        .text(String(d.count));
                    reservedRight += 36;
                }
            } else {
                g.append("text")
                    .attr("class", "bb-d3-enclosure-count")
                    .attr("x", countX)
                    .attr("y", d.y + 22)
                    .attr("text-anchor", "end")
                    .text(String(d.count));

                if (displayFields?.health && d.runtimeStatus) {
                    const pw = appendMeasuredStatusPill(g, {
                        rightX: countX - 18,
                        y: d.y + 9,
                        label: copy.runtimeShort(d.runtimeStatus),
                        role: RUNTIME_STATUS_ROLE[d.runtimeStatus] ?? "neutral"
                    });
                    reservedRight = 32 + pw + 12;
                }
            }

            const titleAvailPx = Math.max(70, d.w - 14 - reservedRight);
            g.append("text")
                .attr("class", "bb-d3-enclosure-title")
                .attr("x", d.x + 14)
                .attr("y", d.y + (d.isCollapsed ? 23 : 21))
                .text(truncateVisual(d.title, titleAvailPx / 7.2));

            g.append("text")
                .attr("class", "bb-d3-enclosure-sub")
                .attr("x", d.x + 14)
                .attr("y", d.y + (d.isCollapsed ? 40 : 37))
                .text(truncateVisual(d.sub, Math.max(80, d.w - 28 - (d.collapsible ? reservedRight : 0)) / 5.7));
        });

        const edgeData = edges.map(e => {
            const s = layout.pos.get(e.source);
            const tgt = layout.pos.get(e.target);
            if (!s || !tgt) return null;
            const isCross = s.groupKey !== tgt.groupKey;
            return {
                ...e,
                _src: s,
                _tgt: tgt,
                _isCross: isCross,
                _geom: boxEdgeGeometry(s, tgt),
                _visual: resolveEdgeVisual(e, s.record.role ?? "neutral", isCross, displayFields, "groups", copy)
            };
        }).filter(Boolean);

        renderEdgesWithVisual(edgeData);
        renderCardNodes([...layout.pos.values()], state, { showSidePorts: false });
    }

    /* ---------- Render 5: Force Constellation (with optional Group By hulls + Role posture toggle) ---------- */
    function renderForce(state) {
        const { model, nodes, edges, forceDistance, forceStrength, groupBy, lang, copy, t, displayFields } = state;
        const layout = computeForceLayout(d3, model, nodes, edges, forceDistance, forceStrength, groupBy, lang, t);
        activePosMap = layout.pos;
        activeOutAdj = layout.outAdj;
        activeInAdj = layout.inAdj;
        currentBounds = layout.bounds;

        clearLayers();

        if (layout.clusterHulls.length > 0) {
            const hullG = bandLayer.selectAll("g.bb-d3-hull")
                .data(layout.clusterHulls, d => d.key)
                .join("g")
                .attr("class", d => `bb-d3-hull role-${d.meta.role}`);

            hullG.append("rect")
                .attr("class", "bb-d3-hull-bg")
                .attr("x", d => d.x).attr("y", d => d.y)
                .attr("width", d => d.w).attr("height", d => d.h)
                .attr("rx", 18);

            hullG.append("text")
                .attr("class", "bb-d3-hull-label")
                .attr("x", d => d.x + 14).attr("y", d => d.y + 20)
                .text(d => `${truncateVisual(d.meta.label, 20)} (${d.count})`);
        }

        if (layout.isoTray) {
            const tray = laneBgLayer.append("g").attr("class", "bb-d3-iso-tray");
            tray.append("rect")
                .attr("class", "bb-d3-iso-tray-bg")
                .attr("x", layout.isoTray.x).attr("y", layout.isoTray.y)
                .attr("width", layout.isoTray.w).attr("height", layout.isoTray.h)
                .attr("rx", 12);
            tray.append("text")
                .attr("class", "bb-d3-iso-caption")
                .attr("x", layout.isoTray.x + 14).attr("y", layout.isoTray.y + 18)
                .text(copy.isolatedDockLabel);
        }

        const edgeData = edges.map(e => {
            const s = layout.pos.get(e.source);
            const tgt = layout.pos.get(e.target);
            if (!s || !tgt) return null;
            const isCross = s.groupKey !== tgt.groupKey;
            const vis = resolveEdgeVisual(e, s.record.role ?? "neutral", isCross, displayFields, "force", copy);
            return {
                ...e,
                _src: s,
                _tgt: tgt,
                _isCross: isCross,
                _geom: { d: constellationEdgePath(s, tgt), midX: (s.x + tgt.x) / 2, midY: (s.y + tgt.y) / 2 },
                _visual: { ...vis, opacity: vis.isRouting ? vis.opacity : Math.min(0.6, vis.opacity) }
            };
        }).filter(Boolean);

        const edgeSel = renderEdgesWithVisual(edgeData);

        const nodeData = [...layout.pos.values()];
        const nodeG = nodeLayer.selectAll("g.bb-d3-node")
            .data(nodeData, d => d.key)
            .join("g")
            .attr("class", d => [
                "bb-d3-node bb-d3-orb",
                `role-${d.record.role}`,
                d.record.isComplex ? "is-complex" : "is-simple",
                d.record.isEntry ? "is-entry" : "",
                d.record.topAlert ? `has-alert is-alert-${d.record.topAlert.toLowerCase()}` : "",
                displayFields?.health && d.record.runtime.status === "Faulted" ? "is-role-faulted" : "",
                displayFields?.health && d.record.runtime.status === "Degraded" ? "is-role-degraded" : "",
                displayFields?.health && d.record.runtime.status === "Inactive" ? "is-role-inactive" : ""
            ].filter(Boolean).join(" "))
            .attr("transform", d => `translate(${d.x.toFixed(1)},${d.y.toFixed(1)})`)
            .style("opacity", 1);

        nodeG.filter(d => d.record.isEntry)
            .each(function (d) {
                const g = d3.select(this);
                if (d.record.isComplex) {
                    const s = d.r + 4;
                    g.append("rect").attr("class", "bb-d3-entry-collar").attr("x", -s).attr("y", -s).attr("width", s * 2).attr("height", s * 2).attr("rx", 11);
                } else {
                    g.append("circle").attr("class", "bb-d3-entry-collar").attr("r", d.r + 4.5);
                }
            });

        nodeG.filter(d => d.record.isComplex)
            .append("rect")
            .attr("class", "bb-d3-orb-body")
            .attr("x", d => -d.r).attr("y", d => -d.r)
            .attr("width", d => d.r * 2).attr("height", d => d.r * 2)
            .attr("rx", 8);

        nodeG.filter(d => !d.record.isComplex)
            .append("circle")
            .attr("class", "bb-d3-orb-body")
            .attr("r", d => d.r);

        nodeG.append("g")
            .attr("class", "bb-d3-orb-icon")
            .attr("transform", "translate(-7.5,-7.5)")
            .html(d => `<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${d.record.icon}</svg>`);

        nodeG.filter(d => d.record.dependedByCount >= 3)
            .append("g")
            .attr("class", "bb-d3-hub-badge")
            .attr("transform", d => `translate(${d.r - 2},${-d.r + 2})`)
            .each(function (d) {
                const g = d3.select(this);
                g.append("rect").attr("x", -10).attr("y", -8).attr("width", 20).attr("height", 15).attr("rx", 7.5);
                g.append("text").attr("y", 3).attr("text-anchor", "middle").text(`↙${d.record.dependedByCount}`);
            });

        if (displayFields?.health) {
            nodeG.filter(d => ["Faulted", "Degraded", "Inactive"].includes(d.record.runtime.status) || Boolean(d.record.requiredRole))
                .append("circle")
                .attr("class", d => {
                    const dotRole = d.record.requiredRole && !d.record.runtime.isActiveOnCurrentHost
                        ? "primary"
                        : d.record.runtime.role;
                    return `bb-d3-health-dot role-${dotRole}`;
                })
                .attr("cx", d => d.r - 2)
                .attr("cy", d => d.r - 2)
                .attr("r", 4.6);
        }

        nodeG.filter(d => d.record.alerts.length > 0)
            .append("circle")
            .attr("class", d => `bb-d3-alert-dot role-${d.record.topAlert === "Error" ? "error" : "warning"}`)
            .attr("cx", d => -d.r + 2).attr("cy", d => -d.r + 2)
            .attr("r", 4.8);

        nodeG.append("text")
            .attr("class", "bb-d3-orb-label-halo")
            .attr("y", d => d.r + 15)
            .attr("text-anchor", "middle")
            .text(d => truncateVisual(blockTitle(d.record, lang), 18));

        nodeG.append("text")
            .attr("class", "bb-d3-orb-label")
            .attr("y", d => d.r + 15)
            .attr("text-anchor", "middle")
            .text(d => truncateVisual(blockTitle(d.record, lang), 18));

        /* Optional sub-line for Role, Owner (ONLY when toggled ON), and notable Role Posture / [RunOnRole] */
        if (displayFields?.owner || displayFields?.role || displayFields?.health) {
            nodeG.append("text")
                .attr("class", "bb-d3-orb-sub")
                .attr("y", d => d.r + 28)
                .attr("text-anchor", "middle")
                .text(d => {
                    const parts = [];
                    if (displayFields.role) parts.push(d.record.roleId ?? d.record.platformModule ?? d.record.domainId ?? d.record.assemblyName);
                    if (displayFields.health) {
                        if (d.record.requiredRole && !d.record.runtime.isActiveOnCurrentHost) parts.push(`RunOnRole→${d.record.runtime.assignedAppId}`);
                        else if (d.record.isLocallyAvailable === false) parts.push(`→${d.record.runtime.assignedAppId}`);
                        else if (["Faulted", "Degraded", "Inactive"].includes(d.record.runtime.status)) parts.push(copy.runtimeShort(d.record.runtime.status));
                    }
                    if (displayFields.owner) parts.push(d.record.owner ? `@${d.record.owner}` : copy.unassignedCard);
                    return truncateVisual(parts.join(" · "), 26);
                });
        }

        nodeG.append("title").text(d => {
            const r = d.record;
            const extra = r.requiredRole ? `\n[RunOnRole("${r.requiredRole}")]` : "";
            return `${blockTitle(r, lang)}\n${copy.kindLabel(r.kind)} · ${r.assemblyName} · ${copy.runtimeLabel(r.runtime.status)} (${r.runtime.assignedAppId})${extra}\n${r.depCount}↗ ${r.dependedByCount}↙\n${r.key}`;
        });

        bindNodeEvents(nodeG);

        const dragBehavior = d3.drag()
            .on("start", function (ev) {
                ev.sourceEvent.stopPropagation();
                d3.select(this).classed("is-dragging", true);
            })
            .on("drag", function (ev, d) {
                d.x = ev.x;
                d.y = ev.y;
                d3.select(this).attr("transform", `translate(${d.x.toFixed(1)},${d.y.toFixed(1)})`);
                viewport.selectAll("path.bb-d3-edge")
                    .filter(e => e.source === d.key || e.target === d.key)
                    .attr("d", e => constellationEdgePath(e._src, e._tgt));
                viewport.selectAll("path.bb-d3-edge-pulse")
                    .filter(e => e.source === d.key || e.target === d.key)
                    .attr("d", e => constellationEdgePath(e._src, e._tgt));
            })
            .on("end", function () {
                d3.select(this).classed("is-dragging", false);
            });

        nodeG.call(dragBehavior);
    }

    /* ---------- Render 6: Generalized Dependency Flow Chord (Kind / Subdomain / Role / Tag / Owner) ---------- */
    function renderChord(state) {
        const { dimensionFlow, copy } = state;
        clearLayers();
        activePosMap = new Map();
        activeOutAdj = new Map();
        activeInAdj = new Map();

        if (!dimensionFlow || dimensionFlow.ids.length === 0) {
            currentBounds = { minX: -200, minY: -120, maxX: 200, maxY: 120 };
            return;
        }

        const { ids, meta, matrix, edgeTotal } = dimensionFlow;
        const R = 186;
        const arcWidth = 18;
        const chordLayout = d3.chordDirected()
            .padAngle(0.05)
            .sortSubgroups(d3.descending)
            .sortChords(d3.descending)(matrix);

        const arcGen = d3.arc().innerRadius(R).outerRadius(R + arcWidth).cornerRadius(3);
        const ribbonGen = d3.ribbonArrow().radius(R - 5).headRadius(9);

        const neighbors = new Map(ids.map(k => [k, new Set()]));
        for (const c of chordLayout) {
            const sk = ids[c.source.index];
            const tk = ids[c.target.index];
            neighbors.get(sk)?.add(tk);
            neighbors.get(tk)?.add(sk);
        }

        laneBgLayer.append("circle").attr("class", "bb-d3-chord-guide").attr("r", R - 5);

        const ribbonData = chordLayout.map(c => Object.assign(c, {
            _srcKind: ids[c.source.index],
            _tgtKind: ids[c.target.index],
            _srcLabel: meta[c.source.index].label,
            _tgtLabel: meta[c.target.index].label,
            _role: meta[c.source.index].role
        }));

        edgeLayer.selectAll("path.bb-d3-ribbon")
            .data(ribbonData, d => `${d._srcKind}->${d._tgtKind}`)
            .join("path")
            .attr("class", d => `bb-d3-ribbon role-${d._role}`)
            .attr("d", ribbonGen)
            .on("pointerenter", (ev, d) => {
                hoveredKind = d._srcKind;
                applyInteractiveHighlight();
                callbacks.onHoverKind?.(d._srcKind, d._tgtKind, d.source.value);
            })
            .on("pointerleave", () => {
                hoveredKind = null;
                applyInteractiveHighlight();
                callbacks.onHoverKind?.(null);
            })
            .append("title")
            .text(d => `${d._srcLabel} → ${d._tgtLabel}: ${d.source.value}`);

        const groupData = chordLayout.groups.map(g => Object.assign(g, {
            _kind: ids[g.index],
            _meta: meta[g.index],
            _neighbors: neighbors.get(ids[g.index]) ?? new Set()
        }));

        const arcG = nodeLayer.selectAll("g.bb-d3-arc-group")
            .data(groupData, d => d._kind)
            .join("g")
            .attr("class", d => `bb-d3-arc-group role-${d._meta.role}`)
            .on("pointerenter", (ev, d) => {
                hoveredKind = d._kind;
                applyInteractiveHighlight();
                callbacks.onHoverKind?.(d._kind);
            })
            .on("pointerleave", () => {
                hoveredKind = null;
                applyInteractiveHighlight();
                callbacks.onHoverKind?.(null);
            })
            .on("click", (ev, d) => {
                ev.stopPropagation();
                callbacks.onSelectKind?.(d._kind);
            });

        arcG.append("path").attr("class", "bb-d3-arc-path").attr("d", arcGen);
        arcG.append("title").text(d => `${d._meta.label} (${d._meta.count}) · ${d._meta.outEdges}↗ / ${d._meta.inEdges}↙`);

        const callouts = computeChordLabelLayout(chordLayout.groups, ids, meta, R);
        currentBounds = callouts.bounds;

        const calloutG = nodeLayer.selectAll("g.bb-d3-chord-callout")
            .data(callouts.items, d => d.id)
            .join("g")
            .attr("class", d => `bb-d3-chord-callout role-${d.meta.role}`)
            .on("pointerenter", (ev, d) => {
                hoveredKind = d.id;
                applyInteractiveHighlight();
                callbacks.onHoverKind?.(d.id);
            })
            .on("pointerleave", () => {
                hoveredKind = null;
                applyInteractiveHighlight();
                callbacks.onHoverKind?.(null);
            })
            .on("click", (ev, d) => {
                ev.stopPropagation();
                callbacks.onSelectKind?.(d.id);
            });

        calloutG.append("polyline")
            .attr("class", "bb-d3-chord-leader")
            .attr("fill", "none")
            .attr("points", d => `${d.anchorX.toFixed(1)},${d.anchorY.toFixed(1)} ${d.elbowX.toFixed(1)},${d.labelY.toFixed(1)} ${(d.labelX + (d.side === "right" ? -6 : 6)).toFixed(1)},${d.labelY.toFixed(1)}`);

        calloutG.append("circle")
            .attr("class", "bb-d3-chord-dot")
            .attr("cx", d => d.labelX + (d.side === "right" ? -6 : 6))
            .attr("cy", d => d.labelY)
            .attr("r", 3);

        calloutG.append("text")
            .attr("class", "bb-d3-chord-label")
            .attr("x", d => d.labelX)
            .attr("y", d => d.labelY + 4)
            .attr("text-anchor", d => d.side === "right" ? "start" : "end")
            .text(d => d.text);

        const centerG = laneBgLayer.append("g").attr("class", "bb-d3-chord-center");
        centerG.append("text").attr("class", "bb-d3-chord-center-num").attr("y", -4).attr("text-anchor", "middle").text(String(edgeTotal));
        centerG.append("text").attr("class", "bb-d3-chord-center-sub").attr("y", 16).attr("text-anchor", "middle").text(copy.chordCenterSub);
    }

    function exportSvg(filename = "building-blocks-graph.svg") {
        const node = svg.node();
        if (!node) return;
        const clone = node.cloneNode(true);
        const from = [node, ...node.querySelectorAll("*")];
        const to = [clone, ...clone.querySelectorAll("*")];
        const properties = ["color", "fill", "fill-opacity", "stroke", "stroke-width", "stroke-opacity",
            "stroke-dasharray", "stroke-linecap", "stroke-linejoin", "opacity", "font-family", "font-size",
            "font-weight", "letter-spacing", "paint-order", "marker-end", "text-anchor", "dominant-baseline"];
        from.forEach((element, index) => {
            const computed = getComputedStyle(element);
            for (const property of properties) {
                const value = computed.getPropertyValue(property).replace(/url\("[^"#]*#([^"]+)"\)/g, "url(#$1)");
                if (value) to[index].style.setProperty(property, value);
            }
        });
        clone.setAttribute("xmlns", "http://www.w3.org/2000/svg");
        const { w, h } = getSize();
        clone.setAttribute("viewBox", `0 0 ${Math.round(w)} ${Math.round(h)}`);
        const bg = getComputedStyle(hostEl).getPropertyValue("--mud-palette-background").trim();
        const bgRect = document.createElementNS("http://www.w3.org/2000/svg", "rect");
        bgRect.setAttribute("width", "100%");
        bgRect.setAttribute("height", "100%");
        bgRect.setAttribute("fill", bg);
        clone.insertBefore(bgRect, clone.firstChild);
        const blob = new Blob([new XMLSerializer().serializeToString(clone)], { type: "image/svg+xml;charset=utf-8" });
        const url = URL.createObjectURL(blob);
        const a = document.createElement("a");
        a.href = url;
        a.download = filename;
        a.hidden = true;
        document.body.append(a);
        a.click();
        a.remove();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    }

    function update(state) {
        const cameraChanged = lastState?.isFullscreen !== state.isFullscreen || lastState?.dockOffsetLeft !== state.dockOffsetLeft;
        if (lastState && (lastState.mode !== state.mode || lastState.groupBy !== state.groupBy)) {
            expandedFallbacks.clear();
        }
        /* Auto-expand a collapsed fallback bucket if the operator explicitly selects a node inside it. */
        if (state.mode === "groups" && state.selectedKey) {
            const dim = ["tag", "owner", "domain", "role", "structure"].includes(state.groupBy) ? state.groupBy : "tag";
            const picked = state.nodes.find(n => n.key === state.selectedKey);
            if (picked) {
                const gk = groupKeyForBlock(picked, dim);
                if (gk === UNTAGGED_KEY || gk === UNASSIGNED_OWNER) expandedFallbacks.add(gk);
            }
        }
        lastState = state;
        if (!state.nodes.length) {
            clearLayers();
            activePosMap = new Map();
            lastGeometrySig = "";
            currentBounds = { minX: -300, minY: -200, maxX: 300, maxY: 200 };
            return;
        }
        const df = state.displayFields ?? {};
        const dfSig = `${df.owner ? 1 : 0}${df.role ? 1 : 0}${df.tags ? 1 : 0}${df.health ? 1 : 0}`;
        const fbSig = [...expandedFallbacks].sort().join(",");
        const geomSig = JSON.stringify([
            state.revision, state.mode, state.groupBy, state.structureLayout, state.forceDistance, state.forceStrength,
            Boolean(state.compactCards), dfSig, fbSig, state.lang,
            state.nodes.map(node => node.key), state.hops.map(hop => hop.signedHop),
            state.edges.map(({ source, target }) => [source, target])
        ]);
        const needRebuild = geomSig !== lastGeometrySig;
        if (needRebuild) {
            lastGeometrySig = geomSig;
            hoveredKey = null;
            hoveredKind = null;
            hoveredClusterKey = null;
            if (state.mode === "trace" && state.traceResult) renderTrace(state);
            else if (state.mode === "layered") renderLayered(state);
            else if (state.mode === "structure") renderStructure(state);
            else if (state.mode === "groups") renderGroups(state);
            else if (state.mode === "chord") renderChord(state);
            else renderForce(state);
            fit(0);
        } else if (cameraChanged) {
            fit(180);
        }

        applyInteractiveHighlight();
    }

    function destroy() {
        clearTimeout(resizeTimer);
        ro.disconnect();
        svg.interrupt().on(".zoom", null);
        svg.remove();
    }

    return { update, fit, zoomBy, focusKeyInCamera, exportSvg, destroy };
}
