import * as d3 from "../../Monica.UI.Console/lib/d3.min.mjs";
import { createSpatialGrid } from "../../Monica.UI.Console/js/graph/canvas-graph-index.js";
import { createCanvasGraphStage } from "../../Monica.UI.Console/js/graph/canvas-graph-stage.js";
import {
    createThemePalette, createTextMeasurer, createIconCache, roundedRectPath, topRoundedRectPath,
    bottomRoundedRectPath, drawPill, traceEdgeGeometry, drawChevronArrowhead
} from "../../Monica.UI.Console/js/graph/canvas-graph-theme.js";
import { commitForceDrag, constellationEdgeGeometry } from "./buildingBlockGraphLayout.js";

const background = "var(--mo-color-background)", surface = "var(--mo-color-surface)", gray = "var(--mo-color-surface-muted)";
const divider = "var(--mo-color-divider)", lines = "var(--mo-color-input-border)";
const primaryText = "var(--mo-color-text)", secondaryText = "var(--mo-color-text-muted)";
const roleTokens = {
    primary: "var(--mo-color-accent)",
    info: "var(--mo-color-info)",
    third: "var(--mo-color-role-third)",
    success: "var(--mo-color-success)",
    warning: "var(--mo-color-warning)",
    error: "var(--mo-color-error)"
};
const roleToken = role => roleTokens[role] ?? secondaryText;
const mix = (role, ratio, base = surface) => `color-mix(in srgb, ${roleToken(role)} ${ratio}%, ${base})`;
const grayMix = (ratio, base = surface) => `color-mix(in srgb, ${gray} ${ratio}%, ${base})`;
const statusRole = { Healthy: "success", Degraded: "warning", Unhealthy: "error", Inactive: "neutral",
    Shared: "third", HostActive: "primary", Initializing: "info", Unobserved: "neutral", NotApplicable: "neutral" };
const DETAIL_SCALE = 0.42;
const font = (fonts, size, weight = 500, mono = false) => `${weight} ${size}px ${mono ? fonts.mono : fonts.body}`;
const boxBounds = (x, y, w, h) => ({ minX: x, minY: y, maxX: x + w, maxY: y + h });
const intersects = (a, b) => a.minX <= b.maxX && a.maxX >= b.minX && a.minY <= b.maxY && a.maxY >= b.minY;

export function roundedRectContains(x, y, left, top, w, h, r) {
    if (x < left || y < top || x > left + w || y > top + h) return false;
    r = Math.min(r, w / 2, h / 2);
    const dx = Math.min(x - left, left + w - x);
    const dy = Math.min(y - top, top + h - y);
    return dx >= r || dy >= r || Math.sqrt(dx / r) + Math.sqrt(dy / r) >= 1;
}

/** Normalize the layout's frames into the same ordered background/header layers. */
function collectFrames(scene, view, copy) {
    const frames = [];
    const add = (items, kind, describe) => {
        for (const item of items ?? []) frames.push({ ...item, kind, ...describe(item) });
    };
    if (scene.mode === "trace" || scene.mode === "layered" && !scene.isMatrix) {
        add(scene.lanes, "lane", lane => ({
            role: lane.side === "up" ? "success" : lane.side === "center" ? "primary" : lane.side === "down" ? "info" : "neutral",
            title: scene.mode === "trace" ? copy.hopLaneTitle(lane.hop) : copy.stratumTitle(lane.stratum),
            headerH: 36
        }));
    } else if (scene.mode === "layered") {
        add(scene.rows, "row", row => ({
            role: row.meta.role, title: row.meta.label, sub: row.meta.sub,
            isDashed: view.displayFields.health && row.meta.runtimeStatus === "Inactive"
        }));
        add(scene.colHeaders, "column", col => ({ y: 0, h: 44, role: "neutral", title: copy.stratumTitle(col.stratum), headerH: 44 }));
    } else if (scene.mode === "structure" || scene.mode === "groups") {
        add(scene.bands, "band", () => ({}));
        add(scene.containers, "enclosure", () => ({}));
        add(scene.subBoxes, "subzone", () => ({}));
    } else if (scene.mode === "force") {
        add(scene.clusterHulls, "hull", hull => ({ role: hull.meta.role, title: hull.meta.label }));
        if (scene.isoTray) add([scene.isoTray], "tray", () => ({ role: "neutral", title: copy.isolatedDockLabel }));
    }
    return frames;
}

function polarBounds(start, end, inner, outer, includeCenter = false) {
    let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
    const include = (a, r) => {
        const x = Math.sin(a) * r, y = -Math.cos(a) * r;
        minX = Math.min(minX, x); minY = Math.min(minY, y);
        maxX = Math.max(maxX, x); maxY = Math.max(maxY, y);
    };
    include(start, inner); include(end, inner); include(start, outer); include(end, outer);
    for (let i = Math.ceil(start / (Math.PI / 2)); i * Math.PI / 2 < end; i++) include(i * Math.PI / 2, outer);
    if (includeCenter) { include(0, 0); }
    return { minX, minY, maxX, maxY };
}
function union(a, b) {
    return { minX: Math.min(a.minX, b.minX), minY: Math.min(a.minY, b.minY),
        maxX: Math.max(a.maxX, b.maxX), maxY: Math.max(a.maxY, b.maxY) };
}

/** Immutable spatial admission records. Force dragging rebuilds them only at commit. */
export function indexGraphScene(scene, view, data) {
    const hitGrid = createSpatialGrid(), edgeGrid = createSpatialGrid();
    let order = 0;
    const insert = (type, item, bounds) => {
        const entry = { type, item, bounds, order: order++ };
        hitGrid.insert(entry, bounds.minX, bounds.minY, bounds.maxX, bounds.maxY);
    };
    for (const frame of collectFrames(scene, view, data.copy)) {
        insert("frame", frame, boxBounds(frame.x, frame.y, frame.w, frame.h));
        if (frame.headerH) insert("header", frame, boxBounds(frame.x, frame.y, frame.w, frame.headerH));
    }
    for (const node of scene.nodes) {
        const bounds = scene.mode === "force"
            ? boxBounds(node.x - 86, node.y - node.outerR - 8, 172, node.outerR + node.r + 46)
            : boxBounds(node.x - node.w / 2 - 3, node.y - node.h / 2 - 3, node.w + 6, node.h + 6);
        insert("node", node, bounds);
    }
    for (const edge of scene.edges) {
        const { minX, minY, maxX, maxY } = edge.geometry.bbox;
        edgeGrid.insert(edge, minX - 8, minY - 8, maxX + 8, maxY + 8);
    }
    for (const item of scene.callouts) insert("edgeCallout", item, boxBounds(item.x - item.w / 2, item.y - item.h / 2, item.w, item.h));
    if (scene.chord) {
        const { radius, arcWidth, groups, ribbons } = scene.chord;
        for (const ribbon of ribbons) {
            const b = union(polarBounds(ribbon.source.startAngle, ribbon.source.endAngle, 0, radius - 5, true),
                polarBounds(ribbon.target.startAngle, ribbon.target.endAngle, 0, radius - 5, true));
            insert("ribbon", ribbon, b);
        }
        for (const group of groups) insert("arc", group, polarBounds(group.startAngle, group.endAngle, radius, radius + arcWidth));
        for (const label of scene.chordCallouts) {
            insert("chordCallout", label, boxBounds(label.side === "left" ? label.labelX - label.textWidth - 8 : label.labelX - 8,
                label.labelY - 10, label.textWidth + 16, 20));
        }
    }
    return { hitGrid, edgeGrid };
}

