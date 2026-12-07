<#
.SYNOPSIS
    Builds UniversalSoundToggle.exe with the C# compiler that ships with Windows.
.DESCRIPTION
    No SDK, no NuGet, no runtime download. The result runs on Windows 7 SP1 and newer
    because it only uses features that are part of the .NET Framework that ships with Windows.
#>
[CmdletBinding()]
param(
    [string]$OutputDir = (Join-Path $PSScriptRoot "dist"),
    [switch]$Quiet
)

$ErrorActionPreference = "Stop"

function Find-Compiler {
    $candidates = @(
        "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
        "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
    )
    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) { return $candidate }
    }
    throw "The .NET Framework 4.x compiler (csc.exe) was not found. Install .NET Framework 4.8: https://dotnet.microsoft.com/download/dotnet-framework"
}

$csc = Find-Compiler
$sourceDir = Join-Path $PSScriptRoot "src"
$sources = Get-ChildItem -Path $sourceDir -Filter *.cs | Select-Object -ExpandProperty FullName
if (-not $sources) { throw "No sources found in $sourceDir" }

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$exePath = Join-Path $OutputDir "UniversalSoundToggle.exe"

$arguments = @(
    "/nologo",
    "/target:winexe",
    "/platform:anycpu",
    "/optimize+",
    "/warn:4",
    "/out:$exePath",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Drawing.dll",
    "/r:System.Runtime.Serialization.dll"
) + $sources

if (-not $Quiet) { Write-Host "Compiling $($sources.Count) source files..." }
$output = & $csc $arguments 2>&1
if ($LASTEXITCODE -ne 0) {
    $output | ForEach-Object { Write-Host $_ }
    throw "Build failed with exit code $LASTEXITCODE"
}
$output | Where-Object { $_ -match "warning" } | ForEach-Object { Write-Warning $_ }

$info = Get-Item $exePath
Write-Host "Built: $($info.FullName) ($([math]::Round($info.Length / 1kb, 1)) KB)"
Write-Host "Next step: .\install.ps1" -ForegroundColor DarkGray