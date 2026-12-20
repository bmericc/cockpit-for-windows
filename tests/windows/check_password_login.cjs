// SPDX-License-Identifier: LGPL-2.1-or-later
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const script = fs.readFileSync(require('node:path').resolve(__dirname, '../../src/windows/ws/wwwroot/index.html'), 'utf8')
  .match(/<script type="text\/javascript">([\s\S]*?)<\/script>/)[1];

async function check(status, failures) {
  const elements = {}, events = {}, navigations = [];
  const element = id => elements[id] ??= {
    dataset: {}, addEventListener(type, callback) { events[id + ':' + type] = callback; }
  };
  let logins = 0, sockets = 0;
  element('login-user-input').value = 'Çağrı';
  element('login-password-input').value = 'şifreş';
  vm.runInNewContext(script, {
    document: {getElementById: element}, windowsText: text => text,
    location: {host: 'localhost:9090', hostname: 'localhost', replace: path => navigations.push(path)},
    btoa, TextEncoder, clearTimeout,
    setTimeout: (fn, ms) => ms === 6000 ? setTimeout(fn, ms) : setImmediate(fn),
    async fetch(path, init) {
      logins++;
      assert.equal(path, '/cockpit/login');
      assert.equal(Buffer.from(init.headers.Authorization.slice(6), 'base64').toString(), 'Çağrı:şifreş');
      return {status, ok: status === 200};
    },
    WebSocket: class {
      constructor(url, protocol) {
        assert.equal(url, 'wss://localhost:9090/cockpit/socket');
        assert.equal(protocol, 'cockpit1');
        sockets++;
        queueMicrotask(() => sockets <= failures ? this.onerror() : this.onmessage({data:'\n{"command":"init"}'}));
      }
      close() {}
    }
  });
  await events['login-form:submit']({preventDefault() {}});
  if (status !== 200) {
    assert.equal(sockets, 0);
    assert.match(element('login-error-message').textContent, status === 401 ? /Wrong user/ : /499/);
    return;
  }
  assert.equal(element('login-password-input').value, '');
  assert.equal(sockets, Math.min(2, failures + 1));
  if (failures === 2) {
    assert.equal(navigations.length, 0);
    assert.equal(element('retry-socket').hidden, false);
    assert.match(element('login-error-message').textContent, /cockpit\/socket/);
    await events['retry-socket:click']();
  }
  assert.deepEqual(navigations, ['/system']);
  assert.equal(logins, 1);
}
Promise.all([check(401), check(499), check(200, 0), check(200, 1), check(200, 2)])
  .then(() => console.log('Password UTF-8, HTTP errors and authenticated WebSocket retry passed.'));
