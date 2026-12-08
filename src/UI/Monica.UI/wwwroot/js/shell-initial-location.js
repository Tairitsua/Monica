// Preserve the current history entry when the browser moved before the circuit could observe it.
export function reconcileInitialLocation(circuitUri) {
    const route = new URL(circuitUri);
    if (route.origin === location.origin &&
        (route.pathname !== location.pathname || route.search !== location.search)) {
        location.reload();
    }
}
