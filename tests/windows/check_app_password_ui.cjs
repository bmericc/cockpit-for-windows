// SPDX-License-Identifier: LGPL-2.1-or-later
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

(async () => {
    const elements = new Map();
    const element = id => {
        if (!elements.has(id))
            elements.set(id, {textContent: '', dataset: {}, hidden: true, focus() {}});
        return elements.get(id);
    };
    const events = {};
    let clipboard;
    let needsSetup = false;
    let cancel = true;
    let prompts = 0;
    let issued = 0;
    const cockpit = {
        async spawn(args) {
            prompts++;
            assert.match(args.at(-1), /GetCurrent\(\)\.User\.Value/);
            assert.match(args.at(-1), /-Verb RunAs/);
            if (cancel) throw new Error('Canceled');
            needsSetup = false;
        },
        gettext: text => text,
        language: 'en',
        language_direction: 'ltr',
        hidden: false,
        transport: {wait: callback => callback()},
        addEventListener(name, handler) { events[name] = handler; },
    };
    const document = {
        documentElement: {},
        getElementById: element,
        querySelectorAll: () => [],
    };
    const context = {
        document,
        window: {
            cockpit, top: {},
            addEventListener() {},
        },
        navigator: {
            clipboard: {async writeText(value) { clipboard = value; }},
        },
        async fetch(endpoint, options) {
            assert.equal(options.method, 'POST');
            if (!endpoint.endsWith('/status')) issued++;
            return {
                ok: true,
                async json() {
                    return endpoint.endsWith('/status')
                        ? {user: 'WINDOWS\\demo', enabled: false, setupRequired: needsSetup}
                        : {user: 'WINDOWS\\demo', password: 'sample-credential'};
                },
            };
        },
    };
    const script = fs.readFileSync(path.resolve(__dirname,
        '../../src/windows/ws/wwwroot/cockpit/system/windows-app-password.js'), 'utf8');
    vm.runInNewContext(script, context);
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(element('account').textContent, 'WINDOWS\\demo');
    await element('create').onclick();
    assert.equal(element('user').textContent, 'WINDOWS\\demo');
    assert.equal(element('password').textContent, 'sample-credential');
    assert.equal(element('password').value, undefined);
    assert.equal(element('secret').hidden, false);
    await element('copy-password').onclick();
    assert.equal(clipboard, 'sample-credential');
    cockpit.hidden = true;
    events.visibilitychange();
    assert.equal(element('password').textContent, '');
    assert.equal(element('user').textContent, '');
    assert.equal(element('secret').hidden, true);
    assert.equal(prompts, 0);
    needsSetup = true;
    cockpit.hidden = false;
    events.visibilitychange();
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(prompts, 0);
    assert.equal(element('create').disabled, false);
    await element('create').onclick();
    assert.equal(prompts, 1);
    assert.equal(issued, 1);
    assert.equal(element('secret').hidden, true);
    cancel = false;
    await element('create').onclick();
    assert.equal(prompts, 2);
    assert.equal(issued, 2);
    assert.equal(element('secret').hidden, false);
    console.log('Application password values are display-only, copyable and cleared when the page is hidden.');
})().catch(error => { console.error(error); process.exitCode = 1; });
