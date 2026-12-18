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
    const cockpit = {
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
            return {
                ok: true,
                async json() {
                    return endpoint.endsWith('/status')
                        ? {user: 'WINDOWS\\demo', enabled: false}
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
    console.log('Application password values are display-only, copyable and cleared when the page is hidden.');
})().catch(error => { console.error(error); process.exitCode = 1; });
