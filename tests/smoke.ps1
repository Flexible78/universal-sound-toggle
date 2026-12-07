<#
.SYNOPSIS
    Self-check for Universal Sound Toggle: builds, enumerates devices, and (when the PC has at
    least two switchable outputs) performs a real round-trip switch and restores it.
.EXAMPLE
    .\tests\smoke.ps1
#>
[CmdletBinding()]
param([string]$Exe = "")

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
if (-not $Exe) { $Exe = Join-Path $root "dist\UniversalSoundToggle.exe" }

$failures = 0
$outFile = Join-Path ([System.IO.Path]::GetTempPath()) ("ust-smoke-" + [guid]::NewGuid() + ".txt")

function Invoke-Ust([string[]]$arguments) {
    $passThru = Start-Process -FilePath $Exe -ArgumentList $arguments -Wait -PassThru -NoNewWindow -RedirectStandardOutput $outFile
    $text = if (Test-Path $outFile) { Get-Content $outFile -Raw } else { "" }
    [pscustomobject]@{ ExitCode = $passThru.ExitCode; Text = $text }
}

function Assert-True([bool]$condition, [string]$message) {
    if ($condition) { Write-Host "  PASS  $message" -ForegroundColor Green }
    else { Write-Host "  FAIL  $message" -ForegroundColor Red; $script:failures++ }
}

if (-not (Test-Path $Exe)) { & (Join-Path $root "build.ps1") -Quiet }
Assert-True (Test-Path $Exe) "executable exists"

Write-Host "`n[1/4] version and help" -ForegroundColor Cyan
$version = Invoke-Ust @("--version")
Assert-True ($version.ExitCode -eq 0 -and $version.Text -match "Universal Sound Toggle") "prints its version"
$help = Invoke-Ust @("--help")
Assert-True ($help.ExitCode -eq 0 -and $help.Text -match "--toggle") "prints usage"

Write-Host "`n[2/4] device enumeration" -ForegroundColor Cyan
$list = Invoke-Ust @("--list")
Assert-True ($list.ExitCode -eq 0) "list command succeeds"
Assert-True ($list.Text -match "Устройства вывода звука") "reports render endpoints"

Write-Host "`n[3/4] status" -ForegroundColor Cyan
$status = Invoke-Ust @("--status")
Assert-True ($status.ExitCode -eq 0) "status command succeeds"
Assert-True ($status.Text -match "По умолчанию:") "reports the current default output"

Write-Host "`n[4/4] live switch round trip" -ForegroundColor Cyan
$before = ($status.Text -split "`r?`n" | Where-Object { $_ -match "^По умолчанию: " } | Select-Object -First 1)
$toggle = Invoke-Ust @("--toggle")
if ($toggle.Text -match "один физический выход|Сейчас подключён только один выход") {
    Write-Host "  NOTE  one output on this PC (shared 3.5 mm jack); checking switching through a second endpoint" -ForegroundColor Yellow
    $lines = $list.Text -split "`r?`n"
    $alternative = $null
    for ($i = 0; $i -lt $lines.Count - 1; $i++) {
        if ($lines[$i] -match '^\s+\d+\.\s+(.+?)(\s+\[|$)') {
            $candidate = $Matches[1].Trim()
            if ($candidate -match "\(") { $candidate = ($candidate -split " \(")[0].Trim() }
            if ($lines[$i + 1] -match "тип: виртуальное, состояние: подключено" -and $candidate -notmatch "по умолчанию") {
                $alternative = $candidate
                break
            }
        }
    }
    if (-not $alternative) {
        Write-Host "  SKIP  no second switchable endpoint on this PC" -ForegroundColor Yellow
    }
    else {
        $original = (($before -split ": ", 2)[1]).Trim()
        if ($original -match "\(") { $original = ($original -split " \(")[0].Trim() }
        $away = Invoke-Ust @("--set", $alternative)
        Assert-True ($away.ExitCode -eq 0) "switched to a second endpoint ($alternative)"
        $statusAway = Invoke-Ust @("--status")
        Assert-True ($statusAway.Text -match [regex]::Escape($alternative)) "second endpoint became the default"
        $back = Invoke-Ust @("--set", $original)
        Assert-True ($back.ExitCode -eq 0) "switched back to $original"
        $statusBack = Invoke-Ust @("--status")
        Assert-True (($statusBack.Text -split "`r?`n" | Where-Object { $_ -match "^По умолчанию: " } | Select-Object -First 1) -eq $before) "original output restored"
    }
}
else {
    Assert-True ($toggle.ExitCode -eq 0) "toggle succeeds"
    $statusAfter = Invoke-Ust @("--status")
    $after = ($statusAfter.Text -split "`r?`n" | Where-Object { $_ -match "^По умолчанию: " } | Select-Object -First 1)
    Assert-True ($after -ne $before) "default output really changed ($before -> $after)"
    $restore = Invoke-Ust @("--toggle")
    $statusRestored = Invoke-Ust @("--status")
    $restored = ($statusRestored.Text -split "`r?`n" | Where-Object { $_ -match "^По умолчанию: " } | Select-Object -First 1)
    Assert-True ($restored -eq $before) "original output restored ($restored)"
}

Remove-Item $outFile -Force -ErrorAction SilentlyContinue
Write-Host ""
if ($failures -eq 0) { Write-Host "Smoke test passed." -ForegroundColor Green; exit 0 }
Write-Host "$failures check(s) failed." -ForegroundColor Red
exit 1