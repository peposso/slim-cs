# Deep-profiles Stb / AStar / Png in the Editor through the unity CLI and prints the markers that allocate the most
# (docs/PERF_NOTES.md: Editor の Deep Profile). The Editor is opened if needed and closed at the end (run-perf.ps1
# refuses to build while it has the project open).
#
#   ./tools/deepprofile/run.ps1 [-Out deep.data] [-Limit 30] [-KeepOpen]
param(
    [string] $Out = (Join-Path ([System.IO.Path]::GetTempPath()) 'slimcs-deep.data'),
    [int] $Limit = 30,
    [switch] $KeepOpen
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot)
$proj = (Resolve-Path (Join-Path $root 'unity/SlimCs.Unity')).Path
function Cmd { unity command --project-path $proj @args }

$wasOpen = (unity status --format tsv --no-header 2>$null | Select-String -SimpleMatch $proj) -ne $null
if (-not $wasOpen) { unity open $proj | Out-Null }
unity status --until-ready --project-path $proj --timeout 600 | Out-Null
try {
    Cmd script eval --code 'UnityEditorInternal.ProfilerDriver.deepProfiling = true; return 0;' | Out-Null
    unity status --until-ready --project-path $proj --timeout 600 | Out-Null   # deep profiling reloads the scripts
    Cmd editor set_auto_tick --enabled true | Out-Null                         # Edit mode records nothing without ticks
    Cmd diagnostics profiler_record --frames 0 --deep-profile true --callstacks GCAlloc --output-path $Out | Out-Null
    for ($i = 0; $i -lt 60 -and -not ((Cmd diagnostics profiler_record_status) -match 'recording'); $i++) { Start-Sleep 1 }
    Cmd script eval --file (Join-Path $PSScriptRoot 'bench_eval.cs') --timeout 600 | Out-Host
    Cmd diagnostics profiler_record_stop | Out-Null
    $session = ((Cmd diagnostics profiler_session --capture $Out --confirm true --timeout 600) -match '^sessionId:') -replace 'sessionId:\s*', ''
    $markers = Cmd diagnostics profiler_markers --session $session --sort gc --limit $Limit --result-only --timeout 600 | ConvertFrom-Json
    $markers | ForEach-Object { '{0,9:N0} KB  calls {1,8}  {2}' -f ($_.gcAllocBytes.sum / 1024), $_.calls, $_.name } | Out-Host
    "session $session (BENCH samples: diagnostics profiler_markers --session $session --filter BENCH; then tools/deepprofile/walk.py)" | Out-Host
}
finally {
    Cmd script eval --code 'UnityEditorInternal.ProfilerDriver.deepProfiling = false; return 0;' 2>$null | Out-Null
    if (-not $KeepOpen) { unity close $proj 2>$null | Out-Null; if ($LASTEXITCODE -ne 0) { unity close $proj --force | Out-Null } }
}