function activateIncident(scene, key, nodes, edges) {
    nodes.add(key);
    for (const edge of scene.incidentEdgesByKey.get(key) ?? []) {
        edges.add(edge);
        nodes.add(edge.source);
        nodes.add(edge.target);
    }
}

/** Compute only the focused neighborhood; no scan of the underlying payload on pointer movement. */
export function computeGraphFocus(scene, view, hover = null) {
    const nodes = new Set(), edges = new Set(), tagPeers = new Set();
    if (!scene) return { active: false, nodes, edges, tagPeers };
    if (scene.chord) {
        const id = hover?.type === "ribbon" ? hover.item.sourceKey
            : hover?.type === "arc" || hover?.type === "chordCallout" ? hover.item.id : view.selectedKind;
        const ribbons = scene.chord.chordsByGroup.get(id);
        return { active: Boolean(ribbons), chordKey: id, ribbons, nodes, edges, tagPeers };
    }
    const tag = hover?.type === "cluster" && view.mode === "groups" && view.groupBy === "tag" ? hover.item.id : null;
    if (tag && !hover.item.isFallbackBand) {
        for (const key of scene.groupIndex.get(tag) ?? []) {
            nodes.add(key);
            for (const edge of scene.incidentEdgesByKey.get(key) ?? []) edges.add(edge);
        }
        for (const key of scene.tagIndex.get(tag.toLowerCase()) ?? []) {
            if (!nodes.has(key)) tagPeers.add(key);
            nodes.add(key);
        }
        return { active: true, nodes, edges, tagPeers, clusterKey: tag };
    }
    const key = hover?.type === "node" ? hover.item.key : view.mode !== "trace" ? view.selectedKey : null;
    if (key && scene.pos.has(key)) {
        if (view.mode === "trace") {
            nodes.add(key);
            for (const adjacency of [scene.outAdj, scene.inAdj]) {
                const visited = new Set([key]), queue = [key];
                for (let i = 0; i < queue.length; i++) {
                    for (const next of adjacency.get(queue[i]) ?? []) if (!visited.has(next)) {
                        visited.add(next);
                        nodes.add(next);
                        queue.push(next);
                    }
                }
            }
            for (const member of nodes) for (const edge of scene.incidentEdgesByKey.get(member) ?? [])
                if (nodes.has(edge.source) && nodes.has(edge.target)) edges.add(edge);
        } else activateIncident(scene, key, nodes, edges);
        return { active: true, key, nodes, edges, tagPeers };
    }
    if (hover?.type === "edge" || hover?.type === "edgeCallout") {
        const edge = hover.type === "edge" ? hover.item : hover.item.edge;
        edges.add(edge);
        nodes.add(edge.source); nodes.add(edge.target);
        return { active: true, nodes, edges, tagPeers };
    }
    if (view.highlightCross) {
        for (const edge of scene.crossEdges) {
            edges.add(edge);
            nodes.add(edge.source); nodes.add(edge.target);
        }
        return { active: true, nodes, edges, tagPeers };
    }
    return { active: false, nodes, edges, tagPeers };
}

export const suppressRestingEdges = (view, focus) => Boolean(view.focusEdgesOnly && focus.active && view.mode !== "trace");

/** Canvas implementation of the scene paint vocabulary. SVG export supplies its own vector implementation. */
function canvasPainter(ctx, palette, icons, data) {
    const color = palette.color;
    let arc, ribbon;
    const style = opts => {
        ctx.globalAlpha = opts.alpha ?? 1;
        ctx.lineWidth = opts.width ?? 1;
        ctx.lineJoin = "round";
        ctx.lineCap = "round";
        ctx.setLineDash(opts.dash ?? []);
        ctx.lineDashOffset = opts.offset ?? 0;
        if (opts.fill) { ctx.fillStyle = color(opts.fill); ctx.fill(); }
        if (opts.stroke) { ctx.strokeStyle = color(opts.stroke); ctx.stroke(); }
    };
    return {
        box(x, y, w, h, r, opts, corner = "all") {
            ctx.beginPath();
            (corner === "top" ? topRoundedRectPath : corner === "bottom" ? bottomRoundedRectPath : roundedRectPath)(ctx, x, y, w, h, r);
            style(opts);
        },
        circle(x, y, r, opts) {
            ctx.beginPath(); ctx.arc(x, y, r, 0, Math.PI * 2);
            style(opts);
        },
        line(points, opts) {
            ctx.beginPath(); ctx.moveTo(...points[0]);
            for (let i = 1; i < points.length; i++) ctx.lineTo(...points[i]);
            style(opts);
        },
        text(text, x, y, typeface, fill, align = "left", halo = null) {
            ctx.globalAlpha = 1;
            ctx.font = typeface;
            ctx.textAlign = align;
            ctx.textBaseline = "alphabetic";
            if (halo) {
                ctx.lineWidth = 4;
                ctx.setLineDash([]);
                ctx.lineJoin = "round";
                ctx.strokeStyle = color(halo);
                ctx.strokeText(text, x, y);
            }
            ctx.fillStyle = color(fill);
            ctx.fillText(text, x, y);
        },
        pill(x, y, w, h, opts) {
            ctx.globalAlpha = 1;
            drawPill(ctx, x, y, w, h, { ...opts, fill: color(opts.fill), stroke: opts.stroke && color(opts.stroke),
                textColor: color(opts.textColor), dotColor: opts.dotColor && color(opts.dotColor) });
        },
        icon(key, x, y, size, fill) {
            ctx.globalAlpha = 1;
            icons.draw(ctx, key, data.icons[key], x, y, size, color(fill));
        },
        edge(geom, opts) {
            ctx.beginPath(); traceEdgeGeometry(ctx, geom); style(opts);
            drawChevronArrowhead(ctx, geom.endX, geom.endY, geom.endAngle, color(opts.stroke));
        },
        arc(chord, group, opts) {
            arc ??= d3.arc().cornerRadius(3).context(ctx);
            ctx.beginPath(); arc.innerRadius(chord.radius).outerRadius(chord.radius + chord.arcWidth)(group); style(opts);
        },
        ribbon(chord, item, opts) {
            ribbon ??= d3.ribbonArrow().headRadius(9).context(ctx);
            ctx.beginPath(); ribbon.radius(chord.radius - 5)(item); style(opts);
        }
    };
}

