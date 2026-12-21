// SPDX-License-Identifier: LGPL-2.1-or-later
const t = window.cockpit.gettext;
const status = document.getElementById('status');
const create = document.getElementById('create');
const revoke = document.getElementById('revoke');
const secret = document.getElementById('secret');
const user = document.getElementById('user');
const password = document.getElementById('password');
const account = document.getElementById('account');
const copyStatus = document.getElementById('copy-status');
const api = '/cockpit/app-password';
let enabled = false;
let busy = false;
let setupRequired = false;

// Capture the Hello desktop SID before UAC can switch to another administrator.
async function configureWorker() {
    const command = String.raw`
        $ErrorActionPreference = "Stop"
        $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $script = Join-Path ([Environment]::GetFolderPath("ProgramFiles")) "Cockpit\configure-app-password.ps1"
        $arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File ""$script"" -User $sid"
        $process = Start-Process -FilePath "$PSHOME\powershell.exe" -Verb RunAs -WindowStyle Hidden -ArgumentList $arguments -PassThru -Wait
        exit $process.ExitCode
    `;
    await window.cockpit.spawn(['powershell.exe', '-NoLogo', '-NoProfile', '-NonInteractive', '-Command', command]);
}

document.querySelectorAll('[data-text]').forEach(node => { node.textContent = t(node.textContent); });
document.title = t(document.title);
document.documentElement.lang = window.cockpit.language.replaceAll('_', '-');
document.documentElement.dir = window.cockpit.language_direction;
if (window === window.top)
    document.querySelector('.app-passwords').setAttribute('data-standalone', '');

function showStatus(state, message) {
    status.dataset.state = state;
    status.textContent = t(message);
}

function update(active) {
    enabled = active;
    create.disabled = false;
    create.textContent = t(enabled ? 'Replace application password' : 'Create application password');
    revoke.disabled = !enabled;
    showStatus(enabled ? 'active' : 'inactive', enabled ? 'Application password active' : 'No application password');
}

function clearSecret() {
    user.textContent = '';
    password.textContent = '';
    copyStatus.textContent = '';
    secret.hidden = true;
}

async function request(path, method) {
    return fetch(path, { method, cache: 'no-store' });
}

async function change(method) {
    if (busy) return;
    const confirmation = method === 'DELETE'
        ? 'Revoking this password disconnects existing app-password sessions. Continue?'
        : 'Replacing this password disconnects existing app-password sessions. Continue?';
    if (enabled && !window.confirm(t(confirmation))) return;
    busy = true;
    create.disabled = revoke.disabled = true;
    clearSecret();
    try {
        if (setupRequired && method === 'POST') {
            showStatus('loading', 'Loading…');
            await configureWorker();
            setupRequired = false;
        }
        const response = await request(api, method);
        if (!response.ok) throw new Error();
        if (method === 'POST') {
            const result = await response.json();
            account.textContent = result.user;
            if (!window.cockpit?.hidden) {
                user.textContent = result.user;
                password.textContent = result.password;
                secret.hidden = false;
                document.getElementById('copy-password').focus();
            }
        }
        update(method === 'POST');
    } catch {
        busy = false;
        await load();
        showStatus('error', 'Could not update the application password.');
    } finally {
        busy = false;
    }
}

async function load() {
    if (busy) return;
    busy = true;
    try {
        const response = await request(api + '/status', 'POST');
        if (response.ok) {
            const result = await response.json();
            account.textContent = result.user;
            setupRequired = result.setupRequired === true;
            update(result.enabled);
            if (setupRequired)
                showStatus('inactive', 'Creating your first application password requires administrator approval to set up background access.');
        } else {
            create.disabled = revoke.disabled = true;
            showStatus('error', response.status === 404
                ? 'Application passwords are not configured for this Windows account.'
                : 'Sign in to Cockpit on localhost to manage application passwords.');
        }
    } catch {
        create.disabled = revoke.disabled = true;
        showStatus('error', 'Could not reach the gateway');
    } finally {
        busy = false;
    }
}

async function copy(element) {
    try {
        await navigator.clipboard.writeText(element.textContent);
        copyStatus.textContent = t('Copied');
    } catch {
        const range = document.createRange();
        range.selectNodeContents(element);
        window.getSelection().removeAllRanges();
        window.getSelection().addRange(range);
        copyStatus.textContent = t('Select and copy this value manually.');
    }
}

create.onclick = () => change('POST');
revoke.onclick = () => change('DELETE');
document.getElementById('copy-user').onclick = () => copy(user);
document.getElementById('copy-password').onclick = () => copy(password);
window.addEventListener('pagehide', clearSecret);
window.cockpit?.addEventListener('visibilitychange', () => {
    if (window.cockpit.hidden) clearSecret();
    else load();
});
if (window !== window.top && window.cockpit?.transport) {
    window.cockpit.transport.wait(load);
} else {
    load();
}
