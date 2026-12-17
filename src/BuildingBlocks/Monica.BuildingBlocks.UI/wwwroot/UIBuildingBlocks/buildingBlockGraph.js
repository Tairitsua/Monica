import { createBuildingBlockCanvasRenderer } from "./buildingBlockGraphCanvasRenderer.js";
import { computeGraphLayout, createForceSeed, finalizeForceLayout, expandSelectedFallback } from "./buildingBlockGraphLayout.js";
import { computeDimensionFlowMatrix } from "./buildingBlockGraphModel.js";
import { createForceRun } from "./buildingBlockForceWorker.js";
import { downloadBuildingBlockGraphSvg } from "./buildingBlockGraphSvgExport.js";

const instances = new WeakMap();
const eventBelongsToInput = event => event.target instanceof Element &&
    event.target.closest("input, textarea, select, [contenteditable], [role=combobox], [role=dialog]");

function format(template, ...values) {
    return template.replace(/{(\d+)}/g, (placeholder, index) => values[index] ?? placeholder);
}

function prepareData(payload) {
    const { labels, ...data } = payload;
    const runtime = (status, type) => labels[type][status] ?? labels[type].NotApplicable;
    const route = (key, ...values) => format(labels.routing[key], ...values);
    data.copy = {
        ...labels.canvas,
        kindLabel: kind => labels.kinds[kind] ?? kind,
        hopLaneTitle: hop => hop === 0 ? labels.canvas.hopCenter
            : format(hop < 0 ? labels.canvas.hopUp : labels.canvas.hopDown, Math.abs(hop)),
        stratumTitle: stratum => labels.strata[stratum],
        runtimeShort: status => runtime(status, "runtimeShort"),
        runtimeLabel: status => runtime(status, "runtimeLabels"),
        extraTags: count => format(labels.canvas.extraTags, count),
        crossMatches: count => format(labels.canvas.crossMatches, count),
        expandFallback: count => format(labels.canvas.expandFallback, count),
        routing: {
            remoteActiveOwnerShort: app => route("remoteActiveOwnerShort", app),
            remoteActiveOwnerFull: (role, app) => route("remoteActiveOwnerFull", role, app),
            localActiveOwnerShort: status => route("localActiveOwnerShort", runtime(status, "runtimeShort")),
            localActiveOwnerFull: (role, status) => route("localActiveOwnerFull", role, runtime(status, "runtimeLabels")),
            remoteArtifactShort: app => route("remoteArtifactShort", app),
            remoteArtifactFull: app => route("remoteArtifactFull", app),
            remoteInactiveCard: app => route("remoteInactiveCard", app),
            localOrdinary: labels.routing.localOrdinary,
            localOrdinaryShort: labels.routing.localOrdinaryShort
        }
    };
    data.t = { structure: { ...labels.structure, runtimeShort: labels.runtimeShort } };
    data.model.recordByKey = new Map(data.nodes.map(record => [record.key, record]));
    return data;
}

const layoutChanged = (previous, next) => !previous ||
    previous.mode !== next.mode || previous.groupBy !== next.groupBy || previous.structureLayout !== next.structureLayout ||
    previous.compactCards !== next.compactCards || previous.forceDistance !== next.forceDistance || previous.forceStrength !== next.forceStrength ||
    Object.keys(next.displayFields).some(key => previous.displayFields[key] !== next.displayFields[key]);

