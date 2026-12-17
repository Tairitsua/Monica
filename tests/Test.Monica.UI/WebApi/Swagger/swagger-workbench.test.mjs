import assert from "node:assert/strict";
import { resolveObjectURL } from "node:buffer";
import test from "node:test";
import { registerHooks } from "node:module";

const moduleUrl = new URL("../../../../src/Web/Monica.WebApi.UI/wwwroot/UISwagger/swagger-workbench.js", import.meta.url);
// Resolve the sibling Razor class library as it is served under _content in a published app.
const lifetime = new URL("../../../../src/UI/Monica.UI.Primitives/wwwroot/element-lifetime.js", import.meta.url);
const hook = registerHooks({
    resolve(specifier, context, nextResolve) {
        return nextResolve(specifier === "../../Monica.UI.Primitives/element-lifetime.js" ? lifetime.href : specifier, context);
    }
});
const { createSession } = await import(moduleUrl.href);
hook.deregister();
const defaultLimit = 1_572_864;

async function execute(t, body, maxInlineResponseBytes = defaultLimit) {
    const session = createSession();
    t.after(() => session.releaseAll());
    t.mock.method(globalThis, "fetch", async () => new Response(body, { headers: { "content-type": "application/json" } }));
    globalThis.window = { location: new URL("https://workbench.test/swagger") };
    t.after(() => { delete globalThis.window; });
    const stream = await session.executeRequest("request-1", {
        url: "https://workbench.test/response",
        method: "GET",
        headers: {},
        contentType: "",
        allowedOrigins: [],
        credentials: "same-origin",
        maxInlineResponseBytes
    }, {});
    const result = JSON.parse(await stream.text());
    assert.equal(result.status, 200, result.error);
    return { session, result };
}

test("text responses up to and including the configured threshold remain complete", async t => {
    const body = '"' + "x".repeat(defaultLimit - 2) + '"';
    const { result } = await execute(t, body);
    assert.equal(result.sizeBytes, defaultLimit);
    assert.equal(result.isTruncated, false);
    assert.equal(result.downloadToken, null);
    assert.equal(result.bodyText, body);
});

test("oversized JSON returns a UTF-8-safe 64 KiB prefix and retains the entire response for download", async t => {
    const prefix = '"' + "x".repeat(65_534);
    const body = prefix + "界" + "x".repeat(defaultLimit) + '"';
    const { session, result } = await execute(t, body);
    assert.equal(result.isTruncated, true);
    assert.equal(result.sizeBytes, Buffer.byteLength(body));
    assert.equal(result.bodyText, prefix);
    assert.equal(Buffer.byteLength(result.bodyText), 65_535);
    assert.ok(result.downloadToken);

    let downloaded;
    globalThis.document = {
        createElement(tag) {
            assert.equal(tag, "a");
            return {
                click() {
                    assert.equal(this.download, "response.json");
                    downloaded = resolveObjectURL(this.href);
                }
            };
        }
    };
    t.after(() => { delete globalThis.document; });
    session.downloadResponse(result.downloadToken, "response.json");
    assert.ok(downloaded instanceof Blob);
    assert.equal(await downloaded.text(), body);
    session.releaseResponse(result.downloadToken);
    downloaded = undefined;
    session.downloadResponse(result.downloadToken, "response.json");
    assert.equal(downloaded, undefined);
});

test("a smaller configured threshold also bounds the truncated preview", async t => {
    const body = '"abcdef界ghi"';
    const { result } = await execute(t, body, 8);
    assert.equal(result.isTruncated, true);
    assert.equal(result.bodyText, '"abcdef');
    assert.ok(result.downloadToken);
});

for (const retirement of ["release", "detach"]) test(`workspace ${retirement} aborts fetches and revokes retained images without replay`, async t => {
    globalThis.window = { location: new URL("https://workbench.test/swagger") };
    t.after(() => { delete globalThis.window; });
    const session = createSession();
    let calls = 0;
    const pending = [];
    t.mock.method(globalThis, "fetch", async (url, { signal }) => {
        calls++;
        if (url.endsWith("thumbnail"))
            return new Response("sample", { headers: { "content-type": "image/png" } });
        pending.push(signal);
        return new Promise((_, reject) => signal.addEventListener("abort", () => reject(signal.reason)));
    });
    const send = async name => {
        const stream = await session.executeRequest(name, {
            url: "https://workbench.test/" + name, method: "GET", headers: {}, contentType: "",
            allowedOrigins: [], credentials: "same-origin", maxInlineResponseBytes: defaultLimit
        }, {});
        return JSON.parse(await stream.text());
    };

    const image = await send("thumbnail");
    assert.ok(resolveObjectURL(image.imageObjectUrl));
    const first = send("first");
    const second = send("second");
    if (retirement === "release") {
        await session.releaseAll();
    } else {
        let mutated;
        globalThis.MutationObserver = class {
            constructor(callback) { mutated = callback; }
            observe() {}
            disconnect() {}
        };
        t.after(() => { delete globalThis.MutationObserver; });
        const root = Object.assign(new EventTarget(), { isConnected: true, parentNode: {}, querySelector: () => root });
        Object.assign(globalThis.window, { addEventListener() {}, removeEventListener() {} });
        session.attachWorkspaceHelpers(null, root, "input");
        root.isConnected = false;
        mutated();
    }
    assert.equal(resolveObjectURL(image.imageObjectUrl), undefined);
    assert.equal(pending.length, 2);
    assert.ok(pending.every(signal => signal.aborted));
    for (const result of await Promise.all([first, second, send("late")])) assert.equal(result.aborted, true);
    assert.equal(calls, 3);
    await session.releaseAll();
});
