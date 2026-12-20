// SPDX-License-Identifier: LGPL-2.1-or-later
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
let callback, observed, inserted, logout;
const body = {};
const makeElement = tag => ({tag, attributes: {}, setAttribute(name,value){this.attributes[name]=value;},
 append(child){this.child=child;}});
const document = {body, querySelector: selector => selector === 'meta[name="cockpit-local-account"]',
 getElementById(id){return id === 'logout' ? logout : inserted?.child?.id === id ? inserted.child : undefined;}, createElement: makeElement};
const window = {cockpit: {gettext: text => text}}; window.top=window;
class MutationObserver {
  constructor(handler){callback=handler;}
  observe(target, options){observed=target; assert.equal(options.subtree,true);}
}
vm.runInNewContext(fs.readFileSync(require('node:path').resolve(__dirname, '../../src/windows/ws/wwwroot/static/windows-session.js'), 'utf8'),
 {window, document, MutationObserver, location:{origin:'https://localhost:9090'}});
assert.equal(observed, body, 'must observe the dropdown portal root');
assert.equal(inserted, undefined);
const row = {className:'pf-menu-item', before(entry){assert.equal(inserted,undefined);inserted=entry;}};
logout = {className:'pf-menu-link', closest(selector){assert.equal(selector,'li'); return row;}};
callback();
assert.equal(inserted.child.textContent,'Application password');
assert.equal(inserted.child.href,'/system/app-password');
callback();
inserted=undefined;
callback();
assert.equal(inserted.child.id,'windows-app-password-link');
const page=fs.readFileSync(require('node:path').resolve(__dirname, '../../src/windows/ws/wwwroot/cockpit/system/app-password.html'), 'utf8');
assert.match(page, /<code id="user">/);
assert.match(page, /<code id="password">/);
assert.doesNotMatch(page, /<input[^>]*id="(?:user|password)"/);
console.log('Session portal: late opening, duplicate protection, and reopening passed.');
