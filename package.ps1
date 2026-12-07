<#
.SYNOPSIS
    Builds UniversalSoundToggle-Portable.zip for handing the app to another person.
.DESCRIPTION
    The archive is self-contained: the executable, a one-click installer, the README and the
    changelog. No build tools, no .NET SDK and no administrator rights are needed on the target PC.
.EXAMPLE
    .\package.ps1
#>
[CmdletBinding()]
param([string]$OutputPath = "")

$ErrorActionPreference = "Stop"
$name = "UniversalSoundToggle"
$version = "1.0.0"
$exeName = "$name.exe"

$exe = Join-Path $PSScriptRoot "dist\$exeName"
if (-not (Test-Path $exe)) { & (Join-Path $PSScriptRoot "build.ps1") -Quiet }
if (-not (Test-Path $exe)) { throw "Build produced no executable at $exe" }

$staging = Join-Path $PSScriptRoot "obj\package"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
New-Item -ItemType Directory -Force -Path $staging | Out-Null

Copy-Item $exe (Join-Path $staging $exeName)
Copy-Item (Join-Path $PSScriptRoot "install.ps1") $staging
Copy-Item (Join-Path $PSScriptRoot "README.md") $staging
if (Test-Path (Join-Path $PSScriptRoot "CHANGELOG.md")) { Copy-Item (Join-Path $PSScriptRoot "CHANGELOG.md") $staging }

# A double-clickable entry point: right-click -> Run with PowerShell is the default action,
# and Install.cmd makes it a plain double-click that also bypasses the execution policy.
$cmd = @"
@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"
if errorlevel 1 pause
"@
Set-Content -Path (Join-Path $staging "Install.cmd") -Value $cmd -Encoding OEM

if (-not $OutputPath) { $OutputPath = Join-Path $PSScriptRoot "dist\$name-Portable.zip" }
New-Item -ItemType Directory -Force -Path (Split-Path $OutputPath) | Out-Null
if (Test-Path $OutputPath) { Remove-Item $OutputPath -Force }
Compress-Archive -Path (Join-Path $staging "*") -DestinationPath $OutputPath -CompressionLevel Optimal

$size = [math]::Round((Get-Item $OutputPath).Length / 1KB, 1)
Write-Host "Packaged: $OutputPath ($size KB, version $version)" -ForegroundColor Green
Remove-Item $staging -Recurse -Force