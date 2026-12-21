import assert from "node:assert/strict";
import test from "node:test";

const attempt = { dataset: { attempt: "Attempt {0}" } };
const panel = Object.assign(new EventTarget(), {
    dataset: {},
    querySelector: selector => selector === "[data-attempt]" ? attempt : retry
});
const retry = new EventTarget();
const dismiss = new EventTarget();
const errorPanel = { style: {}, querySelector: () => dismiss };
const reload = new EventTarget();
let region;
let input;
let markEdited;
let beforeUnload;
let confirmed;
let reloadCount = 0;
let delegated = 0;
let resumed = 0;
globalThis.document = {
    getElementById: id => id === "blazor-error-ui" ? errorPanel : panel,
    elementFromPoint: () => null,
    querySelector: () => region,
    querySelectorAll: selector => selector.includes("data-reload") ? [reload] : [region],
    addEventListener(name, listener) {
        if (name === "input") input = listener;
        if (name === "mo-draft-edit") markEdited = listener;
    }
};
globalThis.location = { reload() { ++reloadCount; } };
globalThis.window = {
    confirm: () => confirmed,
    addEventListener(name, listener) { if (name === "beforeunload") beforeUnload = listener; }
};
globalThis.MutationObserver = class { observe() {} disconnect() {} };
globalThis.HTMLElement = class {};
globalThis.customElements = { define() {} };
globalThis.Blazor = {
    defaultReconnectionHandler: {
        onConnectionDown() { ++delegated; },
        onConnectionUp() {}
    },
    async resumeCircuit() { ++resumed; return false; }
};
await import("../../../../src/UI/Monica.UI.Host/wwwroot/js/recovery.js");
const handler = MoHost.reconnectionHandler;
const edit = () => input({ target: { closest: () => region } });

function disconnect() {
    const previous = globalThis.setTimeout;
    let run;
    globalThis.setTimeout = action => { run = action; };
    try {
        handler.onConnectionDown({ maxRetries: 1, retryIntervalMilliseconds: 0 });
        return run;
    } finally {
        globalThis.setTimeout = previous;
    }
}

test.beforeEach(() => {
    handler.onConnectionUp();
    if (region) region.isConnected = false;
    region = Object.assign(new EventTarget(), { dataset: { moDraft: "Discard?" }, isConnected: true });
    delegated = resumed = reloadCount = 0;
});

test("dismissing the static error leaves reconnection available", () => {
    errorPanel.style.display = "block";
    dismiss.dispatchEvent(new Event("click"));
    assert.equal(errorPanel.style.display, "none");
    assert.equal(delegated, 0);
});

test("the reconnect count follows the active attempt and clears on a fresh connection", () => {
    const update = (state, currentAttempt) => panel.dispatchEvent(new CustomEvent("components-reconnect-state-changed", {
        detail: { state, currentAttempt }
    }));
    update("retrying", 3);
    assert.equal(attempt.hidden, false);
    assert.equal(attempt.textContent, "Attempt 3");
    update("hide");
    update("show");
    assert.equal(attempt.hidden, true);
    update("hide");
});

test("a local edit during reconnect vetoes automatic replacement by a server snapshot", async () => {
    const result = Promise.withResolvers();
    Blazor.reconnect = () => result.promise;
    const run = disconnect();
    const pending = run();
    assert.equal(disconnect(), undefined);
    edit();
    result.resolve(false);
    await pending;
    assert.equal(resumed, 0);
    assert.equal(panel.dataset.connection, "rejected");
});

test("a button edit retains an expired draft and notifies only its live owner", async () => {
    const retired = Object.assign(new EventTarget(), { isConnected: true });
    retired.addEventListener("mo-draft-connection", assert.fail);
    markEdited({ target: { closest: () => retired } });
    retired.isConnected = false;
    const states = [];
    region.addEventListener("mo-draft-connection", event => states.push(event.detail));
    markEdited({ target: { closest: () => region } });
    Blazor.reconnect = async () => false;
    await disconnect()();
    assert.deepEqual(states, ["offline", "expired"]);
    assert.equal(resumed, 0);
    assert.equal(panel.dataset.connection, "rejected");
});

test("reconnection notifies the same mounted form even when its first edit is offline", async () => {
    const states = [];
    region.addEventListener("mo-draft-connection", event => states.push(event.detail));
    const run = disconnect();
    edit();
    Blazor.reconnect = async () => { handler.onConnectionUp(); return true; };
    await run();
    assert.deepEqual(states, ["offline", "restored"]);
    assert.equal(resumed, 0);
});

test("a removed draft cannot veto a snapshot and replacement does not admit new edits", async () => {
    edit();
    region.isConnected = false;
    region = Object.assign(new EventTarget(), { isConnected: true });
    Blazor.reconnect = async () => false;
    const result = Promise.withResolvers();
    const resume = Blazor.resumeCircuit;
    try {
        Blazor.resumeCircuit = () => result.promise;
        const pending = disconnect()();
        await Promise.resolve();
        assert.equal(region.inert, true);
        result.resolve(false);
        await pending;
        assert.equal(region.inert, false);
    } finally {
        Blazor.resumeCircuit = resume;
    }
});

test("a failed transport can be retried and a retained circuit keeps the original draft", async () => {
    edit();
    Blazor.reconnect = async () => { throw new Error("offline"); };
    await disconnect()();
    assert.equal(panel.dataset.connection, "failed");
    Blazor.reconnect = async () => { handler.onConnectionUp(); return true; };
    retry.dispatchEvent(new Event("click"));
    await Promise.resolve();
    assert.equal(panel.dataset.connection, "hide");
    assert.equal(resumed, 0);
});

test("a recovery reload confirms discard once and leaves later native departures protected", () => {
    edit();
    confirmed = false;
    reload.dispatchEvent(new Event("click"));
    assert.equal(reloadCount, 0);
    confirmed = true;
    location.reload = () => {
        ++reloadCount;
        beforeUnload({ preventDefault: assert.fail });
    };
    reload.dispatchEvent(new Event("click"));
    assert.equal(reloadCount, 1);

    let prevented = false;
    beforeUnload({ preventDefault() { prevented = true; } });
    assert.equal(prevented, true);
});

test("a canceled native reload can be retried without changing the URL or history state", () => {
    edit();
    const original = "https://example.test/lab/orders?q=%2B&q=second#focus";
    const changes = [];
    location.href = original;
    globalThis.history = {
        state: { key: 13 },
        replaceState(state, _, url) {
            assert.equal(state, this.state);
            location.href = String(url);
            changes.push(location.href);
        }
    };
    location.replace = url => {
        assert.equal(url, original);
        assert.notEqual(location.href.split("#")[0], original.split("#")[0]);
        beforeUnload({ preventDefault: assert.fail });
    };
    confirmed = true;
    let prevented = false;
    beforeUnload({ preventDefault() { prevented = true; } });
    assert.equal(prevented, true);
    reload.dispatchEvent(new Event("click"));
    assert.equal(reloadCount, 0);
    assert.equal(changes.length, 2);
    assert.equal(location.href, original);

    // An earlier listener vetoes the next replacement and stops event propagation.
    location.replace = () => {};
    reload.dispatchEvent(new Event("click"));
    assert.equal(location.href, original);
    prevented = false;
    beforeUnload({ preventDefault() { prevented = true; } });
    assert.equal(prevented, true);
});

test("documents with no draft region delegate reconnection to Blazor", () => {
    region = null;
    assert.equal(disconnect(), undefined);
    assert.equal(delegated, 1);
});
