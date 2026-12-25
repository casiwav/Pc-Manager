# fosheptic.xyz

Static site, built by `python site/build.py` into `site/dist`, served by [Caddy](https://caddyserver.com) on a Windows server. Caddy gets and renews the HTTPS certificate by itself.

| File | Purpose |
| :--- | :--- |
| `Install-Server.ps1` | Run once on the server, as administrator. Safe to run again. |
| `Caddyfile` | Site configuration |
| `Update-Release.ps1` | Hourly task: copies the latest GitHub release number, size and SHA-256 to `release.json` |
| `Deploy.ps1` | Run on your computer: builds the site and uploads it over SSH |

The liquid metal is drawn live by `site/src/assets/liquid.js` in a worker, so scrolling never waits for it. It uses fewer pixels when a frame takes too long, and gives way to a still picture (`site/src/assets/metal`) without a graphics card, with reduced motion or with data saving. After changing `wordmark.webp` or `f.webp`, run `python site/bevel.py wordmark f`: it makes the maps that tell the light which way the letters lean. Scroll effects use `transform` and `opacity` only.

DNS: `A` records for `@` and `www` point to the server. Ports 80 and 443 must be open.

```powershell
./site/deploy/Deploy.ps1 -Server 203.0.113.10 -KeyFile ~/.ssh/my_key
```
