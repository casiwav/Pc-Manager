# Fosheptic Windows Setup (`Fosheptic-Setup-<version>.exe`)

**Fosheptic** is a free, open-source, local-first Windows 10/11 (x64) System Scanner, 5-Tier File Classifier, Security & System Integrity & Remnants Suite, Storage & Repair Toolkit, and Live Hardware/Process Diagnostics app licensed under the [MIT License](../LICENSE).

---

## English

### What This Installer Does
- Installs the self-contained Fosheptic application files into **`C:\Program Files\Fosheptic\`** (no external .NET runtime download required).
- Creates a clean Start Menu entry and an optional Desktop shortcut (**`FOSHEPTIC.exe`**).
- Stores scan history, Golden Baselines, local allowlist rules, Quarantine Vault items, and 1-click rollback backups (`perf-backup.json`) strictly locally under **`%LocalAppData%\FOSHEPTIC\`**.
- No cloud telemetry, no accounts, and scan data is never uploaded. The only request made without a click is one HTTPS version check to GitHub at startup, which can be turned off.

### SHA-256 Verified In-App Updater
- At startup the app checks GitHub for a new version (`CheckUpdatesOnStartup = true` by default). You can turn this off in the update window.
- The updater uses only HTTPS to five allowed hosts (`api.github.com`, `github.com`, `objects.githubusercontent.com`, `release-assets.githubusercontent.com`, `github-releases.githubusercontent.com`) and accepts release files only from `casiwav/Pc-Manager`. When you click download, it saves the installer to `%TEMP%\Fosheptic-Update\` and verifies its SHA-256 digest against `SHA256SUMS.txt`.
- If the SHA-256 checksum does not match, the downloaded file is **immediately aborted and deleted** before any installer execution.

### Reversible Operations & Safety
- **Quarantine Vault:** Flagged items isolated in Security & Virus Center are moved reversibly with metadata so they can be restored cleanly.
- **Backups:** Performance and Privacy adjustments save a local snapshot (`perf-backup.json`) for 1-click rollback. HOSTS is not part of it: each HOSTS edit first saves a timestamped `hosts-*.bak` copy.
- **Recycle Bin Removals:** Orphaned app leftovers and remnant cleanups move files to the Windows Recycle Bin rather than permanently shredding them.

### Source-Only Repository Principle & Checksum Verification
- The GitHub source repository contains **only auditable source code** (zero precompiled `.exe` binaries).
- Precompiled Windows installers (`Fosheptic-Setup-<version>.exe`) are built from source by GitHub Actions CI and published exclusively on **GitHub Releases** alongside `SHA256SUMS.txt`.

Verify the installer digest in PowerShell before running:
```powershell
Get-FileHash .\Fosheptic-Setup-<version>.exe -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

### Windows SmartScreen Notice
Because this is an independent, non-commercial open-source release without a paid Authenticode EV certificate, Windows SmartScreen may show *"Windows protected your PC"*. You can verify the SHA-256 checksum above or build directly from source (`./scripts/Build-Release.ps1 -Version x.y.z`) before choosing **More info → Run anyway**.

