function getGapWidth(element) {
    const styles = window.getComputedStyle(element);
    const gapValue = styles.columnGap !== "normal" ? styles.columnGap : styles.gap;
    const parsedGap = Number.parseFloat(gapValue);
    return Number.isFinite(parsedGap) ? parsedGap : 0;
}

function measureCategoryWidths(measurementRail) {
    const categoryWidths = Array.from(
        measurementRail.querySelectorAll("[data-nav-measure='category']"),
        (element) => element.getBoundingClientRect().width);

    const moreButton = measurementRail.querySelector("[data-nav-measure='more']");
    const moreWidth = moreButton?.getBoundingClientRect().width ?? 0;

    return { categoryWidths, moreWidth };
}

function calculateVisibleCategoryCount(desktopNav, measurementRail, maxVisibleCategories, safetyMarginPx) {
    const availableWidth = desktopNav.getBoundingClientRect().width - safetyMarginPx;

    if (availableWidth <= 0) {
        return 0;
    }

    const { categoryWidths, moreWidth } = measureCategoryWidths(measurementRail);
    const totalCategories = categoryWidths.length;
    const maxVisibleCount = Math.min(maxVisibleCategories, totalCategories);
    const gapWidth = getGapWidth(desktopNav);

    for (let visibleCount = maxVisibleCount; visibleCount >= 0; visibleCount -= 1) {
        const needsMoreButton = totalCategories > visibleCount;
        const visibleCategoryWidth = categoryWidths
            .slice(0, visibleCount)
            .reduce((sum, width) => sum + width, 0);

        const renderedItemCount = visibleCount + (needsMoreButton ? 1 : 0);
        const renderedGapWidth = Math.max(0, renderedItemCount - 1) * gapWidth;
        const requiredWidth = visibleCategoryWidth
            + (needsMoreButton ? moreWidth : 0)
            + renderedGapWidth;

        if (requiredWidth <= availableWidth) {
            return visibleCount;
        }
    }

    return 0;
}

export function focusFirstNavigation(root) {
    const target = Array.from(root.querySelectorAll('a[href],button:not(:disabled)'))
        .find(element => element.getClientRects().length && getComputedStyle(element).visibility === 'visible');
    target?.focus({ preventScroll: true });
}

export function createNavBarLayoutObserver(
    desktopNav,
    measurementRail,
    maxVisibleCategories,
    safetyMarginPx,
    dotNetRef) {
    let disposed = false;
    let frameId = 0;
    let lastVisibleCount = Number(desktopNav.dataset.visibleCount);
    let lastMobile = false;
    const mobileViewport = window.matchMedia("(max-width: 929px)");
    const pendingNotifications = new Set();

    const notify = (method, ...args) => {
        const notification = dotNetRef.invokeMethodAsync(method, ...args).catch(() => {
            // A disconnected circuit can reject a callback already queued before observer disposal.
        }).finally(() => {
            pendingNotifications.delete(notification);
        });
        pendingNotifications.add(notification);
    };

    const notifyVisibleCount = () => {
        if (disposed) {
            return;
        }

        const visibleCount = calculateVisibleCategoryCount(
            desktopNav,
            measurementRail,
            maxVisibleCategories,
            safetyMarginPx);

        const isMobile = mobileViewport.matches;
        if (visibleCount === lastVisibleCount && isMobile === lastMobile) {
            return;
        }

        lastVisibleCount = visibleCount;
        lastMobile = isMobile;
        notify("UpdateVisibleCategoryCountAsync", visibleCount, isMobile);
    };

    const handleFocusIn = (event) => {
        if (disposed || mobileViewport.matches || !(event.target instanceof Element)) {
            return;
        }

        const layout = desktopNav.closest(".mo-layout");
        const context = layout?.querySelector(".mo-context-navigation");
        if (!context || context.getClientRects().length === 0) {
            return;
        }

        const styles = window.getComputedStyle(context);
        if (styles.display === "none" || styles.visibility === "hidden") {
            return;
        }

        const sidebar = layout.querySelector(".mo-sidebar");
        if (!context.contains(event.target) && !sidebar?.contains(event.target)) {
            notify("CloseContextNavigationOnFocusExitAsync");
        }
    };

    const scheduleMeasurement = () => {
        if (disposed) {
            return;
        }

        if (frameId !== 0) {
            window.cancelAnimationFrame(frameId);
        }

        frameId = window.requestAnimationFrame(() => {
            frameId = 0;
            notifyVisibleCount();
        });
    };

    const resizeObserver = new ResizeObserver(() => {
        scheduleMeasurement();
    });

    resizeObserver.observe(desktopNav);
    resizeObserver.observe(measurementRail);
    window.addEventListener("resize", scheduleMeasurement);
    window.addEventListener("focusin", handleFocusIn);

    // Report the initial viewport in the connection turn. A hidden desktop rail usually
    // matches the rendered count and needs no round trip at all.
    notifyVisibleCount();

    return {
        focusFirst: focusFirstNavigation,
        async dispose() {
            if (disposed) {
                return;
            }

            disposed = true;

            if (frameId !== 0) {
                window.cancelAnimationFrame(frameId);
                frameId = 0;
            }

            resizeObserver.disconnect();
            window.removeEventListener("resize", scheduleMeasurement);
            window.removeEventListener("focusin", handleFocusIn);
            await Promise.allSettled(Array.from(pendingNotifications));
        }
    };
}
