import * as d3 from "../../lib/d3.min.mjs";

export const MAX_CANVAS_PIXELS = 6_291_456;

/**
 * Owns two HiDPI canvases, camera, input arbitration, and frame scheduling.
 * Render callbacks receive world-space contexts and a world-space viewport; the caller owns scene data.
 */
export function createCanvasGraphStage(hostEl, options) {
    const createLayer = interactive => {
        const canvas = document.createElement("canvas");
        canvas.setAttribute("aria-hidden", "true");
        canvas.dataset.graphLayer = interactive ? "overlay" : "static";
        canvas.style.cssText = "position:absolute;inset:0;width:100%;height:100%;display:block;" +
            (interactive ? "touch-action:none" : "pointer-events:none");
        hostEl.append(canvas);
        return canvas;
    };
    const staticCanvas = createLayer(false);
    const overlayCanvas = createLayer(true);
    const staticCtx = staticCanvas.getContext("2d");
    const overlayCtx = overlayCanvas.getContext("2d");
    const selection = d3.select(overlayCanvas);
    const motion = matchMedia("(prefers-reduced-motion: reduce)");
    let size = { w: 1, h: 1, dpr: 1 };
    let transform = d3.zoomIdentity;
    let staticDirty = false, overlayDirty = false, animating = false, frame = 0, disposed = false;
    let pendingDrag = null, suppressClick = false, mousePan = false;

    const screenToWorld = (x, y) => ({ x: (x - transform.x) / transform.k, y: (y - transform.y) / transform.k });
    const worldToScreen = (x, y) => ({ x: x * transform.k + transform.x, y: y * transform.k + transform.y });
    function getWorldViewport(marginPx = 0) {
        const a = screenToWorld(-marginPx, -marginPx);
        const b = screenToWorld(size.w + marginPx, size.h + marginPx);
        return { minX: a.x, minY: a.y, maxX: b.x, maxY: b.y };
    }
    const pointOf = event => {
        const rect = overlayCanvas.getBoundingClientRect();
        const sx = event.clientX - rect.left, sy = event.clientY - rect.top;
        return { ...screenToWorld(sx, sy), sx, sy };
    };

    function schedule() {
        if (!disposed && !frame && (staticDirty || overlayDirty || animating && !motion.matches))
            frame = requestAnimationFrame(draw);
    }
    function render(ctx, callback, now) {
        ctx.setTransform(1, 0, 0, 1, 0, 0);
        ctx.clearRect(0, 0, ctx.canvas.width, ctx.canvas.height);
        const { dpr } = size, { k, x, y } = transform;
        ctx.setTransform(dpr * k, 0, 0, dpr * k, dpr * x, dpr * y);
        ctx.save();
        callback?.(ctx, getWorldViewport(12), transform, now);
        ctx.restore();
    }
    function draw(now) {
        frame = 0;
        if (staticDirty) {
            staticDirty = false;
            render(staticCtx, options.drawStatic, now);
        }
        if (overlayDirty || animating && !motion.matches) {
            overlayDirty = false;
            render(overlayCtx, options.drawOverlay, now);
        }
        schedule();
    }
    function requestStaticRedraw() { staticDirty = true; schedule(); }
    function requestOverlayRedraw() { overlayDirty = true; schedule(); }
    function redraw() { staticDirty = overlayDirty = true; schedule(); }
    function setAnimating(active) {
        if (animating === active) return;
        animating = active;
        requestOverlayRedraw();
    }
    const motionChanged = () => requestOverlayRedraw();
    motion.addEventListener("change", motionChanged);

    function resize(notify = true) {
        const { width, height } = hostEl.getBoundingClientRect();
        if (!width || !height) return;
        const dpr = Math.min(window.devicePixelRatio || 1, 2,
            Math.sqrt(MAX_CANVAS_PIXELS / Math.max(1, width * height)));
        if (size.w === width && size.h === height && size.dpr === dpr) return;
        size = { w: width, h: height, dpr };
        for (const canvas of [staticCanvas, overlayCanvas]) {
            canvas.width = Math.max(1, Math.floor(width * dpr));
            canvas.height = Math.max(1, Math.floor(height * dpr));
        }
        redraw();
        if (notify) options.onResize?.(size);
    }
    const observer = new ResizeObserver(() => resize());
    observer.observe(hostEl);
    resize(false);

    const zoom = d3.zoom()
        .extent(() => [[0, 0], [size.w, size.h]])
        .scaleExtent(options.scaleExtent ?? [0.16, 3.2])
        .clickDistance(3)
        .filter(event => {
            if (event.type === "wheel") return options.isFullscreen?.() || event.ctrlKey || event.metaKey;
            return !event.button && !pendingDrag;
        })
        .on("start", event => { if (event.sourceEvent?.type === "mousedown") mousePan = true; })
        .on("end", () => { mousePan = false; })
        .on("zoom", event => {
            transform = event.transform;
            redraw();
            options.onZoomChange?.(Math.round(transform.k * 100));
        });
    selection.call(zoom).on("dblclick.zoom", null);

    const listeners = new AbortController();
    const listen = (type, callback) => overlayCanvas.addEventListener(type, callback, { signal: listeners.signal });
    listen("pointerdown", event => {
        if (!event.isPrimary || event.button !== 0) return;
        suppressClick = false;
        const point = pointOf(event);
        const candidate = options.canDrag?.(point, event);
        if (!candidate) return;
        selection.interrupt();
        pendingDrag = { id: event.pointerId, point, candidate, active: false };
        overlayCanvas.setPointerCapture(event.pointerId);
    });
    listen("pointermove", event => {
        const point = pointOf(event);
        if (pendingDrag?.id === event.pointerId) {
            const drag = pendingDrag;
            if (!drag.active && Math.hypot(point.sx - drag.point.sx, point.sy - drag.point.sy) >= 3) {
                drag.active = true;
                options.onDragStart?.(drag.point, drag.candidate, event);
            }
            if (drag.active) options.onDragMove?.(point, drag.candidate, event);
        } else options.onPointerMove?.(point, event);
    });
    function finishDrag(event) {
        if (pendingDrag?.id !== event.pointerId) return;
        const drag = pendingDrag;
        pendingDrag = null;
        if (drag.active) {
            suppressClick = true;
            options.onDragEnd?.(pointOf(event), drag.candidate, event);
        }
        if (overlayCanvas.hasPointerCapture(event.pointerId)) overlayCanvas.releasePointerCapture(event.pointerId);
    }
    listen("pointerup", finishDrag);
    listen("pointercancel", finishDrag);
    listen("lostpointercapture", finishDrag);
    listen("pointerleave", event => { if (!pendingDrag) options.onPointerLeave?.(event); });
    listen("click", event => {
        if (suppressClick) { suppressClick = false; return; }
        options.onClick?.(pointOf(event), event);
    });
    listen("dblclick", event => {
        if (!suppressClick) options.onDoubleClick?.(pointOf(event), event);
    });
    listen("contextmenu", event => {
        if (options.onContextMenu?.(pointOf(event), event)) event.preventDefault();
    });

    function cancelDrag() {
        if (!pendingDrag) return;
        const { id } = pendingDrag;
        pendingDrag = null;
        if (overlayCanvas.hasPointerCapture(id)) overlayCanvas.releasePointerCapture(id);
        suppressClick = true;
    }

    function camera(duration, apply) {
        selection.interrupt();
        const target = !motion.matches && duration > 0
            ? selection.transition().duration(duration).ease(d3.easeCubicOut) : selection;
        apply(target);
    }
    function fitToBounds(bounds, { padding = 20, leftInset = 0, bottomInset = 0, maxScale = 1.08, duration = 0 } = {}) {
        resize(false);
        leftInset = Math.min(size.w * 0.42, leftInset);
        const w = Math.max(1, size.w - leftInset - padding * 2);
        const h = Math.max(1, size.h - bottomInset - padding * 2);
        const rawScale = Math.min(w / Math.max(1, bounds.maxX - bounds.minX), h / Math.max(1, bounds.maxY - bounds.minY));
        const [min, max] = zoom.scaleExtent();
        const k = Math.max(min, Math.min(maxScale, max, rawScale));
        const cx = (bounds.minX + bounds.maxX) / 2;
        const cy = (bounds.minY + bounds.maxY) / 2;
        const next = d3.zoomIdentity.translate(leftInset + padding + w / 2 - cx * k, padding + h / 2 - cy * k).scale(k);
        camera(duration, target => target.call(zoom.transform, next));
    }
    function focusPoint(x, y, { minScale = 0.92, leftInset = 0, duration = 280 } = {}) {
        resize(false);
        const k = Math.min(zoom.scaleExtent()[1], Math.max(transform.k, minScale));
        const next = d3.zoomIdentity.translate((size.w + Math.min(leftInset, size.w * 0.42)) / 2 - x * k, size.h / 2 - y * k).scale(k);
        camera(duration, target => target.call(zoom.transform, next));
    }
    return {
        staticCanvas, overlayCanvas,
        requestStaticRedraw, requestOverlayRedraw, setAnimating, cancelDrag,
        get reducedMotion() { return motion.matches; },
        getSize() {
            resize(false);
            return size;
        },
        getTransform: () => transform,
        setScaleExtent: (min, max) => zoom.scaleExtent([min, max]),
        screenToWorld, worldToScreen, getWorldViewport, fitToBounds, focusPoint,
        zoomBy: (factor, { duration = 180 } = {}) => camera(duration, target => target.call(zoom.scaleBy, factor)),
        destroy() {
            disposed = true;
            cancelAnimationFrame(frame);
            observer.disconnect();
            motion.removeEventListener("change", motionChanged);
            listeners.abort();
            selection.interrupt().on(".zoom", null);
            // D3 installs temporary window listeners for an active mouse pan.
            if (mousePan) {
                d3.select(window).on("mousemove.zoom mouseup.zoom dragstart.drag selectstart.drag", null);
                const root = document.documentElement;
                if ("__noselect" in root) {
                    root.style.MozUserSelect = root.__noselect;
                    delete root.__noselect;
                }
            }
            cancelDrag();
            staticCanvas.remove();
            overlayCanvas.remove();
        }
    };
}