export function connect(root, receiver) {
    if (!root?.isConnected || instances.has(root)) return;
    const workspace = root.closest(".bb-graph-workbench");
    const canvas = root.querySelector(".bb-d3-wrap");
    const host = canvas.querySelector(".bb-d3-host");
    let state, data, dataDirty = false, alive = true, zoom = 100, resizeTimer = null;
    let pendingForce = null;
    const expandedFallbacks = new Set();
    const chordFlows = new Map();

    const notify = (command, key = null, x = 0, y = 0) => {
        if (!alive || !root.isConnected) return;
        receiver.invokeMethodAsync("OnGraphCommand", command, key, x, y).catch(error => {
            if (alive && root.isConnected) console.error(error);
        });
    };
    const graph = createBuildingBlockCanvasRenderer(host, {
        onSelectNode: key => notify("pick", key),
        onTraceNode: key => notify("trace", key),
        onSelectKind: key => notify("chord", key),
        onToggleFallback(key) {
            if (expandedFallbacks.has(key)) expandedFallbacks.delete(key);
            else expandedFallbacks.add(key);
            relayout();
        },
        onHoverKind: (source, target = null, count = 0) => {
            if (!alive || !root.isConnected) return;
            receiver.invokeMethodAsync("OnChordHover", source, target, count).catch(error => {
                if (alive && root.isConnected) console.error(error);
            });
        },
        onContextMenu: (key, x, y) => notify("menu", key, x, y),
        onBackgroundClick: () => notify("dismissMenu"),
        onZoomChange: percentage => { zoom = percentage; paintZoom(); },
        onResize() {
            clearTimeout(resizeTimer);
            resizeTimer = setTimeout(() => graph.fit(140), 120);
        },
        onFontsChanged() {
            if (state && !dataDirty && alive) relayout();
        }
    });

    function paintZoom() {
        for (const label of workspace.querySelectorAll("[data-bb-zoom]")) label.textContent = zoom + "%";
    }

    function cancelForce() {
        const pending = pendingForce;
        pendingForce = null;
        if (pending) {
            pending.worker?.terminate();
            clearTimeout(pending.timer);
        }
    }

    function startForce(options) {
        const currentData = data;
        const seed = createForceSeed(currentData, options);
        const pending = { worker: null, timer: null, fallback: false };
        pendingForce = pending;
        graph.setScene(null, currentData, state);

        function finish(coordinates) {
            if (pendingForce !== pending) return;
            cancelForce();
            const scene = finalizeForceLayout(currentData, options, graph.measurer, seed, coordinates);
            graph.setScene(scene, currentData, state);
            graph.fit(0);
        }

        function fallback() {
            if (pendingForce !== pending || pending.fallback) return;
            pending.fallback = true;
            pending.worker?.terminate();
            pending.worker = null;
            let run;
            const chunk = () => {
                if (pendingForce !== pending) return;
                run ??= createForceRun(seed.job);
                if (run.step(8)) finish(run.coordinates());
                else pending.timer = setTimeout(chunk, 0);
            };
            pending.timer = setTimeout(chunk, 0);
        }

        if (!seed.simNodes.length) {
            pending.timer = setTimeout(() => finish(new Float64Array()), 0);
            return;
        }
        try {
            const worker = new Worker(new URL("./buildingBlockForceWorker.js", import.meta.url), { type: "module" });
            pending.worker = worker;
            worker.onmessage = event => finish(event.data);
            worker.onerror = event => {
                event.preventDefault();
                fallback();
            };
            worker.onmessageerror = fallback;
            worker.postMessage(seed.job);
        } catch {
            fallback();
        }
    }

    function relayout() {
        cancelForce();
        const { w, h } = graph.getSize();
        const options = { ...state, expandedFallbacks, fonts: graph.fonts, vpAspect: Math.max(1.15, Math.min(2.1, w / Math.max(280, h))) };
        if (state.mode === "force") {
            startForce(options);
            return;
        }
        if (state.mode === "chord") {
            if (!chordFlows.has(state.groupBy))
                chordFlows.set(state.groupBy, computeDimensionFlowMatrix(data.model, data.nodes, data.edges, state.groupBy));
            options.dimensionFlow = chordFlows.get(state.groupBy);
        }
        graph.setScene(computeGraphLayout(data, options, graph.measurer), data, state);
        graph.fit(0);
    }

    function keydown(event) {
        if (!state || event.defaultPrevented) return;
        if (event.key === "Escape") {
            if (document.querySelector(".mo-side-sheet[role=dialog], [role=dialog] .mo-side-sheet-content") ||
                state.hasInspector || event.target?.closest?.('[role=combobox][aria-expanded=true], [role=listbox]')) return;
            const hasCanvasSelection = canvas.contains(event.target) &&
                (state.mode === "chord" ? state.selectedKind : state.mode !== "trace" && state.selectedKey);
            if (workspace.querySelector(".bb-context-menu") || state.isFullscreen || hasCanvasSelection) {
                event.preventDefault();
                notify("escape");
            }
            return;
        }
        if (!canvas.contains(event.target) || eventBelongsToInput(event)) return;
        if (["f", "F"].includes(event.key) && !event.ctrlKey && !event.metaKey && !event.altKey) {
            event.preventDefault();
            notify("fullscreen");
        } else if (["+", "=", "-", "0"].includes(event.key)) {
            event.preventDefault();
            if (event.key === "0") graph.fit();
            else graph.zoomBy(event.key === "-" ? 1 / 1.2 : 1.2);
        } else if (["ArrowRight", "ArrowDown", "ArrowLeft", "ArrowUp"].includes(event.key)) {
            const chord = state.mode === "chord";
            const choices = chord ? graph.scene?.chord?.ids ?? [] : data.nodes.map(record => record.key);
            if (!choices.length) return;
            const current = choices.indexOf(chord ? state.selectedKind : state.selectedKey);
            const step = ["ArrowRight", "ArrowDown"].includes(event.key) ? 1 : -1;
            const next = current < 0 ? (step < 0 ? choices.length - 1 : 0) : (current + step + choices.length) % choices.length;
            event.preventDefault();
            notify(chord ? "chord" : "pick", choices[next]);
        } else if (event.key === "Enter" && state.mode !== "chord" && state.selectedKey) {
            event.preventDefault();
            notify("trace", state.selectedKey);
        } else if ((event.key === "ContextMenu" || event.shiftKey && event.key === "F10") && state.selectedKey) {
            event.preventDefault();
            const box = canvas.getBoundingClientRect();
            notify("menu", state.selectedKey, box.left + 30, box.top + 30);
        }
    }

    const outside = event => {
        const menu = workspace.querySelector(".bb-context-menu");
        if (menu && !menu.contains(event.target)) notify("dismissMenu");
    };
    document.addEventListener("keydown", keydown);
    document.addEventListener("pointerdown", outside);
    const previousOverflow = document.body.style.overflow;
    const detached = new MutationObserver(() => {
        if (!root.isConnected) disconnect(root);
    });
    detached.observe(document.body, { childList: true, subtree: true });

    const stopCallbacks = () => {
        alive = false;
        cancelForce();
        document.removeEventListener("keydown", keydown);
        document.removeEventListener("pointerdown", outside);
    };
    let isFullscreen = false;
    instances.set(root, {
        setData(payload) {
            cancelForce();
            data = prepareData(payload);
            chordFlows.clear();
            dataDirty = true;
        },
        setView(next) {
            const previous = state;
            const cameraChanged = previous?.isFullscreen !== next.isFullscreen || previous?.dockOffsetLeft !== next.dockOffsetLeft;
            const groupChanged = previous?.mode !== next.mode || previous?.groupBy !== next.groupBy;
            if (groupChanged) expandedFallbacks.clear();
            if (next.isFullscreen !== isFullscreen) {
                isFullscreen = next.isFullscreen;
                document.body.style.overflow = isFullscreen ? "hidden" : previousOverflow;
                canvas.focus({ preventScroll: true });
            }
            const rebuild = dataDirty || layoutChanged(previous, next);
            state = next;
            dataDirty = false;
            // Selection is normally overlay-only. Expand the hidden fallback from cached client data when needed.
            const expanded = state.mode === "groups" && (rebuild || state.selectedKey && !graph.scene?.pos.has(state.selectedKey))
                && expandSelectedFallback(data, state, expandedFallbacks);
            if (rebuild || expanded) relayout();
            else {
                graph.setView(state);
                if (cameraChanged) graph.fit(180);
            }
            paintZoom();
        },
        act(command, key) {
            if (!state) return;
            switch (command) {
                case "fit": graph.fit(); break;
                case "in": graph.zoomBy(1.24); break;
                case "out": graph.zoomBy(1 / 1.24); break;
                case "focus":
                    if (state.mode === "groups" && !graph.scene?.pos.has(key) &&
                        expandSelectedFallback(data, { ...state, selectedKey: key }, expandedFallbacks)) relayout();
                    graph.focusKeyInCamera(key);
                    break;
                case "export": {
                    const snapshot = graph.exportState();
                    if (snapshot) {
                        const group = state.groupBy === "none" ? "" : "-" + state.groupBy;
                        downloadBuildingBlockGraphSvg(snapshot, "building-blocks-" + state.mode + group + ".svg");
                    }
                    break;
                }
                case "canvas": canvas.focus({ preventScroll: true }); break;
            }
            paintZoom();
        },
        stopCallbacks,
        stop() {
            stopCallbacks();
            clearTimeout(resizeTimer);
            detached.disconnect();
            if (isFullscreen) document.body.style.overflow = previousOverflow;
            graph.destroy();
        }
    });
}

export function setData(root, payload) {
    instances.get(root)?.setData(payload);
}

export function setView(root, payload) {
    instances.get(root)?.setView(payload);
}

export function action(root, command, key) {
    instances.get(root)?.act(command, key);
}

export function disconnect(root) {
    instances.get(root)?.stop();
    instances.delete(root);
}

export function stopNotifications(root) {
    instances.get(root)?.stopCallbacks();
}
