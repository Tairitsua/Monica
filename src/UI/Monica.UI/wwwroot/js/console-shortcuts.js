// The visible navigation or the focused workbench supplies the single search command.
// Bind before Blazor starts so a newly interactive page needs no interop round trip.
window.addEventListener("keydown", event => {
    if (event.defaultPrevented || event.isComposing || event.keyCode === 229 || event.repeat ||
        event.altKey || event.shiftKey || !(event.ctrlKey || event.metaKey) || event.key.toLowerCase() !== "k" ||
        document.querySelector("dialog[open]")) return;
    const search = document.querySelector("button[data-mo-search]:enabled");
    if (!search || search.closest("[inert]")) return;
    event.preventDefault();
    search.click();
});
