let renderQueue = Promise.resolve();

function normalizeDiagramText(definition) {
    return (definition ?? '').replace(/\r\n/g, '\n').trim();
}

// Read the applied palette from the embedding document only after its styles have changed.
function readTheme(surface) {
    const style = getComputedStyle(surface);
    const token = name => style.getPropertyValue('--mo-markdown-base-' + name).trim();
    return {
        primary: token('accent'),
        secondary: token('secondary'),
        surface: token('surface'),
        background: token('surface-muted'),
        textPrimary: token('text'),
        textSecondary: token('text-muted'),
        info: token('info'),
        success: token('success'),
        warning: token('warning'),
        error: token('error'),
        fontFamily: style.fontFamily
    };
}

function createConfig(theme) {
    return {
        startOnLoad: false,
        securityLevel: 'strict',
        htmlLabels: false,
        theme: 'base',
        fontFamily: theme.fontFamily,
        themeVariables: {
            primaryColor: theme.primary,
            primaryTextColor: theme.textPrimary,
            primaryBorderColor: theme.primary,
            secondaryColor: theme.secondary,
            secondaryTextColor: theme.textPrimary,
            secondaryBorderColor: theme.secondary,
            tertiaryColor: theme.surface,
            tertiaryTextColor: theme.textPrimary,
            tertiaryBorderColor: theme.primary,
            mainBkg: theme.surface,
            secondBkg: theme.background,
            tertiaryBkg: theme.surface,
            lineColor: theme.primary,
            textColor: theme.textPrimary,
            nodeTextColor: theme.textPrimary,
            edgeLabelBackground: theme.surface,
            clusterBkg: theme.background,
            clusterBorder: theme.primary,
            titleColor: theme.textPrimary,
            actorBkg: theme.surface,
            actorBorder: theme.primary,
            actorTextColor: theme.textPrimary,
            signalColor: theme.primary,
            signalTextColor: theme.textPrimary,
            labelBoxBkgColor: theme.surface,
            labelBoxBorderColor: theme.primary,
            labelTextColor: theme.textPrimary,
            activationBkgColor: theme.background,
            activationBorderColor: theme.primary,
            sectionBkgColor: theme.background,
            altSectionBkgColor: theme.surface,
            c0: theme.primary,
            c1: theme.secondary,
            c2: theme.info,
            c3: theme.success,
            c4: theme.warning,
            c5: theme.error,
            pie1: theme.primary,
            pie2: theme.secondary,
            pie3: theme.info,
            pie4: theme.success,
            pie5: theme.warning,
            pie6: theme.error,
            pie7: theme.background,
            pie8: theme.surface,
            pieOuterStrokeColor: theme.primary,
            pieTitleTextSize: '22px'
        }
    };
}

function createFlowchartConfig(config, theme) {
    return {
        ...config,
        layout: 'elk',
        flowchart: { padding: 18, nodeSpacing: 42, rankSpacing: 58 },
        themeVariables: { ...config.themeVariables, fontSize: '14px', lineColor: theme.textSecondary },
        themeCSS: `
            .node text, .node tspan { font-size: 14px; font-weight: 600; }
            .node .label-container {
                fill: color-mix(in srgb, ${theme.primary} 10%, ${theme.surface});
                stroke: color-mix(in srgb, ${theme.primary} 30%, ${theme.surface});
                stroke-width: 1px;
            }
            .node rect.label-container { rx: 12px; ry: 12px; }
            .node.mo-persistent .label-container { fill: color-mix(in srgb, ${theme.success} 12%, ${theme.surface}); stroke: ${theme.success}; }
            .node.mo-process .label-container { fill: color-mix(in srgb, ${theme.info} 9%, ${theme.surface}); stroke: color-mix(in srgb, ${theme.info} 65%, ${theme.surface}); }
            .node.mo-external .label-container { fill: ${theme.surface}; stroke: ${theme.textSecondary}; stroke-dasharray: 5 4; }
            .node .label-container { transition: fill 140ms ease, stroke 140ms ease, stroke-width 140ms ease; }
            .node:hover .label-container, .node:focus-visible .label-container { stroke: ${theme.primary}; stroke-width: 2px; fill: color-mix(in srgb, ${theme.primary} 16%, ${theme.surface}); }
            .node .mo-mermaid-kind-icon { color: ${theme.textSecondary}; pointer-events: none; }
            .node.mo-persistent .mo-mermaid-kind-icon { color: ${theme.success}; }
            @media (prefers-reduced-motion: reduce) { .node .label-container { transition: none; } }
            .edgeLabels text, .edgeLabels tspan { font-size: 13px; font-weight: 600; fill: ${theme.primary}; }
            .edgeLabel .label rect {
                opacity: 1; rx: 6px; ry: 6px;
                fill: ${theme.surface}; stroke: ${theme.primary}; stroke-width: 1px;
            }
            .edgePaths .flowchart-link { stroke-width: 1px; stroke-linecap: round; stroke-linejoin: round; }
            .cluster rect { fill: ${theme.background}; stroke: color-mix(in srgb, ${theme.textSecondary} 25%, ${theme.surface}); }
            .cluster-label text, .cluster-label tspan { font-size: 14px; font-weight: 600; }
        `
    };
}

