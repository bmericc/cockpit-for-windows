// SPDX-License-Identifier: LGPL-2.1-or-later
// The upstream credentials dialog expects /bin/sh and a Unix agent socket.
(() => {
    const t = typeof window.windowsText === 'function' ? window.windowsText : text => text;
    const inventory = `
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        $agent = Get-Service -Name ssh-agent -ErrorAction SilentlyContinue
        $status = if ($agent) { $agent.Status.ToString() } else { 'Not installed' }
        $profileDir = [Environment]::GetFolderPath('UserProfile')
        if (!$profileDir) { throw 'Windows profile unavailable' }
        $dir = Join-Path $profileDir '.ssh'
        $keys = @()
        if (Test-Path -LiteralPath $dir -PathType Container) {
            $keys = @(Get-ChildItem -LiteralPath $dir -Filter '*.pub' -File -Attributes !ReparsePoint |
                Where-Object { $_.Extension -eq '.pub' -and $_.Length -le 65536 } |
                Sort-Object Name | ForEach-Object {
                    $file = $_
                    $fingerprint = $null
                    $line = Get-Content -LiteralPath $file.FullName -TotalCount 1
                    $parts = "$line".Trim() -split '\\s+', 3
                    if ($parts.Count -ge 2 -and $parts[0] -match '^(ssh-|ecdsa-|sk-)') {
                        try {
                            $blob = [Convert]::FromBase64String($parts[1])
                            $sha = [Security.Cryptography.SHA256]::Create()
                            try { $fingerprint = 'SHA256:' + [Convert]::ToBase64String($sha.ComputeHash($blob)).TrimEnd('=') }
                            finally { $sha.Dispose() }
                        } catch [FormatException] {}
                    }
                    [pscustomobject]@{ name = $file.Name; fingerprint = $fingerprint }
                })
        }
        ConvertTo-Json -InputObject @{ agent = $status; keys = $keys } -Depth 3 -Compress
    `;
    function element(tag, text) {
        const item = document.createElement(tag);
        item.textContent = text;
        return item;
    }
    function showKeys() {
        const dialog = document.createElement('dialog');
        dialog.id = 'windows-ssh';
        dialog.setAttribute('aria-labelledby', 'windows-ssh-title');
        const title = element('h2', t('SSH keys'));
        title.id = 'windows-ssh-title';
        const status = element('p', '');
        status.setAttribute('role', 'status');
        const list = element('dl', '');
        const refresh = element('button', t('Refresh'));
        const close = element('button', t('Close'));
        let job;
        async function load() {
            refresh.disabled = true;
            list.replaceChildren();
            status.textContent = t('Loading…');
            job = cockpit.spawn(['powershell.exe', '-NoLogo', '-NoProfile', '-NonInteractive', '-Command', inventory], { binary: true });
            const timer = setTimeout(() => job.close('timeout'), 15000);
            try {
                const output = await job;
                const result = JSON.parse(typeof output === 'string' ? output : new TextDecoder().decode(output));
                status.textContent = 'ssh-agent · ' + t(result.agent);
                if (!result.keys.length) status.textContent += ' — ' + t('No public keys found.');
                for (const key of result.keys)
                    list.append(element('dt', key.name), element('dd', key.fingerprint || t('Invalid public key')));
            } catch (error) {
                status.textContent = t('Unable to list SSH keys') + ' · ' + error.message;
            } finally {
                clearTimeout(timer);
                refresh.disabled = false;
                job = null;
            }
        }
        close.onclick = () => dialog.close();
        refresh.onclick = load;
        dialog.onclose = () => {
            job?.close();
            dialog.remove();
        };
        dialog.append(title, element('p', t('Read-only view of .pub files in your Windows profile.')), status, list, refresh, close);
        document.body.append(dialog);
        dialog.showModal();
        load();
    }
    document.addEventListener('click', event => {
        if (!event.target.closest('#sshkeys')) return;
        event.preventDefault();
        event.stopPropagation();
        if (!document.getElementById('windows-ssh')) showKeys();
    }, true);
})();
