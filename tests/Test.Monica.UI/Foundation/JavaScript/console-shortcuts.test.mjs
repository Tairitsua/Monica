import assert from 'node:assert/strict';
import test from 'node:test';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const script = readFileSync(new URL('../../../../src/UI/Monica.UI.Console/wwwroot/js/console-shortcuts.js',
    import.meta.url), 'utf8');

function keyboard() {
    let keydown;
    const controls = new Map();
    const clicks = [];
    const window = { addEventListener(name, handler) {
        assert.equal(name, 'keydown');
        assert.equal(keydown, undefined);
        keydown = handler;
    } };
    const document = { querySelector: selector => controls.get(selector) };
    runInNewContext(script, { window, document });
    function mount(command, name, inert = false) {
        controls.set('button[data-mo-' + command + ']:enabled', { closest: () => inert, click: () => clicks.push(name) });
    }
    function press(args) {
        let prevented = false;
        keydown({ preventDefault: () => { prevented = true; }, ...args });
        return prevented;
    }
    return { controls, clicks, mount, press };
}

const focus = { key: 'F', shiftKey: true, altKey: true };
const search = { key: 'k', ctrlKey: true };

test('shortcuts follow the active controls across layout changes without retaining earlier targets', () => {
    const { clicks, mount, press } = keyboard();
    assert.equal(press(focus), false);
    mount('toggle-focus', 'enter');
    assert.equal(press(focus), true);
    mount('toggle-focus', 'exit');
    mount('search', 'palette');
    assert.equal(press(search), true);
    assert.equal(press({ key: 'k', metaKey: true }), true);
    assert.equal(press(focus), true);
    assert.deepEqual(clicks, ['enter', 'palette', 'palette', 'exit']);
});

test('local handlers, composing input, modal dialogs and pending hydration retain their keys', () => {
    const { controls, clicks, mount, press } = keyboard();
    for (const [name, keys] of [['toggle-focus', focus], ['search', search]]) {
        mount(name, name, true);
        assert.equal(press(keys), false);
        mount(name, name);
        for (const condition of [{ isComposing: true }, { keyCode: 229 }, { repeat: true },
            { defaultPrevented: true }, { ctrlKey: true, altKey: true }]) {
            assert.equal(press({ ...keys, ...condition }), false);
        }
        controls.set('dialog[open]', {});
        assert.equal(press(keys), false);
        controls.clear();
    }
    assert.deepEqual(clicks, []);
});
