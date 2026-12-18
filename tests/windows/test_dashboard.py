# SPDX-License-Identifier: LGPL-2.1-or-later
"""Read-only checks of the exact inventory, performance and service queries."""
import json
import re
import subprocess
import sys
import unittest
from pathlib import Path

SYSTEM = Path(__file__).resolve().parents[2] / 'src/windows/ws/wwwroot/cockpit/system'
JS = (SYSTEM / 'windows.js').read_text(encoding='utf-8')


class DashboardTests(unittest.TestCase):
    @unittest.skipUnless(sys.platform == 'win32', 'requires Windows PowerShell')
    def test_ssh_public_inventory(self):
        import tempfile
        import base64
        import hashlib

        script = (SYSTEM / 'windows-ssh.js').read_text(encoding='utf-8')
        command = re.search(r'const inventory = `([^`]+)`;', script).group(1).replace('\\\\', '\\')
        with tempfile.TemporaryDirectory() as temp:
            profile = Path(temp)
            folder = profile / '.ssh'
            folder.mkdir()
            (folder / 'other').write_text('ignored')
            (folder / 'example.pub').write_text('ssh-ed25519 YWJj test')
            (folder / 'invalid.pub').write_text('invalid')
            command = command.replace("[Environment]::GetFolderPath('UserProfile')",
                                      "'" + temp.replace("'", "''") + "'")
            data = json.loads(subprocess.check_output(
                ['powershell.exe', '-NoLogo', '-NoProfile', '-NonInteractive', '-Command', command],
                timeout=20).decode('utf-8-sig'))
            digest = base64.b64encode(hashlib.sha256(b'abc').digest()).decode().rstrip('=')
            self.assertEqual(data['keys'], [{'name': 'example.pub', 'fingerprint': 'SHA256:' + digest},
                                            {'name': 'invalid.pub', 'fingerprint': None}])

    def test_web_assets(self):
        root = SYSTEM.parent.parent
        manifest = json.loads((SYSTEM / 'manifest.json').read_text())
        pages = [root / 'index.html', SYSTEM.parent / 'shell/index.html']
        for section in ('menu', 'tools'):
            pages.extend(SYSTEM / (name + '.html') for name in manifest[section])
        # The gateway generates package translations and manifests at runtime.
        dynamic = {'po.js', '../base1/po.js', '../shell/po.js', '../manifests.js', '../manifests-i18n.js'}
        for page in pages:
            html = page.read_text(encoding='utf-8')
            for asset in re.findall(r'(?:src|href)="([^"]+\.(?:css|js|svg))"', html):
                if asset not in dynamic:
                    base = root if asset.startswith('/') else page.parent
                    self.assertTrue((base / asset.lstrip('/')).is_file(), (page.name, asset))
        self.assertTrue((root / 'static/windows-classic.svg').is_file())

    @unittest.skipUnless(sys.platform == 'win32', 'requires Windows PowerShell')
    def test_terminal(self):
        script = (SYSTEM / 'windows-terminal.js').read_text(encoding='utf-8')
        shell = re.search(r'const shell = `([^`]+)`;', script).group(1)
        output = subprocess.check_output(
            ['powershell.exe', '-NoLogo', '-NoProfile', '-NonInteractive', '-Command', shell],
            input="$sample = 'İstanbul'\n$sample + (20 + 22)\nthrow 'test-error'\n6 * 7\n".encode(),
            timeout=30).decode('utf-8').splitlines()
        self.assertIn('İstanbul42', output)
        self.assertIn('test-error', output)
        self.assertIn('42', output)

    def test_pages(self):
        manifest = json.loads((SYSTEM / 'manifest.json').read_text())
        for page in ['index', 'services', 'logs']:
            self.assertIn(page, manifest['menu'])
            html = (SYSTEM / (page + '.html')).read_text()
            self.assertIn('src="windows.js"', html)
            self.assertIn('href="windows.css"', html)

    @unittest.skipUnless(sys.platform == 'win32', 'requires Windows Event Log')
    def test_events(self):
        events = self.query('eventList')
        self.assertIsInstance(events, list)
        self.assertLessEqual(len(events), 50)
        for event in events:
            self.assertTrue(event['source'])
            self.assertIsInstance(event['id'], int)
            self.assertIsInstance(event['message'], str)

    def query(self, name, prelude='', replacements=None):
        def template(key):
            return re.search(r'const ' + key + r' = `([^`]+)`;', JS).group(1)

        command = template('command').replace('${script}', prelude + '\n' + template(name))
        for original, fixture in (replacements or {}).items():
            self.assertIn(original, command)
            command = command.replace(original, fixture)
        self.assertNotRegex(command, r'(?i)(start|stop)-service')
        output = subprocess.check_output(
            ['powershell.exe', '-NoLogo', '-NoProfile', '-NonInteractive', '-Command', command],
            timeout=30)
        return json.loads(output.decode('utf-8-sig'))

    @unittest.skipUnless(sys.platform == 'win32', 'requires Windows PowerShell')
    def test_inventory(self):
        data = self.query('inventory')
        self.assertTrue(data['Host'])
        self.assertTrue(data['Windows'])

    @unittest.skipUnless(sys.platform == 'win32', 'requires Windows performance counters')
    def test_metrics(self):
        data = self.query('metrics')
        self.assertGreater(data['total'], 0)
        self.assertLessEqual(data['used'], data['total'])
        for key in ['used', 'uptime']:
            self.assertGreaterEqual(data[key], 0, key)
        for key in ['cpu', 'read', 'write', 'receive', 'send']:
            if data[key] is not None:
                self.assertGreaterEqual(data[key], 0, key)

    @unittest.skipUnless(sys.platform == 'win32', 'requires Windows PowerShell')
    def test_missing_counters(self):
        stub = """
        function Get-CimInstance($className) {
            switch ($className) {
                'Win32_OperatingSystem' {
                    [pscustomobject]@{TotalVisibleMemorySize=100;FreePhysicalMemory=40;LastBootUpTime=(Get-Date)}
                }
                'Win32_Processor' { [pscustomobject]@{LoadPercentage=42} }
                default { throw 'Invalid class 0x80041010' }
            }
        }
        """
        for source, expected in [(stub, 42), (stub.replace('LoadPercentage=42', 'LoadPercentage=$null'), None)]:
            data = self.query('metrics', source, {
                "[Diagnostics.PerformanceCounter]::new('Processor', '% Processor Time', '_Total', $true)": "throw 'No CPU'",
                '[Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()': '@()',
                '[Diagnostics.PerformanceCounter]::new($category, $name, \'_Total\', $true)': "throw 'No counters'",
            })
            self.assertEqual(data['cpu'], expected)
            self.assertEqual(data['used'], 60)
            for key in ['read', 'write', 'receive', 'send']:
                self.assertIsNone(data[key])

        fake = """
        $interface = [pscustomobject]@{ OperationalStatus='Up'; NetworkInterfaceType='Ethernet'; count=0 }
        $interface | Add-Member ScriptMethod GetIPStatistics {
            $this.count++
            [pscustomobject]@{ BytesReceived=1000*$this.count; BytesSent=2000*$this.count }
        }
        function New-TestCounter($name) {
            $obj = [pscustomobject]@{ name=$name }
            $obj | Add-Member ScriptMethod NextValue { if ($this.name -like '*Read*') { 123 } else { 456 } }
            $obj | Add-Member ScriptMethod Dispose {}
            $obj
        }
        """
        replacements = {
            '[Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()': '@($interface)',
            '[Diagnostics.PerformanceCounter]::new($category, $name, \'_Total\', $true)': 'New-TestCounter $name',
            '[Diagnostics.Stopwatch]::StartNew()': '[pscustomobject]@{Elapsed=@{TotalSeconds=2}}',
        }
        data = self.query('metrics', stub + fake, replacements)
        self.assertEqual([data[k] for k in ('read', 'write', 'receive', 'send')], [123, 456, 500, 1000])
        packet_fixture = fake.replace('BytesReceived=1000*$this.count; BytesSent=2000*$this.count',
                                      'BytesReceived=0; BytesSent=0; UnicastPacketsReceived=8*$this.count; '
                                      'UnicastPacketsSent=4*$this.count')
        data = self.query('metrics', stub + packet_fixture, replacements)
        self.assertTrue(data['packets'])
        self.assertEqual((data['receive'], data['send']), (4, 2))

    @unittest.skipUnless(sys.platform == 'win32', 'requires Windows PowerShell')
    def test_devices(self):
        storage = self.query('storageList')
        self.assertTrue(any(v['Size'] > 0 for v in storage['volumes'] if v['Size']))
        self.assertIsInstance(storage['disks'], list)
        adapters = self.query('networkList')
        self.assertIsInstance(adapters, list)
        for adapter in adapters:
            self.assertTrue(adapter['name'])
            self.assertIn('addresses', adapter)

    @unittest.skipUnless(sys.platform == 'win32', 'requires Windows service manager')
    def test_services(self):
        services = self.query('serviceList')
        self.assertIsInstance(services, list)
        self.assertTrue(any(s['status'] == 'Running' and s['name'] for s in services))