function measuredText(p, measurer, text, x, y, max, typeface, fill = primaryText) {
    p.text(measurer.truncate(text, typeface, Math.max(0, max)), x, y, typeface, fill);
}

function paintFrameBackground(p, frame) {
    const { x, y, w, h, role, kind } = frame;
    const r = kind === "hull" ? 18 : kind === "subzone" ? 8 : 12;
    let fill = mix(role, 4), stroke = mix(role, 28, divider), dash = frame.isDashed ? [5, 4] : [];
    if (kind === "column") { fill = surface; stroke = divider; }
    if (kind === "lane" && role === "neutral") { fill = `color-mix(in srgb, ${surface} 80%, ${background})`; stroke = divider; }
    if (kind === "band") { fill = mix(role, 3, background); stroke = mix(role, 22, divider); }
    if (kind === "subzone") { fill = mix(role, 4.5, background); stroke = mix(role, 26, divider); }
    if (kind === "hull") { fill = mix(role, 6); dash = [5, 4]; }
    if (kind === "tray") { fill = grayMix(72); stroke = divider; dash = [4, 4]; }
    p.box(x, y, w, h, r, { fill, stroke, dash, width: 1.15 });
}

function paintPill(p, token, x, y, w, h, fonts, { radius = 5, size = 10 } = {}) {
    const role = token.role ?? "neutral";
    const fill = role === "neutral" || token.dashed ? surface : mix(role, token.emphasized ? 17 : 13);
    const stroke = role === "neutral" ? divider : mix(role, token.emphasized ? 46 : 34, lines);
    p.pill(x, y, w, h, { radius, fill, stroke, dash: token.dashed ? [3, 2] : [],
        text: token.text, font: font(fonts, size, 600), textColor: role === "neutral" ? secondaryText : mix(role, 68, primaryText),
        dotColor: token.dot ? roleToken(role) : null });
}

function paintFrameHeader(p, frame, view, data, measurer, fonts, k) {
    const { x, y, w, h, kind, role, title, sub, count, headerH } = frame;
    if (kind === "band" || kind === "hull" || kind === "tray") {
        if (k >= 0.28) {
            const label = kind === "hull" ? `${title} (${count})` : title;
            measuredText(p, measurer, label, x + 14, y + 20, w - 28,
                font(fonts, kind === "band" ? 12.5 : 11.5, 600), kind === "tray" ? secondaryText : mix(role, 68, primaryText));
        }
        return;
    }
    if (kind === "row") {
        const rw = frame.railW;
        p.box(x + 0.8, y + 0.8, rw - 0.8, h - 1.6, 7, { fill: mix(role, 5) });
        p.line([[x + rw, y + 1], [x + rw, y + h - 1]], { stroke: divider, dash: [3, 3] });
        if (k >= 0.28) {
            measuredText(p, measurer, title, x + 12, y + 24, rw - 24, font(fonts, 12.5, 600));
            measuredText(p, measurer, sub ? `${sub} · ${count}` : String(count), x + 12, y + 42, rw - 24, font(fonts, 11, 500, true), secondaryText);
            if (view.displayFields.health && frame.meta?.runtimeStatus) {
                const typeface = font(fonts, 10, 600);
                const label = measurer.truncate(data.copy.runtimeShort(frame.meta.runtimeStatus), typeface, rw - 24 - 21);
                const width = Math.min(rw - 24, measurer.measure(label, typeface) + 21);
                paintPill(p, { text: label, role: statusRole[frame.meta.runtimeStatus], dot: true }, x + 12, y + 52, width, 18, fonts);
            }
        }
        return;
    }
    if (kind === "column" || kind === "lane") {
        if (kind === "lane") {
            p.box(x + 0.6, y + 0.6, w - 1.2, headerH, 11, { fill: mix(role, 7) }, "top");
            p.line([[x, y + headerH], [x + w, y + headerH]], { stroke: divider });
        }
        if (k >= 0.28) {
            measuredText(p, measurer, title, x + 12, y + 23, w - 53, font(fonts, 12, 600));
            p.text(String(count), x + w - 12, y + 23, font(fonts, 11.5, 600, true), secondaryText, "right");
        }
        return;
    }
    const collapsed = frame.isCollapsed;
    p.box(x + 0.8, y + 0.8, w - 1.6, headerH - 0.8, kind === "subzone" ? 7 : 11,
        { fill: mix(role, 8) }, collapsed ? "all" : "top");
    if (!collapsed) p.line([[x + 0.8, y + headerH], [x + w - 0.8, y + headerH]], { stroke: mix(role, 16, divider) });
    if (k < 0.28) return;
    if (kind === "subzone") {
        const typeface = font(fonts, 10, 600);
        const badge = measurer.truncate(frame.badge, typeface, w * 0.39);
        const badgeW = measurer.measure(badge, typeface);
        p.text(badge, x + w - 10, y + 19, typeface, secondaryText, "right");
        measuredText(p, measurer, title, x + 10, y + 19, w - badgeW - 28, font(fonts, 11, 600, true));
        return;
    }
    const isStructure = view.mode === "structure";
    let right = x + w - 13;
    if (frame.collapsible) {
        const text = collapsed ? `${data.copy.expandFallback(count)} ▾` : `${data.copy.collapseFallback} ▴`;
        const label = measurer.truncate(text, font(fonts, 11, 600), w * 0.48);
        const width = measurer.measure(label, font(fonts, 11, 600)) + 20;
        right -= width;
        paintPill(p, { text: label, role: collapsed ? "primary" : "neutral" }, right, y + (headerH - 24) / 2, width, 24, fonts, { radius: 6, size: 11 });
        right -= 10;
    }
    if (!collapsed) {
        const typeface = font(fonts, 11.5, 600, true);
        p.text(String(count), right, y + (isStructure ? 24 : 22), typeface, secondaryText, "right");
        right -= measurer.measure(String(count), typeface) + 14;
        if (!frame.collapsible && view.displayFields.health && frame.runtimeStatus) {
            const label = measurer.truncate(data.copy.runtimeShort(frame.runtimeStatus), font(fonts, 10, 600), w * 0.36);
            const width = measurer.measure(label, font(fonts, 10, 600)) + 21;
            right -= width;
            paintPill(p, { text: label, role: statusRole[frame.runtimeStatus], dot: true }, right, y + (isStructure ? 11 : 7), width, 18, fonts);
            right -= 8;
        }
    }
    measuredText(p, measurer, title, x + 14, y + (isStructure ? 24 : 21), right - x - 22, font(fonts, 13, 600));
    if (!isStructure && sub) measuredText(p, measurer, sub, x + 14, y + (collapsed ? 40 : headerH - 8),
        (frame.collapsible ? right - x : w) - 28, font(fonts, 10.5), secondaryText);
}

