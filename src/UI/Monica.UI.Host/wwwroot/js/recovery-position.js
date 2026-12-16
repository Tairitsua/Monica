// Keep the static recovery controls reachable while a native modal makes its siblings inert.
const placements = new WeakMap();

export function positionRecovery(panel, visible) {
    const stop = placements.get(panel);
    if (!visible) {
        stop?.();
        return;
    }
    if (stop) return;

    let home;
    const observer = new MutationObserver(place);

    function restore() {
        if (!home) return;
        panel.removeAttribute("popover");
        home.replaceWith(panel);
        home = null;
    }

    function place() {
        // A backdrop hit identifies the top modal even if focus moved to browser chrome.
        const modal = document.elementFromPoint(1, 1)?.closest("dialog:modal")
            ?? document.activeElement?.closest("dialog:modal");
        if (!modal) {
            restore();
        } else if (panel.parentElement !== modal) {
            if (!home) {
                home = document.createComment("recovery");
                panel.before(home);
            }
            // Escape transformed or clipped dialog ancestors without making the editor inert.
            panel.popover = "manual";
            modal.append(panel);
            panel.showPopover();
        }
        // Only watch for DOM removal while a dialog actually owns the panel.
        observer.observe(document.body, { subtree: true, attributeFilter: ["open"], childList: !!home });
    }

    placements.set(panel, () => {
        observer.disconnect();
        restore();
        placements.delete(panel);
    });
    place();
}
