<#
.SYNOPSIS
    Compiles and runs the hardware independent logic tests (device classification, selection, hotkeys).
.EXAMPLE
    .\tests\logic-tests.ps1
#>
[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$csc = if (Test-Path "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe") { "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" } else { "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" }

$outDir = Join-Path $root "obj"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$exe = Join-Path $outDir "LogicTests.exe"

$sources = @(
    (Join-Path $root "src\CoreAudio.cs"),
    (Join-Path $root "src\AudioManager.cs"),
    (Join-Path $root "src\AudioModel.cs"),
    (Join-Path $root "src\Settings.cs"),
    (Join-Path $PSScriptRoot "LogicTests.cs")
)

$arguments = @(
    "/nologo", "/target:exe", "/main:Ust.Tests.Runner", "/out:$exe",
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Windows.Forms.dll",
    "/r:System.Drawing.dll", "/r:System.Runtime.Serialization.dll"
) + $sources

$buildOutput = & $csc $arguments 2>&1
if ($LASTEXITCODE -ne 0) { $buildOutput | ForEach-Object { Write-Host $_ }; throw "Could not compile the tests" }

& $exe
exit $LASTEXITCODE