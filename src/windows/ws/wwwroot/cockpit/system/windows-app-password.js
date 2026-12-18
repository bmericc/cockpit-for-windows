// SPDX-License-Identifier: LGPL-2.1-or-later
const t = window.windowsText;
const status = document.getElementById('status');
const create = document.getElementById('create');
const revoke = document.getElementById('revoke');
const secret = document.getElementById('secret');
const password = document.getElementById('password');
const api = '/cockpit/app-password';

document.querySelectorAll('[data-text]').forEach(node => { node.textContent = t(node.textContent); });
document.title = t(document.title);

function update(enabled) {
    create.disabled = false;
    create.textContent = t(enabled ? 'Replace application password' : 'Create application password');
    revoke.disabled = !enabled;
    status.textContent = t(enabled ? 'Application password active' : 'No application password');
}

async function request(path, method) {
    return fetch(path, { method, cache: 'no-store' });
}

async function change(method) {
    create.disabled = revoke.disabled = true;
    password.value = '';
    secret.hidden = true;
    try {
        const response = await request(api, method);
        if (!response.ok) throw new Error();
        if (method === 'POST') {
            const result = await response.json();
            document.getElementById('user').value = result.user;
            password.value = result.password;
            secret.hidden = false;
        }
        update(method === 'POST');
    } catch {
        await load();
        status.textContent = t('Could not update the application password.');
    }
}

async function load() {
    try {
        const response = await request(api + '/status', 'POST');
        if (response.ok) {
            update((await response.json()).enabled);
        } else {
            status.textContent = t(response.status === 404
                ? 'Application passwords are not configured for this Windows account.'
                : 'Sign in to Cockpit on localhost to manage application passwords.');
        }
    } catch {
        status.textContent = t('Could not reach the gateway');
    }
}

create.onclick = () => change('POST');
revoke.onclick = () => change('DELETE');
window.addEventListener('pagehide', () => { password.value = ''; secret.hidden = true; });
load();