export async function clearMermaid(element) {
    if (element) {
        element.replaceChildren();
    }
}

function createDiagramId() {
    if (globalThis.crypto && typeof globalThis.crypto.randomUUID === 'function') {
        return `mo-markdown-mermaid-${globalThis.crypto.randomUUID()}`;
    }

    const fallback = `${Date.now()}-${Math.random().toString(16).slice(2)}`;
    return `mo-markdown-mermaid-${fallback}`;
}

function fitRenderedDiagram(element) {
    const svg = element.querySelector('svg');
    if (!svg) {
        return;
    }

    // Measure after insertion: browser engines can report stale bounds while Mermaid builds its SVG.
    const { x, y, width, height } = svg.getBBox();
    if (![x, y, width, height].every(Number.isFinite) || width <= 0 || height <= 0) {
        return;
    }

    const padding = 8;
    svg.setAttribute('viewBox', `${x - padding} ${y - padding} ${width + padding * 2} ${height + padding * 2}`);
    svg.setAttribute('width', '100%');
    svg.removeAttribute('height');
    svg.style.maxWidth = `${width + padding * 2}px`;
}

function renderDiagram(definition, theme, isCurrent) {
    // Mermaid has global configuration: serialize configuration and rendering across Markdown blocks.
    const pending = renderQueue.then(async () => {
        if (!isCurrent()) return null;
        const { default: mermaid } = await import('../lib/mermaid/mermaid.min.mjs');
        if (!isCurrent()) return null;
        const config = createConfig(theme);
        mermaid.initialize(config);
        const diagramType = mermaid.detectType(definition, config);
        if (diagramType === 'flowchart' || diagramType === 'flowchart-v2') {
            mermaid.initialize(createFlowchartConfig(config, theme));
        }
        return mermaid.render(createDiagramId(), definition);
    });
    renderQueue = pending.catch(() => {});
    return pending;
}

export async function renderMermaid(element, definition, theme, isCurrent = () => true) {
    if (!element || !isCurrent()) {
        return false;
    }

    const normalizedDefinition = normalizeDiagramText(definition);
    if (!normalizedDefinition) {
        element.replaceChildren();
        return false;
    }

    const result = await renderDiagram(normalizedDefinition, theme, isCurrent);
    if (!result || !isCurrent()) return false;

    // This is Mermaid's strict-mode sanitized output, never caller-supplied HTML.
    element.innerHTML = result.svg;
    fitRenderedDiagram(element);
    if (typeof result.bindFunctions === 'function') {
        result.bindFunctions(element);
    }
    return true;
}

function* flowchartNodes(svg) {
    const prefix = svg.id + '-flowchart-';
    for (const node of svg.querySelectorAll('g.node')) {
        const alias = node.id.startsWith(prefix) && /^(.+)-\d+$/.exec(node.id.slice(prefix.length))?.[1];
        if (alias) yield { node, alias };
    }
}

