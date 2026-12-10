/** Resolve inherited theme tokens to actual Canvas-compatible colors. The caller owns disposal. */
export function createThemePalette(hostEl, onThemeChange) {
    const probe = document.createElement("span");
    probe.setAttribute("aria-hidden", "true");
    probe.style.cssText = "position:absolute;width:0;height:0;overflow:hidden;visibility:hidden;pointer-events:none";
    // Resolve final theme values even when global reduced-motion rules shorten transitions.
    probe.style.setProperty("transition", "none", "important");
    hostEl.append(probe);
    const colors = new Map();
    const readFonts = () => {
        const style = getComputedStyle(hostEl);
        return {
            body: style.getPropertyValue("--mo-font-family-body").trim() || "sans-serif",
            mono: style.getPropertyValue("--mo-font-family-mono").trim() || "monospace"
        };
    };
    let fonts = readFonts();
    let frame = 0;
    const invalidate = () => {
        if (frame) return;
        frame = requestAnimationFrame(() => {
            frame = 0;
            colors.clear();
            fonts = readFonts();
            onThemeChange();
        });
    };
    const observer = new MutationObserver(records => {
        if (records.some(({ attributeName: name }) => name === "class" || name === "style" || name.startsWith("data-")))
            invalidate();
    });
    observer.observe(document.documentElement, { attributes: true });
    observer.observe(document.body, { attributes: true });
    const media = matchMedia("(prefers-color-scheme: dark)");
    media.addEventListener("change", invalidate);
    return {
        color(expression) {
            if (!colors.has(expression)) {
                probe.style.color = expression;
                colors.set(expression, getComputedStyle(probe).color);
            }
            return colors.get(expression);
        },
        get fonts() { return fonts; },
        destroy() {
            observer.disconnect();
            media.removeEventListener("change", invalidate);
            cancelAnimationFrame(frame);
            probe.remove();
        }
    };
}

/** Approximate glyph widths for pure layout tests without a DOM. */
export function visualUnits(text) {
    let width = 0;
    for (const char of String(text ?? "")) {
        const cp = char.codePointAt(0);
        if ((cp >= 0x2e80 && cp <= 0x9fff) || (cp >= 0xf900 && cp <= 0xfaff)
            || (cp >= 0xff00 && cp <= 0xffef) || cp >= 0x1f000) width += 1.82;
        else if ("MW@".includes(char)) width += 1.28;
        else if (cp >= 65 && cp <= 90) width += 1.08;
        else if ("ilIj1.,:;| -/()".includes(char)) width += 0.56;
        else width += 0.94;
    }
    return width;
}

/** A bounded measurement cache shared by layout and drawing. */
export function createTextMeasurer(capacity = 4096) {
    const context = typeof document !== "undefined" ? document.createElement("canvas").getContext("2d") : null;
    const widths = new Map();
    function measure(text, font) {
        text = String(text ?? "");
        const key = font + "\0" + text;
        if (widths.has(key)) return widths.get(key);
        let width;
        if (context) {
            if (context.font !== font) context.font = font;
            width = context.measureText(text).width;
        } else {
            const size = Number(/([\d.]+)px/.exec(font)?.[1] ?? 12);
            width = visualUnits(text) * size * 0.55;
        }
        if (widths.size >= capacity) widths.delete(widths.keys().next().value);
        widths.set(key, width);
        return width;
    }

    function truncate(text, font, maxPx) {
        text = String(text ?? "");
        if (measure(text, font) <= maxPx) return text;
        if (measure("…", font) > maxPx) return "";
        const glyphs = Array.from(text);
        let low = 0, high = glyphs.length;
        while (low < high) {
            const mid = Math.ceil((low + high) / 2);
            if (measure(glyphs.slice(0, mid).join("") + "…", font) <= maxPx) low = mid;
            else high = mid - 1;
        }
        return glyphs.slice(0, low).join("") + "…";
    }

    return { measure, truncate, clear: () => widths.clear() };
}

/** Path helpers append to the current path (or a Path2D). */
export function roundedRectPath(ctx, x, y, w, h, r) {
    r = Math.min(r, w / 2, h / 2);
    ctx.moveTo(x + r, y);
    ctx.lineTo(x + w - r, y);
    ctx.quadraticCurveTo(x + w, y, x + w, y + r);
    ctx.lineTo(x + w, y + h - r);
    ctx.quadraticCurveTo(x + w, y + h, x + w - r, y + h);
    ctx.lineTo(x + r, y + h);
    ctx.quadraticCurveTo(x, y + h, x, y + h - r);
    ctx.lineTo(x, y + r);
    ctx.quadraticCurveTo(x, y, x + r, y);
    ctx.closePath();
}

export function topRoundedRectPath(ctx, x, y, w, h, r) {
    r = Math.min(r, w / 2, h);
    ctx.moveTo(x + r, y);
    ctx.lineTo(x + w - r, y);
    ctx.quadraticCurveTo(x + w, y, x + w, y + r);
    ctx.lineTo(x + w, y + h);
    ctx.lineTo(x, y + h);
    ctx.lineTo(x, y + r);
    ctx.quadraticCurveTo(x, y, x + r, y);
    ctx.closePath();
}

export function bottomRoundedRectPath(ctx, x, y, w, h, r) {
    r = Math.min(r, w / 2, h);
    ctx.moveTo(x, y);
    ctx.lineTo(x + w, y);
    ctx.lineTo(x + w, y + h - r);
    ctx.quadraticCurveTo(x + w, y + h, x + w - r, y + h);
    ctx.lineTo(x + r, y + h);
    ctx.quadraticCurveTo(x, y + h, x, y + h - r);
    ctx.closePath();
}

