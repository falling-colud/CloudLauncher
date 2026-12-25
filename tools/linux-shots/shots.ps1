<#
.SYNOPSIS
    Runs the Windows harness' scenarios on the Linux launcher's pages, without a window, and saves a picture and an element list of each step.

.DESCRIPTION
    Ports the scenarios of tools\smoke\showcase (tools\linux-port --scenarios), builds this harness with them, and runs each one against
    its own fake server (127.0.0.1, fictional account "mara") at idle priority. Nothing touches the real profile, server or stores.
    With -Windows the same scenarios run on the Windows launcher too, off the screen, and compare.py says what differs.

.EXAMPLE
    tools\linux-shots\shots.ps1 -Out C:\temp\shots -Scenarios tour-pages,tour-dialogs -Windows

.NOTES
    The tour (TourScenario.cs) walks every page and dialog: tour-pages, tour-panels, tour-instance, tour-mods, tour-files, tour-modstore,
    tour-stores, tour-details, tour-cards, tour-dialogs. CL_TOUR_LOOK=vanilla or classic runs it in that look.
    Runs can go side by side when each has its own -Out and -Port.
#>
param(
    [Parameter(Mandatory)] [string] $Out,
    [string[]] $Scenarios = @("tour-pages"),
    [int] $Port = 5088,
    [switch] $Windows
)

$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = (Resolve-Path (Join-Path $here "..\..")).Path
$work = Join-Path $Out "_work"
$ported = Join-Path $work "scenarios"
New-Item -ItemType Directory -Force $work, $ported | Out-Null

function Invoke-Low([string] $exe, [string[]] $argv) {
    $p = Start-Process $exe -ArgumentList $argv -NoNewWindow -PassThru
    # Read the handle now: without it Windows PowerShell reports no exit code once the process is gone.
    $null = $p.Handle
    try { $p.PriorityClass = "Idle" } catch {}
    $p.WaitForExit()
    return $p.ExitCode
}

function Build([string] $project, [string] $folder, [string[]] $more = @()) {
    $argv = @("build", "`"$repo\$project`"", "--artifacts-path", "`"$work\$folder`"", "-nologo", "-v", "q", "-m:2", "-p:UseSharedCompilation=false") + $more
    if ((Invoke-Low "dotnet" $argv) -ne 0) { throw "$project did not build." }
}

Build "tools\linux-port\linux-port.csproj" "port"
if ((Invoke-Low "dotnet" @("`"$work\port\bin\linux-port\debug\linux-port.dll`"", "`"$repo`"", "--scenarios", "`"$ported`"")) -ne 0) { throw "The scenarios were not ported." }
Build "tools\linux-shots\linux-shots.csproj" "linux" @("-p:Scenarios=`"$ported`"")
if ($Windows) { Build "tools\smoke\showcase\showcase.csproj" "windows" }

$env:CL_SHOTS_TREE = "1"
$env:CL_SHOWCASE_PORT = "$Port"
$env:CL_SHOWCASE_PROFILE = "shots$Port"
foreach ($scenario in $Scenarios) {
    $to = Join-Path $Out "linux\$scenario"
    New-Item -ItemType Directory -Force $to | Out-Null
    $code = Invoke-Low "dotnet" @("`"$work\linux\bin\linux-shots\debug\ClLinuxShots.dll`"", "`"$to`"", $scenario)
    "$scenario on Linux: exit $code"
    if (-not $Windows) { continue }
    $to = Join-Path $Out "windows\$scenario"
    New-Item -ItemType Directory -Force $to | Out-Null
    $env:CL_SHOWCASE_96DPI = "1"
    $code = Invoke-Low "$work\windows\bin\showcase\debug\ClShowcase.exe" @("`"$to`"", $scenario)
    "$scenario on Windows: exit $code"
    Remove-Item -Recurse -Force (Join-Path $env:APPDATA "CloudLauncher\shots$Port") -ErrorAction SilentlyContinue
    python -I (Join-Path $here "compare.py") (Join-Path $Out "windows\$scenario") (Join-Path $Out "linux\$scenario")
}
