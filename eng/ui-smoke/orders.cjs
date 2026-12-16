'use strict';

const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { once } = require('node:events');
const { existsSync } = require('node:fs');
const { homedir } = require('node:os');
const { join } = require('node:path');
const { chromium } = require('playwright');

async function openBrowser() {
    const options = { headless: true };
    const helper = join(homedir(), '.codex', 'playwright', 'chromium-options.cjs');
    if (process.platform === 'win32' && existsSync(helper)) {
        const { chromiumOptions } = require(helper);
        return chromium.launch(await chromiumOptions(require.resolve('playwright'), options));
    }
    return chromium.launch(options);
}

async function verify(browser, url) {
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
}

async function main() {
    const browser = await openBrowser();
    const child = spawn('dotnet', ['Storefront.Api.dll', '--urls', 'http://127.0.0.1:0'], {
        cwd: process.argv[2], windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'],
        env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Production', DOTNET_ENVIRONMENT: 'Production',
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
        await verify(browser, url);
        assert.doesNotMatch(log, /fail:|crit:/i);
        console.log('Package-only Ordering smoke passed.');
    } catch (error) {
        console.error(log.slice(-3000));
        throw error;
    } finally {
        await browser.close();
        if (child.exitCode === null) child.kill();
        await ended;
    }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
