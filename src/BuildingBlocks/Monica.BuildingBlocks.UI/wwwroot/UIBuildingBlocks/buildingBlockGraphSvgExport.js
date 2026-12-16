import * as d3 from "../../Monica.UI.Console/lib/d3.min.mjs";
import { roundedRectPath, topRoundedRectPath, bottomRoundedRectPath, chevronPoints } from "../../Monica.UI.Console/js/graph/canvas-graph-theme.js";
import { edgeGeometryToSvgPath } from "./buildingBlockGraphLayout.js";
import { computeGraphFocus, suppressRestingEdges, paintGraphStatic, paintGraphOverlay } from "./buildingBlockGraphCanvasRenderer.js";

const escape = value => String(value).replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&apos;" }[c]));
const n = value => Number(value.toFixed(3));
const attr = (name, value) => ` ${name}="${escape(value)}"`;
const pointString = points => points.map(point => point.map(n).join(",")).join(" ");

function createSvgPainter(palette, icons) {
    const body = [], symbols = new Map();
    const color = expression => palette.color(expression);
    const style = opts => attr("fill", opts.fill ? color(opts.fill) : "none") +
        (opts.stroke ? attr("stroke", color(opts.stroke)) + attr("stroke-width", opts.width ?? 1) : "") +
        (opts.dash?.length ? attr("stroke-dasharray", opts.dash.join(" ")) : "") +
        (opts.offset != null ? attr("stroke-dashoffset", opts.offset) : "") +
        (opts.alpha != null ? attr("opacity", opts.alpha) : "");
    const path = (d, opts) => body.push(`<path${attr("d", d)}${style(opts)}/>`);
    const text = (value, x, y, typeface, fill, align, halo, baseline) => {
        const anchor = align === "center" ? "middle" : align === "right" ? "end" : "start";
        body.push(`<text x="${n(x)}" y="${n(y)}"${attr("text-anchor", anchor)}${attr("fill", color(fill))}${attr("style", "font:" + typeface)}` +
            (halo ? attr("stroke", color(halo)) + ' stroke-width="4" paint-order="stroke fill"' : "") +
            (baseline ? ' dominant-baseline="central"' : "") + `>${escape(value)}</text>`);
    };
    const p = {
        box(x, y, w, h, r, opts, corner = "all") {
            const commands = [];
            const shape = {
                moveTo: (...p) => commands.push("M" + p.map(n).join(" ")),
                lineTo: (...p) => commands.push("L" + p.map(n).join(" ")),
                quadraticCurveTo: (...p) => commands.push("Q" + p.map(n).join(" ")),
                closePath: () => commands.push("Z")
            };
            (corner === "top" ? topRoundedRectPath : corner === "bottom" ? bottomRoundedRectPath : roundedRectPath)(shape, x, y, w, h, r);
            path(commands.join(" "), opts);
        },
        circle(x, y, r, opts) { body.push(`<circle cx="${n(x)}" cy="${n(y)}" r="${n(r)}"${style(opts)}/>`); },
        line(points, opts) { body.push(`<polyline points="${pointString(points)}"${style(opts)}/>`); },
        text(value, x, y, typeface, fill, align = "left", halo = null) {
            text(value, x, y, typeface, fill, align, halo, false);
        },
        pill(x, y, w, h, opts) {
            p.box(x, y, w, h, opts.radius ?? 5, opts);
            if (opts.dotColor) p.circle(x + 7.2, y + h / 2, 2.3, { fill: opts.dotColor });
            text(opts.text, x + (opts.dotColor ? 13.5 : 7), y + h / 2, opts.font, opts.textColor, "left", null, true);
        },
        icon(key, x, y, size, fill) {
            if (!symbols.has(key)) {
                // The catalog's inner markup is trusted and uses currentColor. Remove its CSS-dependent line width.
                const id = "icon-" + symbols.size;
                const markup = icons[key].replace(/\sstyle="[^"]*"/g, "");
                symbols.set(key, { id, markup });
            }
            body.push(`<use href="#${symbols.get(key).id}" x="${n(x)}" y="${n(y)}" width="${n(size)}" height="${n(size)}"${attr("color", color(fill))}/>`);
        },
        edge(geom, opts) {
            path(edgeGeometryToSvgPath(geom), opts);
            body.push(`<polygon points="${pointString(chevronPoints(geom.endX, geom.endY, geom.endAngle))}"${style({ fill: opts.stroke, alpha: opts.alpha })}/>`);
        },
        arc(chord, group, opts) { path(d3.arc().innerRadius(chord.radius).outerRadius(chord.radius + chord.arcWidth).cornerRadius(3)(group), opts); },
        ribbon(chord, ribbon, opts) { path(d3.ribbonArrow().radius(chord.radius - 5).headRadius(9)(ribbon), opts); }
    };
    return {
        painter: p,
        definitions: () => [...symbols.values()].map(({ id, markup }) =>
            `<symbol id="${id}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5">${markup}</symbol>`).join(""),
        content: () => body.join("")
    };
}

/** Serialize the current camera and view into a standalone vector image. No SVG is kept in the live UI. */
export function serializeBuildingBlockGraphSvg({ scene, index, data, view, palette, measurer, fonts, size, transform, viewport }) {
    const focus = computeGraphFocus(scene, view);
    const output = createSvgPainter(palette, data.icons);
    const detailScale = Math.max(transform.k, 1);
    paintGraphStatic(output.painter, scene, index, data, view, measurer, fonts, viewport, detailScale, suppressRestingEdges(view, focus));
    paintGraphOverlay(output.painter, scene, index, data, view, measurer, fonts, viewport, detailScale, focus);
    const w = Math.round(size.w), h = Math.round(size.h);
    const camera = `translate(${n(transform.x)} ${n(transform.y)}) scale(${n(transform.k)})`;
    return `<svg xmlns="http://www.w3.org/2000/svg" width="${w}" height="${h}" viewBox="0 0 ${w} ${h}" overflow="hidden">` +
        `<defs>${output.definitions()}</defs><rect width="${w}" height="${h}"${attr("fill", palette.color("var(--mo-color-background)"))}/>` +
        `<g transform="${camera}" stroke-linecap="round" stroke-linejoin="round">${output.content()}</g></svg>`;
}

export function downloadBuildingBlockGraphSvg(state, filename) {
    const svg = serializeBuildingBlockGraphSvg(state);
    const url = URL.createObjectURL(new Blob([svg], { type: "image/svg+xml;charset=utf-8" }));
    const link = document.createElement("a");
    link.href = url;
    link.download = filename;
    link.hidden = true;
    document.body.append(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}
