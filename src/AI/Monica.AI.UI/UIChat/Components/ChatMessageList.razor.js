/**
 * Chat message list auto-scroll module
 */

const scrollThreshold = 80; // pixels from bottom to consider "at bottom"

/**
 * Initialize auto-scroll behavior for a message list element
 * @param {HTMLElement} element - The message list container element
 * @returns {Object} - Control object with dispose method
 */
export function initAutoScroll(element) {
    if (!element) return null;

    let shouldStickToBottom = isNearBottom();
    let mutationDebounceTimeout = null;
    let resizeFrame = null;
    let scrollFrame = null;
    let disposed = false;
    let shutdownPromise = null;

    function isNearBottom() {
        const { scrollTop, scrollHeight, clientHeight } = element;
        return scrollHeight - scrollTop - clientHeight <= scrollThreshold;
    }

    const scrollToBottom = (behavior = 'auto') => {
        if (disposed) {
            return;
        }

        shouldStickToBottom = true;
        element.scrollTo({
            top: element.scrollHeight,
            behavior
        });
    };

    const handleScroll = () => {
        shouldStickToBottom = isNearBottom();
    };

    const scheduleStickyScroll = () => {
        if (disposed || !shouldStickToBottom || element.dataset.followChat !== 'true') {
            return;
        }

        clearTimeout(mutationDebounceTimeout);
        mutationDebounceTimeout = setTimeout(() => {
            if (!shouldStickToBottom || element.dataset.followChat !== 'true') {
                return;
            }

            scrollFrame = requestAnimationFrame(() => {
                scrollFrame = null;
                scrollToBottom('auto');
            });
        }, 16);
    };

    // The Markdown command renderer supplies clickable spans without a native Tab stop.
    const commandLink = '.message-prose .mud-link:not([href])';
    const markCommandLinks = () => {
        for (const link of element.querySelectorAll(commandLink)) {
            if (link.hasAttribute('tabindex')) continue;
            link.tabIndex = 0;
            link.setAttribute('role', 'link');
            if (link.textContent.trim().toLowerCase().endsWith('.md')) link.setAttribute('data-chat-citation', '');
        }
    };
    const activateCommandLink = event => {
        if (event.key !== 'Enter' || !event.target.matches(commandLink)) return;
        event.preventDefault();
        event.target.click();
    };

    markCommandLinks();
    element.addEventListener('keydown', activateCommandLink);
    const observer = new MutationObserver(() => {
        markCommandLinks();
        scheduleStickyScroll();
    });
    const resizeObserver = new ResizeObserver(() => {
        if (resizeFrame !== null) {
            cancelAnimationFrame(resizeFrame);
        }

        resizeFrame = requestAnimationFrame(() => {
            resizeFrame = null;
            scheduleStickyScroll();
        });
    });

    element.addEventListener('scroll', handleScroll, { passive: true });
    observer.observe(element, {
        childList: true,
        subtree: true,
        attributes: true,
        characterData: true
    });
    resizeObserver.observe(element);

    const removalObserver = new MutationObserver(() => {
        if (!element.isConnected) {
            void shutdown();
        }
    });
    const observerRoot = element.ownerDocument?.body;
    if (observerRoot) {
        removalObserver.observe(observerRoot, { childList: true, subtree: true });
    }

    const shutdown = () => {
        if (shutdownPromise) {
            return shutdownPromise;
        }

        disposed = true;
        removalObserver.disconnect();
        element.removeEventListener('scroll', handleScroll);
        element.removeEventListener('keydown', activateCommandLink);
        observer.disconnect();
        resizeObserver.disconnect();
        if (resizeFrame !== null) {
            cancelAnimationFrame(resizeFrame);
            resizeFrame = null;
        }
        if (scrollFrame !== null) {
            cancelAnimationFrame(scrollFrame);
            scrollFrame = null;
        }
        clearTimeout(mutationDebounceTimeout);
        mutationDebounceTimeout = null;
        shutdownPromise = Promise.resolve();
        return shutdownPromise;
    };

    return {
        scrollToBottom: () => scrollToBottom('smooth'),
        dispose: shutdown,
        shutdown
    };
}

/**
 * Dispose the auto-scroll instance
 * @param {Object} instance - The instance returned by initAutoScroll
 */
export function disposeAutoScroll(instance) {
    if (instance && typeof instance.dispose === 'function') {
        instance.dispose();
    }
}

/**
 * Manually scroll to bottom
 * @param {Object} instance - The instance returned by initAutoScroll
 */
export function scrollToBottom(instance) {
    if (instance && typeof instance.scrollToBottom === 'function') {
        instance.scrollToBottom();
    }
}
