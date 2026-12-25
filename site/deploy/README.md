# fosheptic.xyz

Static site, built by `python site/build.py` into `site/dist`, served by [Caddy](https://caddyserver.com) on a Windows server. Caddy gets and renews the HTTPS certificate by itself.

| File | Purpose |
| :--- | :--- |
| `Install-Server.ps1` | Run once on the server, as administrator. Safe to run again. |
| `Caddyfile` | Site configuration |
| `Update-Release.ps1` | Hourly task: copies the latest GitHub release number, size and SHA-256 to `release.json` |
| `Deploy.ps1` | Run on your computer: builds the site and uploads it over SSH |

The page moves through a church that `site/src/assets/church.js` draws live behind it, with the wordmark, the liquid metal and the mirrors that hold the app pictures. It runs in a worker, so scrolling never waits for it. The page opens dark with the name, and the light comes up when the engine is ready. It uses fewer pixels when a frame takes too long, and gives way to still pictures (`site/src/assets/church/*.webp`) without a graphics card, with reduced motion or with data saving. After changing `wordmark.webp`, run `python site/bevel.py wordmark`: it makes the map that tells the light which way the letters lean. Scroll effects use `transform` and `opacity` only.

The church and the chrome pieces are modelled and lit by Blender scripts in `site/art`. Each one starts with a note on how to run it: `nave.py` holds the building, `bake.py` its light, `relics.py` the pieces and their still pictures, and `pack.py` turns the results into the files the page loads.

DNS: `A` records for `@` and `www` point to the server. Ports 80 and 443 must be open.

```powershell
./site/deploy/Deploy.ps1 -Server 203.0.113.10 -KeyFile ~/.ssh/my_key
```
