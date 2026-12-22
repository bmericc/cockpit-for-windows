# Cockpit for Windows

<p align="center">
  <a href="https://github.com/bmericc/cockpit-for-windows/actions/workflows/windows-installer.yml"><img src="https://github.com/bmericc/cockpit-for-windows/actions/workflows/windows-installer.yml/badge.svg?event=push" alt="Windows installer and tests"></a>
  <a href="https://github.com/bmericc/cockpit-for-windows/releases/latest"><img src="https://img.shields.io/github/v/release/bmericc/cockpit-for-windows" alt="Latest release"></a>
  <a href="docs/windows-installer.md"><img src="https://img.shields.io/badge/Windows-x64%20MSI-0078D4" alt="Windows x64 MSI"></a>
  <a href="src/windows/ws/Cockpit.Windows.Ws.csproj"><img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&amp;logoColor=white" alt=".NET 10"></a>
  <a href="https://cockpit-project.org/"><img src="https://img.shields.io/badge/Cockpit-upstream-0066CC" alt="Upstream Cockpit"></a>
    <a href="https://github.com/bmericc/cockpit-mcp-gateway"><img src="https://img.shields.io/badge/Cockpit%20MCP%20Gateway-Supported-0066CC" alt="Cockpit MCP Gateway supported"></a>
  <a href="LICENSES/LGPL-2.1.txt"><img src="https://img.shields.io/badge/Windows%20port-LGPL--2.1--or--later-blue" alt="Windows port LGPL-2.1-or-later"></a>
  <a href="https://github.com/sponsors/bmericc"><img src="https://img.shields.io/badge/sponsor-%E2%9D%A4-ea4aaa?logo=githubsponsors" alt="Sponsor"></a>
</p>

[English](README.md) · **Türkçe**

Windows bilgisayarınızı tarayıcıdan yönetin. İşlemci, bellek, disk ve ağ kullanımını izleyin, sistem olaylarını inceleyin ve Windows hesabınızın yetkileriyle PowerShell komutları çalıştırın.

## Cockpit projesine teşekkürler

Bu bağımsız Windows uyarlaması, Linux sunucuları için geliştirilen [Cockpit](https://cockpit-project.org/) projesini temel alır. Shell arayüzü, tarayıcı istemcisi, giriş tasarımı, çeviriler ve iletişim protokolü için [Cockpit’e katkıda bulunanlara](https://github.com/cockpit-project/cockpit/graphs/contributors) teşekkür ederiz.

Windows sürümü .NET ağ geçidi, Windows kimlik doğrulaması ve PowerShell kullanan yönetim sayfaları içerir. [Özgün projeden](https://github.com/cockpit-project/cockpit) bağımsız geliştirilir. Linux için [resmî kurulum kılavuzuna](https://cockpit-project.org/running.html) bakın.

## Windows x64 kurulumu

1. [Sürümlerden](https://github.com/bmericc/cockpit-for-windows/releases) MSI paketini ve aynı sürüme ait SHA-256 dosyasını indirin. Önizleme paketi imzasızdır. Kurmadan önce `Get-FileHash` ile özeti karşılaştırın.
2. 9090 portunu kullanan geliştirme Launcher’ı varsa kapatın. MSI’ı yönetici onayıyla çalıştırın. **Cockpit** hizmeti `C:\Program Files\Cockpit` altına kurulur ve Windows ile birlikte başlar. Ayrı bir .NET SDK gerekmez.
3. [https://localhost:9090](https://localhost:9090/) adresini açın. Windows parolanızı girmeden önce sunucu sertifikasını doğrulayın. [Kurulum ve sertifika notlarını](docs/windows-installer.md) inceleyin.

### Yerel ağdan erişim

v0.1.0 yalnızca aynı bilgisayardan erişime izin verir. v0.1.1 ile kurulum veya yükseltme sırasında **Allow local network access** seçeneğini işaretleyebilirsiniz. Varsayılan olarak kapalıdır. Yalnızca güvendiğiniz ağlarda açın.

Aynı alt ağdaki başka bir cihazdan bağlanırken Windows bilgisayarın özel IPv4 adresini kullanın. Örneğin `https://192.168.1.25:9090/`. İstemcideki `localhost` o cihazın kendisini gösterir. 9090 portunu internete yönlendirmeyin.

## Yönetim ekranları

| Sayfa | İşlev |
| --- | --- |
| Genel bakış | Servis sürümü, web arayüzü dosya özeti, sistem bilgileri ve canlı performans grafikleri |
| Depolama | Birimlerin doluluk oranı, dosya sistemleri ve fiziksel diskler |
| Ağ | Arayüzler, adresler, bağlantı hızları ve trafik sayaçları |
| Hizmetler | Duruma göre filtreleme, onayla başlatma ve durdurma |
| Günlükler | Son 50 Windows sistem olayında arama |
| Uçbirim | Kalıcı PowerShell oturumunda tek satırlı komutlar |
| SSH anahtarları | Açık anahtar parmak izleri ve OpenSSH aracısının durumu |

Hizmeti `Get-Service Cockpit` ile kontrol edebilirsiniz. Kaldırmak için **Ayarlar → Uygulamalar → Yüklü uygulamalar** bölümünü kullanın.

[Geliştirme](docs/windows-development.md) · [Kaynaklar ve lisanslar](README.md#source-and-attribution) · [Yol haritası](docs/windows-roadmap.md)
