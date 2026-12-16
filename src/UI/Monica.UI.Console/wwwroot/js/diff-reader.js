export function reveal(body, logicalIndex, focusRow) {
    const row = body?.querySelector(`[data-logical-index="${logicalIndex}"]`);
    if (!row) return;
    if (focusRow) row.focus({ preventScroll: true });

    const track = body.closest(".diff-result")?.querySelector(".diff-reader-track");
    if (track && track.scrollWidth > track.clientWidth) {
        const active = track.querySelector('[aria-pressed="true"]')?.getBoundingClientRect();
        const viewport = track.getBoundingClientRect();
        if (active?.left < viewport.left) track.scrollLeft += active.left - viewport.left;
        else if (active?.right > viewport.right) track.scrollLeft += active.right - viewport.right;
    }

    const sticky = body.querySelector(".diff-lines__headings");
    const inset = sticky ? sticky.getBoundingClientRect().height + 8 : 8;
    if (body.scrollHeight > body.clientHeight) {
        body.scrollTop += row.getBoundingClientRect().top - body.getBoundingClientRect().top - inset;
    } else {
        row.scrollIntoView({ block: "nearest", inline: "nearest" });
    }
}
