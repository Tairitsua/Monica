import assert from "node:assert/strict";
import test from "node:test";

let Editor;
globalThis.HTMLElement = class extends EventTarget {
    input = { value: "{}", scrollTop: 0, scrollLeft: 0 };
    preview = { textContent: "{}\n" };
    gutter = {};
    querySelector(selector) {
        return { ".json-input": this.input, ".json-highlight": this.preview, ".json-gutter": this.gutter }[selector];
    }
    toggleAttribute(name, force) {
        if (name === "data-editor-ready") this.ready = force;
    }
};
globalThis.customElements = { define(name, type) { if (name === "mo-json-editor") Editor = type; } };
globalThis.MutationObserver = class {
    constructor(changed) { this.changed = changed; }
    observe(editor) {
        this.editor = editor;
        editor.rendered = this.changed;
    }
    disconnect() { this.editor.rendered = undefined; }
};

await import("../../../../src/UI/Monica.UI.Console/Shared/Components/Json/MoJson.razor.js");

test("an older server echo cannot cover a native draft", () => {
    const editor = new Editor();
    editor.connectedCallback();
    assert.equal(editor.ready, true);
    editor.input.value = "草稿\n";
    editor.dispatchEvent(new Event("input"));
    assert.equal(editor.ready, false);
    editor.preview.textContent = "草\n";
    editor.rendered();
    assert.equal(editor.ready, false);
    editor.preview.textContent = "草稿\n\n";
    editor.rendered();
    assert.equal(editor.ready, true);
});

test("reattaching synchronizes the latest draft and scroll position without affecting another editor", () => {
    const editor = new Editor();
    const peer = new Editor();
    editor.connectedCallback();
    peer.connectedCallback();
    editor.disconnectedCallback();
    assert.equal(editor.rendered, undefined);
    editor.input.value = "[]";
    editor.dispatchEvent(new Event("input"));
    assert.equal(editor.ready, true);

    editor.input.scrollTop = 42;
    editor.input.scrollLeft = 13;
    editor.gutter = null;
    editor.connectedCallback();
    assert.equal(editor.ready, false);
    assert.equal(editor.preview.scrollTop, 42);
    assert.equal(editor.preview.scrollLeft, 13);
    editor.gutter = {};
    editor.rendered();
    assert.equal(editor.gutter.scrollTop, 42);
    assert.equal(peer.ready, true);
    assert.equal(peer.gutter.scrollTop, 0);
});
