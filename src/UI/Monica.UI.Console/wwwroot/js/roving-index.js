/** Move within a linear list without wrapping. Return -1 for an empty list or an unrelated key. */
export function rovingIndex(key, current, count) {
    if (!count) return -1;
    switch (key) {
        case "Home": return 0;
        case "End": return count - 1;
        case "ArrowLeft":
        case "ArrowUp": return Math.max(0, current - 1);
        case "ArrowRight":
        case "ArrowDown": return Math.min(count - 1, current + 1);
        default: return -1;
    }
}
