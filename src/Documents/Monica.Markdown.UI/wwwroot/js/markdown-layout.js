export function createMarkdownViewerSession(viewerRoot, dotNetReference) {
    return new MarkdownViewerSession(viewerRoot, dotNetReference);
}

class MarkdownViewerSession {
    constructor(viewerRoot, dotNetReference) {
        this.viewerRoot = viewerRoot;
        this.dotNetReference = dotNetReference;
        this.window = viewerRoot?.ownerDocument?.defaultView ?? window;
        this.activeHeadingTracker = null;
        this.activeSearchHit = null;
        this.pendingCallbacks = new Set();
        this.pendingViewport = null;
        this.workspaceSize = null;
        this.scrollRoot = viewerRoot.closest(".mo-body-content") ?? viewerRoot.ownerDocument.scrollingElement;
        this.activePane = null;
        this.listeners = new AbortController();
        const options = { signal: this.listeners.signal };
        this.window.addEventListener("keydown", event => this.openSearchShortcut(event), { ...options, capture: true });
        viewerRoot.addEventListener("click", event => void this.copySectionLink(event), options);
        this.lastViewport = null;
        this.viewportNotificationTask = null;
        this.disposed = false;
        this.shutdownPromise = null;
        this.removalObserver = new MutationObserver(() => {
            if (!this.viewerRoot?.isConnected) {
                void this.shutdown();
            } else {
                this.syncTemporaryPane();
            }
        });

        const observerRoot = viewerRoot?.ownerDocument?.body;
        if (observerRoot) {
            this.removalObserver.observe(observerRoot, { childList: true, subtree: true });
        }

        this.viewportObserver = new ResizeObserver(entries => {
            for (const entry of entries) {
                if (entry.target === this.viewerRoot) {
                    this.workspaceSize = entry.contentRect;

                }
            }

            this.queueMeasuredViewport();
        });
        this.viewportObserver.observe(viewerRoot);
        this.viewportObserver.observe(this.scrollRoot);
    }

    queueMeasuredViewport() {
        if (!this.workspaceSize || !this.scrollRoot) return;

        const width = this.workspaceSize.width;
        const height = this.scrollRoot.clientHeight;
        if (this.lastViewport?.width === width && this.lastViewport?.height === height) return;

        this.lastViewport = { width, height };
        this.queueViewport(width, height);
    }

