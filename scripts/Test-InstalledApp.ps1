<#
.SYNOPSIS
  Installs Fosheptic on a throwaway machine, opens every page, closes it and removes it again.

.DESCRIPTION
  Unit tests never open the real window. This does: it runs the installer, waits for the window, runs a real scan, walks
  through all pages in both languages with UI Automation, uses every tool that only looks, saves a picture of
  each page, applies the safe tweaks and puts them back. It fails if the app dies, hangs, writes to its error log or leaves a setting changed.
  With -Previous it then does what a user does who updates: it installs each of those versions, changes settings with it, installs
  the new one over it while the app is open, and lets the new version put the old one's changes back.
  It changes the machine it runs on, so it refuses to start outside GitHub Actions.
#>
param(
    [Parameter(Mandatory)] [string] $Setup,
    [string[]] $Previous = @(),
    [string] $Pictures = "smoke"
)

$ErrorActionPreference = "Stop"
if ($env:GITHUB_ACTIONS -ne "true") { throw "This script installs and removes the app. It only runs on GitHub Actions." }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$app = "C:\Program Files\Fosheptic\FOSHEPTIC.exe"
$crashLog = Join-Path $env:LOCALAPPDATA "FOSHEPTIC\crash.log"
New-Item -ItemType Directory -Force $Pictures | Out-Null

function Save-Picture([string] $Name) {
    $area = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $bitmap = New-Object System.Drawing.Bitmap $area.Width, $area.Height
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($area.Location, [System.Drawing.Point]::Empty, $area.Size)
    $bitmap.Save((Join-Path (Resolve-Path $Pictures) "$Name.png"))
    $graphics.Dispose(); $bitmap.Dispose()
}

function Find-Window([int] $Seconds) {
    $isMain = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), "Fosheptic PC Manager"
    for ($i = 0; $i -lt $Seconds * 2; $i++) {
        $window = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst("Children", $isMain)
        if ($window) { return $window }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

function Get-Tabs($Window, [string] $Prefix) {
    $isRadio = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ControlTypeProperty), ([System.Windows.Automation.ControlType]::RadioButton)
    @($Window.FindAll("Descendants", $isRadio) | Where-Object { $_.Current.AutomationId -clike "$Prefix*" -and -not $_.Current.IsOffscreen })
}

function Select-Tab($Tab) {
    $Tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}

function Find-Button($Window, [string] $Id) {
    $isIt = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::AutomationIdProperty), $Id
    $Window.FindFirst("Descendants", $isIt)
}

