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
    def test_pages(self):
        manifest = json.loads((SYSTEM / 'manifest.json').read_text())
        for page in ['index', 'services']:
            self.assertIn(page, manifest['menu'])
            html = (SYSTEM / (page + '.html')).read_text()
            self.assertIn('src="windows.js"', html)
            self.assertIn('href="windows.css"', html)

    def query(self, name):
        def template(key):
            return re.search(r'const ' + key + r' = `([^`]+)`;', JS).group(1)

        command = template('command').replace('${script}', template(name))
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
        for key in ['cpu', 'used', 'read', 'write', 'receive', 'send', 'uptime']:
            self.assertGreaterEqual(data[key], 0, key)

    @unittest.skipUnless(sys.platform == 'win32', 'requires Windows service manager')
    def test_services(self):
        services = self.query('serviceList')
        self.assertIsInstance(services, list)
        self.assertTrue(any(s['status'] == 'Running' and s['name'] for s in services))
