/* Bridge the native Explorer mode control to Monica's shared browser theme preference. */
(() => {
    'use strict';
    const element = document.getElementById('mo-swagger-config');
    if (!element) return;
    const config = JSON.parse(element.textContent), root = document.documentElement;
    const defaultTheme = config.themes.find(theme => theme.themeKind === config.defaults.themeKind) || config.themes[0];
    let selectedTheme = defaultTheme, dark = config.defaults.isDarkMode === true;
    let storage, active = false, revision = 0, hydration = 0;
    const storagePromise = import(config.storage.moduleUrl).catch(() => null);

    function apply() {
        const properties = dark ? selectedTheme.dark : selectedTheme.light;
        for (const [name, value] of Object.entries(properties))
            if (name.startsWith('--mo-swagger-')) root.style.setProperty(name, value);
        root.dataset.moSwaggerTheme = selectedTheme.token + (dark ? '-dark' : '-light');
        root.dataset.moSwaggerMode = dark ? 'dark' : 'light';
        window.dispatchEvent(new CustomEvent('monica-swagger-mode', { detail: { dark, user: false } }));
    }

    function save() {
        if (!storage) return;
        storage.trySetItem('local', config.storage.key, JSON.stringify({
            themeKind: selectedTheme.themeKind, isDarkMode: dark
        }));
    }

    async function hydrate() {
        const admitted = ++hydration, userRevision = revision;
        storage = await storagePromise;
        if (!active || hydration !== admitted) return;
        let preference;
        try {
            const value = JSON.parse(storage?.getItem('local', config.storage.key) || 'null');
            if (Number.isInteger(value?.themeKind) && typeof value.isDarkMode === 'boolean') preference = value;
        } catch { /* Malformed preferences use the host defaults. */ }
        selectedTheme = preference
            ? config.themes.find(theme => theme.themeKind === preference.themeKind) || config.themes[0]
            : defaultTheme;
        if (userRevision === revision) dark = preference?.isDarkMode ?? config.defaults.isDarkMode;
        apply();
        if (userRevision !== revision || !preference) save();
    }

    function onMode(event) {
        if (!event.detail?.user) return;
        revision++;
        dark = event.detail.dark;
        apply();
        save();
    }

    function onStorage(event) {
        if (event.key === config.storage.key || event.key === null) void hydrate();
    }

    function start() {
        if (active) return;
        active = true;
        window.addEventListener('storage', onStorage);
        window.addEventListener('monica-swagger-mode', onMode);
        apply();
        void hydrate();
    }

    function stop() {
        active = false;
        hydration++;
        window.removeEventListener('storage', onStorage);
        window.removeEventListener('monica-swagger-mode', onMode);
    }

    window.addEventListener('pagehide', stop);
    window.addEventListener('pageshow', start);
    start();
})();
