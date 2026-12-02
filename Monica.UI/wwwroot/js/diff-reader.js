export function reveal(body, logicalIndex, focusRow) {
    const row = body?.querySelector(`[data-logical-index="${logicalIndex}"]`);
    if (!row) return;
    if (focusRow) row.focus({ preventScroll: true });

    const sticky = body.querySelector(".diff-lines__headings");
    const inset = sticky ? sticky.getBoundingClientRect().height + 8 : 8;
    if (body.scrollHeight > body.clientHeight) {
        body.scrollTop += row.getBoundingClientRect().top - body.getBoundingClientRect().top - inset;
    } else {
        row.scrollIntoView({ block: "nearest", inline: "nearest" });
    }
}
