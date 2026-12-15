[CmdletBinding()]
param(
    [string]$ExePath = "",
    [switch]$NoLaunch,
    [switch]$Autostart,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$AppName = 'DeepSeek Harness (WSL)'
$InstallDir = Join-Path $env:LOCALAPPDATA 'Programs\dsh-wsl'
$TargetExe = Join-Path $InstallDir 'DshWslTray.exe'
$DesktopShortcut = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) ($AppName + '.lnk')
$StartupShortcut = Join-Path ([Environment]::GetFolderPath('Startup')) ($AppName + '.lnk')
$ReleaseExeUrl = 'https://github.com/chofuhoyu/dsh-wsl/releases/latest/download/DshWslTray.exe'

function Stop-RunningTray {
    $processes = @(Get-Process -Name 'DshWslTray' -ErrorAction SilentlyContinue)
    if ($processes.Count -eq 0) {
        return
    }
    if (Test-Path -LiteralPath $TargetExe) {
        try {
            & $TargetExe --exit | Out-Null
        }
        catch {
            # Older builds may not support --exit.
        }
    }
    for ($i = 0; $i -lt 48; $i++) {
        Start-Sleep -Milliseconds 250
        if (-not (Get-Process -Name 'DshWslTray' -ErrorAction SilentlyContinue)) {
            return
        }
    }
    Get-Process -Name 'DshWslTray' -ErrorAction SilentlyContinue | Stop-Process -Force
}

function New-Shortcut {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Target,
        [string]$Arguments = '',
        [string]$Description = ''
    )
    $shell = New-Object -ComObject WScript.Shell
    try {
        $shortcut = $shell.CreateShortcut($Path)
        $shortcut.TargetPath = $Target
        $shortcut.Arguments = $Arguments
        $shortcut.WorkingDirectory = Split-Path -Parent $Target
        $shortcut.IconLocation = $Target + ',0'
        $shortcut.Description = $Description
        $shortcut.WindowStyle = 1
        $shortcut.Save()
    }
    finally {
        [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) | Out-Null
    }
}

if ($Uninstall) {
    Stop-RunningTray
    foreach ($shortcut in @($DesktopShortcut, $StartupShortcut)) {
        if (Test-Path -LiteralPath $shortcut) {
            Remove-Item -LiteralPath $shortcut -Force
        }
    }
    if (Test-Path -LiteralPath $InstallDir) {
        Remove-Item -LiteralPath $InstallDir -Recurse -Force
    }
    Write-Host 'Uninstalled DeepSeek Harness (WSL) tray launcher.'
    Write-Host 'WSL data in ~/.dsh and ~/.local/share/dsh-wsl was left in place.'
    exit 0
}

if (-not $ExePath) {
    $localCandidates = @(
        (Join-Path $PSScriptRoot 'artifacts\publish\DshWslTray.exe'),
        (Join-Path $PSScriptRoot 'DshWslTray.exe')
    )
    foreach ($candidate in $localCandidates) {
        if (Test-Path -LiteralPath $candidate) {
            $ExePath = $candidate
            break
        }
    }
}

$downloaded = $false
if (-not $ExePath) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $ExePath = Join-Path $env:TEMP 'DshWslTray-download.exe'
    Write-Host "Downloading $ReleaseExeUrl"
    Invoke-WebRequest -UseBasicParsing -Uri $ReleaseExeUrl -OutFile $ExePath
    $downloaded = $true
}

if (-not (Test-Path -LiteralPath $ExePath)) {
    throw "Executable not found: $ExePath"
}

$source = (Resolve-Path -LiteralPath $ExePath).Path
Stop-RunningTray
New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
if ($source -ine $TargetExe) {
    Copy-Item -LiteralPath $source -Destination $TargetExe -Force
}
if ($downloaded) {
    Remove-Item -LiteralPath $source -Force -ErrorAction SilentlyContinue
}

New-Shortcut -Path $DesktopShortcut -Target $TargetExe -Description 'DeepSeek Harness (WSL)'
Write-Host "Installed: $TargetExe"
Write-Host "Desktop shortcut: $DesktopShortcut"

if ($Autostart) {
    New-Shortcut -Path $StartupShortcut -Target $TargetExe -Arguments '--background' -Description 'DeepSeek Harness (WSL) background tray'
    Write-Host "Startup shortcut: $StartupShortcut"
}

if (-not $NoLaunch) {
    Start-Process -FilePath $TargetExe
    Write-Host 'Started DeepSeek Harness (WSL). The tray icon may be under the ^ hidden-icons menu.'
}
