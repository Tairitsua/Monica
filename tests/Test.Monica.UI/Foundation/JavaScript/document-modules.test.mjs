import assert from "node:assert/strict";
import test from "node:test";
import { prepareModules, resolveModule } from "../../../../src/UI/Monica.UI.Host/wwwroot/js/document-modules.js";

const baseURI = new URL("../../../../src/UI/Monica.UI.Host/wwwroot/js/", import.meta.url).href;
const script = { src: new URL("recovery-position.js?v=1", baseURI).href };

test("first render resolves the prepared namespace synchronously under a base path", async () => {
    globalThis.document = { baseURI, querySelectorAll: () => [script, script] };
    await prepareModules();
    const module = resolveModule("./recovery-position.js?v=1");
    assert.equal(typeof module.positionRecovery, "function");
    assert.equal(module, await import(script.src));
    assert.equal(module, resolveModule(script.src));
});

test("an interactive visit imports an unmarked or differently versioned asset on demand", async () => {
    globalThis.document = { baseURI, querySelectorAll: () => [] };
    await prepareModules();
    const module = resolveModule("./recovery-position.js?v=2");
    assert.ok(module instanceof Promise);
    assert.equal(typeof (await module).positionRecovery, "function");
});

test("a missing required asset fails preparation before activation", async () => {
    globalThis.document = { baseURI, querySelectorAll: () => [{ src: new URL("missing.js", baseURI).href }] };
    await assert.rejects(prepareModules(), { code: "ERR_MODULE_NOT_FOUND" });
});
