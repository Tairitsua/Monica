import assert from "node:assert/strict";
import test from "node:test";
import { attach } from "../../../../src/Jobs/Monica.JobScheduler.UI/Components/JobPolicyDialog.razor.js";

// Drive the edit/receipt protocol independently of rendering or browser layout.
function editor(initialFields = [["MaxConcurrency", "5"], ["RetryCount", "2"]]) {
    const calls = [];
    const events = new Map();
    const dialog = Object.assign(new EventTarget(), { toggleAttribute() {} });
    const lock = { querySelector: () => ({ matches: () => lock.disabled }) };
    const actions = { querySelector: () => lock };
    const fields = initialFields.map(([policyField, value, type = "text"]) => ({
        value, type, isConnected: true, getAttribute: () => value,
        dataset: { policyEdit: "input", policyField },
        closest() { return this; }
    }));
    const notice = () => ({ hidden: true, querySelector: () => ({}), scrollIntoView() {} });
    const unknown = notice(), unsynced = notice();
    let frame, render;
    globalThis.document = { activeElement: null };
    globalThis.requestAnimationFrame = callback => { frame = callback; return 1; };
    globalThis.cancelAnimationFrame = () => { frame = undefined; };
    globalThis.MutationObserver = class {
        constructor(callback) { render = callback; }
        observe() {}
        disconnect() { render = undefined; }
    };
    const form = {
        id: "editor", isConnected: true, dataset: { edit: "0", receipt: "0" },
        closest: () => dialog,
        addEventListener: (name, callback) => events.set(name, callback),
        setAttribute() {},
        querySelector: selector => ({
            "[data-policy-unconfirmed]": unknown,
            "[data-policy-unsynced]": unsynced
        })[selector],
        querySelectorAll: selector => selector === "button, select" ? [] : fields
    };
    const receiver = {
        async invokeMethodAsync(...args) { calls.push(args); }
    };
    attach(form, actions, receiver);
    return {
        fields, calls, lock, actions, form, unknown, unsynced,
        input(field) { events.get("input")({ type: "input", target: fields[field], stopPropagation() {} }); },
        submit() { events.get("submit")({ preventDefault() {}, stopPropagation() {} }); },
        connection(detail) { events.get("mo-draft-connection")({ detail }); },
        flush() { frame?.(); frame = undefined; },
        received(change) { Object.assign(form.dataset, change); render?.(); }
    };
}

test("an acknowledgement for another field cannot authorize an interrupted edit", () => {
    const e = editor();
    e.input(0);
    e.connection("offline");
    e.flush();
    e.connection("restored");
    assert.equal(e.unsynced.hidden, false);
    assert.deepEqual(e.calls, []);
    e.input(1);
    e.flush();
    e.received({ edit: "2" });
    e.submit();
    assert.equal(e.lock.disabled, true);
    assert.deepEqual(e.calls, [["AcknowledgeEdit", "editor", 2]]);
    e.input(0);
    e.flush();
    e.received({ edit: "3" });
    assert.equal(e.lock.disabled, false);
    assert.equal(e.unsynced.hidden, true);
});

test("a pending save remains readable without replay and only its receipt permits another submit", () => {
    const e = editor();
    e.submit();
    e.fields[0].disabled = true;
    e.connection("offline");
    assert.equal(e.form.inert, false);
    assert.equal(e.fields[0].disabled, false);
    assert.equal(e.fields[0].readOnly, true);
    assert.equal(e.unknown.hidden, false);
    e.connection("restored");
    assert.equal(e.actions.inert, false);
    e.received({ receipt: "0" });
    e.submit();
    assert.equal(e.calls.length, 1);
    assert.equal(e.lock.disabled, true);
    e.received({ receipt: "1" });
    assert.equal(e.unknown.hidden, true);
    assert.equal(e.fields[0].readOnly, false);
    e.submit();
    assert.deepEqual(e.calls.map(call => call.slice(0, 3)), [
        ["SubmitAsync", "editor", 1], ["SubmitAsync", "editor", 2]
    ]);
});

test("an expired editor retains local text and cannot issue a command", () => {
    const e = editor();
    e.connection("offline");
    e.fields[0].value = "12e";
    e.input(0);
    e.connection("expired");
    e.flush();
    e.submit();
    assert.equal(e.fields[0].value, "12e");
    assert.equal(e.fields[0].readOnly, true);
    assert.equal(e.lock.disabled, true);
    assert.deepEqual(e.calls, []);
});

test("submission keys snapshot values by explicit field name regardless of DOM order", () => {
    const forward = editor([["MaxConcurrency", "5"], ["RetryCount", "2"], ["start:time", "09:30", "time"]]);
    const reversed = editor([["start:time", "09:30", "time"], ["RetryCount", "2"], ["MaxConcurrency", "5"]]);
    forward.submit();
    reversed.submit();
    const expected = { MaxConcurrency: "5", RetryCount: "2", "start:time": "09:30:00" };
    assert.deepEqual(forward.calls[0][4], expected);
    assert.deepEqual(reversed.calls[0][4], expected);
});

test("duplicate policy field names abort submission without freezing the form", () => {
    const e = editor([["MaxConcurrency", "5"], ["MaxConcurrency", "2"]]);
    e.submit();
    assert.deepEqual(e.calls, []);
    assert.equal(e.form.inert, false);
    assert.equal(e.lock.disabled, false);
});