function postureStyle(node, view, active, far) {
    const r = node.record;
    const role = r.role;
    let fill = view.mode === "force" ? mix(role, active ? 22 : far ? 26 : 14) : far ? mix(role, 16) : surface;
    let stroke = active || view.mode === "force" ? roleToken(role) : mix(role, 38, lines);
    let width = active ? 2.4 : view.mode === "force" ? 1.8 : 1.25, dash = [];
    if (node.isFocus) { fill = mix("primary", 6); stroke = roleToken("primary"); width = 2.2; }
    if (view.displayFields.health) {
        const status = r.runtime.status;
        if (status === "Unhealthy" || status === "Degraded") {
            stroke = roleToken(statusRole[status]);
            width = Math.max(width, 2);
        } else if (status === "Inactive") {
            stroke = r.routeKind === "remote-runonrole" ? roleToken("primary") : mix("neutral", 52, lines);
            fill = grayMix(46); dash = [5, 3.5];
        }
    }
    if (r.topAlert) stroke = roleToken(r.topAlert === "Error" ? "error" : "warning");
    return { fill, stroke, width, dash };
}

function paintDot(p, x, y, r, role) {
    p.circle(x, y, r, { fill: roleToken(role), stroke: surface, width: 1.5 });
}

function healthRole(record, view) {
    if (!view.displayFields.health) return null;
    if (record.routeKind === "remote-runonrole") return "primary";
    if (record.routeKind === "remote-artifact") return "third";
    return ["Unhealthy", "Degraded", "Inactive"].includes(record.runtime.status) || record.requiredRole ? record.runtime.role : null;
}

function paintCard(p, node, view, data, measurer, fonts, k, focus) {
    const { record: r, x, y, w, h, isCompact, headerH } = node;
    const left = x - w / 2, top = y - h / 2, right = left + w;
    const far = k < 0.28, near = k >= DETAIL_SCALE;
    const active = focus?.nodes.has(node.key) || node.key === view.selectedKey && Boolean(focus);
    const style = postureStyle(node, view, active, far);
    if (focus?.tagPeers.has(node.key)) {
        style.stroke = roleToken("info"); style.width = 2.2; style.dash = [4, 3];
    }
    p.box(left, top, w, h, isCompact ? 8 : 10, style);
    const health = healthRole(r, view);
    if (r.topAlert) paintDot(p, left + 6, top + 6, isCompact ? 3.6 : 4.4, r.topAlert === "Error" ? "error" : "warning");
    if (health) paintDot(p, right - 5, top + 5, 3.5, health);
    if (far) return;

    const tileSize = isCompact ? 22 : 30;
    const tileX = left + (isCompact ? 8 : 11);
    const tileY = isCompact ? y - 11 : top + (node.isFocus ? 18 : 11);
    p.box(tileX, tileY, tileSize, tileSize, isCompact ? 5.5 : 7, { fill: mix(r.role, 14) });
    const iconSize = isCompact ? 12 : 15;
    p.icon(r.kind, tileX + (tileSize - iconSize) / 2, tileY + (tileSize - iconSize) / 2, iconSize, mix(r.role, 76, primaryText));
    const degree = r.totalDegree ? `${r.depCount}↗${r.dependedByCount}↙` : "0";
    const degreeFont = font(fonts, 9.5, 600, true);
    const degreeW = measurer.measure(degree, degreeFont);
    const textX = left + (isCompact ? 37 : 49);
    let titleRight = right - 13;
    if (isCompact || !near) {
        titleRight -= degreeW + 6;
        p.text(degree, right - 8, isCompact ? y + 3.4 : top + 24, degreeFont, secondaryText, "right");
    }
    if (!isCompact && near && view.mode === "trace" && r.isEntry && !node.isFocus) {
        const typeface = font(fonts, 9.5, 600);
        const label = measurer.truncate(data.copy.entryTag, typeface, 64);
        const width = measurer.measure(label, typeface) + 14;
        titleRight = right - width - 16;
        paintPill(p, { text: label, role: "primary" }, right - width - 9, top + 8, width, 16, fonts, { size: 9.5 });
    }
    if (!isCompact && near && node.isFocus)
        measuredText(p, measurer, data.copy.focusBadge, textX, top + 17, w - 62, font(fonts, 10.2, 600), mix("primary", 76, primaryText));
    const titleY = isCompact ? y + 3.8 : top + (node.isFocus && near ? 35 : 24);
    measuredText(p, measurer, r.title, textX, titleY, titleRight - textX, font(fonts, isCompact ? 11.4 : 12.2, 600));

    if (!isCompact && near) {
        const typeface = font(fonts, 10.5);
        const subY = top + (node.isFocus ? 50 : 40);
        measuredText(p, measurer, data.copy.kindLabel(r.kind), textX, subY, right - 13 - degreeW - textX - 8, typeface, secondaryText);
        p.text(degree, right - 11, subY, degreeFont, secondaryText, "right");
    }
    if (!isCompact && node.metaRows > 0) {
        const trayY = top + headerH;
        p.box(left + 0.9, trayY, w - 1.8, h - headerH - 0.9, 9.2,
            { fill: node.isFocus ? mix("primary", 9) : grayMix(64) }, "bottom");
        p.line([[left + 0.9, trayY], [right - 0.9, trayY]], { stroke: divider });
        if (near) for (const pill of node.pills) paintPill(p, pill, left + pill.x, trayY + pill.y, pill.w, pill.h, fonts);
    }
    if (near && (view.mode === "trace" || view.mode === "layered")) {
        const port = { fill: surface, stroke: mix(r.role, 55, lines), width: 1.4 };
        p.circle(left, y, isCompact ? 2.1 : 2.5, port);
        p.circle(right, y, isCompact ? 2.1 : 2.5, port);
    }
}

