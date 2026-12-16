// Native popovers live in the top layer but keep their original ownership and inherited styles.
export function position(popup, anchor, side = false) {
    const b = anchor instanceof Element ? anchor.getBoundingClientRect() : anchor;
    const w = popup.offsetWidth, h = popup.offsetHeight;
    const vw = document.documentElement.clientWidth, vh = document.documentElement.clientHeight;
    let x = b.left, y = b.bottom + 4;
    if (side) {
        x = b.right + w + 8 < vw ? b.right + 4 : b.left - w - 4;
        y = b.top;
    } else if (y + h + 4 > vh && b.top > vh - b.bottom) {
        y = b.top - h - 4;
    }
    popup.style.position = 'fixed';
    popup.style.margin = '0';
    popup.style.inset = 'auto';
    popup.style.left = Math.max(4, Math.min(x, vw - w - 4)) + 'px';
    popup.style.top = Math.max(4, Math.min(y, vh - h - 4)) + 'px';
}

// Window and document handlers are active only while a popup is visible.
export function track(controller, reposition, outside) {
    const signal = controller.signal;
    window.addEventListener('resize', reposition, { signal });
    document.addEventListener('scroll', reposition, { capture: true, signal });
    document.addEventListener('pointerdown', outside, { capture: true, signal });
}
