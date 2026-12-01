export function focusDraftAfterDismissal(heading, draft) {
    const dialog = heading?.closest('[role="dialog"]');
    if (!dialog || !draft?.isConnected) return;

    const observer = new MutationObserver(() => {
        if (!draft.isConnected) {
            observer.disconnect();
        } else if (!dialog.isConnected) {
            observer.disconnect();
            // Let the native dialog restore its opener before focusing the draft requested by the action.
            requestAnimationFrame(() => {
                if (draft.isConnected) draft.focus();
            });
        }
    });
    observer.observe(dialog.ownerDocument.body, { childList: true, subtree: true });
}