function paintOrb(p, node, view, data, measurer, fonts, k, focus) {
    const { x, y, r, record } = node;
    const far = k < 0.30;
    const active = Boolean(focus && (focus.nodes.has(node.key) || node.key === view.selectedKey));
    const style = postureStyle(node, view, active, far);
    if (record.isEntry) {
        const collar = { stroke: mix(record.role, 48, lines), width: 1.25, dash: [3, 3] };
        if (record.isComplex) p.box(x - r - 4, y - r - 4, 2 * (r + 4), 2 * (r + 4), 11, collar);
        else p.circle(x, y, r + 4.5, collar);
    }
    if (record.isComplex) p.box(x - r, y - r, 2 * r, 2 * r, 8, style);
    else p.circle(x, y, r, style);
    const health = healthRole(record, view);
    if (health) paintDot(p, x + r - 2, y + r - 2, 4.6, health);
    if (record.topAlert) paintDot(p, x - r + 2, y - r + 2, 4.8, record.topAlert === "Error" ? "error" : "warning");
    if (far) return;

    p.icon(record.kind, x - 7.5, y - 7.5, 15, mix(record.role, 76, primaryText));
    if (record.dependedByCount >= 3) {
        const typeface = font(fonts, 9.5, 600, true);
        const label = "↙" + record.dependedByCount;
        const w = Math.max(20, measurer.measure(label, typeface) + 6);
        p.box(x + r - 2 - w / 2, y - r - 6, w, 15, 7.5, { fill: surface, stroke: lines });
        p.text(label, x + r - 2, y - r + 5, typeface, primaryText, "center");
    }
    const titleFont = font(fonts, 11, 550);
    p.text(measurer.truncate(record.title, titleFont, 164), x, y + r + 15, titleFont, primaryText, "center", background);
    const parts = [];
    const fields = view.displayFields;
    if (fields.role) parts.push(record.roleId ?? record.platformModule ?? record.domainId ?? record.assemblyName);
    if (fields.health) {
        if (record.routeKind === "remote-runonrole") parts.push(data.copy.routing.remoteActiveOwnerShort(record.runtime.assignedAppId));
        else if (record.routeKind === "remote-artifact") parts.push(data.copy.routing.remoteArtifactShort(record.runtime.assignedAppId));
        else if (["Unhealthy", "Degraded", "Inactive"].includes(record.runtime.status)) parts.push(data.copy.runtimeShort(record.runtime.status));
    }
    if (fields.owner) parts.push(record.owner ? "@" + record.owner : data.copy.unassignedCard);
    if (fields.tags && record.tags.length) parts.push("#" + record.tags[0]);
    if (parts.length) {
        const subFont = font(fonts, 9.8, 500, true);
        p.text(measurer.truncate(parts.join(" · "), subFont, 166), x, y + r + 28, subFont, secondaryText, "center", background);
    }
}

function paintNode(p, node, view, data, measurer, fonts, k, focus = null) {
    if (view.mode === "force") paintOrb(p, node, view, data, measurer, fonts, k, focus);
    else paintCard(p, node, view, data, measurer, fonts, k, focus);
}

function paintEdge(p, edge, active, phase = null) {
    const { visual, geometry } = edge;
    const opts = { stroke: roleToken(visual.role), width: active ? Math.max(2.35, visual.width) : visual.width,
        alpha: active ? 1 : visual.opacity, dash: visual.dash };
    if (active && phase != null) { opts.dash = [6, 7]; opts.offset = phase; }
    p.edge(geometry, opts);
}

function paintCallout(p, item, fonts) {
    paintPill(p, { role: item.edge.visual.role, text: item.edge.visual.callout, dashed: item.edge.visual.role === "neutral" },
        item.x - item.w / 2, item.y - item.h / 2, item.w, item.h, fonts, { radius: 9 });
}

function paintChordRibbon(p, chord, ribbon, active) {
    p.ribbon(chord, ribbon, { fill: roleToken(ribbon.role), stroke: roleToken(ribbon.role), alpha: active ? 0.72 : 0.36,
        width: active ? 1.2 : 0.8 });
}

function paintChordArc(p, chord, group, selected) {
    p.arc(chord, group, { fill: roleToken(group.meta.role), stroke: surface, width: selected ? 2.3 : 1.4 });
}

function paintChordCallout(p, item, fonts, selected) {
    const endX = item.labelX + (item.side === "right" ? -6 : 6);
    p.line([[item.anchorX, item.anchorY], [item.elbowX, item.labelY], [endX, item.labelY]], { stroke: mix(item.meta.role, 50, lines), width: 1.1 });
    p.circle(endX, item.labelY, 3, { fill: roleToken(item.meta.role) });
    p.text(item.text, item.labelX, item.labelY + 4, font(fonts, 11.5, selected ? 700 : 550), primaryText,
        item.side === "right" ? "left" : "right");
}

function paintChordCenter(p, scene, data, fonts) {
    p.text(String(scene.chord.edgeTotal), 0, -4, font(fonts, 32, 300), primaryText, "center");
    p.text(data.copy.chordCenterSub, 0, 16, font(fonts, 11.5), secondaryText, "center");
}

function candidatesIn(index, viewport) {
    const { minX, minY, maxX, maxY } = viewport;
    return index.hitGrid.queryRect(minX, minY, maxX, maxY);
}

