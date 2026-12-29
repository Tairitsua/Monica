export function createTerminalScroller(element, receiver) {
    let disposed = false;
    let following = true;
    let frame = null;
    let shutdownPromise = null;
    let callback = null;
    let pendingState = null;
    let publishedState = null;
    let scrollIntent = null;
    let scrollbarPointer = null;
    let touch = null;
    let lastScrollTop = element.scrollTop;
    let lines = null;
    let trail = null;
    let selectedTurn = null;
    let latestTurn = null;
    let focusOnReveal = false;
    let document = element.ownerDocument;
    let workspace = element.closest(".tm-stage");
    let page = workspace.closest(".tm-page");
    const wide = matchMedia("(min-width: 1160px)");

    const scoped = () => element.dataset.scoped === "true";
    const atEnd = () => element.scrollHeight - element.scrollTop - element.clientHeight <= 24;
    const publish = () => {
        if (disposed) return;
        const state = [!wide.matches, !following];
        if (publishedState?.every((value, index) => value === state[index])) {
            pendingState = null;
            return;
        }
        pendingState = state;
        pump();
    };
    const pump = () => {
        if (disposed || callback || !pendingState) return;
        const state = pendingState;
        pendingState = null;
        publishedState = state;
        callback = receiver.invokeMethodAsync("ReceiveStateAsync", ...state);
        callback.catch(error => {
            if (!disposed) console.error("Terminal workspace observation failed", error);
        }).finally(() => {
            callback = null;
            pump();
        });
    };
    const syncTrail = () => {
        const list = workspace.querySelector(".tx-scroll");
        const selected = list?.querySelector('[aria-pressed="true"]');
        const latest = list?.lastElementChild;
        if (trail === list && selectedTurn === selected && latestTurn === latest) return;
        trail = list;
        selectedTurn = selected;
        latestTurn = latest;
        if (!list) return;
        if (!selected) list.scrollTop = list.scrollHeight;
        else if (selected.offsetTop < list.scrollTop) list.scrollTop = selected.offsetTop;
        else if (selected.offsetTop + selected.offsetHeight > list.scrollTop + list.clientHeight)
            list.scrollTop = selected.offsetTop + selected.offsetHeight - list.clientHeight;
    };
    const update = (revealLatest = false, scopeChanged = false) => {
        if (disposed) return false;
        const content = element.querySelector(".tm-lines");
        if (content !== lines) {
            if (lines) resize.unobserve(lines);
            lines = content;
            if (lines) resize.observe(lines);
        }
        if (revealLatest || scopeChanged) {
            following = true;
            scrollIntent = null;
            scrollbarPointer = null;
            focusOnReveal = revealLatest;
            if (scopeChanged) {
                element.scrollLeft = 0;
                if (scoped()) element.scrollTop = 0;
            }
        }
        if (frame !== null) cancelAnimationFrame(frame);
        frame = requestAnimationFrame(() => {
            frame = null;
            if (disposed || !element?.isConnected) return;
            if (following && !scoped()) element.scrollTop = element.scrollHeight;
            syncTrail();
            if (focusOnReveal) element.focus({ preventScroll: true });
            focusOnReveal = false;
            publish();
        });
        return !following;
    };
    const onScroll = () => {
        if (disposed || scoped()) return;
        // Layout, anchoring, and our own writes do not change the user's follow choice.
        if (scrollbarPointer === null && scrollIntent === "toward-latest" &&
            element.scrollTop > lastScrollTop && atEnd()) {
            following = true;
            scrollIntent = null;
            update();
        }
        lastScrollTop = element.scrollTop;
        publish();
    };
    const beginScroll = direction => {
        if (disposed || scoped() || scrollbarPointer !== null) return;
        lastScrollTop = element.scrollTop;
        if (direction < 0) {
            scrollIntent = null;
            if (element.scrollHeight > element.clientHeight) following = false;
        } else if (direction > 0) {
            if (atEnd()) {
                following = true;
                scrollIntent = null;
                update();
            } else {
                scrollIntent = "toward-latest";
            }
        }
        publish();
    };
    const onWheel = event => {
        if (!event.defaultPrevented && !event.ctrlKey) beginScroll(event.deltaY);
    };
    const onKeyDown = event => {
        if (event.target !== element || event.defaultPrevented || event.altKey || event.metaKey || event.ctrlKey) return;
        if (["ArrowUp", "PageUp", "Home"].includes(event.key) || event.key === " " && event.shiftKey) {
            beginScroll(-1);
        } else if (["ArrowDown", "PageDown", "End"].includes(event.key) || event.key === " ") {
            beginScroll(1);
        }
    };
    const onTouchStart = event => {
        const point = event.targetTouches[0];
        touch = point ? { id: point.identifier, y: point.clientY } : null;
    };
    const onTouchMove = event => {
        const point = touch && [...event.changedTouches].find(point => point.identifier === touch.id);
        if (!point) return;
        if (!event.defaultPrevented) beginScroll(touch.y - point.clientY);
        touch.y = point.clientY;
    };
    const onTouchEnd = event => {
        if (touch && [...event.changedTouches].some(point => point.identifier === touch.id)) touch = null;
    };
    const onPointerDown = event => {
        if (disposed || scoped() || event.button !== 0 || event.pointerType !== "mouse" ||
            element.scrollHeight <= element.clientHeight) return;
        const bounds = element.getBoundingClientRect();
        const style = getComputedStyle(element);
        const innerLeft = bounds.left + parseFloat(style.borderLeftWidth);
        const innerRight = bounds.right - parseFloat(style.borderRightWidth);
        const viewportLeft = bounds.left + element.clientLeft;
        const viewportRight = viewportLeft + element.clientWidth;
        // The native vertical gutter can sit on either side of the local viewport.
        if (event.clientX >= innerLeft && event.clientX < innerRight &&
            (event.clientX < viewportLeft || event.clientX >= viewportRight)) {
            scrollbarPointer = event.pointerId;
            scrollIntent = null;
            following = false;
            publish();
        }
    };
    const onPointerEnd = event => {
        if (disposed || event.pointerId !== scrollbarPointer) return;
        scrollbarPointer = null;
        following = atEnd();
        if (following) update();
        publish();
    };
    const onScrollEnd = () => { scrollIntent = null; };
    const onWorkbenchKeyDown = event => {
        const target = event.target.closest("[data-terminal-keys]");
        if (!target || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
        if (event.isComposing || event.keyCode === 229) {
            if (target.dataset.terminalKeys === "draft") event.stopPropagation();
            return;
        }
        const keys = target.dataset.terminalKeys === "draft"
            ? ["Enter", "ArrowUp", "ArrowDown"]
            : ["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown", "Home", "End"];
        if (!keys.includes(event.key)) return;
        event.preventDefault();
        if (target.dataset.terminalKeys !== "trail") return;
        const buttons = [...target.querySelectorAll("button:not(:disabled)")];
        const at = buttons.indexOf(event.target);
        if (at < 0) return;
        const delta = ["ArrowUp", "ArrowLeft"].includes(event.key) ? -1 : 1;
        const next = event.key === "Home" ? 0 : event.key === "End" ? buttons.length - 1 :
            (at + delta + buttons.length) % buttons.length;
        buttons[next].focus();
    };
    const stopWatchingDraft = watchTerminalDraft(page);
    page.addEventListener("keydown", onWorkbenchKeyDown);
    wide.addEventListener("change", publish);
    element.addEventListener("scroll", onScroll, { passive: true });
    element.addEventListener("scrollend", onScrollEnd, { passive: true });
    element.addEventListener("wheel", onWheel, { passive: true });
    element.addEventListener("keydown", onKeyDown);
    element.addEventListener("touchstart", onTouchStart, { passive: true });
    element.addEventListener("touchmove", onTouchMove, { passive: true });
    element.addEventListener("touchend", onTouchEnd, { passive: true });
    element.addEventListener("touchcancel", onTouchEnd, { passive: true });
    element.addEventListener("pointerdown", onPointerDown);
    document.addEventListener("pointerup", onPointerEnd);
    document.addEventListener("pointercancel", onPointerEnd);
    const resize = new ResizeObserver(() => update());
    resize.observe(workspace);
    resize.observe(element);
    const shutdown = () => {
        if (shutdownPromise) return shutdownPromise;
        disposed = true;
        removal.disconnect();
        resize.disconnect();
        wide.removeEventListener("change", publish);
        stopWatchingDraft();
        page?.removeEventListener("keydown", onWorkbenchKeyDown);
        element?.removeEventListener("scroll", onScroll);
        element?.removeEventListener("scrollend", onScrollEnd);
        element?.removeEventListener("wheel", onWheel);
        element?.removeEventListener("keydown", onKeyDown);
        element?.removeEventListener("touchstart", onTouchStart);
        element?.removeEventListener("touchmove", onTouchMove);
        element?.removeEventListener("touchend", onTouchEnd);
        element?.removeEventListener("touchcancel", onTouchEnd);
        element?.removeEventListener("pointerdown", onPointerDown);
        document.removeEventListener("pointerup", onPointerEnd);
        document.removeEventListener("pointercancel", onPointerEnd);
        if (frame !== null) cancelAnimationFrame(frame);
        frame = null;
        pendingState = null;
        scrollIntent = null;
        scrollbarPointer = null;
        touch = null;
        shutdownPromise = (async () => {
            if (callback) await callback.catch(() => {});
            lines = trail = selectedTurn = latestTurn = null;
            element = null;
            workspace = null;
            receiver = null;
            page = null;
            document = null;
        })();
        return shutdownPromise;
    };
    const removal = new MutationObserver(() => {
        if (!element?.isConnected) void shutdown();
    });
    removal.observe(document.body, { childList: true, subtree: true });
    update();
    return { update, shutdown };
}

function watchTerminalDraft(page) {
    const selector = 'input[data-terminal-keys="draft"]';
    const edits = new WeakMap();

    const onInput = event => {
        const input = event.target;
        if (input instanceof HTMLInputElement && input.matches(selector)) edits.set(input, input.value);
    };

    const applyReplacement = input => {
        if (!input?.isConnected || !input.dataset.terminalDraftReplacement) return;
        const { expectedInput, value } = JSON.parse(input.dataset.terminalDraftReplacement);
        if (!edits.has(input))
            edits.set(input, input.value === input.dataset.terminalInitialText ? input.dataset.terminalInitialInput : input.value);
        const latestInput = edits.get(input);
        // Preserve edits already made in the browser while the server response was in transit.
        if (latestInput === expectedInput && input.value !== value) input.value = value;
    };

    applyReplacement(page.querySelector(selector));

    const observer = new MutationObserver(records => {
        for (const { target } of records) applyReplacement(target);
    });
    observer.observe(page, { subtree: true, attributeFilter: ["data-terminal-draft-replacement"] });
    page.addEventListener("input", onInput, true);
    return () => {
        observer.disconnect();
        page.removeEventListener("input", onInput, true);
    };
}
