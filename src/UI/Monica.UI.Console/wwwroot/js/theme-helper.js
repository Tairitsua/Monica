// One interactive owner per Console document. Fixed modes never install a media listener.
let systemQuery;
let systemHandler;

function applyTheme(theme) {
    const root = document.documentElement;
    if (root.dataset.theme === theme) return;
    if (root.dataset.theme) root.classList.remove("mo-theme-" + root.dataset.theme);
    root.dataset.theme = theme;
    root.classList.add("mo-theme-" + theme);
}

export function stopSystemTheme() {
    systemQuery?.removeEventListener("change", systemHandler);
    systemQuery = systemHandler = undefined;
}

export function setDocumentTheme(theme) {
    stopSystemTheme();
    applyTheme(theme);
    return matchMedia("(prefers-color-scheme: dark)").matches;
}

export function followSystemTheme(kind, observer) {
    stopSystemTheme();
    const query = matchMedia("(prefers-color-scheme: dark)");
    const apply = () => applyTheme(kind + (query.matches ? "-dark" : "-light"));
    const changed = () => {
        apply();
        observer.invokeMethodAsync("OnSystemModeChanged", query.matches).catch(() => {
            if (systemHandler === changed) stopSystemTheme();
        });
    };
    systemQuery = query;
    systemHandler = changed;
    query.addEventListener("change", changed);
    apply();
    return query.matches;
}