### Uninstall, GDPR/KVKK/ePrivacy & MIT No-Warranty Notice
- Uninstall cleanly anytime from **Windows Settings → Apps → Installed apps → Fosheptic** (your local data and backups in `%LocalAppData%\FOSHEPTIC\` remain preserved unless you remove them). If the app changed Windows settings, the uninstaller asks whether to put them back first.
- **GDPR / KVKK / ePrivacy Compliance:** 100% local execution with zero external fonts or CDNs (zero IP leaks to third-party font servers), zero cookies, zero `localStorage` tracking, and zero telemetry. Network use: the startup version check (can be turned off) and features you start yourself — update download, DNS benchmark, game server ping, LAN device name lookup, winget check/upgrade, Defender signature update, Windows Update, DISM repair and web links (details in [PRIVACY.md](../PRIVACY.md)).
- **Non-Affiliation:** Fosheptic is an independent open-source tool and is not affiliated with Riot Vanguard, FACEIT, Easy Anti-Cheat (EAC), BattlEye, or Microsoft.
- **No Warranty:** Provided `"AS IS"` without warranty of any kind under the MIT License, for authorized local diagnostics on systems you own or are explicitly authorized to administer (TCK m. 243–245 / CFAA).

---

## Türkçe

### Bu Kurulum Dosyası Ne Yapar?
- Bağımsız (self-contained) Fosheptic uygulama dosyalarını **`C:\Program Files\Fosheptic\`** klasörüne kurar (ek .NET kurulumu gerektirmez).
- Başlat Menüsü girişi ve isteğe bağlı Masaüstü kısayolu (**`FOSHEPTIC.exe`**) oluşturur.
- Tarama geçmişini, Altın Taban (Golden Baseline) kayıtlarını, yerel izin listesini, Karantina Kasasını (Quarantine Vault) ve tek tıkla geri alma yedeklerini (`perf-backup.json`) yalnızca yerel olarak **`%LocalAppData%\FOSHEPTIC\`** altında saklar.
- Bulut telemetrisi ve hesap sistemi yoktur, tarama verileri hiçbir yere yüklenmez. Tıklamadan yapılan tek istek, açılışta GitHub'a giden tek bir HTTPS sürüm denetimidir; kapatılabilir.

### SHA-256 Doğrulamalı Uygulama İçi Güncelleyici
- Uygulama açılışta yeni sürüm olup olmadığını GitHub'dan denetler (`CheckUpdatesOnStartup` varsayılan olarak `true`). Güncelleme penceresinden kapatabilirsiniz.
- Güncelleyici yalnızca HTTPS ile izin verilen beş sunucuya (`api.github.com`, `github.com`, `objects.githubusercontent.com`, `release-assets.githubusercontent.com`, `github-releases.githubusercontent.com`) bağlanır ve sürüm dosyalarını yalnızca `casiwav/Pc-Manager` deposundan kabul eder. İndirmeyi siz başlattığınızda kurulum dosyası `SHA256SUMS.txt` ile SHA-256 doğrulamasından geçirilir.
- Özet (hash) uyuşmazsa dosya **anında iptal edilir ve silinir**.

### Geri Alınabilir İşlemler & Güvenlik
- **Karantina Kasası, JSON Yedekleri (`perf-backup.json`) ve Geri Dönüşüm Kutusu:** Güvenlik, performans, gizlilik ve artık dosya temizleme işlemleri geri alınabilir şekilde tasarlanmıştır. `perf-backup.json` HOSTS dosyasını içermez; her HOSTS düzenlemesinden önce ayrı bir `hosts-*.bak` kopyası alınır.

### Bütünlük Doğrulama (PowerShell SHA-256)
```powershell
Get-FileHash .\Fosheptic-Setup-<version>.exe -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

### Kaldırma, GDPR/KVKK/ePrivacy, Bağımsızlık & MIT Garantisiz Kullanım Bildirimi
- **Windows Ayarlar → Uygulamalar → Yüklü uygulamalar → Fosheptic** üzerinden tek tıkla kaldırılabilir. Uygulama Windows ayarlarını değiştirdiyse kaldırma programı önce bunları geri almayı sorar.
- **GDPR / KVKK / ePrivacy Uyumu:** Harici yazı tipi veya CDN kullanmaz (üçüncü taraf font sunucularına IP sızıntısı yoktur), çerez (cookie), `localStorage` takibi ve telemetri içermez. Tüm tarama ve **Sistem Bütünlüğü & Kalıntılar** analizleri %100 yerel çalışır; ağ istekleri, açılıştaki sürüm denetimi (kapatılabilir) ile sizin başlattığınız işlemlerle sınırlıdır: güncelleme indirme, DNS testi, oyun sunucusu ping'i, yerel ağ cihaz adı sorgusu, winget denetimi/yükseltmesi, Defender imza güncellemesi, Windows Update, DISM onarımı ve web bağlantıları (ayrıntılar [PRIVACY.md](../PRIVACY.md) dosyasında).
- Fosheptic bağımsız bir açık kaynak aracıdır; Riot Vanguard, FACEIT, Easy Anti-Cheat (EAC), BattlEye veya Microsoft ile hiçbir bağlantısı yoktur.
- MIT Lisansı kapsamında hiçbir garanti olmaksızın `"OLDUĞU GİBİ"` sunulur; yalnızca kendi cihazınızda veya açık yetkiniz olan sistemlerde yerel tanılama amacıyla kullanılmalıdır (TCK m. 243–245).
