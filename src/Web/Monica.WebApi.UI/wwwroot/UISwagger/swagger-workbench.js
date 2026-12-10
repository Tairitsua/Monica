// A browser-owned request session. Upload files remain in HTML input elements; only response evidence crosses interop.
export function createSession() {
    const requests = new Map();
    const retained = new Map();
    const downloadUrls = new Set();
    let disposed = false;
    let detachHelpers = () => {};
    const releaseResponse = token => {
        const entry = retained.get(token);
        if (entry?.url) URL.revokeObjectURL(entry.url);
        retained.delete(token);
    };
    // Blazor wraps a returned Blob when the invocation expects IJSStreamReference.
    const resultStream = result => new Blob([JSON.stringify(result)], { type: "application/json" });
    return {
        async executeRequest(requestId, spec, fileInputs) {
            if (disposed) return resultStream({ aborted: true });
            const controller = new AbortController();
            requests.set(requestId, controller);
            const start = performance.now();
            try {
                const headers = new Headers(spec.headers);
                const url = new URL(spec.url, window.location.href);
                if (!["http:", "https:"].includes(url.protocol) || url.username || url.password ||
                    (url.origin !== window.location.origin && !(spec.allowedOrigins ?? []).includes(url.origin)))
                    throw new Error("Request origin is not permitted by this document.");
                let body;
                const type = spec.contentType.toLowerCase();
                const file = name => fileInputs?.[name]?.files?.[0];
                if (type.startsWith("multipart/form-data")) {
                    body = new FormData();
                    for (const field of spec.form) {
                        if (field.file) {
                            const selected = file(field.name);
                            if (selected) body.append(field.name, selected);
                        } else body.append(field.name, field.value);
                    }
                    headers.delete("Content-Type");
                } else if (type.startsWith("application/x-www-form-urlencoded")) {
                    body = new URLSearchParams(spec.form.filter(f => !f.file).map(f => [f.name, f.value]));
                    headers.set("Content-Type", spec.contentType);
                } else if (spec.body != null) {
                    body = spec.body;
                    headers.set("Content-Type", spec.contentType);
                } else if (type) {
                    body = file(spec.form.find(f => f.file)?.name);
                    if (body) headers.set("Content-Type", spec.contentType);
                }
                const response = await fetch(url.href, {
                    method: spec.method, headers, body, signal: controller.signal, redirect: "error",
                    credentials: url.origin === window.location.origin ? spec.credentials : "omit"
                });
                const blob = await response.blob();
                const contentType = response.headers.get("content-type") ?? "";
                const isImage = contentType.startsWith("image/");
                const isText = !contentType || /^text\/|json|xml|javascript|x-www-form-urlencoded/i.test(contentType);
                const isTruncated = isText && blob.size > spec.maxInlineResponseBytes;
                const isBinary = !isText;
                let downloadToken = null, imageObjectUrl = null;
                if (!disposed && (isBinary || isTruncated)) {
                    downloadToken = requestId;
                    imageObjectUrl = isImage ? URL.createObjectURL(blob) : null;
                    retained.set(downloadToken, { blob, url: imageObjectUrl });
                }
                let bodyText = null;
                if (isText) {
                    const previewBytes = isTruncated ? Math.min(spec.maxInlineResponseBytes, 65_536) : blob.size;
                    const bytes = await blob.slice(0, previewBytes).arrayBuffer();
                    // Streaming decode omits an incomplete UTF-8 character at the cutoff.
                    bodyText = new TextDecoder().decode(bytes, { stream: isTruncated });
                }
                return resultStream({ status: response.status, statusText: response.statusText,
                    headers: Object.fromEntries(response.headers.entries()), elapsedMs: performance.now() - start,
                    sizeBytes: blob.size, contentType, isImage, imageObjectUrl, bodyText, isTruncated, isBinary, downloadToken });
            } catch (error) {
                return resultStream({ elapsedMs: performance.now() - start,
                    aborted: controller.signal.aborted, error: controller.signal.aborted ? null : String(error.message ?? error) });
            } finally {
                requests.delete(requestId);
            }
        },
        abortRequest(requestId) { requests.get(requestId)?.abort(); },
        downloadResponse(token, fileName) {
            const entry = retained.get(token);
            if (!entry) return;
            const url = URL.createObjectURL(entry.blob);
            downloadUrls.add(url);
            const a = document.createElement("a");
            a.href = url; a.download = fileName;
            a.click();
            setTimeout(() => { URL.revokeObjectURL(url); downloadUrls.delete(url); }, 1000);
        },
        releaseResponse,
        releaseAll() {
            disposed = true;
            for (const controller of requests.values()) controller.abort();
            for (const token of retained.keys()) releaseResponse(token);
            for (const url of downloadUrls) URL.revokeObjectURL(url);
            downloadUrls.clear();
            return detachHelpers();
        },
        getSessionAuth(key) { try { return sessionStorage.getItem(key); } catch { return null; } },
        setSessionAuth(key, value) { try { sessionStorage.setItem(key, value); } catch { /* unavailable storage */ } },
        removeSessionAuth(key) { try { sessionStorage.removeItem(key); } catch { /* unavailable storage */ } },
        attachWorkspaceHelpers(dotNetRef, root, searchSelector, shellSearchEnabled) {
            detachHelpers();
            // Navigation can remove the workbench while the module is importing.
            const resizer = root?.querySelector(".sw-rail-resizer");
            if (disposed || !resizer?.isConnected) return;
            let saved;
            try { saved = Number(localStorage.getItem("mo:swagger:rail-width")); } catch { /* storage unavailable */ }
            if (saved >= 236 && saved <= 420) root.style.setProperty("--sw-rail-width", saved + "px");
            let startX, startWidth;
            const pointerDown = event => {
                startX = event.clientX;
                startWidth = root.querySelector(".sw-rail").getBoundingClientRect().width;
                resizer.setPointerCapture(event.pointerId);
                event.preventDefault();
            };
            const pointerMove = event => {
                if (startX === undefined) return;
                const width = Math.max(236, Math.min(420, startWidth + event.clientX - startX));
                root.style.setProperty("--sw-rail-width", width + "px");
                try { localStorage.setItem("mo:swagger:rail-width", String(width)); } catch { /* storage unavailable */ }
            };
            const pointerUp = () => { startX = undefined; };
            const pending = new Set();
            const notify = method => {
                const promise = dotNetRef.invokeMethodAsync(method).catch(() => {}).finally(() => pending.delete(promise));
                pending.add(promise);
            };
            const keydown = event => {
                if (disposed || !root.isConnected || event.isComposing || event.keyCode === 229 || event.repeat) return;
                const command = event.ctrlKey || event.metaKey;
                const dialog = document.querySelector(".mud-dialog-container");
                const input = event.target instanceof Element && event.target.closest("input, textarea, select, [contenteditable]:not([contenteditable=false])");
                if (dialog || event.altKey) return;
                if (command && event.key.toLowerCase() === "k" &&
                    (!shellSearchEnabled || root.closest(".mo-layout")?.dataset.focusMode === "true")) {
                    event.preventDefault(); notify("OpenQuickSearchAsync");
                } else if (command && event.key === "Enter") {
                    event.preventDefault(); notify("ExecuteShortcutAsync");
                } else if (!command && !input && event.key === "/") {
                    event.preventDefault();
                    const search = root.querySelector(searchSelector);
                    if (search?.offsetParent) search.focus(); else notify("FocusRailSearchAsync");
                } else if (!command && !input && event.key === "[") {
                    event.preventDefault(); notify("ToggleRailAsync");
                } else if (event.key === "Escape" && root.dataset.drawerOpen === "true") {
                    event.preventDefault(); notify("CloseRailAsync");
                }
            };
            resizer.addEventListener("pointerdown", pointerDown);
            resizer.addEventListener("pointermove", pointerMove);
            resizer.addEventListener("pointerup", pointerUp);
            resizer.addEventListener("pointercancel", pointerUp);
            window.addEventListener("keydown", keydown);
            detachHelpers = () => {
                resizer.removeEventListener("pointerdown", pointerDown);
                resizer.removeEventListener("pointermove", pointerMove);
                resizer.removeEventListener("pointerup", pointerUp);
                resizer.removeEventListener("pointercancel", pointerUp);
                window.removeEventListener("keydown", keydown);
                return Promise.allSettled([...pending]);
            };
        },
        isNarrow(root) { return root?.isConnected ? root.clientWidth <= 900 : null; },
        focusSearch(root, selector) { root?.querySelector(selector)?.focus(); }
    };
}

