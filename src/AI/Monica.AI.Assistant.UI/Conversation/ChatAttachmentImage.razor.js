export function observeThumbnail(root, callback) {
    let stopped = false;
    let sourceUrl = null;
    let pending = Promise.resolve();
    const visible = new IntersectionObserver(entries => {
        if (stopped || !entries.some(entry => entry.isIntersecting)) return;
        visible.disconnect();
        pending = callback.invokeMethodAsync('LoadPreviewAsync').catch(() => {});
    }, { rootMargin: '160px' });
    const removal = new MutationObserver(() => { if (!root.isConnected) shutdown(); });
    visible.observe(root);
    removal.observe(document.body, { childList: true, subtree: true });
    function shutdown() {
        stopped = true;
        visible.disconnect();
        removal.disconnect();
        if (sourceUrl !== null) {
            URL.revokeObjectURL(sourceUrl);
            sourceUrl = null;
        }
        return pending;
    }
    async function createSource(stream, mediaType) {
        const data = await stream.arrayBuffer();
        if (stopped) return null;
        sourceUrl = URL.createObjectURL(new Blob([data], { type: mediaType }));
        return sourceUrl;
    }
    return { createSource, shutdown };
}

export function showPreview(dialog) {
    if (!dialog.isConnected) return;
    return new Promise(resolve => {
        dialog.addEventListener("close", () => resolve(), { once: true });
        dialog.showModal();
    });
}
