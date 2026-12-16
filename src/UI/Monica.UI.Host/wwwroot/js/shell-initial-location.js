// A fragment change alone does not require new route data.
export function findMissedLocation(circuitUri) {
    const route = new URL(circuitUri);
    return route.origin === location.origin &&
        (route.pathname !== location.pathname || route.search !== location.search)
        ? location.href : null;
}

export function reloadIfCurrent(missed) {
    if (location.href === missed) location.reload();
}
