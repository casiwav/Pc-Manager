<#
.SYNOPSIS
    Prepares a Windows server for fosheptic.xyz: Caddy as a service, folders, firewall, hourly release task.
.DESCRIPTION
    Everything lives in C:\fosheptic. Caddy and the task run as LOCAL SERVICE, which can write only to the
    data, logs and live folders. Safe to run again.
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$root = 'C:\fosheptic'
$caddyVersion = '2.11.9'
$caddySha256 = 'ad93112d335ee687100c4c9f11bced16ca590377976b7fe7883882b9e797e472'
$localService = '*S-1-5-19'

foreach ($d in '', 'bin', 'www', 'live', 'data', 'logs', 'incoming') { New-Item -ItemType Directory -Force (Join-Path $root $d) | Out-Null }
icacls $root /inheritance:r /grant '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' "${localService}:(OI)(CI)RX" | Out-Null
foreach ($d in 'data', 'logs', 'live') { icacls "$root\$d" /grant "${localService}:(OI)(CI)M" | Out-Null }

$caddy = "$root\bin\caddy.exe"
$installed = if (Test-Path $caddy) { (& $caddy version) -replace '^v(\S+).*', '$1' }
if ($installed -ne $caddyVersion) {
    $zip = "$root\incoming\caddy.zip"
    Invoke-WebRequest "https://github.com/caddyserver/caddy/releases/download/v$caddyVersion/caddy_${caddyVersion}_windows_amd64.zip" -OutFile $zip -UseBasicParsing
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $caddySha256) { Remove-Item $zip; throw 'Caddy checksum mismatch' }
    if (Get-Service caddy -ErrorAction SilentlyContinue) { Stop-Service caddy }
    Expand-Archive $zip "$root\incoming\caddy" -Force
    Copy-Item "$root\incoming\caddy\caddy.exe" $caddy -Force
    Remove-Item $zip, "$root\incoming\caddy" -Recurse
}

@'
# Installs what Deploy.ps1 uploaded to C:\fosheptic\incoming. A bad Caddyfile is rejected before anything changes.
$ErrorActionPreference = 'Stop'
$root = 'C:\fosheptic'; $in = "$root\incoming"; $caddy = "$root\bin\caddy.exe"
# Native programs log to stderr; that alone is not a failure
function Invoke-Caddy { $ErrorActionPreference = 'Continue'; $out = & $caddy @args 2>&1 | Out-String; if ($LASTEXITCODE) { throw $out } }
Invoke-Caddy validate --config "$in\Caddyfile" --adapter caddyfile
Copy-Item "$in\Caddyfile", "$in\Update-Release.ps1" $root -Force
$new = "$root\www.new"
if (Test-Path $new) { Remove-Item $new -Recurse -Force }
Expand-Archive "$in\fosheptic-site.zip" $new
if (-not (Test-Path "$new\index.html")) { throw 'Upload has no index.html' }
robocopy $new "$root\www" /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed: $LASTEXITCODE" }
if (-not (Test-Path "$root\live\release.json")) { Copy-Item "$new\release.json" "$root\live\release.json" }
Remove-Item $new -Recurse -Force
if ((Get-Service caddy).Status -eq 'Running') { Invoke-Caddy reload --config "$root\Caddyfile" --adapter caddyfile } else { Start-Service caddy }
Start-ScheduledTask -TaskName 'Fosheptic release info'
'Published'
exit 0
'@ | Set-Content "$root\Publish.ps1" -Encoding ascii

if (-not (Get-Service caddy -ErrorAction SilentlyContinue)) {
    New-Service -Name caddy -DisplayName 'Caddy web server' -StartupType Automatic -BinaryPathName "`"$caddy`" run --config `"$root\Caddyfile`" --adapter caddyfile" | Out-Null
    sc.exe config caddy obj= 'NT AUTHORITY\LocalService' | Out-Null
    if ($LASTEXITCODE) { throw 'Could not set the service account' }
    sc.exe failure caddy reset= 86400 actions= restart/5000/restart/30000/restart/60000 | Out-Null
}

foreach ($rule in @(@{ n = 'fosheptic-web-tcp'; p = 'TCP'; l = 80, 443 }, @{ n = 'fosheptic-web-quic'; p = 'UDP'; l = 443 })) {
    if (-not (Get-NetFirewallRule -Name $rule.n -ErrorAction SilentlyContinue)) {
        New-NetFirewallRule -Name $rule.n -DisplayName $rule.n -Direction Inbound -Protocol $rule.p -LocalPort $rule.l -Program $caddy -Action Allow | Out-Null
    }
}

$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File $root\Update-Release.ps1"
$trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).Date -RepetitionInterval (New-TimeSpan -Hours 1)
$principal = New-ScheduledTaskPrincipal -UserId 'S-1-5-19' -LogonType ServiceAccount
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 5)
Register-ScheduledTask -TaskName 'Fosheptic release info' -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
'Server ready'
