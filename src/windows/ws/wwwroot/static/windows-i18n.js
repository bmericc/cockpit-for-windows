// SPDX-License-Identifier: LGPL-2.1-or-later
(() => {
    // Shell restores its per-tab machine overlay before fetching packages.
    // Refresh only the local system menu on upgrades, including existing tabs.
    const api = window.cockpit;
    const currentSystem = api?.manifests?.system;
    if (window === window.top && currentSystem?.menu && api.sessionStorage) {
        try {
            const key = api.sessionStorage.prefixedKey('v2-machines.json');
            const machines = JSON.parse(window.sessionStorage.getItem(key));
            const system = machines?.overlay?.localhost?.manifests?.system;
            if (system && (JSON.stringify(system.menu) !== JSON.stringify(currentSystem.menu) ||
                JSON.stringify(system.tools) !== JSON.stringify(currentSystem.tools))) {
                system.menu = currentSystem.menu;
                system.tools = currentSystem.tools;
                window.sessionStorage.setItem(key, JSON.stringify(machines));
            }
        } catch {
            // Let Shell handle unavailable or incompatible storage.
        }
    }
    let turkish = false;
    try {
        turkish = /(?:^|;\s*)CockpitLang=tr(?:[-_]tr)?(?:;|$)/i.test(document.cookie);
    } catch {
        // Cookie access can be blocked in an embedded frame.
        turkish = window.cockpit?.language === 'tr';
    }
    const messages = {
        'Web UI': 'Web arayüzü',
        'User name': 'Kullanıcı adı', Password: 'Parola', 'Log in': 'Oturum aç',
        'Could not reach the gateway': 'Ağ geçidine ulaşılamadı',
        'Too many attempts. Wait and try again.': 'Çok fazla deneme yapıldı. Bekleyip tekrar deneyin.',
        'Wrong user name or password': 'Kullanıcı adı veya parola yanlış',
        'Sign in with Windows Hello': 'Windows Hello ile giriş',
        'Waiting for Windows Hello…': 'Windows Hello doğrulaması bekleniyor…',
        'Application password': 'Uygulama parolası',
        'Client authentication': 'İstemci kimlik doğrulaması',
        'Windows account': 'Windows hesabı',
        'Password status': 'Parola durumu',
        'New application password': 'Yeni uygulama parolası',
        'Copy user name': 'Kullanıcı adını kopyala',
        'Copy password': 'Parolayı kopyala',
        Copied: 'Kopyalandı',
        'Select and copy this value manually.': 'Bu değeri seçip elle kopyalayın.',
        'Replacing this password disconnects existing app-password sessions. Continue?': 'Parolayı yenilemek mevcut uygulama parolası oturumlarını keser. Devam edilsin mi?',
        'Revoking this password disconnects existing app-password sessions. Continue?': 'Parolayı iptal etmek mevcut uygulama parolası oturumlarını keser. Devam edilsin mi?',
        'Back to Cockpit': 'Cockpit’e dön',
        'Use the application password to connect a cockpit-ws or MCP client with your Windows account.': 'Windows hesabınla cockpit-ws veya MCP istemcisine bağlanmak için uygulama parolasını kullan.',
        'Create application password': 'Uygulama parolası oluştur',
        'Replace application password': 'Uygulama parolasını yenile',
        'Revoke application password': 'Uygulama parolasını iptal et',
        'Copy the password now. It will only be shown once.': 'Parolayı şimdi kopyala. Yalnızca bir kez gösterilir.',
        'Application password active': 'Uygulama parolası etkin',
        'No application password': 'Uygulama parolası yok',
        'Could not update the application password.': 'Uygulama parolası güncellenemedi.',
        'Application passwords are not configured for this Windows account.': 'Bu Windows hesabı için uygulama parolası kurulumu yapılmamış.',
        'Sign in to Cockpit on localhost to manage application passwords.': 'Uygulama parolalarını yönetmek için bu bilgisayarda Cockpit’e giriş yap.',
        'Windows Hello sign-in did not complete. Try again or use your password.': 'Windows Hello girişi tamamlanmadı. Tekrar deneyin veya parolanızı kullanın.',
        Overview: 'Genel bakış', Services: 'Hizmetler', Logs: 'Günlükler', Terminal: 'Uçbirim',
        CPU: 'İşlemci', Memory: 'Bellek', Disk: 'Disk', Network: 'Ağ',
        Storage: 'Depolama', Networking: 'Ağ', Volumes: 'Birimler', Volume: 'Birim',
        'Physical disks': 'Fiziksel diskler', 'File system': 'Dosya sistemi',
        Capacity: 'Kapasite', Used: 'Kullanılan', Free: 'Boş', Partitions: 'Bölümler',
        Interfaces: 'Arayüzler', Interface: 'Arayüz', Addresses: 'Adresler',
        Gateway: 'Ağ geçidi', 'Link speed': 'Bağlantı hızı', Received: 'Alınan', Sent: 'Gönderilen',
        Up: 'Bağlı', Down: 'Bağlı değil', 'No data': 'Veri yok',
        'packets/s': 'paket/sn', packets: 'paket',
        'Processor time': 'İşlemci süresi', Read: 'Okuma', Write: 'Yazma', In: 'Gelen', Out: 'Giden',
        'System information': 'Sistem bilgileri', 'Cockpit version': 'Cockpit sürümü', Uptime: 'Çalışma süresi',
        'System information unavailable.': 'Sistem bilgileri alınamadı.',
        'Waiting for data': 'Veri bekleniyor', 'Loading…': 'Yükleniyor…',
        Host: 'Bilgisayar adı', Build: 'Derleme', Domain: 'Etki alanı', Processor: 'İşlemci',
        d: ' gün', h: ' sa', m: ' dk', Refresh: 'Yenile', Updated: 'Son güncelleme',
        'Refresh failed': 'Yenileme başarısız', 'Filter services': 'Hizmetleri filtrele',
        Service: 'Hizmet', Status: 'Durum', Action: 'İşlem', Running: 'Çalışıyor',
        Stopped: 'Durduruldu', Paused: 'Duraklatıldı', StartPending: 'Başlatılıyor',
        StopPending: 'Durduruluyor', PausePending: 'Duraklatılıyor', ContinuePending: 'Sürdürülüyor',
        Start: 'Başlat', Stop: 'Durdur', 'Request completed': 'İstek tamamlandı',
        'System · Latest 50 events': 'Sistem · Son 50 olay', 'Filter events': 'Olayları filtrele',
        Time: 'Zaman', Level: 'Düzey', Source: 'Kaynak', ID: 'Kimlik', Message: 'İleti',
        Clear: 'Temizle', Connect: 'Bağlan', Disconnect: 'Bağlantıyı kes', Run: 'Çalıştır',
        'Connecting…': 'Bağlanıyor…', Disconnected: 'Bağlantı kesildi', 'PowerShell output': 'PowerShell çıktısı',
        'Single-line commands only. Disconnect ends the session. Full-screen programs and password prompts are unsupported.':
            'Yalnızca tek satırlı komutlar desteklenir. Bağlantıyı kesmek oturumu kapatır. Tam ekran programlar ve parola istemleri desteklenmez.',
        'SSH keys': 'SSH anahtarları', 'Public keys': 'Açık anahtarlar', Close: 'Kapat',
        'No public keys found.': 'Açık anahtar bulunamadı.', 'Invalid public key': 'Geçersiz açık anahtar',
        'Not installed': 'Kurulu değil', 'Unable to list SSH keys': 'SSH anahtarları listelenemedi',
        'Read-only view of .pub files in your Windows profile.': 'Windows profilinizdeki .pub dosyaları salt okunur olarak gösterilir.',
    };
    const t = text => turkish && Object.hasOwn(messages, text) ? messages[text] : text;
    window.windowsText = t;
    if (!turkish) return;
    document.documentElement.lang = 'tr';
    document.title = t(document.title);
    if (window.cockpit)
        cockpit.locale(Object.fromEntries(Object.entries(messages).map(([key, value]) => [key, [null, value]])));
    document.addEventListener('DOMContentLoaded', () => {
        for (const item of document.querySelectorAll('#login-form label, #login-button-text, #terminal h1, #terminal button, #terminal small'))
            item.textContent = t(item.textContent);
        if (document.querySelector('#terminal #output'))
            document.getElementById('output').setAttribute('aria-label', t('PowerShell output'));
    });
})();
