import { focusFirstNavigation } from "./navbar-layout.js";

const navigationMenus = new Set();
const POINTER_LEAVE_GRACE_MS = 180;

function isVisible(element) {
    return element?.getClientRects().length && getComputedStyle(element).visibility === "visible";
}

// The server renders an authorized branch on demand. Keep placement, transient pointer motion
// and keyboard focus local while that render is pending.
export function createNavigationPopoverObserver(
    trigger, popupId, enabled, renderedOpen, hoverOpening, focusFirst, restoreFocus, version, dotNetRef) {
    const listeners = new AbortController();
    const { signal } = listeners;
    const navigationRow = trigger.closest(".navbar-nav") ?? trigger.parentElement;
    const finePointer = matchMedia("(hover: hover) and (pointer: fine)");
    const pending = new Set();
    const popup = () => document.getElementById(popupId);
    const contains = target => target instanceof Node && (trigger.contains(target) || popup()?.contains(target));
    const size = new ResizeObserver(place);
    let initialized = false;
    let hoverEnabled = false;
    let openedByHover = false;
    let open = false;
    let suppressed = false;
    let pointerVersion = 0;
    let closeTimer;

    function place() {
        const surface = popup();
        if (!open || !surface?.matches(":popover-open")) return;
        if (!isVisible(trigger)) {
            close();
            return;
        }

        const bounds = trigger.getBoundingClientRect();
        const width = surface.offsetWidth;
        const desired = surface.dataset.align === "end" ? bounds.right - width : bounds.left + (bounds.width - width) / 2;
        const maxLeft = document.documentElement.clientWidth - width - 10;
        surface.style.left = Math.max(10, Math.min(maxLeft, desired)) + "px";
        surface.style.top = bounds.bottom + 8 + "px";
    }

    function notify(value) {
        const request = dotNetRef.invokeMethodAsync("UpdatePointerNavigationAsync", value, ++pointerVersion)
            .catch(() => {
                // An already dispatched message can be rejected when the circuit retires.
            }).finally(() => pending.delete(request));
        pending.add(request);
    }

    function close() {
        clearTimeout(closeTimer);
        if (!open) return;
        open = false;
        size.disconnect();
        const surface = popup();
        if (surface?.matches(":popover-open")) surface.hidePopover();
        notify(false);
    }

    function closeNeighbors() {
        for (const menu of navigationMenus) {
            if (menu !== controller && menu.navigationRow === navigationRow) menu.close();
        }
    }

    function hover() {
        return trigger.matches(":hover") || popup()?.matches(":hover");
    }

    function scheduleClose() {
        clearTimeout(closeTimer);
        if (!open || !openedByHover) return;
        closeTimer = setTimeout(() => {
            if (!hover() && !popup()?.contains(document.activeElement)) close();
        }, POINTER_LEAVE_GRACE_MS);
    }

    function openOnHover() {
        clearTimeout(closeTimer);
        if (!hoverEnabled || suppressed || open || !finePointer.matches) return;
        closeNeighbors();
        open = true;
        openedByHover = true;
        notify(true);
    }

    trigger.addEventListener("pointerenter", event => {
        if (event.pointerType === "mouse") openOnHover();
    }, { signal });
    trigger.addEventListener("pointerleave", () => {
        suppressed = false;
        scheduleClose();
    }, { signal });
    trigger.addEventListener("keydown", event => {
        if (event.key !== "ArrowDown" || event.isComposing || event.repeat) return;
        event.preventDefault();
        if (open && !openedByHover && popup()) focusFirstNavigation(popup());
        else trigger.click();
    }, { signal });

    function closeOutside(event) {
        if (open && !contains(event.target)) close();
    }

    document.addEventListener("pointerdown", closeOutside, { capture: true, signal });
    document.addEventListener("focusin", closeOutside, { signal });
    document.addEventListener("keydown", event => {
        if (!open || event.key !== "Escape" || event.defaultPrevented || event.isComposing) return;
        const restore = contains(event.target);
        if (restore) event.preventDefault();
        suppressed = trigger.matches(":hover");
        close();
        if (restore && isVisible(trigger)) trigger.focus({ preventScroll: true });
    }, { signal });
    window.addEventListener("resize", place, { signal });

    const controller = {
        navigationRow,
        close,
        synchronize(enabled, renderedOpen, hoverOpening, focusFirst, restoreFocus, acknowledgedVersion) {
            if (signal.aborted) return;
            hoverEnabled = enabled;
            if (!initialized) {
                initialized = true;
                // The first hover can precede the observer on a slow interactive connection.
                if (!renderedOpen && trigger.matches(":hover")) openOnHover();
            }
            if (acknowledgedVersion < pointerVersion && !focusFirst && !restoreFocus) return;
            clearTimeout(closeTimer);
            open = renderedOpen;
            openedByHover = hoverOpening;
            if (!open) {
                size.disconnect();
                if (restoreFocus && isVisible(trigger)) {
                    suppressed = trigger.matches(":hover");
                    trigger.focus({ preventScroll: true });
                }
                return;
            }

            const surface = popup();
            if (!surface || !isVisible(trigger)) {
                close();
                return;
            }

            closeNeighbors();
            if (!surface.matches(":popover-open")) {
                surface.showPopover();
                surface.addEventListener("pointerleave", scheduleClose);
                size.observe(surface);
                size.observe(trigger);
            }
            place();
            if (focusFirst) focusFirstNavigation(surface);
            if (openedByHover && !hover()) scheduleClose();
        },
        async dispose() {
            listeners.abort();
            clearTimeout(closeTimer);
            size.disconnect();
            navigationMenus.delete(controller);
            await Promise.allSettled(pending);
        }
    };
    navigationMenus.add(controller);
    controller.synchronize(enabled, renderedOpen, hoverOpening, focusFirst, restoreFocus, version);
    return controller;
}