function Push-Button($Window, [string] $Id) {
    $button = Find-Button $Window $Id
    if (-not $button) { throw "The button '$Id' is not on the page." }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Wait-Button($Window, [string] $Id, [int] $Seconds) {
    for ($i = 0; $i -lt $Seconds * 2; $i++) {
        $button = Find-Button $Window $Id
        if ($button -and $button.Current.IsEnabled -and -not $button.Current.IsOffscreen) { return }
        Start-Sleep -Milliseconds 500
    }
    throw "'$Id' was not ready after $Seconds seconds."
}

# The settings the safe tweaks change, as text.
function Get-Settings {
    $keys = "HKLM:\SYSTEM\CurrentControlSet\Control\PriorityControl",
        "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
        "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games",
        "HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem", "HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management",
        "HKLM:\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HKCU:\System\GameConfigStore", "HKCU:\Control Panel\Mouse",
        "HKCU:\Control Panel\Desktop", "HKCU:\Control Panel\Desktop\WindowMetrics", "HKLM:\SOFTWARE\Microsoft\Windows\Dwm",
        "HKLM:\SOFTWARE\Policies\Microsoft\Windows\Psched", "HKLM:\SYSTEM\CurrentControlSet\Control\Power",
        "HKLM:\SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "HKLM:\SYSTEM\CurrentControlSet\Services\SysMain",
        "HKLM:\SYSTEM\CurrentControlSet\Services\DiagTrack", "HKLM:\SYSTEM\CurrentControlSet\Services\dmwappushservice",
        "HKCU:\Software\Microsoft\Windows\CurrentVersion\GameDVR"
    foreach ($key in $keys) {
        $item = Get-Item $key -ErrorAction SilentlyContinue
        if ($item) { foreach ($name in $item.GetValueNames() | Sort-Object) { "$key\$name = $($item.GetValue($name))" } }
    }
    (& powercfg.exe /getactivescheme) -join ""
}

# Tools that only look: pressed on every page they are on. Nothing here deletes, repairs or changes a setting.
$lookingTools = "BtnSmartCareAudit", "BtnDriversRefresh", "BtnRunMemScan", "BtnRefreshProcTree", "BtnPersistScan", "BtnAcRunAudit",
    "BtnAcScanServices", "BtnAcScanGames", "BtnScanCaches", "BtnStorageAnalyze", "BtnScanOrphans", "BtnRefreshRestorePoints",
    "BtnRefreshPowerBattery", "BtnRunDnsBench", "BtnAnalyzeBsod", "BtnLoadHwDrivers", "BtnGuardCapture", "BtnFirewallRefresh",
    "BtnRefreshCamMic", "BtnScanExtensions", "BtnLoadInstalledApps", "BtnLoadAppx", "BtnLoadTasks", "BtnLoadContextMenu",
    "BtnHubCheckWinget", "BtnRunGamePing", "BtnAnalyzeBoot", "BtnRunDiskBench", "BtnScanDriversUpd", "BtnCheckWinUpdates", "BtnFanRefresh"
$pressed = New-Object System.Collections.Generic.HashSet[string]

function Use-Tools($Window) {
    $isButton = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ControlTypeProperty), ([System.Windows.Automation.ControlType]::Button)
    $used = 0
    foreach ($button in $Window.FindAll("Descendants", $isButton)) {
        $id = $button.Current.AutomationId
        if ($lookingTools -notcontains $id -or -not $button.Current.IsEnabled -or -not $pressed.Add($id)) { continue }
        $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 300
        Assert-Alive $id
        $used++
    }
    if ($used) { Start-Sleep -Seconds 7 }
}

# The page is left alone here: the values have to move by themselves, second by second.
function Assert-LiveValues($Window) {
    $seen = New-Object System.Collections.Generic.HashSet[string]
    for ($i = 0; $i -lt 60 -and $seen.Count -lt 5; $i++) {
        $line = Find-Button $Window "HealthUptimeText"
        if ($line -and $line.Current.Name) { [void] $seen.Add($line.Current.Name) }
        Start-Sleep -Milliseconds 250
    }
    if ($seen.Count -lt 5) { throw "The live values stand still: $($seen.Count) different measurements in 15 seconds." }
    Write-Host "The live values move by themselves ($($seen.Count) measurements)."
}

function Open-Pages($Window, [string] $Language) {
    $number = 1
    foreach ($hub in "NavOverview", "NavSecurityHub", "NavCleanHub", "NavSpeedHub", "NavSystemHub", "NavUpdatesHub", "NavExpertHub", "NavThemeStudio") {
        $main = Get-Tabs $Window $hub | Select-Object -First 1
        if (-not $main) { throw "'$hub' is not in the menu." }
        Select-Tab $main
        Start-Sleep -Milliseconds 800
        Assert-Alive $hub
        $tabs = @(Get-Tabs $Window "Sub" | ForEach-Object { $_.Current.AutomationId } | Where-Object { $_ -match "^Sub(Sec|Clean|Upd|Sys|Set)" })
        if (-not $tabs) {
            if ($Language -eq "en") { Use-Tools $Window }
            Save-Picture ("{0}-{1:00}-{2}" -f $Language, $number++, $hub)
        }
        foreach ($id in $tabs) {
            $tab = Get-Tabs $Window $id | Select-Object -First 1
            if (-not $tab) { continue }
            Select-Tab $tab
            Start-Sleep -Milliseconds 1000
            if ($Language -eq "en") {
                Use-Tools $Window
                if ($id -eq "SubSecDeepInspect") {
                    foreach ($inner in "SubDriversBtn", "SubMemBtn", "SubProcBtn") {
                        Select-Tab (Get-Tabs $Window $inner | Select-Object -First 1)
                        Start-Sleep -Milliseconds 800
                        Use-Tools $Window
                        Save-Picture "en-$inner"
                    }
                }
            }
            Assert-Alive $id
            if ($id -eq "SubSysHealth") { Assert-LiveValues $Window }
            Save-Picture ("{0}-{1:00}-{2}" -f $Language, $number++, $id)
        }
    }
    $number--
    Write-Host "Opened $number pages ($Language)."
    if ($number -lt 25) { throw "Only $number pages were found; there should be about 30." }
}

