<#
.SYNOPSIS
    Installs Universal Sound Toggle for the current Windows user (no admin rights needed).
.DESCRIPTION
    Copies the executable to %LOCALAPPDATA%\Programs\UniversalSoundToggle, creates Desktop and
    Start menu shortcuts, optionally registers autostart, and launches the tray icon.
.PARAMETER Uninstall
    Removes the shortcuts, the autostart entry and the installed executable.
.PARAMETER NoStartup
    Do not start the tray automatically when the user signs in.
.PARAMETER NoRun
    Install without starting the application afterwards.
#>
[CmdletBinding()]
param(
    [switch]$Uninstall,
    [switch]$NoStartup,
    [switch]$NoRun,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "Programs\UniversalSoundToggle")
)

$ErrorActionPreference = "Stop"
$exeName = "UniversalSoundToggle.exe"
$installedExe = Join-Path $InstallDir $exeName
$runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$runValueName = "UniversalSoundToggle"
$desktopLink = Join-Path ([Environment]::GetFolderPath("Desktop")) "Universal Sound Toggle.lnk"
$startMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
$startMenuLink = Join-Path $startMenuDir "Universal Sound Toggle.lnk"

function Stop-RunningApp {
    Get-Process -Name "UniversalSoundToggle" -ErrorAction SilentlyContinue | ForEach-Object {
        try { $_.CloseMainWindow() | Out-Null; Start-Sleep -Milliseconds 300 } catch { }
        if (-not $_.HasExited) { try { $_.Kill() } catch { } }
    }
}

function Remove-Shortcut([string]$path) {
    if (Test-Path $path) { Remove-Item $path -Force }
}

Stop-RunningApp

if ($Uninstall) {
    Remove-Shortcut $desktopLink
    Remove-Shortcut $startMenuLink
    if (Test-Path $runKeyPath) { Remove-ItemProperty -Path $runKeyPath -Name $runValueName -ErrorAction SilentlyContinue }
    if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
    Write-Host "Universal Sound Toggle removed." -ForegroundColor Green
    Write-Host "Your settings in $env:LOCALAPPDATA\UniversalSoundToggle were kept. Delete that folder for a clean reset." -ForegroundColor DarkGray
    return
}

# A downloaded package has the exe next to this script; a source checkout keeps it in dist\.
$sourceExe = Join-Path $PSScriptRoot $exeName
if (-not (Test-Path $sourceExe)) {
    $sourceExe = Join-Path $PSScriptRoot "dist\$exeName"
    if (-not (Test-Path $sourceExe) -and (Test-Path (Join-Path $PSScriptRoot "build.ps1"))) {
        Write-Host "Building first..." -ForegroundColor DarkGray
        & (Join-Path $PSScriptRoot "build.ps1") -Quiet
    }
}
if (-not (Test-Path $sourceExe)) { throw "Could not find $exeName next to $PSCommandPath" }

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -Path $sourceExe -Destination $installedExe -Force

$shell = New-Object -ComObject WScript.Shell
foreach ($linkPath in @($desktopLink, $startMenuLink)) {
    New-Item -ItemType Directory -Force -Path (Split-Path $linkPath) | Out-Null
    $shortcut = $shell.CreateShortcut($linkPath)
    $shortcut.TargetPath = $installedExe
    $shortcut.Arguments = "--tray"
    $shortcut.WorkingDirectory = $InstallDir
    $shortcut.IconLocation = "$installedExe,0"
    $shortcut.Description = "Switch audio output devices on any PC"
    $shortcut.Save()
}

if ($NoStartup) {
    if (Test-Path $runKeyPath) { Remove-ItemProperty -Path $runKeyPath -Name $runValueName -ErrorAction SilentlyContinue }
} else {
    New-Item -Path $runKeyPath -Force | Out-Null
    $runValue = '"' + $installedExe + '" --tray'
    Set-ItemProperty -Path $runKeyPath -Name $runValueName -Value $runValue
}

# Make the documentation available from the shortcut folder.
$readme = Join-Path $PSScriptRoot "README.md"
if (Test-Path $readme) { Copy-Item $readme (Join-Path $InstallDir "README.md") -Force }

Write-Host ""
Write-Host "Universal Sound Toggle installed" -ForegroundColor Green
Write-Host "  program   : $installedExe"
Write-Host "  shortcuts : Desktop + Start menu"
Write-Host "  autostart : $(if ($NoStartup) { "off" } else { "on" })"
Write-Host ""
Write-Host "Hotkey: Ctrl+Alt+S (change it in the window or with --auto / settings.json)" -ForegroundColor Cyan
Write-Host "Commands: `"$installedExe`" --list | --toggle | --speakers | --headphones | --status" -ForegroundColor DarkGray

if (-not $NoRun) { Start-Process -FilePath $installedExe -ArgumentList "--tray" }