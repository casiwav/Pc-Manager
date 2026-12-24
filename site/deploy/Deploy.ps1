<#
.SYNOPSIS
    Builds the site and publishes it to the server over SSH (key login).
#>
param(
    [Parameter(Mandatory)][string]$Server,
    [Parameter(Mandatory)][string]$KeyFile,
    [string]$User = 'administrator'
)
$ErrorActionPreference = 'Stop'
$site = Split-Path $PSScriptRoot
python (Join-Path $site 'build.py')
if ($LASTEXITCODE) { throw 'Build failed' }

$zip = Join-Path ([IO.Path]::GetTempPath()) 'fosheptic-site.zip'
Compress-Archive -Path (Join-Path $site 'dist\*') -DestinationPath $zip -Force
$ssh = @('-i', $KeyFile, '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=accept-new')
scp @ssh $zip (Join-Path $PSScriptRoot 'Caddyfile') (Join-Path $PSScriptRoot 'Update-Release.ps1') "${User}@${Server}:C:/fosheptic/incoming/"
if ($LASTEXITCODE) { throw 'Upload failed' }
ssh @ssh "$User@$Server" 'powershell -NoProfile -ExecutionPolicy Bypass -File C:\fosheptic\Publish.ps1'
if ($LASTEXITCODE) { throw 'Publish failed' }