    openSearchShortcut(event) {
        if (event.defaultPrevented || event.isComposing || event.keyCode === 229) return;
        const search = event.target?.closest?.("dialog.document-search-sheet[open]");
        if (search) {
            this.navigateSearchResults(event, search);
            return;
        }

        const isSearchKey = (event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k";
        const isSlash = event.key === "/" && !event.ctrlKey && !event.metaKey && !event.altKey;
        const editing = event.target?.closest?.("input, textarea, select, [contenteditable='true']");
        if ((!isSearchKey && (!isSlash || editing)) || event.repeat
            || this.viewerRoot.ownerDocument.querySelector("dialog[open], :popover-open"))
            return;

        const trigger = this.viewerRoot.querySelector("[data-markdown-search-trigger]");
        if (!trigger || trigger.disabled) return;

        event.preventDefault();
        event.stopImmediatePropagation();
        trigger.focus({ preventScroll: true });
        trigger.click();
    }

    // Travel between real buttons locally. Only activation reaches the interactive server.
    navigateSearchResults(event, search) {
        if (event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return;
        if (!["ArrowDown", "ArrowUp", "Enter"].includes(event.key)) return;
        const input = search.querySelector(".document-search-input input");
        const results = search.querySelector("[data-markdown-result-query]");
        if (!input || !results || input.value !== results.dataset.markdownResultQuery) return;

        const row = event.target.closest("[data-markdown-result]");
        if (!row && event.target !== input) return;
        if (event.key === "Enter" && row) return;
        const rows = Array.from(results.querySelectorAll("[data-markdown-result]"));
        if (!rows.length) return;

        event.preventDefault();
        if (event.key === "Enter") {
            if (!event.repeat) rows[0].click();
            return;
        }
        const step = event.key === "ArrowDown" ? 1 : -1;
        const index = row ? rows.indexOf(row) + step : step > 0 ? 0 : rows.length - 1;
        rows[Math.max(0, Math.min(rows.length - 1, index))].focus();
    }

    async copySectionLink(event) {
        const button = event.target?.closest?.(".doc-copy-anchor");
        if (!button) return;

        const content = button.closest("[data-markdown-content-root]");
        const url = new URL(content.dataset.markdownDocumentUrl, this.window.location.href);
        url.hash = button.dataset.anchorId;
        let copied = false;
        try {
            await this.window.navigator.clipboard.writeText(url.href);
            copied = true;
        } catch {
            // Clipboard availability and permission are browser decisions.
        }

        if (this.disposed || !button.isConnected) return;
        const feedback = copied ? content.dataset.markdownCopySuccess : content.dataset.markdownCopyError;
        button.textContent = copied ? "✓" : "!";
        button.title = feedback;
        this.viewerRoot.querySelector("[data-markdown-copy-feedback]").textContent = feedback;
    }

    syncTemporaryPane() {
        const pane = this.viewerRoot.querySelector("[data-markdown-drawer]");
        if (pane === this.activePane) return;

        const previous = this.activePane;
        this.activePane = pane;
        this.window.requestAnimationFrame(() => {
            if (this.disposed || this.activePane !== pane) return;
            const doc = this.viewerRoot.ownerDocument;
            if (pane) {
                if (this.activeHeadingTracker) this.activeHeadingTracker.sync(false);
            } else if (previous && !doc.querySelector("dialog[open]")
                       && (doc.activeElement === doc.body || previous.contains(doc.activeElement))) {
                this.viewerRoot.querySelector(`[data-markdown-pane="${previous.dataset.markdownDrawer}"]`)?.focus({ preventScroll: true });
            }
        });
    }

    rememberDialogOpener() {
        const focused = this.viewerRoot.ownerDocument.activeElement;
        this.dialogOpener = this.viewerRoot.contains(focused) ? focused : null;
    }

    async restoreDialogOpener(fallbackSelector) {
        const opener = this.dialogOpener;
        this.dialogOpener = null;
        await new Promise(resolve => this.window.requestAnimationFrame(resolve));
        if (this.disposed) return;
        const target = opener?.isConnected ? opener : this.viewerRoot.querySelector(fallbackSelector);
        target?.focus({ preventScroll: true });
    }

    scrollToTop() {
        this.scrollRoot?.scrollTo({ top: 0, behavior: "instant" });
    }

    queueViewport(width, height) {
        if (this.disposed || !Number.isFinite(width) || !Number.isFinite(height)) {
            return;
        }

        this.pendingViewport = { width, height };
        if (this.viewportNotificationTask) {
            return;
        }

        const task = Promise.resolve().then(async () => {
            while (!this.disposed && this.pendingViewport) {
                const measurement = this.pendingViewport;
                this.pendingViewport = null;
                await this.dotNetReference?.invokeMethodAsync(
                    "OnViewportChanged", measurement.width, measurement.height);
            }
        }).catch(() => {}).finally(() => {
            this.pendingCallbacks.delete(task);
            this.viewportNotificationTask = null;
            if (!this.disposed && this.pendingViewport) {
                const measurement = this.pendingViewport;
                this.queueViewport(measurement.width, measurement.height);
            }
        });

        this.viewportNotificationTask = task;
        this.pendingCallbacks.add(task);
    }

    observeActiveHeading(headingDescriptors, currentAnchorId, version) {
        if (this.disposed) {
            return;
        }

        this.disposeActiveHeadingTracker();

        const tracker = createActiveHeadingTracker(this, headingDescriptors, currentAnchorId, version);
        if (!tracker) {
            return;
        }

        this.activeHeadingTracker = tracker;
        tracker.sync(true);
        tracker.scrollRoot.addEventListener("scroll", tracker.handleScroll, { passive: true });
        this.window.addEventListener("resize", tracker.handleResize);
    }

    revealDocumentHeading(groupKey, documentRelativePath, culture) {
        if (this.disposed || !this.viewerRoot?.isConnected) {
            return false;
        }

        const content = this.viewerRoot.querySelector("[data-markdown-content-root='true']");
        if (!content || content.dataset.markdownGroup !== groupKey
            || content.dataset.markdownDocument !== documentRelativePath
            || (content.dataset.markdownCulture ?? "").toLowerCase() !== (culture ?? "").toLowerCase()) {
            return false;
        }

        const heading = content.querySelector("[data-markdown-document-heading='true']");
        const scrollRoot = this.scrollRoot;
        if (!heading || !scrollRoot) {
            return false;
        }

        heading.focus({ preventScroll: true });
        scrollRoot.scrollTo({ top: 0, behavior: "auto" });
        return true;
    }

    disposeActiveHeadingTracker() {
        const tracker = this.activeHeadingTracker;
        if (!tracker) {
            return;
        }

        for (const control of tracker.controls) control.remove();
        tracker.scrollRoot.removeEventListener("scroll", tracker.handleScroll);
        this.window.removeEventListener("resize", tracker.handleResize);

        if (tracker.animationFrameId !== null) {
            this.window.cancelAnimationFrame(tracker.animationFrameId);
        }

        this.activeHeadingTracker = null;
    }

    clearSearchHit() {
        const searchHit = this.activeSearchHit;
        if (!searchHit?.parentNode) {
            this.activeSearchHit = null;
            return;
        }

        const parent = searchHit.parentNode;
        while (searchHit.firstChild) {
            parent.insertBefore(searchHit.firstChild, searchHit);
        }

        parent.removeChild(searchHit);
        parent.normalize();
        this.activeSearchHit = null;
    }

    highlightSearchHit(anchorId, headingLevel, matchedText, prefixContext, suffixContext) {
        if (this.disposed) {
            return false;
        }

        this.clearSearchHit();

        if (!matchedText) {
            return false;
        }

        const scrollRoot = this.scrollRoot;
        const contentRoot = this.viewerRoot.querySelector("[data-markdown-content-root='true']");
        if (!scrollRoot || !contentRoot) {
            return false;
        }

        const documentHeading = contentRoot.querySelector("[data-markdown-document-heading='true']");
        const markdownBody = contentRoot.querySelector("[data-markdown-body='true']");
        const searchableRoots = [documentHeading, markdownBody].filter(Boolean);
        const textMap = buildNormalizedTextMap(contentRoot, searchableRoots);
        if (!textMap.text) {
            return false;
        }

        const searchWindow = resolveSearchWindow(contentRoot, textMap, anchorId, headingLevel);
        const match = locateSearchMatch(
            textMap.text,
            searchWindow,
            matchedText,
            prefixContext ?? "",
            suffixContext ?? "");

        if (!match) {
            return false;
        }

        const mark = wrapMatchRange(textMap, match.start, match.end);
        if (!mark) {
            return false;
        }

        this.activeSearchHit = mark;
        mark.tabIndex = -1;
        mark.focus({ preventScroll: true });
        scrollElementIntoView(scrollRoot, mark);
        return true;
    }

    notifyActiveHeadingChanged(anchorId, version) {
        const callbackReference = this.dotNetReference;
        if (this.disposed || !callbackReference) {
            return;
        }

        const callback = callbackReference.invokeMethodAsync("OnHashChangedAsync", anchorId, version);
        this.pendingCallbacks.add(callback);
        callback
            .catch(() => {
            })
            .finally(() => this.pendingCallbacks.delete(callback));
    }

    shutdown() {
        if (this.shutdownPromise) {
            return this.shutdownPromise;
        }

        this.disposed = true;
        this.removalObserver.disconnect();
        this.viewportObserver.disconnect();
        this.listeners.abort();
        this.pendingViewport = null;
        this.disposeActiveHeadingTracker();
        this.dotNetReference = null;
        this.activeSearchHit = null;
        this.viewerRoot = null;
        this.scrollRoot = null;
        this.workspaceSize = null;
        this.activePane = null;
        this.dialogOpener = null;
        this.shutdownPromise = Promise.allSettled(Array.from(this.pendingCallbacks));
        return this.shutdownPromise;
    }
}

function createActiveHeadingTracker(session, headingDescriptors, currentAnchorId, version) {
    if (!Array.isArray(headingDescriptors) || headingDescriptors.length === 0) {
        return null;
    }

    const scrollRoot = session.scrollRoot;
    const markdownBody = session.viewerRoot.querySelector("[data-markdown-body='true']");
    if (!scrollRoot || !markdownBody) {
        return null;
    }

    const headings = headingDescriptors
        .map(descriptor => {
            const element = resolveHeadingElement(markdownBody, descriptor.id);
            if (!element) {
                return null;
            }

            return {
                anchorId: descriptor.explicitId ?? descriptor.id,
                explicitId: descriptor.explicitId,
                level: descriptor.level,
                element
            };
        })
        .filter(Boolean);

    if (headings.length === 0) {
        return null;
    }

    const content = markdownBody.closest("[data-markdown-content-root]");
    const controls = [];
    for (const heading of headings) {
        if (heading.explicitId && heading.explicitId !== heading.element.id
            && !resolveHeadingElement(markdownBody, heading.explicitId)) {
            const alias = content.ownerDocument.createElement("span");
            alias.id = heading.explicitId;
            alias.dataset.markdownHeadingAlias = "true";
            heading.element.prepend(alias);
            controls.push(alias);
        }
        if (!content?.dataset.markdownDocumentUrl) continue;

        const button = content.ownerDocument.createElement("button");
        button.type = "button";
        button.className = "doc-copy-anchor";
        button.dataset.anchorId = heading.anchorId;
        button.dataset.markdownSearchIgnore = "true";
        button.title = content.dataset.markdownCopyLabel;
        button.setAttribute("aria-label", content.dataset.markdownCopyLabel + " · " + heading.element.textContent.trim());
        button.textContent = "#";
        heading.element.append(button);
        controls.push(button);
    }

    const tracker = {
        animationFrameId: null,
        currentAnchorId: null,
        revealedHeading: null,
        headings,
        content,
        controls,
        session,
        scrollRoot,
        version,
        handleResize: () => scheduleSync(tracker, false),
        handleScroll: () => scheduleSync(tracker, false),
        sync: alignCurrentAnchor => syncActiveHeading(tracker, alignCurrentAnchor)
    };

    tracker.currentAnchorId = normalizeAnchorId(currentAnchorId);
    return tracker;
}

function scheduleSync(tracker, alignCurrentAnchor) {
    if (tracker.animationFrameId !== null || tracker.session.disposed) {
        return;
    }

    tracker.animationFrameId = tracker.session.window.requestAnimationFrame(() => {
        tracker.animationFrameId = null;
        tracker.sync(alignCurrentAnchor);
    });
}

function syncActiveHeading(tracker, alignCurrentAnchor) {
    if (tracker.session.disposed) {
        return;
    }

    const activeHeading = resolveActiveHeading(tracker, alignCurrentAnchor);
    const nextAnchorId = activeHeading?.anchorId ?? null;
    updateReadingProgress(tracker);

    if (!nextAnchorId || nextAnchorId === tracker.currentAnchorId) {
        return;
    }

    tracker.currentAnchorId = nextAnchorId;
    tracker.session.notifyActiveHeadingChanged(nextAnchorId, tracker.version);
}

function resolveActiveHeading(tracker, alignCurrentAnchor) {
    const top = viewportTop(tracker.scrollRoot);
    const toolbar = tracker.session.viewerRoot.querySelector(".doc-reader-toolbar");
    const inset = (toolbar?.offsetHeight ?? 0) + 14;
    const activationLine = top + inset + 16;

    if (alignCurrentAnchor) {
        const currentHeading = tracker.headings.find(heading => heading.anchorId === tracker.currentAnchorId);
        if (currentHeading) {
            scrollHeadingIntoView(tracker.scrollRoot, currentHeading.element, inset);
            tracker.revealedHeading = {
                heading: currentHeading,
                scrollTop: tracker.scrollRoot.scrollTop,
                atEnd: isAtScrollEnd(tracker.scrollRoot)
            };
            return currentHeading;
        }
    }

    if (tracker.revealedHeading) {
        const { heading, scrollTop, atEnd } = tracker.revealedHeading;
        // A heading near the end can be visible without reaching the activation line.
        if (Math.abs(tracker.scrollRoot.scrollTop - scrollTop) <= 1
            || (atEnd && isAtScrollEnd(tracker.scrollRoot))) {
            return heading;
        }

        tracker.revealedHeading = null;
    }

    const outline = tracker.headings.filter(heading => heading.level <= 3);
    let activeHeading = outline[0];

    for (const heading of outline) {
        const rect = heading.element.getBoundingClientRect();
        if (rect.bottom <= top) {
            activeHeading = heading;
            continue;
        }

        if (rect.top <= activationLine) {
            activeHeading = heading;
            continue;
        }

        break;
    }

    return activeHeading;
}

function isAtScrollEnd(scrollRoot) {
    return scrollRoot.scrollHeight - scrollRoot.clientHeight - scrollRoot.scrollTop <= 1;
}

function scrollHeadingIntoView(scrollRoot, headingElement, inset) {
    const headingRect = headingElement.getBoundingClientRect();
    const targetTop = scrollRoot.scrollTop + headingRect.top - viewportTop(scrollRoot) - inset;

    scrollRoot.scrollTo({
        top: Math.max(targetTop, 0),
        behavior: "auto"
    });
}

function scrollElementIntoView(scrollRoot, element) {
    const elementRect = element.getBoundingClientRect();
    const targetTop = scrollRoot.scrollTop + elementRect.top - viewportTop(scrollRoot) - Math.max(96, scrollRoot.clientHeight * 0.2);

    scrollRoot.scrollTo({
        top: Math.max(targetTop, 0),
        behavior: "smooth"
    });
}

function viewportTop(root) {
    return root === root.ownerDocument.scrollingElement ? 0 : root.getBoundingClientRect().top;
}

function updateReadingProgress(tracker) {
    if (!tracker.content?.isConnected) return;
    const reader = tracker.session.viewerRoot;
    const progress = reader.querySelector("[data-markdown-progress]");
    const output = reader.querySelector("[data-markdown-progress-label]");
    if (!progress || !output) return;

    const root = tracker.scrollRoot;
    const distance = Math.max(1, root.scrollHeight - root.clientHeight);
    const value = Math.round(Math.max(0, Math.min(1, root.scrollTop / distance)) * 100);
    const text = value + "%";
    if (progress.value !== value) progress.value = value;
    if (output.textContent !== text) output.textContent = text;
}

function normalizeAnchorId(anchorId) {
    if (!anchorId) {
        return null;
    }

    const normalized = anchorId.startsWith("#")
        ? anchorId.slice(1)
        : anchorId;

    return normalized || null;
}

function resolveHeadingElement(markdownBody, anchorId) {
    const candidates = [
        anchorId,
        decodeAnchorId(anchorId)
    ].filter(Boolean);

    for (const candidate of candidates) {
        const element = markdownBody.querySelector(`#${CSS.escape(candidate)}`);
        if (element) {
            return element.dataset.markdownHeadingAlias ? element.parentElement : element;
        }
    }

    return null;
}

function buildNormalizedTextMap(root, searchableRoots) {
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT, {
        acceptNode(node) {
            if (!node.textContent || !searchableRoots.some(element => element.contains(node))) {
                return NodeFilter.FILTER_REJECT;
            }

            const parentElement = node.parentElement;
            if (!parentElement || parentElement.closest('[data-markdown-search-ignore="true"]')) {
                return NodeFilter.FILTER_REJECT;
            }

            const tagName = parentElement.tagName;
            if (tagName === "SCRIPT" || tagName === "STYLE") {
                return NodeFilter.FILTER_REJECT;
            }

            return NodeFilter.FILTER_ACCEPT;
        }
    });

    const indexMap = [];
    let text = "";
    let previousWasWhitespace = true;
    let previousRoot = null;

    while (walker.nextNode()) {
        const node = walker.currentNode;
        const value = node.textContent ?? "";
        const currentRoot = searchableRoots.find(element => element.contains(node));

        // The title and authored body are separate text regions. Their intervening
        // breadcrumbs, summary, and inspector are deliberately outside the search map.
        if (previousRoot && currentRoot !== previousRoot && !previousWasWhitespace) {
            text += " ";
            indexMap.push({ node, offset: 0 });
            previousWasWhitespace = true;
        }
        previousRoot = currentRoot;

        for (let index = 0; index < value.length; index++) {
            const character = value[index];
            if (/\s/.test(character)) {
                if (!previousWasWhitespace) {
                    text += " ";
                    indexMap.push({ node, offset: index });
                    previousWasWhitespace = true;
                }

                continue;
            }

            text += character;
            indexMap.push({ node, offset: index });
            previousWasWhitespace = false;
        }
    }

    let trimStart = 0;
    while (trimStart < text.length && text[trimStart] === " ") {
        trimStart++;
    }

    let trimEnd = text.length;
    while (trimEnd > trimStart && text[trimEnd - 1] === " ") {
        trimEnd--;
    }

    return {
        text: text.slice(trimStart, trimEnd),
        indexMap: indexMap.slice(trimStart, trimEnd)
    };
}

function resolveSearchWindow(contentRoot, textMap, anchorId, headingLevel) {
    const windowRange = {
        start: 0,
        end: textMap.text.length
    };

    if (!anchorId) {
        return windowRange;
    }

    const anchorElement = resolveHeadingElement(contentRoot, anchorId);
    if (!anchorElement) {
        return windowRange;
    }

    const startIndex = findFirstIndexForElement(textMap, anchorElement);
    if (startIndex !== null) {
        windowRange.start = startIndex;
    }

    const boundaryHeading = findBoundaryHeading(contentRoot, anchorElement, headingLevel);
    if (!boundaryHeading) {
        return windowRange;
    }

    const endIndex = findFirstIndexForElement(textMap, boundaryHeading);
    if (endIndex !== null && endIndex > windowRange.start) {
        windowRange.end = endIndex;
    }

    return windowRange;
}

function findBoundaryHeading(contentRoot, anchorElement, headingLevel) {
    const headings = Array.from(contentRoot.querySelectorAll("h1, h2, h3, h4, h5, h6"));
    const anchorIndex = headings.indexOf(anchorElement);
    if (anchorIndex < 0) {
        return null;
    }

    const normalizedHeadingLevel = typeof headingLevel === "number"
        ? headingLevel
        : parseHeadingLevel(anchorElement);

    for (let index = anchorIndex + 1; index < headings.length; index++) {
        const candidate = headings[index];
        if (parseHeadingLevel(candidate) <= normalizedHeadingLevel) {
            return candidate;
        }
    }

    return null;
}

function parseHeadingLevel(element) {
    const match = /^H([1-6])$/i.exec(element.tagName);
    return match ? Number.parseInt(match[1], 10) : 6;
}

function findFirstIndexForElement(textMap, element) {
    for (let index = 0; index < textMap.indexMap.length; index++) {
        if (element.contains(textMap.indexMap[index].node)) {
            return index;
        }
    }

    return null;
}

function locateSearchMatch(text, searchWindow, matchedText, prefixContext, suffixContext) {
    const occurrences = findOccurrences(text, matchedText, searchWindow.start, searchWindow.end);
    if (occurrences.length === 0) {
        return null;
    }

    let best = null;

    for (const start of occurrences) {
        const end = start + matchedText.length;
        let score = 0;

        if (prefixContext) {
            const actualPrefix = text.slice(Math.max(searchWindow.start, start - prefixContext.length), start);
            score += actualPrefix.endsWith(prefixContext)
                ? 1000
                : commonSuffixLength(actualPrefix, prefixContext) * 12;
        }

        if (suffixContext) {
            const actualSuffix = text.slice(end, Math.min(searchWindow.end, end + suffixContext.length));
            score += actualSuffix.startsWith(suffixContext)
                ? 1000
                : commonPrefixLength(actualSuffix, suffixContext) * 12;
        }

        score -= Math.abs(start - searchWindow.start) * 0.05;

        if (!best || score > best.score) {
            best = { start, end, score };
        }
    }

    return best;
}

function findOccurrences(text, value, start, end) {
    if (!text || !value || end <= start) {
        return [];
    }

    const matches = [];
    let fromIndex = start;

    while (fromIndex < end) {
        const index = indexOfIgnoreCase(text, value, fromIndex);
        if (index < 0 || index + value.length > end) {
            break;
        }

        matches.push(index);
        fromIndex = index + Math.max(value.length, 1);
    }

    return matches;
}

function indexOfIgnoreCase(text, value, startIndex) {
    return text.toLocaleLowerCase().indexOf(value.toLocaleLowerCase(), startIndex);
}

function commonPrefixLength(left, right) {
    const maxLength = Math.min(left.length, right.length);

    for (let index = 0; index < maxLength; index++) {
        if (left[index] !== right[index]) {
            return index;
        }
    }

    return maxLength;
}

function commonSuffixLength(left, right) {
    const maxLength = Math.min(left.length, right.length);

    for (let offset = 0; offset < maxLength; offset++) {
        if (left[left.length - offset - 1] !== right[right.length - offset - 1]) {
            return offset;
        }
    }

    return maxLength;
}

function wrapMatchRange(textMap, start, end) {
    const startMap = textMap.indexMap[start];
    const endMap = textMap.indexMap[end - 1];

    if (!startMap || !endMap) {
        return null;
    }

    const range = document.createRange();
    range.setStart(startMap.node, startMap.offset);
    range.setEnd(endMap.node, endMap.offset + 1);

    const mark = document.createElement("mark");
    mark.setAttribute("data-markdown-search-hit", "true");
    mark.className = "mo-markdown-search-hit";

    try {
        range.surroundContents(mark);
    }
    catch {
        const fragment = range.extractContents();
        mark.appendChild(fragment);
        range.insertNode(mark);
    }

    return mark;
}

function decodeAnchorId(anchorId) {
    try {
        return decodeURIComponent(anchorId);
    }
    catch {
        return anchorId;
    }
}
