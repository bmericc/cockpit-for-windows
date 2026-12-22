// SPDX-License-Identifier: LGPL-2.1-or-later
// Run with node tests/windows/check_dashboard_locale.js. No live host required.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const root = path.join(__dirname, '../../src/windows/ws/wwwroot');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const panel = read('cockpit/system/windows.js');
const locale = read('static/windows-i18n.js');
for (const selected of Object.keys(JSON.parse(read('cockpit/shell/manifest.json')).locales)) {
    const labels = ['User name', 'Password', 'Log in'].map(textContent => ({textContent}));
    const document = {
        cookie: 'CockpitLang=' + selected, documentElement: {}, title: 'Windows',
        addEventListener(event, handler) { handler(); },
        querySelectorAll() { return labels; },
        querySelector() { return null; },
    };
    const window = {};
    vm.runInNewContext(locale, {window, document});
    if (selected !== 'en-us') {
        assert.equal(document.documentElement.lang, selected);
        assert.notEqual(labels[2].textContent, 'Log in', selected);
        assert.notEqual(window.windowsText('Sign in with Windows Hello'), 'Sign in with Windows Hello', selected);
        assert.equal(document.documentElement.dir, ['ar-eg','he-il'].includes(selected) ? 'rtl' : 'ltr');
    }
}
for (const [id, en, tr] of [['overview', 'Overview', 'Genel bakış'],
                            ['storage', 'Storage', 'Depolama'], ['networking', 'Networking', 'Ağ'],
                            ['services', 'Services', 'Hizmetler'], ['logs', 'Logs', 'Günlükler']]) {
    for (const mode of ['absent', 'invalid', 'blocked', 'english', 'turkish']) {
        const elements = { [id]: {}, refresh: {}, filter: {} };
        const context = vm.createContext({
            window: { windowsText: mode === 'invalid' ? {} : undefined },
            document: {
                get cookie() {
                    if (mode === 'blocked') throw new Error('Cookies unavailable');
                    return mode === 'turkish' ? 'CockpitLang=tr-tr' : '';
                },
                documentElement: {}, title: en, hidden: true,
                getElementById: key => elements[key], addEventListener() {},
            },
            cockpit: { addEventListener() {}, locale() {}, spawn: () => new Promise(() => {}) },
            clearTimeout() {}, setTimeout() {},
        });
        if (mode !== 'absent' && mode !== 'invalid') vm.runInContext(locale, context);
        vm.runInContext(panel, context);
        assert.ok(elements[id].innerHTML.includes('<h1>' + (mode === 'turkish' ? tr : en) + '</h1>'), id + mode);
    }
}
const machines = { overlay: {
    localhost: { manifests: { system: { menu: { index: {} }, tools: { terminal: {}, 'app-password': {} } } } },
    remote: { label: 'Other host' },
} };
const menu = { index: {}, storage: {}, networking: {} };
const { tools } = JSON.parse(read('cockpit/system/manifest.json'));
assert.ok(tools.terminal);
assert.ok(!tools['app-password']);
let saved = JSON.stringify(machines);
const frame = {
    cockpit: { manifests: { system: { menu, tools } }, sessionStorage: { prefixedKey: key => 'test:' + key } },
    sessionStorage: {
        getItem: key => key === 'test:v2-machines.json' ? saved : null,
        setItem(key, value) { assert.equal(key, 'test:v2-machines.json'); saved = value; },
    },
};
frame.top = frame;
const runShell = () => vm.runInNewContext(locale, { window: frame, document: { cookie: '' } });
runShell();
machines.overlay.localhost.manifests.system = { menu, tools };
assert.deepEqual(JSON.parse(saved), machines);
frame.sessionStorage.getItem = () => { throw new Error('blocked'); };
runShell();
console.log('Dashboard locale and menu checks passed');