function decorateNodes(surface, nodes, interactive) {
    const svg = surface.querySelector('svg');
    if (!svg) return;

    const svgNamespace = 'http://www.w3.org/2000/svg';
    for (const { node, alias } of flowchartNodes(svg)) {
        if (!Object.hasOwn(nodes, alias)) continue;
        const presentation = nodes[alias];
        const label = [presentation.kind, presentation.label].filter(Boolean).join(' · ');
        const title = document.createElementNS(svgNamespace, 'title');
        title.textContent = label;
        node.prepend(title);
        node.setAttribute('aria-label', label);
        if (interactive) {
            node.dataset.moMermaidNode = alias;
            node.setAttribute('tabindex', '0');
            node.setAttribute('role', 'button');
        }
        const rectangle = node.querySelector('rect.label-container');
        if (!presentation.icon || !rectangle) continue;
        const bounds = rectangle.getBBox();
        const icon = document.createElementNS(svgNamespace, 'svg');
        icon.setAttribute('class', 'mo-mermaid-kind-icon');
        icon.setAttribute('viewBox', '0 0 24 24');
        icon.setAttribute('x', bounds.x + 8);
        icon.setAttribute('y', bounds.y + 6);
        icon.setAttribute('width', '16');
        icon.setAttribute('height', '16');
        icon.setAttribute('aria-hidden', 'true');
        // This fragment comes exclusively from the host's MoIcons catalog, never from Markdown.
        icon.innerHTML = presentation.icon;
        node.append(icon);
    }
}

function diagramRoles(surface) {
    return ['persistent', 'process', 'external'].filter(role => surface.querySelector(`g.node.mo-${role}`));
}