/** Paint a measured pill in world coordinates. */
export function drawPill(ctx, x, y, w, h, { radius = 5, fill, stroke, dash = [], text, font, textColor, dotColor }) {
    ctx.save();
    ctx.beginPath();
    roundedRectPath(ctx, x, y, w, h, radius);
    ctx.fillStyle = fill;
    ctx.fill();
    if (stroke) {
        ctx.strokeStyle = stroke;
        ctx.lineWidth = 1;
        ctx.setLineDash(dash);
        ctx.lineDashOffset = 0;
        ctx.stroke();
    }
    if (dotColor) {
        ctx.beginPath();
        ctx.arc(x + 7.2, y + h / 2, 2.3, 0, Math.PI * 2);
        ctx.fillStyle = dotColor;
        ctx.fill();
    }
    ctx.fillStyle = textColor;
    ctx.font = font;
    ctx.textAlign = "left";
    ctx.textBaseline = "middle";
    ctx.fillText(text, x + (dotColor ? 13.5 : 7), y + h / 2);
    ctx.restore();
}

/** Trace structured M/L/Q/C commands onto Canvas or Path2D without parsing SVG strings. */
export function traceEdgeGeometry(ctx, geometry) {
    for (const p of geometry.commands) {
        switch (p[0]) {
            case "M": ctx.moveTo(p[1], p[2]); break;
            case "L": ctx.lineTo(p[1], p[2]); break;
            case "Q": ctx.quadraticCurveTo(p[1], p[2], p[3], p[4]); break;
            case "C": ctx.bezierCurveTo(p[1], p[2], p[3], p[4], p[5], p[6]); break;
        }
    }
}

/** Precision notched chevron; its tip extends 6.9 world units beyond the curve endpoint. */
const chevron = [[-2.3, -3.6], [6.9, 0], [-2.3, 3.6], [-0.5, 0]];

export function chevronPoints(endX, endY, endAngle) {
    const cos = Math.cos(endAngle), sin = Math.sin(endAngle);
    return chevron.map(([x, y]) => [endX + x * cos - y * sin, endY + x * sin + y * cos]);
}

export function drawChevronArrowhead(ctx, endX, endY, endAngle, color) {
    const cos = Math.cos(endAngle), sin = Math.sin(endAngle);
    ctx.beginPath();
    for (let i = 0; i < chevron.length; i++) {
        const [x, y] = chevron[i];
        const px = endX + x * cos - y * sin, py = endY + x * sin + y * cos;
        if (i === 0) ctx.moveTo(px, py);
        else ctx.lineTo(px, py);
    }
    ctx.closePath();
    ctx.fillStyle = color;
    ctx.fill();
}

/** Cache stroked 24x24 SVG icon geometry, including the shapes used by Monica's icon catalog. */
export function createIconCache() {
    const icons = new Map();
    const num = (el, name) => Number(el.getAttribute(name));
    function parse(markup) {
        const doc = new DOMParser().parseFromString('<svg xmlns="http://www.w3.org/2000/svg">' + markup + '</svg>', "image/svg+xml");
        const paths = [];
        for (const el of doc.querySelectorAll("path,circle,ellipse,rect,line,polyline,polygon")) {
            const tag = el.localName;
            if (tag === "path") {
                if (typeof Path2D !== "undefined") paths.push(new Path2D(el.getAttribute("d")));
                continue;
            }
            let trace;
            if (tag === "circle" || tag === "ellipse") {
                const x = num(el, "cx"), y = num(el, "cy");
                const rx = num(el, tag === "circle" ? "r" : "rx");
                const ry = tag === "circle" ? rx : num(el, "ry");
                trace = ctx => ctx.ellipse(x, y, rx, ry, 0, 0, Math.PI * 2);
            } else if (tag === "rect") {
                const x = num(el, "x"), y = num(el, "y"), w = num(el, "width"), h = num(el, "height"), r = num(el, "rx");
                trace = ctx => roundedRectPath(ctx, x, y, w, h, r);
            } else if (tag === "line") {
                const x1 = num(el, "x1"), y1 = num(el, "y1"), x2 = num(el, "x2"), y2 = num(el, "y2");
                trace = ctx => { ctx.moveTo(x1, y1); ctx.lineTo(x2, y2); };
            } else {
                const points = el.getAttribute("points").trim().split(/[\s,]+/).map(Number);
                trace = ctx => {
                    ctx.moveTo(points[0], points[1]);
                    for (let i = 2; i < points.length; i += 2) ctx.lineTo(points[i], points[i + 1]);
                    if (tag === "polygon") ctx.closePath();
                };
            }
            if (typeof Path2D !== "undefined") {
                const path = new Path2D();
                trace(path);
                paths.push(path);
            } else paths.push(trace);
        }
        return paths;
    }
    return {
        draw(ctx, key, markup, x, y, size, color, strokeWidth = 1.5) {
            let cached = icons.get(key);
            if (!cached || cached.markup !== markup) {
                cached = { markup, paths: parse(markup) };
                icons.set(key, cached);
            }
            ctx.save();
            ctx.translate(x, y);
            ctx.scale(size / 24, size / 24);
            ctx.strokeStyle = color;
            ctx.lineWidth = strokeWidth;
            ctx.lineCap = ctx.lineJoin = "round";
            for (const path of cached.paths) {
                if (typeof path === "function") {
                    ctx.beginPath();
                    path(ctx);
                    ctx.stroke();
                } else ctx.stroke(path);
            }
            ctx.restore();
        },
        clear() { icons.clear(); }
    };
}