/** Draw resting geometry. Camera changes and suppression flips are the only focus-related static redraws. */
export function paintGraphStatic(p, scene, index, data, view, measurer, fonts, viewport, k, suppress, draggingKey = null) {
    if (!scene) return;
    const candidates = candidatesIn(index, viewport);
    if (scene.chord) {
        const { chord } = scene;
        p.circle(0, 0, chord.radius - 5, { stroke: divider, dash: [3, 4] });
        for (const entry of candidates) if (entry.type === "ribbon") paintChordRibbon(p, chord, entry.item, false);
        for (const entry of candidates) if (entry.type === "arc") paintChordArc(p, chord, entry.item, false);
        if (k >= 0.28) {
            for (const entry of candidates) if (entry.type === "chordCallout") paintChordCallout(p, entry.item, fonts, false);
            paintChordCenter(p, scene, data, fonts);
        }
        return;
    }
    const frames = candidates.filter(entry => entry.type === "frame").sort((a, b) => a.order - b.order);
    for (const { item: frame } of frames) paintFrameBackground(p, frame);
    const skip = edge => draggingKey && (edge.source === draggingKey || edge.target === draggingKey);
    if (!suppress) {
        const edges = index.edgeGrid.queryRect(viewport.minX, viewport.minY, viewport.maxX, viewport.maxY);
        for (const edge of edges) if (!skip(edge) && (!view.focusEdgesOnly || edge.visual.isRouting))
            paintEdge(p, edge, false);
    }
    // Headers stay opaque and cover crossing resting edges.
    for (const { item: frame } of frames) paintFrameHeader(p, frame, view, data, measurer, fonts, k);
    if (scene.isoSepY != null) {
        const y = scene.isoSepY;
        const [sepLeft, sepRight] = scene.lanes?.length
            ? [scene.lanes[0].x, scene.lanes.at(-1).x + scene.lanes.at(-1).w]
            : [scene.bounds.minX + 12, scene.bounds.maxX - 12];
        p.line([[sepLeft, y], [sepRight, y]], { stroke: lines, dash: [4, 4] });
        if (k >= 0.28) p.text(data.copy.isolatedDockLabel, sepLeft + 2, y + 16, font(fonts, 11), secondaryText);
    }
    for (const { type, item } of candidates) if (type === "node" && item.key !== draggingKey)
        paintNode(p, item, view, data, measurer, fonts, k);
    if (k >= DETAIL_SCALE && !suppress) {
        for (const { type, item } of candidates) if (type === "edgeCallout" && !skip(item.edge) &&
            (!view.focusEdgesOnly || item.edge.visual.isRouting)) paintCallout(p, item, fonts);
    }
}

/** Paint only the active neighborhood over the cached static layer. */
export function paintGraphOverlay(p, scene, index, data, view, measurer, fonts, viewport, k, focus, phase = null, dragging = null) {
    if (!scene) return;
    if (dragging) {
        for (const edge of scene.incidentEdgesByKey.get(dragging.key)) {
            paintEdge(p, edge, true);
            if (k >= DETAIL_SCALE && edge.callout) paintCallout(p, { ...edge.callout, x: edge.geometry.midX, y: edge.geometry.midY }, fonts);
        }
        paintNode(p, dragging, view, data, measurer, fonts, k, { nodes: new Set([dragging.key]), tagPeers: new Set() });
        return;
    }
    if (!focus.active) {
        const selected = scene.pos.get(view.selectedKey);
        if (selected) paintNode(p, selected, view, data, measurer, fonts, k, focus);
        return;
    }
    // The veil is screen-sized, independent of graph size and the number of inactive objects.
    p.box(viewport.minX, viewport.minY, viewport.maxX - viewport.minX, viewport.maxY - viewport.minY, 0, { fill: background, alpha: 0.78 });
    if (scene.chord) {
        const { chord } = scene;
        const highlighted = new Set([focus.chordKey]);
        for (const ribbon of focus.ribbons) {
            highlighted.add(ribbon.sourceKey); highlighted.add(ribbon.targetKey);
            paintChordRibbon(p, chord, ribbon, true);
        }
        for (const group of chord.groups) if (highlighted.has(group.id)) paintChordArc(p, chord, group, group.id === view.selectedKind);
        if (k >= 0.28) {
            for (const label of scene.chordCallouts) if (highlighted.has(label.id)) paintChordCallout(p, label, fonts, label.id === view.selectedKind);
            paintChordCenter(p, scene, data, fonts);
        }
        return;
    }
    for (const edge of focus.edges) {
        if (intersects(edge.geometry.bbox, viewport)) paintEdge(p, edge, true, phase);
    }
    if (k >= DETAIL_SCALE) for (const edge of focus.edges) {
        if (edge.callout && intersects(boxBounds(edge.callout.x - edge.callout.w / 2, edge.callout.y - 9, edge.callout.w, 18), viewport))
            paintCallout(p, edge.callout, fonts);
    }
    for (const key of focus.nodes) {
        const node = scene.pos.get(key);
        const b = view.mode === "force" ? boxBounds(node.x - 86, node.y - 46, 172, 112)
            : boxBounds(node.x - node.w / 2, node.y - node.h / 2, node.w, node.h);
        if (intersects(b, viewport)) paintNode(p, node, view, data, measurer, fonts, k, focus);
    }
}

function nodeContains(node, mode, point) {
    const { x, y } = point;
    if (mode !== "force") return roundedRectContains(x, y, node.x - node.w / 2, node.y - node.h / 2, node.w, node.h, node.isCompact ? 8 : 10);
    if (node.record.isComplex) return roundedRectContains(x, y, node.x - node.r, node.y - node.r, 2 * node.r, 2 * node.r, 8);
    return Math.hypot(x - node.x, y - node.y) <= node.r;
}

function hitScene(scene, index, view, point, scale, context, nodesOnly, isEdgeVisible) {
    if (!scene) return null;
    const { x, y } = point;
    // A point intersects one cell, whose entries retain insertion (paint) order.
    const candidates = index.hitGrid.queryPoint(x, y).reverse();
    for (const entry of candidates) {
        if (entry.type === "node" && nodeContains(entry.item, view.mode, point)) return entry;
    }
    if (nodesOnly) return null;

    if (scene.chord) {
        const { radius, arcWidth } = scene.chord;
        const rho = Math.hypot(x, y);
        const angle = (Math.atan2(x, -y) + Math.PI * 2) % (Math.PI * 2);
        for (const entry of candidates) {
            if (entry.type === "chordCallout" && scale >= 0.28) return entry;
            if (entry.type === "arc" && rho >= radius && rho <= radius + arcWidth &&
                angle >= entry.item.startAngle && angle <= entry.item.endAngle) {
                context.beginPath();
                d3.arc().innerRadius(radius).outerRadius(radius + arcWidth).cornerRadius(3).context(context)(entry.item);
                if (context.isPointInPath(x, y)) return entry;
            }
        }
        const ribbon = d3.ribbonArrow().radius(radius - 5).headRadius(9).context(context);
        for (const entry of candidates) if (entry.type === "ribbon") {
            context.beginPath();
            ribbon(entry.item);
            if (context.isPointInPath(x, y)) return entry;
        }
        return null;
    }

    for (const entry of candidates) {
        if (entry.type === "edgeCallout" && scale >= DETAIL_SCALE && isEdgeVisible(entry.item.edge)) return entry;
        if (entry.type === "header" &&
            roundedRectContains(x, y, entry.item.x, entry.item.y, entry.item.w, entry.item.h, 12)) {
            if (entry.item.collapsible) return { type: "fallback", item: entry.item };
            if (view.mode === "groups") return { type: "cluster", item: entry.item };
            return null;
        }
    }

    // Actual stroked curves, not endpoint or bounding-box proximity, determine edge hits.
    const tolerance = Math.max(3, 5 / scale);
    for (const edge of index.edgeGrid.queryRect(x - tolerance, y - tolerance, x + tolerance, y + tolerance)) {
        if (!isEdgeVisible(edge)) continue;
        context.beginPath();
        traceEdgeGeometry(context, edge.geometry);
        context.lineWidth = tolerance * 2 + edge.visual.width;
        if (context.isPointInStroke(x, y)) return { type: "edge", item: edge };
    }
    if (view.mode === "groups") {
        for (const { type, item } of candidates) {
            if (type === "frame" && item.kind === "enclosure" &&
                roundedRectContains(x, y, item.x, item.y, item.w, item.h, 12))
                return { type: item.isCollapsed ? "fallback" : "cluster", item };
        }
    }
    return null;
}

