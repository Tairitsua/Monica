import assert from "node:assert/strict";
import test from "node:test";
import { rovingIndex } from "../../../../src/UI/Monica.UI.Console/wwwroot/js/roving-index.js";

test("the four arrows move by one without wrapping", () => {
    for (const key of ["ArrowLeft", "ArrowUp"]) {
        assert.equal(rovingIndex(key, 2, 4), 1);
        assert.equal(rovingIndex(key, 0, 4), 0);
    }
    for (const key of ["ArrowRight", "ArrowDown"]) {
        assert.equal(rovingIndex(key, 1, 4), 2);
        assert.equal(rovingIndex(key, 3, 4), 3);
    }
});

test("Home and End choose the boundaries and activation stays with the control", () => {
    assert.equal(rovingIndex("Home", 1, 4), 0);
    assert.equal(rovingIndex("End", 1, 4), 3);
    assert.equal(rovingIndex("Home", -1, 0), -1);
    assert.equal(rovingIndex("ArrowDown", 0, 1), 0);
    for (const key of ["Enter", " ", "Tab", "Escape"]) {
        assert.equal(rovingIndex(key, 1, 4), -1);
    }
});
