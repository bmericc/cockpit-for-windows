// SPDX-License-Identifier: LGPL-2.1-or-later
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const root = path.resolve(__dirname, '../../src/windows/ws');
const script = fs.readFileSync(path.join(root, 'wwwroot/index.html'), 'utf8')
  .match(/<script type="text\/javascript">([\s\S]*?)<\/script>/)[1];

async function check({resume = false, hostname = 'localhost', local = true} = {}) {
  const events = {};
  const storage = new Map();
  const elements = new Map();
  const existing = resume ? 'a'.repeat(64) : null;
  if (existing) {
    storage.set('cockpit.windowsHello.pending', JSON.stringify({key: existing, expires: Date.now() + 10000}));
  }
  const element = id => {
    if (!elements.has(id)) {
      elements.set(id, {
        dataset: {localHello: String(local)}, hidden: true,
        addEventListener(name, handler) { events[id + ':' + name] = handler; },
      });
    }
    return elements.get(id);
  };
  const requests = [];
  const attempts = [
    new Error('Navigation interrupted the first request'),
    {ok: false, status: 409},
    {ok: true, status: 204},
  ];
  const navigations = [];
  let complete;
  const done = new Promise(resolve => { complete = resolve; });
  const location = {
    origin: 'https://' + hostname + ':9090',
    host: hostname + ':9090',
    hostname,
    pathname: '/',
    replace(url) { navigations.push(url); complete(); },
  };
  const context = {
    document: {getElementById: element},
    location,
    history: {replaceState() {}},
    sessionStorage: {
      getItem: key => storage.get(key) ?? null,
      setItem: (key, value) => storage.set(key, value),
      removeItem: key => storage.delete(key),
    },
    windowsText: value => value,
    crypto: require('node:crypto').webcrypto,
    AbortController,
    Uint8Array,
    clearTimeout,
    setTimeout: (callback, ms) => ms === 6000 ? setTimeout(callback, ms) : setImmediate(callback),
    WebSocket: class {
      constructor(url) {
        assert.equal(url, 'wss://' + hostname + ':9090/cockpit/socket');
        queueMicrotask(() => this.onmessage({data: '\n{"command":"init"}'}));
      }
      close() {}
    },
    async fetch(endpoint, options) {
      requests.push({endpoint, key: options.headers['X-Cockpit-Hello']});
      const result = attempts.shift();
      if (result instanceof Error) throw result;
      if (!result) throw new Error('Unexpected poll');
      return result;
    },
  };
  vm.runInNewContext(script, context);
  assert.equal(element('windows-hello').hidden, !local);
  if (!local) {
    assert.equal(events['windows-hello-link:click'], undefined);
    assert.equal(requests.length, 0);
    return;
  }
  if (!resume) {
    events['windows-hello-link:click']({preventDefault(){ throw new Error('External protocol activation was prevented'); }});
    assert.match(element('windows-hello-link').href, /^cockpit-windows-hello:[a-f0-9]{64}$/);
  }
  const timeout = new Promise((_, reject) => setTimeout(
    () => reject(new Error('Hello attempt did not complete')), 2000));
  await Promise.race([done, timeout]);
  assert.deepEqual(navigations, ['/system']);
  assert.equal(requests.length, 3);
  assert.ok(requests.every(request => request.endpoint === '/cockpit/hello/local' && request.key === requests[0].key));
  assert.equal(storage.has('cockpit.windowsHello.pending'), false);
}

(async () => {
  await check();
  await check({resume: true});
  await check({hostname: '192.168.1.20'});
  await check({hostname: '192.168.1.20', resume: true});
  await check({hostname: '192.168.1.20', local: false});
  const worker = fs.readFileSync(path.join(root, 'Program.cs'), 'utf8');
  assert.match(worker, /new LocalHello\(localHelloKey\)\.RunAsync\(SessionTtl, null/);
  console.log('Windows Hello polling recovers from interrupted requests and resumes in the original tab.');
})().catch(error => { console.error(error); process.exitCode = 1; });
