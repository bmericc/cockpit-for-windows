// SPDX-License-Identifier: LGPL-2.1-or-later
if (window === window.top && location.origin === 'https://localhost:9090') {
    const addLink = () => {
        const logout = document.getElementById('logout');
        const item = logout?.closest('li');
        if (!item || document.getElementById('windows-app-password-link')) return;

        const entry = document.createElement('li');
        entry.className = item.className;
        entry.setAttribute('role', 'none');
        const link = document.createElement('a');
        link.id = 'windows-app-password-link';
        link.href = '/cockpit/system/app-password.html';
        link.className = logout.className;
        link.setAttribute('role', 'menuitem');
        link.textContent = window.windowsText('Application password');
        entry.append(link);
        item.before(entry);
    };

    // PatternFly mounts dropdowns in a portal under document.body.
    new MutationObserver(addLink).observe(document.body, { childList: true, subtree: true });
    addLink();
}
