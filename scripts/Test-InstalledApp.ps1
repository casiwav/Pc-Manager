<#
.SYNOPSIS
  Installs Fosheptic on a throwaway machine, opens every page, closes it and removes it again.

.DESCRIPTION
  Unit tests never open the real window. This does: it runs the installer, waits for the window, walks through all
  pages with UI Automation, saves a picture of each one, and fails if the app dies, hangs or writes to its error log.
  It changes the machine it runs on, so it refuses to start outside GitHub Actions.
#>
param(
    [Parameter(Mandatory)] [string] $Setup,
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

function Assert-Alive([string] $Where) {
    $process = Get-Process FOSHEPTIC -ErrorAction SilentlyContinue
    if (-not $process) { throw "The app closed by itself on '$Where'." }
    for ($i = 0; $i -lt 40 -and -not $process.Responding; $i++) { Start-Sleep -Milliseconds 500; $process.Refresh() }
    if (-not $process.Responding) { throw "The window stopped answering on '$Where'." }
}

try {
    Write-Host "Installing $Setup"
    $install = Start-Process $Setup -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" -PassThru
    if (-not $install.WaitForExit(180000)) { throw "The installer did not finish." }
    if ($install.ExitCode -ne 0) { throw "The installer ended with code $($install.ExitCode)." }

    $window = Find-Window 60
    if (-not $window) { Save-Picture "no-window"; throw "The window never opened." }
    Start-Sleep -Seconds 12
    Assert-Alive "start"
    Save-Picture "00-start"

    $number = 1
    $pages = 0
    foreach ($hub in "NavOverview", "NavSecurityHub", "NavCleanHub", "NavUpdatesHub", "NavSystemHub", "NavThemeStudio") {
        $main = Get-Tabs $window $hub | Select-Object -First 1
        if (-not $main) { throw "'$hub' is not in the menu." }
        Select-Tab $main
        Start-Sleep -Milliseconds 1500
        Assert-Alive $hub
        Save-Picture ("{0:00}-{1}" -f $number++, $hub)
        $pages++
        foreach ($id in @(Get-Tabs $window "Sub" | ForEach-Object { $_.Current.AutomationId } | Where-Object { $_ -match "^Sub(Sec|Clean|Upd|Sys)" })) {
            $tab = Get-Tabs $window $id | Select-Object -First 1
            if (-not $tab) { continue }
            Select-Tab $tab
            Start-Sleep -Milliseconds 1200
            Assert-Alive $id
            Save-Picture ("{0:00}-{1}" -f $number++, $id)
            $pages++
        }
    }
    Write-Host "Opened $pages pages."
    if ($pages -lt 25) { throw "Only $pages pages were found; there should be about 30." }

    & $app --exit | Out-Null
    for ($i = 0; $i -lt 40 -and (Get-Process FOSHEPTIC -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
    if (Get-Process FOSHEPTIC -ErrorAction SilentlyContinue) { throw "The app did not close with --exit." }

    if (Test-Path $crashLog) { throw "The app wrote to its error log." }

    $remove = Start-Process "C:\Program Files\Fosheptic\unins000.exe" -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" -PassThru
    if (-not $remove.WaitForExit(120000)) { throw "The uninstaller did not finish." }
    Start-Sleep -Seconds 3
    if (Test-Path $app) { throw "The uninstaller left the app behind." }
    $task = & schtasks.exe /Query /TN FoshepticAutoStart 2>&1
    if ($LASTEXITCODE -eq 0) { throw "The uninstaller left the autostart task behind: $task" }
    Write-Host "Installed, opened, closed and removed without a problem."
}
finally {
    if (Test-Path $crashLog) {
        Write-Host "---- error log ----"
        Get-Content $crashLog -Tail 80
        Copy-Item $crashLog $Pictures
    }
}
