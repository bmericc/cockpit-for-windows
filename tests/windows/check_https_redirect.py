# SPDX-License-Identifier: LGPL-2.1-or-later
"""Read-only checks against a running local gateway. No credentials required."""
import argparse
import http.client


def check(port):
    for host in ('127.0.0.1', '::1'):
        for method, headers, expected in (
            ('GET', {}, 308),
            ('HEAD', {'Host': 'example.invalid'}, 308),
            ('POST', {}, 400),
            ('GET', {'Upgrade': 'websocket', 'Connection': 'Upgrade'}, 400),
            ('GET', {'Authorization': 'invalid'}, 400),
        ):
            conn = http.client.HTTPConnection(host, port, timeout=5)
            try:
                path = '/system/logs?q=one%20two'
                conn.request(method, path, headers=headers)
                response = conn.getresponse()
                assert response.status == expected, (method, host, response.status)
                location = response.getheader('Location')
                target = f'https://localhost:{port}{path}' if expected == 308 else None
                assert location == target, location
                assert not response.getheader('Set-Cookie')
                assert response.read() == (b'' if method == 'HEAD' else b'HTTPS required')
            finally:
                conn.close()
    print('IPv4 and IPv6 redirect checks passed')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--port', type=int, default=9090)
    check(parser.parse_args().port)
