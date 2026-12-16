# Compose Canvas 2D graphs

Monica.UI.Console ships browser ES modules under `_content/Monica.UI.Console/js/graph/`. Normal `AddUIConsole()` and static-asset hosting are sufficient; no additional module or CDN is required. Use these primitives for custom graph workbenches that need a camera, spatial lookup and separate resting/interactive drawing layers. The feature owns its graph model, layouts, accessible controls and export format.

```js
import { createCanvasGraphStage } from "../../Monica.UI.Console/js/graph/canvas-graph-stage.js";

const stage = createCanvasGraphStage(host, {
    drawStatic(ctx, viewport, transform) {
        // Draw resting scene geometry intersecting the world-space viewport.
    },
    drawOverlay(ctx, viewport, transform, now) {
        // Draw the active neighborhood or drag preview.
    },
    isFullscreen: () => fullscreen
});
```

The import above assumes a feature RCL module one directory below its package asset root. The host needs a positioned container with a definite size. Drawing receives a camera-transformed Canvas context in world coordinates; do not multiply coordinates by device pixel ratio. Call `fitToBounds`, `focusPoint` or `zoomBy` to change the camera. `getSize`, `fitToBounds` and `focusPoint` synchronously measure a visible host and retain its last valid size while hidden. Set `canDrag` to return a drag target for a world-space point; the stage distinguishes a click from a drag before calling the supplied drag callbacks.

- Use `createSpatialGrid` from `canvas-graph-index.js` to index world-space object bounds. Query the viewport or pointer, then perform exact shape hit tests on the candidates.
- Use `createThemePalette` from `canvas-graph-theme.js` to resolve `--mo-color-*` tokens and CSS color expressions before painting. In its theme-change callback redraw both layers, and remeasure if fonts changed. The same module supplies bounded text measurement, icon drawing, and geometry primitives.
- Change the resting layer only when its scene or camera changes; call `requestOverlayRedraw` for transient focus. Enable `setAnimating(true)` only while overlay animation is needed; reduced-motion preferences disable its continuous frame loop.

The feature owns the stage and palette: destroy both when the host detaches. Keep data and view state separate across Blazor JS interop so pointer and selection changes do not reserialize topology. The Building Blocks graph is a working example of these primitives, with its own layout, worker, renderer, accessible ledger and on-demand SVG export.