function Assert-Alive([string] $Where) {
    $process = Get-Process FOSHEPTIC -ErrorAction SilentlyContinue
    if (-not $process) { throw "The app closed by itself on '$Where'." }
    for ($i = 0; $i -lt 40 -and -not $process.Responding; $i++) { Start-Sleep -Milliseconds 500; $process.Refresh() }
    if (-not $process.Responding) { throw "The window stopped answering on '$Where'." }
}

function Install-App([string] $File, [string[]] $Options = @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART")) {
    Write-Host "Installing $File"
    $install = Start-Process $File -ArgumentList $Options -PassThru
    if (-not $install.WaitForExit(180000)) { throw "The installer did not finish." }
    if ($install.ExitCode -ne 0) { throw "The installer ended with code $($install.ExitCode)." }
    $found = Find-Window 60
    if (-not $found) { Save-Picture "no-window"; throw "The window never opened." }
    $found
}

function Use-SafeTweaks($Window) {
    Write-Host "Applying the safe tweaks"
    # Since 1.4 the tweaks are with the expert tools; an older version has them under cleaning.
    $hub = Get-Tabs $Window "NavExpertHub" | Select-Object -First 1
    if (-not $hub) { $hub = Get-Tabs $Window "NavCleanHub" | Select-Object -First 1 }
    Select-Tab $hub
    Start-Sleep -Milliseconds 800
    $tab = Get-Tabs $Window "SubCleanTweaks" | Select-Object -First 1
    if (-not $tab) { Write-Host "This version has no tab for them (before 1.2.0)."; return }
    Select-Tab $tab
    Wait-Button $Window "BtnTweakSafePreset" 30
    Push-Button $Window "BtnTweakSafePreset"
    Start-Sleep -Seconds 2
    Wait-Button $Window "BtnTweakSafePreset" 90
    Assert-Alive "safe tweaks"
}