function nodeDetails(record, data) {
    const { copy } = data;
    const identity = [copy.kindLabel(record.kind), record.assemblyName, copy.runtimeLabel(record.runtime.status)].filter(Boolean).join(" · ");
    const runtime = record.runtime.assignedAppId ? identity + " (" + record.runtime.assignedAppId + ")" : identity;
    const details = [record.title, runtime, `${record.depCount}↗ ${record.dependedByCount}↙`];
    if (record.routeKind === "remote-runonrole") details.push(copy.routing.remoteActiveOwnerFull(record.requiredRole, record.runtime.assignedAppId));
    else if (record.routeKind === "local-runonrole") details.push(copy.routing.localActiveOwnerFull(record.requiredRole));
    else if (record.routeKind === "remote-artifact") details.push(copy.routing.remoteArtifactFull(record.runtime.assignedAppId));
    if (record.owner) details.push(`${copy.ownerLabel}: ${record.owner}`);
    if (record.tags.length) details.push(`${copy.tagsLabel}: ${record.tags.join(", ")}`);
    details.push(record.key);
    return details.join("\n");
}

function groupDetails(meta) {
    return `${meta.label} (${meta.count}) · ${meta.outEdges}↗ / ${meta.inEdges}↙`;
}

function hitDetails(hit, data) {
    const { type, item } = hit;
    if (type === "node") return nodeDetails(item.record, data);
    if (type === "arc" || type === "chordCallout") return groupDetails(item.meta);
    if (type === "ribbon") return `${item.sourceLabel} → ${item.targetLabel}: ${item.source.value}`;
    if (type === "edge" || type === "edgeCallout") {
        const edge = type === "edge" ? item : item.edge;
        return [`${edge.src.record.title} → ${edge.tgt.record.title}`, edge.visual.tooltip].filter(Boolean).join("\n");
    }
    return [`${item.title} (${item.count})`, item.sub, item.collapsible
        ? item.isCollapsed ? data.copy.expandFallback(item.count) : data.copy.collapseFallback : null].filter(Boolean).join("\n");
}

