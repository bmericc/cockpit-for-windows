// SPDX-License-Identifier: LGPL-2.1-or-later
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const root = path.resolve(__dirname, '../../src/windows/ws/wwwroot');
const shell = path.join(root, 'cockpit/shell');
const manifest = JSON.parse(fs.readFileSync(path.join(shell, 'manifest.json'), 'utf8'));
const appCatalog = fs.readFileSync(path.join(root, 'static/windows-app-password-locale.js'), 'utf8');
const page = fs.readFileSync(path.join(root, 'cockpit/system/app-password.html'), 'utf8');
const ui = fs.readFileSync(path.join(root, 'cockpit/system/windows-app-password.js'), 'utf8');
const required = new Set([
    ...Array.from(page.matchAll(/data-text>([^<]+)</g), match => match[1]),
    ...Array.from(ui.matchAll(/'([^'\r\n]+)'/g), match => match[1]).filter(value =>
        value.includes(' ') && !value.startsWith('/')),
]);
required.add('Copied');

for (const selected of Object.keys(manifest.locales)) {
    const normalized = selected.replace(/-([a-z]{2})$/, (_, region) => '_' + region.toUpperCase());
    const filename = [normalized, selected.split('-')[0]]
        .map(language => path.join(shell, 'po.' + language + '.js'))
        .find(candidate => fs.existsSync(candidate));
    if (selected !== 'en-us') assert.ok(filename, selected + ' has no Shell catalog');
    for (const id of ['shell-page', 'system-app-password-page']) {
        const translations = {};
        const cockpit = {
            language: 'en',
            language_direction: 'ltr',
            locale(catalog) {
                Object.assign(translations, catalog);
                this.language = catalog['']?.language ?? this.language;
                this.language_direction = catalog['']?.['language-direction'] ?? this.language_direction;
            },
        };
        const context = {cockpit, window: {cockpit}, document: {documentElement: {id}}};
        if (filename) vm.runInNewContext(fs.readFileSync(filename, 'utf8'), context);
        const original = {...translations};
        vm.runInNewContext(appCatalog, context);
        if (selected === 'en-us') {
            assert.deepEqual(translations, original);
            continue;
        }
        assert.ok(translations['Application password']?.[1], selected);
        if (id === 'shell-page') {
            assert.equal(Object.keys(translations).length, Object.keys(original).length + 1, selected);
        } else {
            for (const text of required)
                assert.ok(translations[text]?.[1], selected + ': ' + text);
        }
        if (id === 'system-app-password-page' && ['ar-eg', 'he-il'].includes(selected))
            assert.equal(cockpit.language_direction, 'rtl');
    }
}

console.log('The application password page and Session menu cover all 27 Cockpit locale selections.');
