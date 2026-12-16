// Parser-blocking Console startup. Read the same preference as the interactive host, before CSS paint.
(() => {
    const { storageKey, themes, defaultTheme } = document.currentScript.dataset;
    let theme = defaultTheme;
    try {
        const saved = JSON.parse(localStorage.getItem(storageKey));
        if (Number.isInteger(saved?.themeKind) && saved.themeKind >= -2147483648 && saved.themeKind <= 2147483647 &&
            (typeof saved.isDarkMode === "boolean" || saved.isDarkMode === null)) {
            const names = JSON.parse(themes);
            const kind = names[saved.themeKind] ?? names[0];
            const dark = saved.isDarkMode ?? matchMedia("(prefers-color-scheme: dark)").matches;
            theme = kind + (dark ? "-dark" : "-light");
        }
    } catch {
        // Unreadable storage or corrupt JSON leaves the server-selected default in effect.
    }

    const root = document.documentElement;
    root.dataset.theme = theme;
    root.classList.add("mo-theme-" + theme);
})();
