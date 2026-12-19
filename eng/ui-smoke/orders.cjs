'use strict';

const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { once } = require('node:events');
const { existsSync } = require('node:fs');
const { homedir } = require('node:os');
const { join } = require('node:path');
const { chromium, firefox } = require('playwright');

async function openBrowser() {
    const options = { headless: true };
    const helper = join(homedir(), '.codex', 'playwright', 'chromium-options.cjs');
    if (process.platform === 'win32' && existsSync(helper)) {
        const { chromiumOptions } = require(helper);
        return chromium.launch(await chromiumOptions(require.resolve('playwright'), options));
    }
    return chromium.launch(options);
}

async function verifyModule(page, asset, preloaded) {
    const result = await page.evaluate(async asset => {
        const imports = JSON.parse(document.querySelector('script[type="importmap"]').textContent).imports;
        const path = './_content/' + asset;
        const logical = new URL(path, document.baseURI).href;
        const key = Object.keys(imports).find(name => new URL(name, document.baseURI).href === logical);
        if (!key) throw new Error('Missing import map entry for ' + logical);
        const canonical = new URL(imports[key], document.baseURI).href;
        const requests = performance.getEntriesByType('resource').map(entry => entry.name);
        const resolved = MoHost.module(path);
        const loaded = await import(canonical);
        const script = [...document.querySelectorAll('script[data-mo-module]')].some(node => node.src === canonical);
        return {
            canonical, logical, requested: requests.includes(canonical), alias: requests.includes(logical),
            same: await resolved === loaded, preloaded: script && resolved === loaded
        };
    }, asset);
    assert.notEqual(result.canonical, result.logical);
    assert.ok(result.requested && !result.alias && result.same, JSON.stringify(result));
    if (preloaded) assert.ok(result.preloaded, 'Expected synchronous resolution for ' + asset);
}

async function verifyEntryStyles(page) {
    const rules = await page.evaluate(() => Array.from(document.styleSheets)
        .filter(sheet => sheet.href?.includes('/Storefront.Api.') && sheet.href.endsWith('.bundle.scp.css'))
        .flatMap(sheet => Array.from(sheet.cssRules, rule => rule.cssText)));
    assert.ok(rules.some(text => text.includes('--storefront-banner')), 'Missing Web project stylesheet');
    assert.ok(!rules.some(text => text.startsWith('@import')), 'Web project stylesheet imported another library');
}

async function verify(browser, url, entryStyles = false) {
    const page = await browser.newPage({ viewport: { width: 360, height: 760 } });
    const failures = [];
    const requests = [];
    page.on('pageerror', error => failures.push(error.message));
    page.on('response', response => {
        if (response.status() >= 400) failures.push(response.status() + ' ' + response.url());
    });
    page.on('request', request => requests.push(new URL(request.url()).pathname));
    await page.goto(url + '/orders');
    await page.locator('form button:enabled').waitFor();
    assert.match(await page.locator('h1').innerText(), /Storefront/);
    if (entryStyles) await verifyEntryStyles(page);
    assert.equal(await page.locator('form button').evaluate(button => getComputedStyle(button).backgroundColor),
        'rgb(113, 59, 142)');
    assert.ok(!requests.some(path => path.includes('Monica.UI.Primitives/')), 'Unexpected eager picker script');

    const submit = page.locator('form button');
    await submit.click();
    assert.equal(await page.locator('form:invalid').count(), 1);
    const fields = page.locator('form input');
    for (const [index, value] of ['SHOP-15', 'Finch', '42.35'].entries()) await fields.nth(index).fill(value);
    await submit.click();
    const order = page.getByRole('row').filter({ hasText: 'SHOP-15' });
    await order.locator('button:enabled').waitFor();

    await page.locator('button.open-review').click();
    const picker = page.getByRole('combobox');
    await picker.waitFor();
    const toggle = page.locator('[data-tracked]');
    await toggle.click();
    await page.locator('[data-tracked="1"][aria-expanded="true"]').waitFor();
    await page.getByRole('option').filter({ hasText: 'SHOP-15' }).click();
    await page.locator('[data-mo-commit]').click();
    const confirmation = page.locator('dialog dialog[open]');
    await confirmation.waitFor();
    assert.deepEqual(await confirmation.locator('dd').allTextContents(), ['SHOP-15', 'Finch', '42.35']);
    await page.keyboard.press('Escape');
    await confirmation.waitFor({ state: 'hidden' });
    assert.ok(await picker.isVisible(), 'Escape must dismiss only the confirmation');
    await page.locator('[data-mo-commit]').click();
    await confirmation.locator('button.primary').click();
    await picker.waitFor({ state: 'hidden' });
    await page.reload();
    await page.locator('form button:enabled').waitFor();
    await order.locator('button:disabled').waitFor();

    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth), false);
    assert.ok(requests.some(path => path.includes('/Storefront.UI/') && path.endsWith('.bundle.scp.css')));
    assert.deepEqual(requests.filter(path => /MudBlazor|Monica\.Reference|Monica\.UI\.(Console|Content)|\.styles\.css/i.test(path)), []);
    assert.deepEqual(failures, []);
    await page.close();
}

