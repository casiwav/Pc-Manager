# fosheptic.xyz

Static site, built by `python site/build.py` into `site/dist`, served by [Caddy](https://caddyserver.com) on a Windows server. Caddy gets and renews the HTTPS certificate by itself.

| File | Purpose |
| :--- | :--- |
| `Install-Server.ps1` | Run once on the server, as administrator. Safe to run again. |
| `Caddyfile` | Site configuration |
| `Update-Release.ps1` | Hourly task: copies the latest GitHub release number, size and SHA-256 to `release.json` |
| `Deploy.ps1` | Run on your computer: builds the site and uploads it over SSH |

DNS: `A` records for `@` and `www` point to the server. Ports 80 and 443 must be open.

```powershell
./site/deploy/Deploy.ps1 -Server 203.0.113.10 -KeyFile ~/.ssh/my_key
```
