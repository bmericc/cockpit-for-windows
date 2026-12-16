// SPDX-License-Identifier: LGPL-2.1-or-later
(() => {
    const get = id => document.getElementById(id);
    const t = typeof window.windowsText === 'function' ? window.windowsText : text => text;
    const input = get('command');
    const output = get('output');
    const shell = `
        [Console]::InputEncoding = [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        while ($true) {
            [Console]::WriteLine("PS $pwd>")
            $line = [Console]::ReadLine()
            if ($null -eq $line) { break }
            [Console]::WriteLine($line)
            try { . ([scriptblock]::Create($line)) *>&1 | Out-String -Stream | ForEach-Object { [Console]::WriteLine($_) } }
            catch { [Console]::WriteLine($_.ToString()) }
        }
    `;
    let channel;
    function append(text) {
        output.textContent = (output.textContent + text).slice(-100000);
        output.scrollTop = output.scrollHeight;
    }
    function connect() {
        const decoder = new TextDecoder();
        channel = cockpit.channel({ payload: 'stream', binary: true,
            spawn: ['powershell.exe', '-NoLogo', '-NoProfile', '-NonInteractive', '-Command', shell] });
        get('toggle').textContent = t('Disconnect');
        get('state').textContent = t('Connecting…');
        channel.addEventListener('message', (_, bytes) => {
            if (input.disabled) {
                input.disabled = get('run').disabled = false;
                get('state').textContent = 'Windows PowerShell';
                input.focus();
            }
            append(decoder.decode(bytes, { stream: true }));
        });
        channel.addEventListener('close', (_, info) => {
            append(decoder.decode());
            channel = null;
            input.value = '';
            input.disabled = get('run').disabled = true;
            get('toggle').textContent = t('Connect');
            get('state').textContent = info.message || info.problem || t('Disconnected');
        });
    }
    get('prompt').onsubmit = event => {
        event.preventDefault();
        if (!channel || input.disabled || !input.value.trim()) return;
        channel.send(new TextEncoder().encode(input.value + '\n'));
        input.value = '';
        input.focus();
    };
    get('toggle').onclick = () => channel ? channel.close() : connect();
    get('clear').onclick = () => { output.textContent = ''; };
    window.addEventListener('pagehide', () => channel?.close());
    connect();
})();