function Close-App {
    & $app --exit | Out-Null
    for ($i = 0; $i -lt 40 -and (Get-Process FOSHEPTIC -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
    if (Get-Process FOSHEPTIC -ErrorAction SilentlyContinue) { throw "The app did not close with --exit." }
}

function Undo-Everything($Before) {
    $count = (Start-Process $app -ArgumentList "--undo-count" -PassThru -Wait).ExitCode
    Write-Host "$count setting(s) can be put back."
    if ($count -lt 1 -or $count -gt 200) { throw "The app does not know what it changed (code $count)." }
    $undone = (Start-Process $app -ArgumentList "--undo-settings" -PassThru -Wait).ExitCode
    if ($undone -ne 0) { throw "Putting the settings back ended with code $undone." }
    $left = Compare-Object $Before (Get-Settings)
    if ($left) { $left | Format-Table -AutoSize -Wrap | Out-String | Write-Host; throw "Some settings did not go back." }
    $count = (Start-Process $app -ArgumentList "--undo-count" -PassThru -Wait).ExitCode
    if ($count -ne 0) { throw "$count setting(s) are still listed after everything was put back." }
}

function Remove-App {
    $remove = Start-Process "C:\Program Files\Fosheptic\unins000.exe" -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" -PassThru
    if (-not $remove.WaitForExit(120000)) { throw "The uninstaller did not finish." }
    Start-Sleep -Seconds 3
    if (Test-Path $app) { throw "The uninstaller left the app behind." }
    if (Get-ScheduledTask -TaskName FoshepticAutoStart -ErrorAction SilentlyContinue) { throw "The uninstaller left the autostart task behind." }
}

try {
    $window = Install-App $Setup
    [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point 0, 0 # no tooltips in the pictures
    Start-Sleep -Seconds 12
    Assert-Alive "start"
    Save-Picture "00-start"

    Write-Host "Scanning"
    Push-Button $window "RescanButton"
    Wait-Button $window "BtnRescanConfirm" 10
    Push-Button $window "BtnRescanConfirm"
    Start-Sleep -Seconds 3
    Wait-Button $window "RescanButton" 120
    Assert-Alive "scan"

    Open-Pages $window "en"
    Write-Host "Used $($pressed.Count) of $($lookingTools.Count) tools. Not found: $(($lookingTools | Where-Object { -not $pressed.Contains($_) }) -join ', ')"
    Push-Button $window "LangToggleButton"
    Start-Sleep -Seconds 2
    Open-Pages $window "tr"

    $before = Get-Settings
    Use-SafeTweaks $window
    Save-Picture "tweaks-applied"
    $applied = Get-Settings
    if (-not (Compare-Object $before $applied)) { throw "The safe tweaks changed nothing." }

    Write-Host "Leaving the app alone in the tray"
    $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    Start-Sleep -Seconds 15
    Assert-Alive "closing to the tray"
    $quiet = Get-Process FOSHEPTIC
    $started = $quiet.TotalProcessorTime
    Start-Sleep -Seconds 30
    $quiet.Refresh()
    $busy = ($quiet.TotalProcessorTime - $started).TotalSeconds / 30 * 100
    Write-Host ("In the tray: {0:0.0}% of one core, {1:0} MB of memory ({2:0} MB private)." -f $busy, ($quiet.WorkingSet64 / 1MB), ($quiet.PrivateMemorySize64 / 1MB))
    if ($busy -gt 25) { throw "The app keeps the processor busy while it waits in the tray." }

    Close-App
    Undo-Everything $before

    if (Test-Path $crashLog) { throw "The app wrote to its error log." }

    Remove-App
    Write-Host "Installed, scanned, opened, changed, put back, closed and removed without a problem."

    foreach ($version in $Previous) {
        Remove-Item (Split-Path $crashLog) -Recurse -Force
        $before = Get-Settings
        $window = Install-App $version
        $old = (Get-Item $app).VersionInfo.ProductVersion
        Start-Sleep -Seconds 12
        Use-SafeTweaks $window
        $changed = [bool](Compare-Object $before (Get-Settings))
        if (-not $changed -and $old -notlike "1.1.*") { throw "The safe tweaks of $old changed nothing." }
        Push-Button $window "LangToggleButton"
        Start-Sleep -Seconds 3
        Save-Picture "update-$($old -replace '\+.*')-before"
        if (Test-Path $crashLog) { Remove-Item $crashLog } # only the new version is on trial

        # The same options the app's own updater uses.
        $window = Install-App $Setup "/SILENT", "/CLOSEAPPLICATIONS", "/RESTARTAPPLICATIONS", "/NORESTART"
        $new = (Get-Item $app).VersionInfo.ProductVersion
        if ($new -eq $old) { throw "The program file is still $old." }
        Start-Sleep -Seconds 12
        Assert-Alive "start after the update"
        if (@(Get-Process FOSHEPTIC).Count -ne 1) { throw "More than one app runs after the update." }
        Save-Picture "update-$($old -replace '\+.*')-after"
        $label = (Find-Button $window "RescanButton").Current.Name
        if ($label -notlike "*Tara*") { throw "The language was lost in the update (the scan button says '$label')." }
        Close-App
        if ($changed) { Undo-Everything $before }
        if (Test-Path $crashLog) { throw "The app wrote to its error log after the update." }
        Remove-App
        Write-Host "Updated $old to $new with the app open; its settings stayed$(if ($changed) { " and its changes went back" })."
    }
}
catch {
    Save-Picture "failed"
    throw
}
finally {
    if (Test-Path $crashLog) {
        Write-Host "---- error log ----"
        Get-Content $crashLog -Tail 80
        Copy-Item $crashLog $Pictures
    }
}
