// Move to the result only when the responsive layout places it below the editor.
export function focusStackedOutput(input, heading) {
    if (!input?.isConnected || !heading?.isConnected) return;
    if (heading.getBoundingClientRect().top >= input.getBoundingClientRect().bottom) heading.focus();
}
