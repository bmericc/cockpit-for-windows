// SPDX-License-Identifier: LGPL-2.1-or-later
(function windowsPanel(){
    const get = id => document.getElementById(id);
    const t = typeof window.windowsText === 'function' ? window.windowsText : text => text;
    const overview = get('overview');
    const logs = get('logs');
    const storage = get('storage');
    const networking = get('networking');
    const devices = storage || networking;
    const root = overview || logs || devices || get('services');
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
        # Avoid probing missing WMI performance classes on every refresh.
        $cpuCounter = $null
        try {
            $cpuCounter = [Diagnostics.PerformanceCounter]::new('Processor', '% Processor Time', '_Total', $true)
            $null = $cpuCounter.NextValue()
        } catch {
            if ($cpuCounter) { $cpuCounter.Dispose() }
            $cpuCounter = $null
        }
        $result = @{
            cpu = $null
            total = $os.TotalVisibleMemorySize
            used = $os.TotalVisibleMemorySize - $os.FreePhysicalMemory
            read = $null
            write = $null
            receive = $null
            send = $null
            uptime = [math]::Floor(((Get-Date) - $os.LastBootUpTime).TotalMinutes)
        }
        $counters = @()
        foreach ($category in 'PhysicalDisk','LogicalDisk') {
            try {
                foreach ($name in 'Disk Read Bytes/sec','Disk Write Bytes/sec') {
                    $counter = [Diagnostics.PerformanceCounter]::new($category, $name, '_Total', $true)
                    $counters += $counter
                    $null = $counter.NextValue()
                }
                break
            } catch {
                foreach ($counter in $counters) { $counter.Dispose() }
                $counters = @()
            }
        }
        $adapters = @()
        try {
            foreach ($nic in [Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
                if ($nic.OperationalStatus -ne 'Up' -or $nic.NetworkInterfaceType -eq 'Loopback') { continue }
                try {
                    $before = $nic.GetIPStatistics()
                    $adapters += @{ nic = $nic; before = $before; clock = [Diagnostics.Stopwatch]::StartNew() }
                } catch { continue }
            }
        } catch { $adapters = @() }
        # All rate counters share the same sampling interval.
        if ($cpuCounter -or $counters.Count -or $adapters.Count) { Start-Sleep -Milliseconds 1000 }
        if ($cpuCounter) {
            try { $result.cpu = [math]::Round($cpuCounter.NextValue()) }
            catch { $result.cpu = $null }
            finally { $cpuCounter.Dispose() }
        }
        if ($counters.Count) {
            try {
                $readRate = $counters[0].NextValue()
                $writeRate = $counters[1].NextValue()
                $result.read = $readRate
                $result.write = $writeRate
            } catch {
                # Keep unavailable rates null.
            } finally {
                foreach ($counter in $counters) { $counter.Dispose() }
            }
        }
        $hasBytes = $false
        $hasPackets = $false
        $inPackets = $outPackets = 0
        foreach ($adapter in $adapters) {
            try {
                $after = $adapter.nic.GetIPStatistics()
                $seconds = $adapter.clock.Elapsed.TotalSeconds
                $rx = $after.BytesReceived - $adapter.before.BytesReceived
                $tx = $after.BytesSent - $adapter.before.BytesSent
                if ($rx -lt 0 -or $tx -lt 0 -or $seconds -le 0) { continue }
                if ($after.BytesReceived -or $after.BytesSent) { $hasBytes = $true }
                $inCount = $after.UnicastPacketsReceived + $after.NonUnicastPacketsReceived
                $outCount = $after.UnicastPacketsSent + $after.NonUnicastPacketsSent
                $inDelta = $inCount - $adapter.before.UnicastPacketsReceived - $adapter.before.NonUnicastPacketsReceived
                $outDelta = $outCount - $adapter.before.UnicastPacketsSent - $adapter.before.NonUnicastPacketsSent
                if (($inCount -or $outCount) -and $inDelta -ge 0 -and $outDelta -ge 0) {
                    $hasPackets = $true
                    $inPackets += $inDelta / $seconds
                    $outPackets += $outDelta / $seconds
                }
                $result.receive += $rx / $seconds
                $result.send += $tx / $seconds
            } catch { continue }
        }
        if (!$hasBytes -and $hasPackets) {
            $result.packets = $true
            $result.receive = $inPackets
            $result.send = $outPackets
        }
        if ($null -eq $result.cpu) {
            $processors = Get-OptionalMetric Win32_Processor | Where-Object { $null -ne $_.LoadPercentage }
            if ($processors) { $result.cpu = [math]::Round(($processors | Measure-Object LoadPercentage -Average).Average) }
        }
        if ($null -eq $result.read) {
            $disk = Get-OptionalMetric Win32_PerfFormattedData_PerfDisk_PhysicalDisk | Where-Object Name -eq '_Total'
            $result.read = $disk.DiskReadBytesPersec
            $result.write = $disk.DiskWriteBytesPersec
        }
        if ($null -eq $result.receive) {
            $net = Get-OptionalMetric Win32_PerfFormattedData_Tcpip_NetworkInterface
            if ($net) {
                $result.receive = ($net | Measure-Object BytesReceivedPersec -Sum).Sum
                $result.send = ($net | Measure-Object BytesSentPersec -Sum).Sum
            }
        }
    `;

    const storageList = `
        $result = @{
            volumes = @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType = 3 OR DriveType = 2' |
                Select-Object DeviceID,VolumeName,FileSystem,Size,FreeSpace)
            disks = @(Get-CimInstance Win32_DiskDrive |
                Select-Object Index,Model,InterfaceType,Size,Partitions,Status)
        }
    `;

    const networkList = `
        $result = @([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() |
            Where-Object NetworkInterfaceType -ne 'Loopback' | ForEach-Object {
                $nic = $_
                $ip = $null
                $stats = $null
                try { $ip = $nic.GetIPProperties() } catch {}
                try { $stats = $nic.GetIPStatistics() } catch {}
                [pscustomobject]@{
                    name = $nic.Name
                    status = $nic.OperationalStatus.ToString()
                    speed = $nic.Speed
                    addresses = ($ip.UnicastAddresses | ForEach-Object { $_.Address.IPAddressToString }) -join ', '
                    gateway = ($ip.GatewayAddresses | ForEach-Object { $_.Address.IPAddressToString }) -join ', '
                    dns = ($ip.DnsAddresses | ForEach-Object { $_.IPAddressToString }) -join ', '
                    received = $stats.BytesReceived
                    sent = $stats.BytesSent
                    packetsIn = $stats.UnicastPacketsReceived + $stats.NonUnicastPacketsReceived
                    packetsOut = $stats.UnicastPacketsSent + $stats.NonUnicastPacketsSent
                }
            })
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
        # Read the MSI service version once per inventory, outside metric polling.
        try {
            $svc = Get-CimInstance Win32_Service -Filter "Name='Cockpit'" -ErrorAction Stop
            $exe = $svc.PathName.Trim('"')
            if ($svc.State -eq 'Running' -and $exe -match '^[A-Z]:[\\\\].*[\\\\]Cockpit[.]Windows[.]Ws[.]exe$') {
                $result.GatewayVersion = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion.Split('+')[0]
                $panel = Join-Path (Split-Path -LiteralPath $exe) 'wwwroot/cockpit/system/windows.js'
                $result.PanelHash = (Get-FileHash -LiteralPath $panel).Hash.Substring(0,8).ToLowerInvariant()
            }
        } catch { } # Portable deployments may have no installed service.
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

    let packetMode = false;
    function renderMetrics(m) {
        const memory = 100 * m.used / m.total;
        plot(0, m.cpu == null ? '—' : m.cpu + '%', t('Processor time'), m.cpu);
        plot(1, memory.toFixed(1) + '%', (m.used / 1048576).toFixed(1) + ' / ' +
            (m.total / 1048576).toFixed(1) + ' GiB', memory);
        plot(2, t('Read') + ' ' + rate(m.read), t('Write') + ' ' + rate(m.write), m.read, m.write);
        if (packetMode !== Boolean(m.packets)) samples[3].length = 0;
        packetMode = Boolean(m.packets);
        const networkRate = packetMode ? n => n.toFixed(1) + ' ' + t('packets/s') : rate;
        plot(3, t('In') + ' ' + networkRate(m.receive), t('Out') + ' ' + networkRate(m.send), m.receive, m.send);
        get('uptime').textContent = Math.floor(m.uptime / 1440) + t('d') + ' ' +
            Math.floor(m.uptime / 60) % 24 + t('h') + ' ' + m.uptime % 60 + t('m');
    }

    async function loadVersion() {
        try {
            const response = await fetch('/static/windows-version.json', { cache: 'no-store' });
            if (!response.ok) return;
            const { version } = await response.json();
            if (typeof version === 'string' && version)
                get('cockpit-version').textContent = version;
        } catch { /* Portable builds can report the version through inventory. */ }
    }

    async function loadInventory() {
        try {
            const { GatewayVersion, PanelHash, ...info } = await query(inventory);
            const version = get('cockpit-version');
            if (version.textContent === '—' && GatewayVersion)
                version.textContent = GatewayVersion;
            if (PanelHash) info['Web UI'] = '#' + PanelHash;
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

    function bytes(value) {
        if (value == null) return '—';
        const units = ['B', 'KiB', 'MiB', 'GiB', 'TiB', 'PiB'];
        let i = 0;
        while (value >= 1024 && i < units.length - 1) { value /= 1024; i++; }
        return value.toLocaleString(undefined, { maximumFractionDigits: 1 }) + ' ' + units[i];
    }

    function deviceTable(title, headers, rows) {
        const section = node('section');
        section.append(node('h2', t(title)));
        if (!rows.length) {
            section.append(node('p', t('No data')));
            return section;
        }
        const table = node('table');
        table.setAttribute('aria-label', t(title));
        const head = table.createTHead().insertRow();
        headers.forEach(label => head.append(node('th', t(label))));
        const body = table.createTBody();
        for (const values of rows) {
            const row = body.insertRow();
            for (const value of values) {
                const cell = row.insertCell();
                if (value instanceof HTMLElement) cell.append(value);
                else cell.textContent = value === '' || value == null ? '—' : value;
            }
        }
        section.append(table);
        return section;
    }

    function usage(volume) {
        if (!volume.Size || volume.FreeSpace == null) return '—';
        const used = volume.Size - volume.FreeSpace;
        const box = node('div', bytes(used));
        const bar = node('progress');
        bar.max = volume.Size;
        bar.value = used;
        bar.setAttribute('aria-label', volume.DeviceID + ' ' + t('Used'));
        box.append(bar);
        return box;
    }

    function renderDevices(data) {
        const target = get('devices');
        if (storage) {
            target.replaceChildren(
                deviceTable('Volumes', ['Volume', 'File system', 'Used', 'Free', 'Capacity'],
                    data.volumes.map(v => [[v.DeviceID, v.VolumeName].filter(Boolean).join(' '),
                        v.FileSystem, usage(v), bytes(v.FreeSpace), bytes(v.Size)])),
                deviceTable('Physical disks', ['Disk', 'Model', 'Interface', 'Partitions', 'Capacity', 'Status'],
                    data.disks.map(d => [d.Index, d.Model, d.InterfaceType, d.Partitions, bytes(d.Size), d.Status])));
        } else {
            target.replaceChildren(
                deviceTable('Interfaces', ['Interface', 'Status', 'Link speed', 'Received', 'Sent'],
                    data.map(n => [n.name, t(n.status), n.status === 'Up' && n.speed > 0
                        ? n.speed / 1e6 + ' Mbps' : '—', traffic(n, true), traffic(n, false)])),
                deviceTable('Addresses', ['Interface', 'Addresses', 'Gateway', 'DNS'],
                    data.map(n => [n.name, n.addresses, n.gateway, n.dns])));
        }
    }

    function traffic(n, incoming) {
        if (!n.received && !n.sent && (n.packetsIn || n.packetsOut))
            return (incoming ? n.packetsIn : n.packetsOut).toLocaleString() + ' ' + t('packets');
        return bytes(incoming ? n.received : n.sent);
    }

    async function refresh() {
        clearTimeout(timer);
        if (busy || cockpit.hidden || document.hidden) return;
        const started = Date.now();
        busy = true;
        get('refresh').disabled = true;
        try {
            if (overview) renderMetrics(await query(metrics));
            else if (devices) renderDevices(await query(storage ? storageList : networkList));
            else if (logs) events = await query(eventList);
            else services = await query(serviceList);
            get('updated').textContent = t('Updated') + ' ' + new Date().toLocaleTimeString();
        } catch (error) {
            get('updated').textContent = t('Refresh failed') + ' · ' + error.message;
        } finally {
            busy = false;
            get('refresh').disabled = false;
            if (logs) renderEvents();
            else if (!overview && !devices) renderServices();
            if (overview) timer = setTimeout(refresh, Math.max(1000, 5000 - (Date.now() - started)));
        }
    }

    const title = overview ? 'Overview' : logs ? 'Logs' : storage ? 'Storage' : networking ? 'Networking' : 'Services';
    root.className = 'windows';
    root.innerHTML = `
        <header><div style="margin-right:auto"><h1>${t(title)}</h1></div>
        <span role="status" id="updated">${t('Loading…')}</span><button id="refresh">${t('Refresh')}</button></header>
    ` + (overview ? `
        <div class="metrics">${cards.map((name, i) => `
            <section id="metric${i}"><h2>${t(name)}</h2><strong>—</strong><small>${t('Waiting for data')}</small>
            <canvas width="600" height="120" aria-hidden="true"></canvas></section>`).join('')}</div>
        <section><h2>${t('System information')}</h2><dl>
        <dt>${t('Uptime')}</dt><dd id="uptime">—</dd>
        <dt>${t('Cockpit version')}</dt><dd id="cockpit-version">—</dd></dl>
        <dl id="facts">${t('Loading…')}</dl></section>
    ` : devices ? '<div id="devices"></div>' : logs ? `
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
    if (overview) {
        loadVersion();
        loadInventory();
    }
    else if (!devices) get('filter').oninput = logs ? renderEvents : renderServices;
    get('refresh').onclick = () => {
        if (overview) loadInventory();
        refresh();
    };
    cockpit.addEventListener('visibilitychange', refresh);
    document.addEventListener('visibilitychange', refresh);
    refresh();
})();