/** Browser-owned interaction/render lifetime. The renderer never processes a new topology itself. */
export function createBuildingBlockCanvasRenderer(host, callbacks) {
    const wrap = host.parentElement;
    const tooltip = document.createElement("div");
    tooltip.className = "bb-canvas-tooltip";
    tooltip.hidden = true;
    tooltip.setAttribute("aria-hidden", "true");
    const live = document.createElement("div");
    live.className = "bb-sr-only";
    live.setAttribute("aria-live", "polite");
    live.setAttribute("aria-atomic", "true");
    wrap.append(tooltip, live);

    let data, view, scene, index, hover, dragging;
    let focus = computeGraphFocus(null, {});
    let suppress = false;
    let announcement = null;
    let chordHover = [null, null, 0], tooltipSize, tooltipHit;
    const measurer = createTextMeasurer();
    const icons = createIconCache();
    const hitContext = document.createElement("canvas").getContext("2d");
    const palette = createThemePalette(host, () => {
        const next = palette.fonts;
        const changed = fonts.body !== next.body || fonts.mono !== next.mono;
        fonts = next;
        if (changed) {
            measurer.clear();
            callbacks.onFontsChanged();
        }
        stage.requestStaticRedraw();
        stage.requestOverlayRedraw();
    });
    let fonts = palette.fonts;

    function publishChordHover(hit) {
        let next = [null, null, 0];
        if (hit?.type === "ribbon") next = [hit.item.sourceKey, hit.item.targetKey, hit.item.source.value];
        else if (hit?.type === "arc" || hit?.type === "chordCallout") next = [hit.item.id, null, 0];
        if (next.some((value, i) => value !== chordHover[i])) {
            chordHover = next;
            callbacks.onHoverKind(...next);
        }
    }

    function refreshFocus() {
        if (!view) return;
        focus = computeGraphFocus(scene, view, hover);
        const next = suppressRestingEdges(view, focus);
        if (next !== suppress) {
            suppress = next;
            stage.requestStaticRedraw();
        }
        stage.setAnimating(Boolean(!dragging && focus.active && focus.edges.size));
        stage.requestOverlayRedraw();
    }
    function setHover(hit) {
        if (hover?.type === hit?.type && hover?.item === hit?.item) return;
        hover = hit;
        publishChordHover(hit);
        refreshFocus();
    }
    function hideTooltip() { tooltip.hidden = true; tooltipSize = tooltipHit = null; }
    function showTooltip(hit, point) {
        if (!hit) { hideTooltip(); return; }
        if (tooltipHit?.type !== hit.type || tooltipHit?.item !== hit.item) {
            tooltipHit = hit;
            tooltip.textContent = hitDetails(hit, data);
            tooltipSize = null;
        }
        tooltip.hidden = false;
        const { w, h } = stage.getSize();
        tooltipSize ??= { w: tooltip.offsetWidth, h: tooltip.offsetHeight };
        const left = point.sx + 14 + tooltipSize.w <= w ? point.sx + 14 : point.sx - tooltipSize.w - 14;
        const top = point.sy + 18 + tooltipSize.h <= h ? point.sy + 18 : point.sy - tooltipSize.h - 14;
        tooltip.style.transform = `translate(${Math.max(0, Math.min(w - tooltipSize.w, left))}px, ${Math.max(0, Math.min(h - tooltipSize.h, top))}px)`;
    }
    const pickHit = (point, nodesOnly = false) => hitScene(scene, index, view, point, stage.getTransform().k, hitContext, nodesOnly,
        edge => !view.focusEdgesOnly || (suppress ? focus.edges.has(edge) : edge.visual.isRouting));
    function announce() {
        const record = data?.model.recordByKey.get(view?.selectedKey);
        const group = scene?.chord?.groups.find(group => group.id === view.selectedKind);
        const text = view?.mode === "chord" ? group ? groupDetails(group.meta) : "" : record ? nodeDetails(record, data) : "";
        if (announcement !== text) {
            announcement = text;
            live.textContent = text;
        }
    }

    const stage = createCanvasGraphStage(host, {
        isFullscreen: () => Boolean(view?.isFullscreen),
        onZoomChange: value => {
            setHover(null);
            hideTooltip();
            callbacks.onZoomChange(value);
        },
        onResize: () => callbacks.onResize(),
        drawStatic(ctx, viewport, transform) {
            if (scene) paintGraphStatic(canvasPainter(ctx, palette, icons, data), scene, index, data, view, measurer, fonts, viewport,
                transform.k, suppress, dragging?.node.key);
        },
        drawOverlay(ctx, viewport, transform, now) {
            if (scene) paintGraphOverlay(canvasPainter(ctx, palette, icons, data), scene, index, data, view, measurer, fonts, viewport,
                transform.k, focus, stage.reducedMotion ? null : -(now / 40) % 13, dragging?.node);
        },
        onPointerMove(point, event) {
            if (event.buttons) { setHover(null); hideTooltip(); return; }
            const hit = pickHit(point);
            stage.overlayCanvas.style.cursor = hit ? view.mode === "force" && hit.type === "node" ? "grab" : "pointer" : "";
            setHover(hit);
            showTooltip(hit, point);
        },
        onPointerLeave() {
            setHover(null);
            hideTooltip();
        },
        onClick(point) {
            wrap.focus({ preventScroll: true });
            const hit = pickHit(point);
            if (hit?.type === "node") callbacks.onSelectNode(hit.item.key);
            else if (hit?.type === "arc" || hit?.type === "chordCallout") callbacks.onSelectKind(hit.item.id);
            else if (hit?.type === "fallback") callbacks.onToggleFallback(hit.item.id);
            else callbacks.onBackgroundClick();
        },
        onDoubleClick(point) {
            const hit = pickHit(point, true);
            if (hit) callbacks.onTraceNode(hit.item.key);
        },
        onContextMenu(point, event) {
            const hit = pickHit(point, true);
            if (!hit) return false;
            callbacks.onContextMenu(hit.item.key, event.clientX, event.clientY);
            return true;
        },
        canDrag(point) { return view?.mode === "force" ? pickHit(point, true)?.item : null; },
        onDragStart(point, node) {
            dragging = { node, dx: node.x - point.x, dy: node.y - point.y };
            setHover(null);
            hideTooltip();
            stage.overlayCanvas.style.cursor = "grabbing";
            stage.setAnimating(false);
            stage.requestStaticRedraw();
            stage.requestOverlayRedraw();
        },
        onDragMove(point, node) {
            if (!dragging) return;
            node.x = point.x + dragging.dx;
            node.y = point.y + dragging.dy;
            for (const edge of scene.incidentEdgesByKey.get(node.key)) edge.geometry = constellationEdgeGeometry(edge.src, edge.tgt);
            stage.requestOverlayRedraw();
        },
        onDragEnd(point, node, event) {
            if (!dragging) return;
            if (event.type === "pointerup") {
                node.x = point.x + dragging.dx;
                node.y = point.y + dragging.dy;
            }
            commitForceDrag(scene, node, measurer, { ...view, fonts });
            dragging = null;
            index = indexGraphScene(scene, view, data);
            stage.overlayCanvas.style.cursor = "grab";
            refreshFocus();
            stage.requestStaticRedraw();
        }
    });

    function setScene(next, nextData, nextView) {
        stage.cancelDrag();
        dragging = null;
        setHover(null);
        hideTooltip();
        data = nextData;
        view = nextView;
        scene = next;
        index = scene ? indexGraphScene(scene, view, data) : null;
        announce();
        refreshFocus();
        stage.requestStaticRedraw();
    }
    function setView(nextView) {
        const previous = view;
        view = nextView;
        announce();
        if (!previous || previous.focusEdgesOnly !== view.focusEdgesOnly) stage.requestStaticRedraw();
        if (!previous || previous.focusEdgesOnly !== view.focusEdgesOnly || previous.selectedKey !== view.selectedKey ||
            previous.selectedKind !== view.selectedKind || previous.highlightCross !== view.highlightCross)
            refreshFocus();
    }
    function fit(duration = 260) {
        if (!scene || !data.nodes.length) return;
        const { w, h } = stage.getSize();
        const pad = view.isFullscreen ? 36 : 20;
        const left = Math.min(w * 0.42, view.dockOffsetLeft ?? 0);
        const rawScale = Math.min(Math.max(1, w - left - 2 * pad) / Math.max(1, scene.bounds.maxX - scene.bounds.minX),
            Math.max(1, h - 2 * pad - (view.isFullscreen ? 36 : 0)) / Math.max(1, scene.bounds.maxY - scene.bounds.minY));
        stage.setScaleExtent(Math.min(0.16, Math.max(0.004, rawScale * 0.72)), 3.2);
        stage.fitToBounds(scene.bounds, { padding: pad, leftInset: left, bottomInset: view.isFullscreen ? 36 : 0,
            maxScale: view.mode === "trace" ? 1.12 : 1.08, duration });
    }
    return {
        setScene, setView, fit,
        get fonts() { return fonts; },
        get measurer() { return measurer; },
        get scene() { return scene; },
        getSize: stage.getSize,
        zoomBy: factor => stage.zoomBy(factor),
        focusKeyInCamera(key) {
            const node = scene?.pos.get(key);
            if (node) stage.focusPoint(node.x, node.y, { leftInset: view.dockOffsetLeft });
        },
        exportState() {
            if (!scene) return null;
            return { scene, index, data, view, palette, measurer, fonts, size: stage.getSize(),
                transform: stage.getTransform(), viewport: stage.getWorldViewport(12) };
        },
        destroy() {
            stage.destroy();
            palette.destroy();
            tooltip.remove();
            live.remove();
        }
    };
}
