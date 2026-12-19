const modules = new Map();

// An initial module also runs as a normal module script. Hold its namespace before the
// first render so a synchronous lookup can reply even on a page that immediately exits.
export async function prepareModules() {
    const urls = new Set([...document.querySelectorAll('script[type="module"][data-mo-module][src]')]
        .map(script => script.src));
    await Promise.all([...urls].map(async url => modules.set(url, await import(url))));
}

export function resolveModule(path) {
    // Resolve document-relative interop paths through the same import map as nested imports.
    const url = import.meta.resolve(new URL(path, document.baseURI).href);
    return modules.get(url) ?? import(url);
}
