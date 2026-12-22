# SPDX-License-Identifier: LGPL-2.1-or-later
"""Check the public base1 catalog on a running, trusted localhost gateway."""
import http.client
from http.cookies import SimpleCookie
import re
import unittest


class LocaleTests(unittest.TestCase):
    def test_language_switch(self):
        conn = http.client.HTTPSConnection('localhost', 9090, timeout=5)
        self.addCleanup(conn.close)
        conn.request('GET', '/')
        login = conn.getresponse()
        login.read()
        default = SimpleCookie(login.getheader('Set-Cookie', ''))['CockpitLang'].value
        for selection, expected in [('tr-tr', 'tr'), ('en-us', 'en'), ('TR_tr', 'tr'),
                                    ('missing', 'en'), (None, default.split('-')[0])]:
            with self.subTest(selection=selection):
                headers = {'Cookie': f'CockpitLang={selection}'} if selection else {}
                conn.request('GET', '/cockpit/base1/po.js', headers=headers)
                response = conn.getresponse()
                body = response.read().decode('utf-8')
                self.assertEqual(response.status, 200)
                self.assertIn('no-store', response.getheader('Cache-Control', ''))
                self.assertIn('Cookie', response.getheader('Vary', ''))
                language = re.search(r'"language":\s*"([^"]+)"', body)
                self.assertIsNotNone(language)
                self.assertEqual(re.split('[-_]', language.group(1))[0], expected)


if __name__ == '__main__':
    unittest.main()