function cloneDiagram(source) {
    const clone = source.cloneNode(true);
    for (const { node, alias } of flowchartNodes(clone)) {
        if (node.hasAttribute('data-mo-mermaid-node') || node.querySelector('a[href], a[xlink\\:href]')) continue;
        const label = node.querySelector('.nodeLabel, .label text')?.textContent.trim();
        const identity = label && label !== alias ? alias + ' · ' + label : alias;
        node.dataset.moMermaidInspect = identity;
        node.setAttribute('role', 'button');
        node.setAttribute('tabindex', '0');
        node.setAttribute('aria-label', identity);
        node.setAttribute('aria-pressed', 'false');
    }
    const prefix = `${createDiagramId()}-reader-`;
    const ids = new Map();
    for (const element of [clone, ...clone.querySelectorAll('[id]')]) {
        if (!element.id) continue;
        const previous = element.id;
        element.id = `${prefix}${ids.size}`;
        ids.set(previous, element.id);
    }
    const replaceUrls = value => value.replace(/url\(\s*(['"]?)#([^)'"\s]+)\1\s*\)/g,
        (match, quote, id) => ids.has(id) ? `url(#${ids.get(id)})` : match);
    for (const element of [clone, ...clone.querySelectorAll('*')]) {
        for (const attribute of [...element.attributes]) {
            if (attribute.name === 'id') continue;
            let value = replaceUrls(attribute.value);
            if (['href', 'xlink:href'].includes(attribute.name) && value.startsWith('#')) {
                value = ids.has(value.slice(1)) ? `#${ids.get(value.slice(1))}` : value;
            } else if (['aria-labelledby', 'aria-describedby', 'for'].includes(attribute.name)) {
                value = value.split(/\s+/).map(id => ids.get(id) ?? id).join(' ');
            }
            if (value !== attribute.value) element.setAttribute(attribute.name, value);
        }
        if (element.localName === 'style') {
            let css = replaceUrls(element.textContent);
            // Mermaid scopes generated CSS with the root SVG ID and references marker/clip IDs.
            for (const [previous, replacement] of ids) {
                const escaped = previous.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
                css = css.replace(new RegExp(`#${escaped}(?![\\w-])`, 'g'), `#${replacement}`);
            }
            element.textContent = css;
        }
    }
    return clone;
}

/** Owns browser producers only; the Blazor renderer owns the dialog and all DOM removal. */
export function connectReader(root, surface, dialog, nodeTarget = null) {
    const viewport = dialog.querySelector('[data-mo-mermaid-viewport]');
    const canvas = dialog.querySelector('[data-mo-mermaid-canvas]');
    const zoomLabel = dialog.querySelector('[data-mo-mermaid-zoom]');
    const selection = dialog.querySelector('[data-mo-mermaid-selection]');
    const zoomOut = dialog.querySelector('[data-mo-mermaid-action="out"]');
    const zoomIn = dialog.querySelector('[data-mo-mermaid-action="in"]');
    const closeButton = dialog.querySelector('[data-mo-mermaid-action="close"]');
    const listeners = new AbortController();
    const MAX_SCALE = 8;
    const ZOOM_FACTOR = 1.2;
    let retired = false;
    let generation = 0;
    let width = 0, height = 0;
    let scale = 1, x = 0, y = 0;
    let lastWidth = 0, lastHeight = 0;
    let fitted = true;
    let opener;
    let pointer;
    let focusFrame = 0;
    let nodeLabels = {};
    let navigatingNode = false;
    let inspectedNode;

    function listen(element, event, handler, options = {}) {
        element.addEventListener(event, handler, { ...options, signal: listeners.signal });
    }
    function active() { return !retired && root.isConnected; }
    function isFramed() { return dialog.classList.contains('mo-mermaid-reader--framed'); }
    function hasLink(target) { return target instanceof Element && Boolean(target.closest('a, [data-mo-mermaid-node], [data-mo-mermaid-inspect]')); }
    function activateNode(event) {
        const node = event.target.closest?.('[data-mo-mermaid-node]');
        const alias = node?.dataset.moMermaidNode;
        if (!active() || !nodeTarget || !root.contains(node) || !Object.hasOwn(nodeLabels, alias)) return false;
        event.preventDefault();
        event.stopPropagation();
        if (dialog.open) { navigatingNode = true; close(); }
        // The .NET callback performs application navigation; no diagram-authored script is evaluated.
        nodeTarget.invokeMethodAsync('ActivateNode', alias).catch(() => {});
        return true;
    }
    function inspectNode(event) {
        const node = event.target.closest?.('[data-mo-mermaid-inspect]');
        if (!dialog.open || !node || !canvas.contains(node)) return false;
        event.preventDefault();
        event.stopPropagation();
        const deselected = node === inspectedNode;
        inspectedNode?.setAttribute('aria-pressed', 'false');
        inspectedNode = deselected ? undefined : node;
        inspectedNode?.setAttribute('aria-pressed', 'true');
        selection.textContent = inspectedNode?.dataset.moMermaidInspect ?? '';
        selection.hidden = !inspectedNode;
        return true;
    }
    function fitScale() {
        return Math.min(isFramed() ? 2.2 : MAX_SCALE, Math.max(0.000001,
            Math.min(Math.max(1, viewport.clientWidth - 48) / width,
                Math.max(1, viewport.clientHeight - 48) / height)));
    }
    function minimumScale() { return Math.min(isFramed() ? 0.15 : 0.05, fitScale()); }
    function paint() {
        canvas.style.transform = `translate(${x}px, ${y}px) scale(${scale})`;
        // Tiny fitted diagrams still need a useful, nonzero percentage indicator.
        zoomLabel.textContent = `${scale < 0.1 ? Number((scale * 100).toPrecision(3)) : Math.round(scale * 100)}%`;
        zoomOut.disabled = scale <= minimumScale() + 0.000001;
        zoomIn.disabled = scale >= MAX_SCALE;
    }
    function center(nextScale) {
        scale = nextScale;
        x = (viewport.clientWidth - width * scale) / 2;
        y = (viewport.clientHeight - height * scale) / 2;
        paint();
    }
    function fit() {
        if (!width || !height) return;
        fitted = true;
        center(fitScale());
    }
    function zoom(nextScale, anchorX = viewport.clientWidth / 2, anchorY = viewport.clientHeight / 2) {
        const next = Math.min(MAX_SCALE, Math.max(minimumScale(), nextScale));
        x = anchorX - (anchorX - x) * next / scale;
        y = anchorY - (anchorY - y) * next / scale;
        scale = next;
        fitted = false;
        paint();
    }
    function stopPan() {
        if (!pointer) return;
        const id = pointer.id;
        pointer = undefined;
        if (viewport.hasPointerCapture(id)) viewport.releasePointerCapture(id);
        viewport.classList.remove('is-panning');
    }
    function refreshClone() {
        const source = surface.querySelector('svg');
        if (!source) return false;
        const bounds = source.viewBox.baseVal;
        if (bounds.width <= 0 || bounds.height <= 0) return false;
        const clone = cloneDiagram(source);
        width = bounds.width;
        height = bounds.height;
        clone.setAttribute('width', width);
        clone.setAttribute('height', height);
        clone.style.width = `${width}px`;
        clone.style.height = `${height}px`;
        clone.style.maxWidth = 'none';
        canvas.style.width = `${width}px`;
        canvas.style.height = `${height}px`;
        // The source was already sanitized/rendered. Cloning preserves direct SVG links without
        // rerendering Mermaid or binding a second set of handlers against the source diagram.
        canvas.replaceChildren(clone);
        inspectedNode = undefined;
        selection.hidden = true;
        selection.textContent = '';
        return true;
    }
    function open(trigger) {
        if (!active() || dialog.open || !refreshClone()) return;
        opener = trigger;
        dialog.showModal();
        lastWidth = viewport.clientWidth;
        lastHeight = viewport.clientHeight;
        fit();
        (isFramed() && !zoomOut.disabled ? zoomOut : closeButton).focus({ preventScroll: true });
    }
    function close() {
        if (dialog.open) dialog.close();
    }
    function restoreFocus() {
        stopPan();
        if (navigatingNode) { navigatingNode = false; return; }
        cancelAnimationFrame(focusFrame);
        focusFrame = requestAnimationFrame(() => {
            if (active()) (opener?.isConnected ? opener : surface).focus({ preventScroll: true });
        });
    }
    function action(name, trigger) {
        if (name === 'open') { open(trigger); return; }
        if (!dialog.open) return;
        if (name === 'close') close();
        else if (name === 'in') zoom(scale * ZOOM_FACTOR);
        else if (name === 'out') zoom(scale / ZOOM_FACTOR);
        else if (name === 'fit') fit();
        else if (name === 'reset') { fitted = false; center(1); }
    }
    listen(root, 'click', event => {
        if (activateNode(event) || inspectNode(event)) return;
        const button = event.target.closest?.('button[data-mo-mermaid-action]');
        if (button && root.contains(button)) { action(button.dataset.moMermaidAction, button); return; }
        if (surface.contains(event.target) && !hasLink(event.target)) open(surface);
    });
    listen(root, 'keydown', event => {
        if (['Enter', ' '].includes(event.key) && !activateNode(event)) inspectNode(event);
    }, { capture: true });
    listen(surface, 'keydown', event => {
        if (event.target !== surface || !['Enter', ' '].includes(event.key)) return;
        event.preventDefault();
        open(surface);
    });
    listen(dialog, 'click', event => {
        if (event.target !== dialog) return;
        const bounds = dialog.getBoundingClientRect();
        if (event.clientX < bounds.left || event.clientX > bounds.right || event.clientY < bounds.top || event.clientY > bounds.bottom) close();
    });
    listen(dialog, 'cancel', event => { event.preventDefault(); close(); });
    listen(dialog, 'close', restoreFocus);
    listen(dialog, 'keydown', event => {
        if (!dialog.open || event.altKey || event.ctrlKey || event.metaKey) return;
        if (event.key === 'Tab') {
            const focusable = [...dialog.querySelectorAll('button:not(:disabled), a[href], [tabindex="0"]')]
                .filter(element => element.tabIndex >= 0 && element.getClientRects().length > 0);
            const first = focusable[0], last = focusable.at(-1);
            if (event.shiftKey && (document.activeElement === first || !dialog.contains(document.activeElement))) {
                event.preventDefault(); last?.focus();
            } else if (!event.shiftKey && (document.activeElement === last || !dialog.contains(document.activeElement))) {
                event.preventDefault(); first?.focus();
            }
            return;
        }
        const key = event.key.toLowerCase();
        if (key === 'escape') { close(); event.stopPropagation(); }
        else if (key === '+' || key === '=') zoom(scale * ZOOM_FACTOR);
        else if (key === '-' || key === '_') zoom(scale / ZOOM_FACTOR);
        else if (key === '0') { fitted = false; center(1); }
        else if (key === 'f') fit();
        else if (key.startsWith('arrow')) {
            const distance = event.shiftKey ? 80 : 40;
            x += key === 'arrowleft' ? distance : key === 'arrowright' ? -distance : 0;
            y += key === 'arrowup' ? distance : key === 'arrowdown' ? -distance : 0;
            fitted = false;
            paint();
        } else if (!['pageup', 'pagedown', 'home', 'end'].includes(key) && !(key === ' ' && event.target === viewport)) return;
        event.preventDefault();
    });
    listen(viewport, 'wheel', event => {
        event.preventDefault();
        const bounds = viewport.getBoundingClientRect();
        const delta = event.deltaY * (event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? viewport.clientHeight : 1);
        zoom(scale * Math.exp(-Math.max(-100, Math.min(100, delta)) * 0.002), event.clientX - bounds.left, event.clientY - bounds.top);
    }, { passive: false });
    listen(viewport, 'pointerdown', event => {
        if (event.button !== 0 || pointer || hasLink(event.target)) return;
        pointer = { id: event.pointerId, x: event.clientX, y: event.clientY };
        viewport.setPointerCapture(event.pointerId);
        viewport.classList.add('is-panning');
        viewport.focus({ preventScroll: true });
        event.preventDefault();
    });
    listen(viewport, 'pointermove', event => {
        if (pointer?.id !== event.pointerId) return;
        x += event.clientX - pointer.x;
        y += event.clientY - pointer.y;
        pointer.x = event.clientX;
        pointer.y = event.clientY;
        fitted = false;
        paint();
    });
    listen(viewport, 'pointerup', stopPan);
    listen(viewport, 'pointercancel', stopPan);
    listen(viewport, 'lostpointercapture', stopPan);
    listen(viewport, 'dblclick', event => {
        if (!hasLink(event.target)) { event.preventDefault(); fit(); }
    });
    // A native dialog makes background content inert but does not lock its scroll position.
    // Cancel background gestures instead of changing body styles shared with other dialogs.
    listen(document, 'wheel', event => {
        if (dialog.open && !viewport.contains(event.target)) event.preventDefault();
    }, { passive: false });
    listen(document, 'touchmove', event => {
        if (dialog.open) event.preventDefault();
    }, { passive: false });

    const resizeObserver = new ResizeObserver(() => {
        if (!active() || !dialog.open) return;
        if (fitted) fit();
        else {
            x += (viewport.clientWidth - lastWidth) / 2;
            y += (viewport.clientHeight - lastHeight) / 2;
            paint();
        }
        lastWidth = viewport.clientWidth;
        lastHeight = viewport.clientHeight;
    });
    resizeObserver.observe(viewport);
    let renderedPalette;
    function refreshTheme() {
        if (!active() || !renderedPalette) return;
        const next = JSON.stringify(readTheme(surface));
        if (next === renderedPalette) return;
        renderedPalette = next;
        nodeTarget?.invokeMethodAsync('RefreshTheme').catch(() => {});
    }
    const themeObserver = new MutationObserver(refreshTheme);
    themeObserver.observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme', 'class', 'style'] });
    listen(matchMedia('(prefers-color-scheme: dark)'), 'change', refreshTheme);
    const removalObserver = new MutationObserver(() => { if (!root.isConnected) dispose(); });
    removalObserver.observe(document.body, { childList: true, subtree: true });
    function dispose() {
        if (retired) return;
        retired = true;
        generation++;
        listeners.abort();
        resizeObserver.disconnect();
        removalObserver.disconnect();
        themeObserver.disconnect();
        cancelAnimationFrame(focusFrame);
        // Do not close/remove/clear DOM here: this can run after the Blazor renderer removed it.
    }
    return {
        async render(definition, nodes = null, interactive = false) {
            if (!active()) return { rendered: false, roles: [] };
            const version = ++generation;
            const isCurrent = () => active() && version === generation;
            try {
                const theme = readTheme(surface);
                renderedPalette = JSON.stringify(theme);
                const rendered = await renderMermaid(surface, definition, theme, isCurrent);
                if (!isCurrent()) return { rendered: false, roles: [] };
                nodeLabels = interactive ? nodes ?? {} : {};
                if (rendered) decorateNodes(surface, nodes ?? {}, interactive);
                if (!rendered) close();
                else if (dialog.open) { refreshClone(); if (fitted) fit(); else paint(); }
                return { rendered, roles: rendered ? diagramRoles(surface) : [] };
            } catch (error) {
                if (isCurrent()) { surface.replaceChildren(); close(); }
                throw error;
            }
        },
        dispose
    };
}
