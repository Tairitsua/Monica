import assert from "node:assert/strict";
import test from "node:test";

let SessionLink;
globalThis.HTMLElement = class {
    isConnected = true;
    dataset = {};
};
globalThis.customElements = {
    define(name, type) { if (name === "mo-chat-session-link") SessionLink = type; }
};
await import("../../../../src/AI/Monica.AI.UI/Pages/ChatPage.razor.js");

function startVisit() {
    const calls = [];
    globalThis.location = new URL("https://app.test/lab/ai-chat?keep=%2B%23%26&keep=2#focus");
    globalThis.Blazor = { navigateTo: (url, options) => calls.push({ url: new URL(url), options }) };
    const marker = new SessionLink();
    marker.dataset.entry = location.href;
    marker.dataset.session = "initial";
    marker.connectedCallback();
    return { calls, marker };
}

test("the initial chat session replaces only its own history entry", async () => {
    const { calls } = startVisit();
    await Promise.resolve();
    assert.equal(calls.length, 1);
    const [{ url, options }] = calls;
    assert.deepEqual(options, { replaceHistoryEntry: true });
    assert.equal(url.pathname, "/lab/ai-chat");
    assert.equal(url.hash, "#focus");
    assert.deepEqual(url.searchParams.getAll("keep"), ["+#&", "2"]);
    assert.deepEqual(url.searchParams.getAll("session"), ["initial"]);
});

test("back, a newer selection, an anchor change or removal wins over the delayed session link", async () => {
    for (const change of [
        () => { location.pathname = "/lab/product"; },
        () => { location.searchParams.set("session", "chosen"); },
        () => { location.hash = "#other"; },
        marker => { marker.isConnected = false; }
    ]) {
        const { calls, marker } = startVisit();
        change(marker);
        await Promise.resolve();
        assert.deepEqual(calls, []);
    }
});
