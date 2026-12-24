# Writes C:\fosheptic\live\release.json from the latest GitHub release. Runs hourly as a scheduled task.
# Visitors read this file from our own server, so their browsers never contact GitHub just to see a version.
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$r = Invoke-RestMethod 'https://api.github.com/repos/casiwav/Pc-Manager/releases/latest' -UserAgent 'fosheptic-site' -TimeoutSec 30
$version = $r.tag_name.TrimStart('v')
$asset = $r.assets | Where-Object name -eq "Fosheptic-Setup-$version.exe" | Select-Object -First 1
if ($version -notmatch '^\d+(\.\d+)+$' -or -not $asset -or $asset.digest -notmatch '^sha256:[0-9a-f]{64}$') { throw 'Unexpected release data' }
$json = [ordered]@{ version = $version; date = ([datetime]$r.published_at).ToString('yyyy-MM-dd'); size = $asset.size; sha256 = $asset.digest.Substring(7) } | ConvertTo-Json
$target = 'C:\fosheptic\live\release.json'
[IO.File]::WriteAllText("$target.tmp", $json)
Move-Item "$target.tmp" $target -Force
