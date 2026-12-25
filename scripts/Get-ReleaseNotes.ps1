<#
.SYNOPSIS
    Returns the short release notes of a version from CHANGELOG.md, in English and Turkish.
.DESCRIPTION
    A version's section starts with what matters most in both languages. Everything under "### Details" is left out,
    because the release page and Discord have little room; the full list stays in CHANGELOG.md.
    Returns nothing when the changelog has no section for the version.
#>
[CmdletBinding()]
param([Parameter(Mandatory = $true)] [string]$Tag)

$changelog = Join-Path (Split-Path -Parent $PSScriptRoot) "CHANGELOG.md"
if (-not (Test-Path $changelog)) { return }

$heading = "^\s*##\s*\[?$([regex]::Escape($Tag))\]?(\s|$)"
$found = $false
$notes = foreach ($line in Get-Content -Path $changelog -Encoding UTF8) {
    if (-not $found) { $found = $line -match $heading; continue }
    if ($line -match "^\s*##\s+" -or $line -match "^###\s+Details\b") { break }
    $line
}
$text = ($notes -join "`n").Trim()
if ($text) { $text }
