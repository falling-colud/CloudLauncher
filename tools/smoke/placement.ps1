#requires -Version 5.1
<#
.SYNOPSIS
    Checks that the launcher window opens the way it was closed: maximized over its old size, or at its
    old size when it was not maximized. Three real starts of the published exe on a hidden desktop (see
    tools\smoke\desk, modes place1..place3), on one throwaway profile, against the showcase fake server.

.EXAMPLE
    ./tools/smoke/placement.ps1        # after publish-release.ps1 -NoUpload
#>
[CmdletBinding()]
param(
    # Defaults to artifacts\installer-build\CloudLauncher.exe.
    [string]$Exe,
    # Defaults to %TEMP%\cloudlauncher-placement.
    [string]$Work
)

$ErrorActionPreference = "Stop"
if (-not $Exe) { $Exe = Join-Path $PSScriptRoot "..\..\artifacts\installer-build\CloudLauncher.exe" }
if (-not $Work) { $Work = Join-Path $env:TEMP "cloudlauncher-placement" }
$Exe = (Resolve-Path $Exe).Path
$build = Join-Path $Work "build"
$out = Join-Path $Work "out"
$serve = Join-Path $Work "serve"

dotnet build (Join-Path $PSScriptRoot "showcase\showcase.csproj") --artifacts-path $build -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "The showcase (fake server) build failed." }
dotnet build (Join-Path $PSScriptRoot "desk\desk.csproj") -c Release --artifacts-path $build -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "The desk (probe) build failed." }

foreach ($d in $out, $serve) {
    if (Test-Path $d) { Remove-Item $d -Recurse -Force }
    New-Item -ItemType Directory -Force $d | Out-Null
}

$server = Start-Process (Join-Path $build "bin\showcase\debug\ClShowcase.exe") -ArgumentList "`"$serve`"", "serve" -PassThru
try {
    $up = $false
    for ($i = 0; $i -lt 60 -and -not $up; $i++) {
        try { Invoke-WebRequest "http://127.0.0.1:5088/auth/me" -UseBasicParsing -TimeoutSec 2 | Out-Null; $up = $true }
        catch { Start-Sleep -Milliseconds 500 }
    }
    if (-not $up) { throw "The fake server did not come up; its log is in $serve." }

    foreach ($step in "place1", "place2", "place3") {
        & (Join-Path $build "bin\desk\release\ClDesk.exe") run $Exe (Join-Path $out $step) $step
    }
}
finally {
    New-Item -ItemType File -Force (Join-Path $serve "stop") | Out-Null
    if (-not $server.WaitForExit(15000)) { $server.Kill() }

    $profileDir = Join-Path $env:APPDATA "CloudLauncher\showcase"
    if (Test-Path $profileDir) { Remove-Item $profileDir -Recurse -Force }
    foreach ($f in "FEATURE_BROWSER_EMULATION", "FEATURE_96DPI_PIXEL") {
        Remove-ItemProperty "HKCU:\Software\Microsoft\Internet Explorer\Main\FeatureControl\$f" -Name "ClShowcase.exe" -ErrorAction SilentlyContinue
    }
}

$failed = $false
foreach ($step in "place1", "place2", "place3") {
    Write-Host "`n== $step" -ForegroundColor Cyan
    Get-Content (Join-Path $out "$step\probe.txt") -Encoding UTF8 | Where-Object { $_ -notmatch "EXTRA WINDOW class=(UAC|Popup)" }
    Get-Content (Join-Path $out "$step\run.txt") -Encoding UTF8 | Where-Object { $_ -match "exited|terminating|finished" }
    if (Select-String -Path (Join-Path $out "$step\probe.txt") -Pattern "^\s*\S+ FAIL |NO MAIN WINDOW|PROBE FAILED|#32770" -Quiet) { $failed = $true }
    if (-not (Select-String -Path (Join-Path $out "$step\run.txt") -Pattern "exited by itself, code 0 " -Quiet)) { $failed = $true }
}
if ($failed) { Write-Host "`nPLACEMENT CHECK FAILED. Logs: $out" -ForegroundColor Red; exit 1 }
Write-Host "`nPlacement check passed. Logs: $out" -ForegroundColor Green
