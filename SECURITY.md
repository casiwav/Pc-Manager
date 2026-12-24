# Security Policy

## Reporting a Vulnerability

If you discover a security vulnerability in **Fosheptic**, please report it responsibly rather than opening a public issue with exploit details.

- **Preferred Channel:** Open a private **GitHub Security Advisory** at `https://github.com/casiwav/Pc-Manager/security/advisories/new`.
- **What to Include:**
  - Affected version (e.g., `v1.0.0`) and component (collector, parser, cleaner, updater, or CLI).
  - Step-by-step reproduction instructions or a minimal proof-of-concept.
  - Impact assessment (e.g., local privilege boundary, parser crash, path traversal, or integrity bypass).
- **Response Expectations:** Reports are triaged on a best-effort basis by maintainers. Once confirmed, fixes are shipped in a source-only commit and a checksummed GitHub Release.

## Release Integrity & Verification

- **Source-Only Repository:** Zero precompiled `.exe`, `.dll`, or `.msi` binaries are committed to Git. Official Windows installers (`Fosheptic-Setup-<version>.exe`) are built from source by GitHub Actions CI.
- **SHA-256 Verification (`SHA256SUMS.txt`):** Every GitHub Release publishes `SHA256SUMS.txt` alongside `Fosheptic-Setup-<version>.exe`. Verify before running:

```powershell
Get-FileHash .\Fosheptic-Setup-<version>.exe -Algorithm SHA256
Get-Content .\SHA256SUMS.txt
```

## In-App Updater Security Model

Fosheptic's in-app updater (`AppUpdateService`) enforces strict transport and integrity controls:

- **Startup Check:** `CheckUpdatesOnStartup` defaults to `true`: one HTTPS request to GitHub at launch to see whether a newer version exists. It can be turned off in the update window. Downloading and installing always need a click.
- **Strict HTTPS Host Allowlist:** Every request and redirect URI is validated to use `https://` and belong strictly to:
  - `api.github.com`
  - `github.com`
  - `objects.githubusercontent.com`
  - `release-assets.githubusercontent.com`
  - `github-releases.githubusercontent.com`
- **This Repository Only:** Release files are accepted only from `https://github.com/casiwav/Pc-Manager/releases/download/`.
- **Mandatory SHA-256 Verification:** Before launching the Inno Setup installer (`/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS`), the updater verifies the downloaded installer against `SHA256SUMS.txt` from the same release. Any mismatch **aborts the update and deletes the downloaded file immediately**. The file stays locked against changes from the final hash check until the installer process has started.

## Secure Coding & Defender-Safe Architecture

- **Safe P/Invoke Search Paths:** All native Windows API declarations carry `[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]` to prevent DLL preloading / search-order hijacking.
- **Zero Kernel Drivers:** Fosheptic never installs, drops, or loads any kernel-mode driver (`NtLoadDriver` / `ZwLoadDriver` are never used).
- **Zero Process Injection:** Fosheptic never performs remote process injection or memory patching (`WriteProcessMemory`, `CreateRemoteThread`, `VirtualAllocEx`, and `SetWindowsHookEx` are never used).
- **No Shell Execution or Obfuscation:** Process invocations avoid `cmd.exe`; `UseShellExecute = true` is used only to open web and Windows Settings links. No binary packing or obfuscation is used.
- **Zero External Fonts, CDNs, or Tracking:** All UI typography and System Integrity & Remnants / Security Center assets are 100% local — zero external font/CDN requests, zero cookies, zero `localStorage` tracking, and zero telemetry (GDPR / KVKK / ePrivacy compliant). Network features are listed in [PRIVACY.md](PRIVACY.md).
- **Least Privilege:** Runs as a standard user by default; Administrator elevation is optional and only requested when accessing protected system artifacts or running repair tools (e.g., SFC/DISM, Defender scans, HOSTS edits).