async function verifyStartupRecovery(browser, url) {
    for (const [path, ready] of [
        ['/orders', 'form button:enabled'],
        ['/swagger/v1', '.mo-console-document:not([inert]) .sw-root']
    ]) {
        const page = await browser.newPage();
        const failures = [];
        page.on('pageerror', error => failures.push(error.message));
        try {
            const target = url + path + '?source=recovery#draft';
            // Firefox can request the script twice during a single navigation.
            const startup = u => /\/document-start(?:\.[^./]+)?\.js$/.test(u.pathname);
            await page.route(startup, route => route.abort());
            await page.goto(target);
            const reload = page.locator('#blazor-error-ui [data-reload]');
            await reload.waitFor();
            await page.unroute(startup);
            await Promise.all([page.waitForEvent('domcontentloaded'), reload.click()]);
            await page.locator(ready).waitFor();
            assert.equal(page.url(), target);
            assert.equal(await reload.isVisible(), false);
            assert.deepEqual(failures, []);
        } finally {
            await page.close();
        }
    }
}

async function verifyDocuments(browser, url, entryStyles) {
    const context = await browser.newContext({ viewport: { width: 1320, height: 840 } });
    const page = await context.newPage();
    const prefix = new URL(url).pathname.replace(/\/$/, '');
    const failures = [];
    const documents = [];
    const assets = [];
    page.on('pageerror', error => failures.push(error.message));
    page.on('response', response => {
        if (response.status() >= 400) failures.push(response.status() + ' ' + response.url());
    });
    page.on('request', request => {
        const pathname = new URL(request.url()).pathname;
        if (['document', 'script', 'stylesheet', 'font', 'fetch'].includes(request.resourceType())
            && !pathname.startsWith(prefix + '/')) failures.push('Request escaped the application path: ' + pathname);
        const path = pathname.slice(prefix.length);
        if (request.resourceType() === 'document') documents.push(path);
        else if (['script', 'stylesheet', 'font'].includes(request.resourceType())) assets.push([documents.at(-1), path]);
        else if (request.resourceType() === 'fetch' && ['/orders', '/swagger/v1'].includes(path)) {
            failures.push('A second navigation attempted to fetch ' + path);
        }
    });
    try {
        const product = page.locator('html[data-mo-surface="product"] form button:enabled');
        const workbench = page.locator('html[data-mo-surface="console"] .mo-console-document:not([inert]) .sw-root');
        await page.goto(url + '/orders');
        await product.waitFor();
        assert.equal(await page.evaluate(() => document.baseURI), url + '/');
        if (entryStyles) await verifyEntryStyles(page);
        const draft = page.locator('form input').first();
        await draft.fill('UNSAVED');
        const dialogs = [];
        page.on('dialog', async dialog => {
            dialogs.push(dialog.type());
            if (dialogs.length === 1) await dialog.dismiss();
            else await dialog.accept();
        });
        await page.locator('nav a[href="module-system-dashboard"]').click();
        // A real server action after cancellation must still target the original layout and form.
        const theme = page.locator('nav button[aria-pressed]');
        await theme.click();
        await page.locator('nav button[aria-pressed="true"]').waitFor();
        assert.deepEqual(dialogs, ['confirm']);
        assert.deepEqual(documents, ['/orders']);
        assert.equal(await draft.inputValue(), 'UNSAVED');
        await verifyModule(page, 'Monica.UI.Host/js/drafts.js', false);

        await page.locator('nav [data-api]').click();
        await workbench.waitFor();
        assert.deepEqual(dialogs, ['confirm', 'confirm']);
        assert.equal(new URL(page.url()).search, '?trip=orders');
        assert.equal(new URL(page.url()).hash, '#api');
        assert.equal(await page.evaluate(() => document.baseURI), url + '/');
        assert.equal(await page.locator('link[rel="stylesheet"][href*="Storefront."]').count(), 0);
        await verifyModule(page, 'Monica.UI.Primitives/popover.js', true);
        await verifyModule(page, 'Monica.UI.Console/js/query-controls.js', true);
        await page.goBack({ waitUntil: 'domcontentloaded' });
        await product.waitFor();
        await page.goForward({ waitUntil: 'domcontentloaded' });
        await workbench.waitFor();
        assert.deepEqual(documents, ['/orders', '/swagger/v1', '/orders', '/swagger/v1']);

        // A history traversal first changes the URL in the current document. Wait for the
        // replacement document's DOM, then leave it before its interactive circuit is ready.
        for (let i = 0; i < 2; i++) {
            await Promise.all([page.waitForEvent('domcontentloaded'), page.goBack({ waitUntil: 'commit' })]);
            assert.equal(new URL(page.url()).pathname, prefix + '/orders');
            await Promise.all([page.waitForEvent('domcontentloaded'), page.goForward({ waitUntil: 'commit' })]);
            assert.equal(new URL(page.url()).pathname, prefix + '/swagger/v1');
        }
        await workbench.waitFor();
        await page.locator('.sw-rail-op').first().click();
        await page.waitForURL(u => u.searchParams.has('op'));

        assert.deepEqual(documents, Array(4).fill(['/orders', '/swagger/v1']).flat());
        assert.ok(assets.some(([doc, path]) => doc === '/swagger/v1' && path.includes('Monica.UI.Console/')));
        for (const [doc, path] of assets) {
            assert.doesNotMatch(path, /MudBlazor|\.styles\.css/i);
            if (doc === '/orders') assert.doesNotMatch(path, /Monica\.UI\.(Console|Content)|Monica\.WebApi\.UI/);
            if (doc === '/swagger/v1') assert.doesNotMatch(path, /Storefront\.(UI|Api)/);
        }
        if (entryStyles) {
            await page.goto(url + '/banner');
            await page.waitForFunction(() => {
                const banner = document.querySelector('[data-banner]');
                return banner && getComputedStyle(banner).getPropertyValue('--storefront-banner').trim() === '1';
            });
        }
        assert.deepEqual(failures, []);
    } finally {
        await context.close();
    }
}

