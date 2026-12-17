// The active toolbar supplies the command. No listener or .NET callback outlives its workbench.
window.addEventListener("keydown", event => {
    if (event.defaultPrevented || event.isComposing || event.keyCode === 229 || event.repeat) return;

    const key = event.key.toLowerCase();
    const command = event.ctrlKey || event.metaKey;
    const search = key === "k" && command && !event.altKey && !event.shiftKey;
    const focus = key === "f" && !command && event.altKey && event.shiftKey;
    if ((!search && !focus) || document.querySelector("dialog[open]")) return;

    const button = document.querySelector(search ? "button[data-mo-search]:enabled" : "button[data-mo-toggle-focus]:enabled");
    if (!button || button.closest("[inert]")) return;
    event.preventDefault();
    button.click();
});
