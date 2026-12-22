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
    let selected = '';
    try {
        selected = document.cookie.match(/(?:^|;\s*)CockpitLang=([^;]+)/i)?.[1] || '';
    } catch {
        // Cookie access can be blocked in an embedded frame.
        selected = window.cockpit?.language || '';
    }
    selected = selected.toLowerCase().replaceAll('_', '-');
    const turkish = selected === 'tr' || selected === 'tr-tr';
    // Login runs before the authenticated Shell catalog is available.
    const login = {
        'ar-eg': ["اسم المستخدِم","كلمة السر","تسجيل الدخول","تسجيل الدخول باستخدام Windows Hello"],
        'ca-es': ["Nom d'usuari","Contrasta","Inicia la sessió","Inicia la sessió amb Windows Hello"],
        'cs-cz': ["Uživatelské jméno","Heslo","Přihlásit se","Přihlásit se pomocí Windows Hello"],
        'de-de': ["Benutzername","Passwort","Anmelden","Mit Windows Hello anmelden"],
        'es-es': ["Nombre de usuario","Contraseña","Iniciar sesión","Iniciar sesión con Windows Hello"],
        'fi-fi': ["Käyttäjänimi","Salasana","Kirjaudu sisään","Kirjaudu Windows Hellolla"],
        'fr-fr': ["Nom d’utilisateur","Mot de passe","Connexion","Se connecter avec Windows Hello"],
        'he-il': ["שם משתמש","סיסמה","כניסה","כניסה באמצעות Windows Hello"],
        'id-id': ["Nama pengguna","Kata sandi","Masuk","Masuk dengan Windows Hello"],
        'it-it': ["Nome utente","Password","Accedi","Accedi con Windows Hello"],
        'ja-jp': ["ユーザー名","パスワード","ログイン","Windows Hello でサインイン"],
        'ka-ge': ["მომხმარებლის სახელი","პაროლი","შესვლა","Windows Hello-ით შესვლა"],
        'ko-kr': ["사용자 이름","비밀번호","로그인","Windows Hello로 로그인"],
        'lo-la': ["ຊື່ຜູ້ໃຊ້","ລະຫັດຜ່ານ","ເຂົ້າສູ່ລະບົບ","ເຂົ້າສູ່ລະບົບດ້ວຍ Windows Hello"],
        'lv-lv': ["Lietotājvārds","Parole","Pieteikties","Pierakstīties ar Windows Hello"],
        'nl-nl': ["Gebruikersnaam","Wachtwoord","Inloggen","Aanmelden met Windows Hello"],
        'pl-pl': ["Nazwa użytkownika","Hasło","Zaloguj","Zaloguj się za pomocą funkcji Windows Hello"],
        'pt-br': ["Nome do usuário","Senha","Entrar","Entrar com o Windows Hello"],
        'ro-ro': ["Numele utilizatorului","Parola","Conectează-te","Conectare cu Windows Hello"],
        'ru-ru': ["Имя пользователя","Пароль","Войти","Войти с помощью Windows Hello"],
        'sk-sk': ["Meno používateľa","Heslo","Prihlásiť","Prihlásiť sa cez Windows Hello"],
        'sv-se': ["Användarnamn","Lösenord","Logga in","Logga in med Windows Hello"],
        'tr-tr': ["Kullanıcı adı","Parola","Oturum aç","Windows Hello ile giriş"],
        'uk-ua': ["Ім'я користувача","Пароль","Увійти","Увійти за допомогою Windows Hello"],
        'zh-cn': ["用户名","密码","登录","使用 Windows Hello 登录"],
        'zh-tw': ["使用者名稱","密碼","登入","使用 Windows Hello 登入"],
    };
    const choice = Object.keys(login).find(key => key === selected || key.split('-')[0] === selected);
    const fields = ['User name', 'Password', 'Log in', 'Sign in with Windows Hello'];
    const messages = {
        'Web UI': 'Web arayüzü',
        'User name': 'Kullanıcı adı', Password: 'Parola', 'Log in': 'Oturum aç',
        'Could not reach the gateway': 'Ağ geçidine ulaşılamadı',
        'Too many attempts. Wait and try again.': 'Çok fazla deneme yapıldı. Bekleyip tekrar deneyin.',
        'Wrong user name or password': 'Kullanıcı adı veya parola yanlış',
        'Retry connection': 'Bağlantıyı tekrar dene',
        'Signed in, but /cockpit/socket failed. Check the certificate and security software, then retry the connection.':
            'Giriş başarılı ancak /cockpit/socket bağlantısı kurulamadı. Sertifikayı ve güvenlik yazılımını kontrol edip bağlantıyı tekrar deneyin.',
        'Sign in with Windows Hello': 'Windows Hello ile giriş',
        'Waiting for Windows Hello…': 'Windows Hello doğrulaması bekleniyor…',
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
    const t = text => {
        if (turkish && Object.hasOwn(messages, text)) return messages[text];
        const index = fields.indexOf(text);
        return choice && index >= 0 ? login[choice][index] : text;
    };
    window.windowsText = t;
    if (!choice) return;
    document.documentElement.lang = choice;
    document.documentElement.dir = ['ar-eg', 'he-il'].includes(choice) ? 'rtl' : 'ltr';
    document.title = t(document.title);
    if (turkish && window.cockpit)
        cockpit.locale(Object.fromEntries(Object.entries(messages).map(([key, value]) => [key, [null, value]])));
    document.addEventListener('DOMContentLoaded', () => {
        for (const item of document.querySelectorAll('#login-form label, #login-button-text, #terminal h1, #terminal button, #terminal small'))
            item.textContent = t(item.textContent);
        if (document.querySelector('#terminal #output'))
            document.getElementById('output').setAttribute('aria-label', t('PowerShell output'));
    });
})();