async function withHost(directory, diagnostics, run, selfContained = false) {
    const host = join(directory, process.platform === 'win32' ? 'Storefront.Api.exe' : 'Storefront.Api');
    const args = selfContained ? [] : ['Storefront.Api.dll'];
    if (selfContained) assert.ok(existsSync(join(directory, 'System.Private.CoreLib.dll')));
    const child = spawn(selfContained ? host : 'dotnet', [...args, '--urls', 'http://127.0.0.1:0'], {
        cwd: directory, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'],
        env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Production', DOTNET_ENVIRONMENT: 'Production',
            ReferenceUI__EnableDiagnostics: String(diagnostics),
            Logging__LogLevel__Default: 'Warning', 'Logging__LogLevel__Microsoft.Hosting.Lifetime': 'Information' }
    });
    const ended = once(child, 'close');
    let log = '';
    try {
        const url = await new Promise((resolve, reject) => {
            const timer = setTimeout(() => reject(new Error('Ordering host startup timeout')), 60000);
            child.stderr.on('data', data => { log += data; });
            child.stdout.on('data', data => {
                log += data;
                const match = log.match(/Now listening on: (http:\/\/127\.0\.0\.1:\d+)/);
                if (match) { clearTimeout(timer); resolve(match[1]); }
            });
            ended.then(() => { clearTimeout(timer); reject(new Error('Ordering host exited')); }, reject);
        });
        await run(url);
        assert.doesNotMatch(log, /fail:|crit:|Unhandled exception in circuit/i);
    } catch (error) {
        console.error(log.slice(-3000));
        throw error;
    } finally {
        if (child.exitCode === null) child.kill();
        await ended;
    }
}

async function main() {
    const browser = await openBrowser();
    try {
        await withHost(process.argv[2], false, url => verify(browser, url));
        console.log('Package-only Ordering smoke passed.');
        await withHost(process.argv[3], false, url => verify(browser, url, true));
        console.log('Product entry styles stayed isolated with diagnostics installed and disabled.');
        const second = await firefox.launch({ headless: true });
        try {
            await withHost(process.argv[3], true, async url => {
                for (const engine of [browser, second]) {
                    console.log('Checking mixed documents in ' + engine.browserType().name());
                    await verifyStartupRecovery(engine, url + '/store');
                    await verifyDocuments(engine, url + '/store', true);
                }
            });
            await withHost(process.argv[4], true, async url => {
                for (const engine of [browser, second]) await verifyDocuments(engine, url, false);
            }, true);
        } finally {
            await second.close();
        }
        console.log('Product and Console startup recovery and navigation passed in Chromium and Firefox.');
    } finally {
        await browser.close();
    }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
