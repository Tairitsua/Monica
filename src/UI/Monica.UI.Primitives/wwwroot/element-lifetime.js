// Observe only the ancestor chain. Mutations inside a live chart need no lifetime work.
export function onDetach(root, cleanup) {
    const observer = new MutationObserver(() => {
        if (root.isConnected) return;
        observer.disconnect();
        cleanup();
    });
    for (let parent = root.parentNode; parent; parent = parent.parentNode) {
        observer.observe(parent, { childList: true });
    }
}
