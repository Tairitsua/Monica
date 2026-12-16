import assert from "node:assert/strict";
import test from "node:test";

let Reload;
let reloads = 0;
globalThis.location = Object.assign(new URL("https://app.test/lab/orders?review=3#notes"), {
    reload() { ++reloads; }
});
globalThis.HTMLElement = class {
    isConnected = true;
    dataset = {};
};
globalThis.customElements = {
    define(name, type) { if (name === "mo-document-reload") Reload = type; }
};
const { findMissedLocation, focusDeniedHeading } = await import("../../../../src/UI/Monica.UI.Host/wwwroot/js/document-navigation.js");

test("startup reconciles a missed path or query but leaves anchors and other origins alone", () => {
    assert.equal(findMissedLocation("https://app.test/lab/orders?review=3#summary"), null);
    assert.equal(findMissedLocation("https://app.test/lab/orders?review=2"), location.href);
    assert.equal(findMissedLocation("https://app.test/lab/swagger"), location.href);
    assert.equal(findMissedLocation("https://other.test/lab/orders"), null);
});

test("navigation waits for the batch and skips a removed or superseded destination", async () => {
    const current = new Reload();
    current.dataset.location = location.href;
    current.connectedCallback();
    assert.equal(reloads, 0);
    await Promise.resolve();
    assert.equal(reloads, 1);

    const stale = new Reload();
    stale.dataset.location = location.href;
    stale.connectedCallback();
    stale.isConnected = false;
    await Promise.resolve();
    assert.equal(reloads, 1);

    current.connectedCallback();
    location.hash = "different";
    await Promise.resolve();
    assert.equal(reloads, 1);
});

test("a denial focuses only its own live heading and respects existing focus", () => {
    const heading = new HTMLElement();
    let modal = null;
    globalThis.document = { body: {}, documentElement: {}, querySelector: () => modal };
    heading.focus = () => { document.activeElement = heading; };
    const field = new HTMLElement();
    document.activeElement = field;
    assert.equal(focusDeniedHeading(heading), false);
    assert.equal(document.activeElement, field);

    document.activeElement = document.body;
    modal = new HTMLElement();
    assert.equal(focusDeniedHeading(heading), false);
    modal = null;
    heading.isConnected = false;
    assert.equal(focusDeniedHeading(heading), false);
    assert.equal(document.activeElement, document.body);

    heading.isConnected = true;
    assert.equal(focusDeniedHeading(heading), true);
    assert.equal(document.activeElement, heading);
});
