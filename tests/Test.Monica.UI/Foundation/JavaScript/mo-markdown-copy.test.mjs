import assert from 'node:assert/strict';
import test from 'node:test';

import { copyText } from '../../../../src/UI/Monica.UI.Content/wwwroot/js/mo-markdown.js';

test('clipboard refusal does not fall through to a second copy command', async t => {
    const calls = [];
    Object.defineProperty(navigator, 'clipboard', {
        configurable: true,
        value: { async writeText(text) { calls.push(text); throw new Error('denied'); } }
    });
    t.after(() => { delete navigator.clipboard; });

    const source = 'let file = "src/Order.cs";\r\n  save(file);';
    assert.equal(await copyText(source), false);
    assert.deepEqual(calls, [source]);
});

for (const moveFocus of [false, true]) {
    test('HTTP clipboard fallback only restores focus it still owns, moveFocus=' + moveFocus, async t => {
        const previous = {
            isConnected: true,
            closest: () => dialog,
            focus() { document.activeElement = this; }
        };
        const dialog = { append(element) { mounted = element; } };
        const other = {};
        let mounted;
        let copied;
        globalThis.document = {
            activeElement: previous,
            createElement: () => ({
                style: {},
                focus() { document.activeElement = this; },
                select() { copied = this.value; },
                remove() { mounted = null; }
            }),
            execCommand(command) {
                assert.equal(command, 'copy');
                assert.equal(mounted, this.activeElement);
                if (moveFocus) this.activeElement = other;
                return true;
            }
        };
        t.after(() => { delete globalThis.document; });

        assert.equal(await copyText('src/Order.cs'), true);
        assert.equal(copied, 'src/Order.cs');
        assert.equal(mounted, null);
        assert.equal(document.activeElement, moveFocus ? other : previous);
    });
}
