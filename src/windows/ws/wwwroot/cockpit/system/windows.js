// SPDX-License-Identifier: LGPL-2.1-or-later
(function windowsPanel(){
    const get = id => document.getElementById(id);
    const t = typeof window.windowsText === 'function' ? window.windowsText : text => text;
    const overview = get('overview');
    const logs = get('logs');
    const root = overview || logs || get('services');
    const node = (tag, text) => {
        const item = document.createElement(tag);
        item.textContent = text;
        return item;
    };

    async function query(script) {
        const command = `
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
            ${script}
            ConvertTo-Json -InputObject $result -Depth 4 -Compress
        `;
        const job = cockpit.spawn(['powershell.exe', '-NoLogo', '-NoProfile', '-NonInteractive',
            '-Command', command], { binary: true });
        const timeout = setTimeout(() => job.close('timeout'), 30000);
        try {
            const output = await job;
            return JSON.parse(typeof output === 'string' ? output : new TextDecoder().decode(output));
        } finally {
            clearTimeout(timeout);
        }
    }

    const metrics = `
        $os = Get-CimInstance Win32_OperatingSystem
        function Get-OptionalMetric($className) {
            try { Get-CimInstance $className -ErrorAction Stop } catch { return $null }
        }
        $cpu = Get-OptionalMetric Win32_PerfFormattedData_PerfOS_Processor | Where-Object Name -eq '_Total'
        $load = $cpu.PercentProcessorTime
        if ($null -eq $load) {
            $processors = Get-OptionalMetric Win32_Processor | Where-Object { $null -ne $_.LoadPercentage }
            if ($processors) { $load = [math]::Round(($processors | Measure-Object LoadPercentage -Average).Average) }
        }
        $disk = Get-OptionalMetric Win32_PerfFormattedData_PerfDisk_PhysicalDisk | Where-Object Name -eq '_Total'
        $net = Get-OptionalMetric Win32_PerfFormattedData_Tcpip_NetworkInterface
        $result = @{
            cpu = $load
            total = $os.TotalVisibleMemorySize
            used = $os.TotalVisibleMemorySize - $os.FreePhysicalMemory
            read = $disk.DiskReadBytesPersec
            write = $disk.DiskWriteBytesPersec
            receive = $null
            send = $null
            uptime = [math]::Floor(((Get-Date) - $os.LastBootUpTime).TotalMinutes)
        }
        if ($net) {
            $result.receive = ($net | Measure-Object BytesReceivedPersec -Sum).Sum
            $result.send = ($net | Measure-Object BytesSentPersec -Sum).Sum
        }
    `;

    const inventory = `
        $os = Get-CimInstance Win32_OperatingSystem
        $pc = Get-CimInstance Win32_ComputerSystem
        $cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
        $bios = Get-CimInstance Win32_BIOS
        $result = [ordered]@{
            Host = $pc.Name
            Windows = $os.Caption
            Build = $os.Version
            Domain = $pc.Domain
            Processor = $cpu.Name
            Model = $pc.Model
            BIOS = $bios.SMBIOSBIOSVersion
        }
    `;

    const eventList = `
        $result = @(Get-WinEvent -LogName System -MaxEvents 50 | ForEach-Object {
            $message = try { [string]$_.Message } catch { '' }
            if ($message.Length -gt 2048) { $message = $message.Substring(0, 2048) + '…' }
            [pscustomobject]@{
                time = $_.TimeCreated.ToString('yyyy-MM-dd HH:mm:ss')
                level = $_.LevelDisplayName
                source = $_.ProviderName
                id = $_.Id
                message = $message
            }
        })
    `;

    let events = [];
    function renderEvents() {
        const term = get('filter').value.toLowerCase();
        const rows = events.filter(event => Object.values(event).join(' ').toLowerCase().includes(term));
        get('count').textContent = rows.length + ' / ' + events.length;
        get('rows').replaceChildren(...rows.map(event => {
            const row = document.createElement('tr');
            for (const value of [event.time, event.level, event.source, event.id, event.message]) {
                row.append(node('td', value ?? '—'));
            }
            return row;
        }));
    }

    const serviceList = `
        $result = @(Get-Service | Sort-Object DisplayName | ForEach-Object {
            @{ name = $_.Name; label = $_.DisplayName; status = $_.Status.ToString(); canStop = $_.CanStop }
        })
    `;

    function serviceCommand(name, action) {
        if (!['Start', 'Stop'].includes(action)) throw new Error('Invalid operation');
        // Service names are data, never PowerShell expressions or wildcard patterns.
        const data = btoa(String.fromCharCode(...new TextEncoder().encode(name)));
        return `
            $name = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('${data}'))
            $service = Get-Service | Where-Object { $_.Name -eq $name }
            if (@($service).Count -ne 1) { throw 'Service unavailable' }
            ${action}-Service -InputObject $service -ErrorAction Stop -WarningAction SilentlyContinue
            $result = $true
        `;
    }

    const cards = ['CPU', 'Memory', 'Disk', 'Network'];
    const samples = cards.map(() => []);
    const rate = n => n == null ? '—' : n < 1048576 ? (n / 1024).toFixed(1) + ' KiB/s' : (n / 1048576).toFixed(1) + ' MiB/s';

    function plot(index, value, detail, ...series) {
        const card = get('metric' + index);
        card.querySelector('strong').textContent = value;
        card.querySelector('small').textContent = detail;
        const points = samples[index];
        points.push(series);
        if (points.length > 60) points.shift();
        const max = index < 2 ? 100 : Math.max(1, ...points.flat());
        const ctx = card.querySelector('canvas').getContext('2d');
        ctx.clearRect(0, 0, 600, 120);
        series.forEach((_, line) => {
            ctx.beginPath();
            ctx.strokeStyle = line ? '#009596' : '#2684ff';
            ctx.lineWidth = 4;
            points.forEach((sample, i) => {
                if (sample[line] == null) return;
                const x = (60 - points.length + i) * 10;
                const y = 114 - sample[line] / max * 108;
                if (i && points[i - 1][line] != null) ctx.lineTo(x, y);
                else ctx.moveTo(x, y);
            });
            ctx.stroke();
        });
    }

    function renderMetrics(m) {
        const memory = 100 * m.used / m.total;
        plot(0, m.cpu == null ? '—' : m.cpu + '%', t('Processor time'), m.cpu);
        plot(1, memory.toFixed(1) + '%', (m.used / 1048576).toFixed(1) + ' / ' +
            (m.total / 1048576).toFixed(1) + ' GiB', memory);
        plot(2, t('Read') + ' ' + rate(m.read), t('Write') + ' ' + rate(m.write), m.read, m.write);
        plot(3, t('In') + ' ' + rate(m.receive), t('Out') + ' ' + rate(m.send), m.receive, m.send);
        get('uptime').textContent = Math.floor(m.uptime / 1440) + t('d') + ' ' +
            Math.floor(m.uptime / 60) % 24 + t('h') + ' ' + m.uptime % 60 + t('m');
    }

    async function loadInventory() {
        try {
            const info = await query(inventory);
            get('facts').replaceChildren(...Object.entries(info).flatMap(([key, value]) =>
                [node('dt', t(key)), node('dd', value || '—')]));
        } catch (error) {
            get('facts').textContent = t('System information unavailable.') + ' ' + error.message;
        }
    }

    let services = [];
    let busy = false;
    let timer;

    function renderServices() {
        const filter = get('filter').value.toLowerCase();
        const rows = services.filter(s => [s.name, s.label, s.status, t(s.status)].some(v => v.toLowerCase().includes(filter)));
        get('count').textContent = rows.length + ' / ' + services.length;
        get('rows').replaceChildren(...rows.map(s => {
            const row = node('tr', '');
            const label = node('td', s.label);
            label.append(node('small', s.name));
            const cell = node('td', '');
            const action = s.status === 'Stopped' ? 'Start' : s.status === 'Running' && s.canStop ? 'Stop' : null;
            if (action) {
                const button = node('button', t(action));
                button.disabled = busy;
                button.onclick = () => changeService(s, action);
                cell.append(button);
            }
            row.append(label, node('td', t(s.status)), cell);
            return row;
        }));
    }

    async function changeService(service, action) {
        if (busy || !confirm(t(action) + ' ' + service.label + ' (' + service.name + ')?')) return;
        busy = true;
        renderServices();
        get('operation').textContent = t(action) + ' · ' + service.name + '…';
        try {
            await query(serviceCommand(service.name, action));
            get('operation').textContent = service.name + ' · ' + t('Request completed');
        } catch (error) {
            get('operation').textContent = service.name + ' · ' + error.message;
        } finally {
            busy = false;
            await refresh();
        }
    }

    async function refresh() {
        clearTimeout(timer);
        if (busy || cockpit.hidden || document.hidden) return;
        busy = true;
        get('refresh').disabled = true;
        try {
            if (overview) renderMetrics(await query(metrics));
            else if (logs) events = await query(eventList);
            else services = await query(serviceList);
            get('updated').textContent = t('Updated') + ' ' + new Date().toLocaleTimeString();
        } catch (error) {
            get('updated').textContent = t('Refresh failed') + ' · ' + error.message;
        } finally {
            busy = false;
            get('refresh').disabled = false;
            if (logs) renderEvents();
            else if (!overview) renderServices();
            if (overview) timer = setTimeout(refresh, 5000);
        }
    }

    root.className = 'windows';
    root.innerHTML = `
        <header><h1>${t(overview ? 'Overview' : logs ? 'Logs' : 'Services')}</h1>
        <span role="status" id="updated">${t('Loading…')}</span><button id="refresh">${t('Refresh')}</button></header>
    ` + (overview ? `
        <div class="metrics">${cards.map((name, i) => `
            <section id="metric${i}"><h2>${t(name)}</h2><strong>—</strong><small>${t('Waiting for data')}</small>
            <canvas width="600" height="120" aria-hidden="true"></canvas></section>`).join('')}</div>
        <section><h2>${t('System information')}</h2><dl><dt>${t('Uptime')}</dt><dd id="uptime">—</dd></dl>
        <dl id="facts">${t('Loading…')}</dl></section>
    ` : logs ? `
        <section><h2>${t('System · Latest 50 events')}</h2>
        <input type="search" id="filter" placeholder="${t('Filter events')}" aria-label="${t('Filter events')}">
        <span id="count"></span>
        <table><thead><tr><th>${t('Time')}</th><th>${t('Level')}</th><th>${t('Source')}</th><th>${t('ID')}</th><th>${t('Message')}</th></tr></thead>
        <tbody id="rows"></tbody></table></section>
    ` : `
        <section><input type="search" id="filter" placeholder="${t('Filter services')}" aria-label="${t('Filter services')}">
        <span id="count"></span><p id="operation" role="status"></p>
        <table><thead><tr><th>${t('Service')}</th><th>${t('Status')}</th><th>${t('Action')}</th></tr></thead>
        <tbody id="rows"></tbody></table></section>
    `);
    if (overview) loadInventory();
    else get('filter').oninput = logs ? renderEvents : renderServices;
    get('refresh').onclick = () => {
        if (overview) loadInventory();
        refresh();
    };
    cockpit.addEventListener('visibilitychange', refresh);
    document.addEventListener('visibilitychange', refresh);
    refresh();
})();
