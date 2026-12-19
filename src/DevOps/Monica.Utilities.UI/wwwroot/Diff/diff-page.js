// Compact workbenches can live in the document or in a scrolling shell.
export function revealAccepted(page, headingId, revision, visit) {
    if (!page?.isConnected || page.dataset.visit !== visit || page.dataset.acceptedRevision !== revision || page.dataset.draftRevision !== revision) return;
    const drafts = page.querySelector('.diff-draft-surface');
    if (!drafts || contentWidth(drafts) >= 900) return;
    const heading = page.querySelector(`#${headingId}`);
    if (!heading) return;
    heading.scrollIntoView({ block: "start", inline: "nearest", behavior: "instant" });
    heading.focus({ preventScroll: true });
}

function contentWidth(element) {
    const style = getComputedStyle(element);
    const width = parseFloat(style.width);
    if (style.boxSizing !== 'border-box') return width;
    return width - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight)
        - parseFloat(style.borderLeftWidth) - parseFloat(style.borderRightWidth);
}
