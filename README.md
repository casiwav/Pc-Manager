# Fosheptic

Open-source, 100% local **Windows System Scanner, File Classifier, Security & System Integrity Suite, Storage & Repair Toolkit, and Live Diagnostics** — installed cleanly via Windows Setup (`Fosheptic-Setup-<version>.exe`).

[![Fosheptic home screen](site/src/assets/app-home-en.webp)](https://fosheptic.xyz)

- **Zero Telemetry, Local-First** — Zero accounts and zero analytics; scan data is never uploaded. The only request made without a click is one HTTPS version check to GitHub at startup, which you can turn off. Every other network action is started by you.
- **Clean Windows Installer & SHA-256 Verified Updater** — Downloads as a single `Fosheptic-Setup-<version>.exe` installer from GitHub Releases, installs self-contained runtime files into `C:\Program Files\Fosheptic\`, and has an in-app updater verified against `SHA256SUMS.txt`.
- **Dark Metallic Studio (`EN / TR`)** — Opens directly into the full Dark Metallic Studio in English by default (with Turkish available via the header switcher), auto-loads the latest saved scan if available, and runs scans only on demand. Home says in one sentence how the PC is doing and what to do next.
- **Simple View & Keyboard Support** — One tick in Settings hides the Expert Tools (Ctrl+K still opens every page). Every control can be reached by keyboard and has a name for screen readers.
- **700+ Automated Unit Tests** — Core collectors, parsers, file classifiers, security/repair engines, CLI, and updater logic are backed by 700+ automated xUnit v3 unit tests.

## Features

### 1. System Forensics & 5-Tier File Classification
- **20 Built-In Local Collectors** — Inspects running processes & loaded modules, binary/DLL integrity, user-space executables, Prefetch, BAM/DAM, AppCompat/ShimCache, Amcache, SRUM, USN Journal, ShellBags, Recent/LNK targets, USB history & external drive activity, Windows Defender/security state, PowerShell history, autoruns, crash artifacts, and Windows Event logs.
- **5-Tier File Classification** — Separates every artifact into **Verified Windows OS**, **Trusted 3rd-Party**, **Unsigned / Unverified**, **System / Admin Tool**, and **Suspicious / Anomalous** — keeping verified Windows/Microsoft binaries out of false-positive alerts and 3rd-party lists, with click-to-expand details on every row.
- **PE Deep Profiler & File Inspector** — Drag-and-drop inspection computing SHA-256 & MD5, Authenticode trust, compiler/packer heuristics, maximum section entropy, `imphash`, imported DLL counts, disk tamper checks, offline reference matches, and optional browser-only VirusTotal lookup.
- **Offline USB VID/PID Decoder & Reference Guide** — Decodes USB hardware vendors and provides offline verification commands without touching the network.

### 2. Security & Virus Center
- **Windows Defender Integration (`MpCmdRun`)** — Triggers local Quick/Full/Custom Defender scans, checks protection status, and supports user-initiated signature updates via `MpCmdRun.exe`.
- **Persistence & Hijack Cleaner** — Audits and safely remediates IFEO debugger hijacks, WMI event subscriptions, suspicious Run/RunOnce entries, Winlogon/AppInit_DLLs, and scheduled persistence hooks with reversible JSON backups.
- **Offline IOC Scanner** — Matches local artifacts against built-in offline Indicators of Compromise (paths, hashes, command patterns) with zero cloud lookups.
- **Reversible Quarantine Vault** — Isolates flagged files into a local Quarantine Vault with metadata tracking so false positives can be restored cleanly at any time.

### 3. System Integrity & Remnants
- **System Integrity & Security Posture Auditor** — Checks Windows platform integrity prerequisites such as Secure Boot, TPM 2.0, HVCI / Core Isolation, VBS, Test-Signing / DSE state, and Windows Defender health.
- **Kernel Driver & BYOVD Auditor** — Audits loaded kernel drivers with signature verification, Windows-signed vs. unsigned badges, BYOVD (Bring Your Own Vulnerable Driver) risk warnings, normalized paths, and SHA-256 hashes.
- **BYOVD & Proxy DLL Remnant Cleaner** — Detects and safely removes leftover vulnerable driver artifacts and proxy DLL remnants (to the Windows Recycle Bin / Quarantine) without installing any kernel driver or injecting into any process.

### 4. Storage & System Repair
- **Clean my PC** — One guided page previews temporary files, old update downloads, crash records, browser, app and game caches, driver and Windows setup leftovers and the Recycle Bin on every drive, and deletes only the groups you leave ticked. It can close the programs that lock their cache, says what stayed and why, and can delete the rest at the next restart. Passwords, sign-ins and history are never touched.
- **Uninstall with Leftovers** — Runs a program's own uninstaller, then lists the folders, shortcuts, registry keys, startup entries, tasks, services and firewall rules it left. You pick what goes; folders go to the Recycle Bin and the rest is backed up.
- **Undo Center** — Lists every Windows setting the app has changed with its old value, to put back one by one or all at once. Startup hijacks, Defender exclusions and driver services it removed come back from here too. The uninstaller offers the same.
- **Disk & Duplicate Analyzer** — Maps large folders and identifies duplicate files locally by size and SHA-256 hash.
- **Every Cache, One by One** — The same places folder by folder. Game shader caches (NVIDIA/AMD/Intel/DirectX) are protected unless you say otherwise.
- **SFC / DISM & Restore Points** — Guided 1-click System File Checker (`sfc /scannow`), DISM image health repair (`RestoreHealth`), and Windows System Restore Point creation.
- **Protected UWP/Appx & Scheduled Tasks Manager** — Inspects and manages non-critical UWP/Appx packages and scheduled tasks while guarding critical Windows system components against accidental removal.
- **Reversible Performance, Privacy & HOSTS Suite** — 1-click Power Plan switcher, Game Mode & HAGS toggles, RAM working-set trim, DNS cache flush, App-Aware Cache Cleaner, Orphaned App Leftover Scanner (Recycle Bin), Startup Manager, and Telemetry toggles backed up to `perf-backup.json` for 1-click restore. HOSTS edits keep untouched lines as they are and save a timestamped `hosts-*.bak` copy first.
- **App Updates through winget** — Lists outdated apps and upgrades the ones you pick, with a plain reason for each one that failed.
- **Least Privilege for Others** — Web pages and uninstallers of per-user programs open with your own rights, not the app's administrator rights.

### 5. Network, Game, BSOD & Hardware Diagnostics
- **Live Network Connection Mapper & DNS Benchmark** — Enumerates active TCP/UDP endpoints with PID, process name, and 5-tier classification badges, plus an optional user-initiated DNS latency benchmark.
- **Game & BSOD Crash Diagnostics** — Parses Windows minidumps/BSOD bugchecks and recent application crash events to surface offending drivers or modules.
- **Hardware Health, Memory & Process Diagnostics** — Auto-updating CPU & GPU temperatures, CPU/RAM/Disk usage, physical drive S.M.A.R.T. health/wear telemetry, on-demand Memory Anomaly Scanner (`private-rwx-region`, `unbacked-pe-header`), and Process Tree & File-Lock Finder.

### 6. Power-User Workflow, Baselines & Headless CLI
- **Golden Baseline & Scan Diff** — Save any trusted scan as your Golden Baseline and compare future scans against it to surface newly added/removed artifacts, new suspicious findings, and driver changes.
- **Local Allowlist** — Allowlist trusted files by SHA-256 or path directly from the UI (`%LocalAppData%\FOSHEPTIC\allowlist.json`).
- **Multi-Format & PII-Redacted Export** — Automatically stores up to 30 scans in `%LocalAppData%\FOSHEPTIC\scans\` and exports self-contained **HTML**, **Markdown (`.md`)**, **JSON**, and **PII-Redacted Support Bundles** (masking usernames, machine names, and user-profile paths).
- **Headless CLI Mode** — Automate scans, baseline diffs, and redacted exports directly from PowerShell or scheduled scripts:

```powershell
FOSHEPTIC.exe --help
FOSHEPTIC.exe --scan --export-json report.json --redact
FOSHEPTIC.exe --scan --diff-baseline --export-json diff-report.json
FOSHEPTIC.exe --scan --export-html report.html --export-md report.md --redact
FOSHEPTIC.exe --scan --save-baseline
```

| Exit code | Meaning |
| --- | --- |
| 0 | Clean, or the command succeeded |
| 2 | Suspicious findings, or something needs review (allowed files do not count) |
| 3 | Error, invalid arguments, or a damaged baseline file |
| 4 | Incomplete scan: core checks did not finish |

## Network Policy

No telemetry, no analytics, and scan data is never uploaded. At startup the app makes **one HTTPS request to GitHub** to check for a new version (`CheckUpdatesOnStartup`, on by default, can be turned off in the update window). Nothing is downloaded or installed without a click. Everything else runs only when you start it:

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

The updater accepts HTTPS only, from five hosts: `api.github.com`, `github.com`, `objects.githubusercontent.com`, `release-assets.githubusercontent.com`, `github-releases.githubusercontent.com`.

See [PRIVACY.md](PRIVACY.md) and [SECURITY.md](SECURITY.md) for full details.

## GDPR, KVKK & ePrivacy Compliance

- **Zero External Fonts or CDNs:** Uses 100% local/system typography — zero requests to external font servers (`fonts.googleapis.com` or CDNs) and zero third-party IP leaks.
- **Zero Cookies, Tracking, or Telemetry:** Zero cookies, zero `localStorage` tracking, zero analytics SDKs, and zero background telemetry.
- **100% Local Execution:** All scanning, classification, and diagnostics run locally on your machine; outbound network activity is limited to the startup version check (can be turned off) and the actions you start, listed above.

## Install (GitHub Releases)

Download the latest Windows installer from the [Releases](https://github.com/casiwav/Pc-Manager/releases) page:

- `Fosheptic-Setup-<version>.exe` — Windows x64 installer (English & Turkish UI)
- `SHA256SUMS.txt` — SHA-256 checksum for verification

Verify the installer checksum in PowerShell:

```powershell
Get-FileHash .\Fosheptic-Setup-<version>.exe -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

See [installer/SETUP_README.md](installer/SETUP_README.md) for installer behavior, SmartScreen notice, and clean uninstall details.

## Open-Source Principle

This repository contains **source code only** — zero precompiled `.exe`, `.dll`, or `.msi` binaries are committed to Git. You can either install the checksummed Setup from **GitHub Releases** (built automatically by GitHub Actions from this source) or compile the installer yourself locally.

## Build from Source

### Requirements

- Windows 10/11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/) (`10.0.100` or newer)
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`) — required only to build `Fosheptic-Setup-<version>.exe`

### Build & Run Tests

```powershell
dotnet restore Fosheptic.slnx
dotnet build Fosheptic.slnx -c Release --no-restore
dotnet run --project tests/Fosheptic.Scanner.Tests.csproj -c Release --no-build
```

### Build Windows Installer

```powershell
./scripts/Build-Release.ps1 -Version x.y.z
```

Outputs:

- `artifacts/release/Fosheptic-Setup-<version>.exe`
- `artifacts/release/SHA256SUMS.txt`

## Project Structure

```text
scanner/        WPF desktop app, 20 collectors, 5-tier classifier, Security/Anti-Cheat/Repair/Diagnostics & CLI
shared/         Shared scan report & evidence wire models (JSON export/import)
tests/          700+ xUnit v3 unit tests for collectors, parsers, classification, security/repair tools, updater & CLI
installer/      Inno Setup 6 Windows installer definition (Fosheptic.iss) & SETUP_README.md
scripts/        Installer & release build script (Build-Release.ps1)
.github/        GitHub Actions CI and tag-triggered Release workflows
```

## Disclaimers & Safe Use

- **Non-Affiliation Notice:** Fosheptic is an independent, community open-source project. It is **not affiliated with, endorsed by, or associated with** Riot Games (Riot Vanguard), FACEIT, Epic Games (Easy Anti-Cheat / EAC), BattlEye Innovations, or Microsoft Corporation. All product names and trademarks belong to their respective owners.
- **No Kernel Driver / No Injection:** Fosheptic operates strictly in user mode using documented Windows APIs (`DllImportSearchPath.System32`), loads zero kernel drivers, and performs zero process injection or memory patching.
- **Authorized Local Use & No Warranty:** Provided `"AS IS"` without warranty of any kind under the [MIT License](LICENSE), strictly for authorized local diagnostics and maintenance on systems you own or have explicit permission to administer.
