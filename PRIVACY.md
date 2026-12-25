# Privacy Policy

**Fosheptic** is built on a **Zero-Telemetry, Local-First** architecture.

## Zero-Telemetry Guarantee

- **One Startup Request:** At launch Fosheptic makes one HTTPS request to GitHub to check for a new version. It can be turned off in the update window. Scans and idle operation make no requests of their own.
- **No Tracking or Accounts:** There are no user accounts, no analytics SDKs, no crash-reporting servers, and no advertising identifiers.
- **No Scan Uploads:** Scan results, file hashes, process lists, and system diagnostics (including System Integrity & Remnants checks) never leave your machine.

## GDPR, KVKK & ePrivacy Compliance

- **Zero External Fonts or CDNs:** Fosheptic uses 100% self-hosted/local system typography — no requests are ever made to external font providers or CDNs, preventing third-party IP address leaks.
- **Zero Cookies or `localStorage` Tracking:** No cookies, no `localStorage` tracking, no fingerprinting, and no behavioral telemetry exist anywhere in the application.
- **100% Local Execution:** All 18 collectors, 5-tier classification, Security & Virus Center, System Integrity & Remnants, and Storage & Repair features execute strictly locally. Apart from the startup version check, outbound network connections occur only when you start one of the features documented below.

## Local-Only Data Storage

All persistent application data is stored exclusively on your local drive under **`%LocalAppData%\FOSHEPTIC\`** (Windows case-insensitive path `%LocalAppData%\Fosheptic\`):

| Path | Purpose |
| :--- | :--- |
| `scans\` | Up to 30 locally saved JSON scan records |
| `baseline.json` | Optional Golden Baseline scan for local drift comparison |
| `allowlist.json` | Local SHA-256 / path allowlist rules |
| `quarantine\` | Reversible Quarantine Vault items and metadata |
| `backups\perf-backup.json` | Reversible snapshot for 1-click performance & privacy restore (does not contain HOSTS) |
| `backups\hosts-*.bak` | Copy of the HOSTS file saved before each edit |
| `settings.json` | UI language (`en` / `tr`) and local preferences (including the startup update check toggle) |
| `crash.log` | Local-only diagnostic log if an unhandled exception occurs |

When you download an update, the installer is staged under `%TEMP%\Fosheptic-Update\`. It is deleted if verification fails, and replaced by the next download of the same version. `SHA256SUMS.txt` is read in memory only.

Uninstalling Fosheptic via **Windows Settings → Apps → Installed apps** removes `C:\Program Files\Fosheptic\` and shortcuts; your local data in `%LocalAppData%\FOSHEPTIC\` stays on your disk unless you delete it manually.

## Network Features

This is the complete list. Only the update check runs without a click, and it can be turned off.

| Feature | When | What goes over the network |
| :--- | :--- | :--- |
| **GitHub update check** | At app start (on by default; can be turned off in the update window) and on **Check for Updates** | One HTTPS request to the GitHub Releases API for `casiwav/Pc-Manager` |
| **Update download** | User clicks **Download & Verify** | `SHA256SUMS.txt` and the installer from this repository's GitHub release, SHA-256 verified before it can run |
| **DNS latency benchmark** | User runs the DNS benchmark | DNS queries for `one.one.one.one` to Cloudflare, Google, Quad9, AdGuard and OpenDNS resolvers |
| **Game server ping** | User runs the game ping test | The public Counter-Strike 2 region list from `api.steampowered.com`, one ICMP ping to each region, then to the five closest and to `1.1.1.1`, `8.8.8.8` and `9.9.9.9` |
| **LAN device name lookup** | User scans LAN devices | Reverse DNS lookups for the addresses in the local ARP table, sent to your configured DNS server |
| **Winget check and upgrade** | User checks for or installs app upgrades | `winget.exe` contacts its package sources and downloads installers from publishers |
| **Defender signature update** | User clicks **Update Defender Signatures** | Windows Defender (`MpCmdRun.exe -SignatureUpdate`) |
| **Windows Update check and launch** | User checks for or starts Windows updates | Windows Update Agent, `UsoClient.exe` and the Windows Settings page |
| **DISM health repair** | User runs DISM RestoreHealth (alone or as part of the repair sequence) | Windows may download repair files from Windows Update |
| **Web links** | User clicks a VirusTotal or driver vendor link | Opens in your default browser; Fosheptic itself uploads nothing |

The updater accepts HTTPS only, from five hosts: `api.github.com`, `github.com`, `objects.githubusercontent.com`, `release-assets.githubusercontent.com`, `github-releases.githubusercontent.com`. Release files are accepted only from `https://github.com/casiwav/Pc-Manager/releases/download/`. These requests carry no scan data or identifiers beyond what any HTTPS request reveals (your IP address and the updater's user agent).

## PII-Redacted Support Exports

When exporting reports (`HTML`, `Markdown`, `JSON`), you can enable **PII Redaction** (`--redact` in CLI or the UI export option) to mask Windows usernames, machine names, and user-profile directory paths before sharing a report with someone else.
