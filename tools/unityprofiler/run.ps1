# The SlimCs compile (or any eval script) under the Unity Profiler in the Editor, through the unity CLI. docs/UNITY_PROFILER.md.
#
#   ./tools/unityprofiler/run.ps1 -Mode time  [-Runs 5]   # wall time of the eval script, no Profiler (A/B: run it per build)
#   ./tools/unityprofiler/run.ps1 -Mode alloc             # GC.Alloc call stacks (no Deep Profile): bytes by SlimCs method
#   ./tools/unityprofiler/run.ps1 -Mode deep  [-Limit 40] # Deep Profile: self / total time and calls by method
#
# -Eval: the script to run (default compile_eval.cs: Stb compiled 3 times inside a "BENCH compile" sample).
# -Build: dotnet build src/SlimCs first and copy SlimCs.dll into package/Runtime (the Editor reloads it).
# The Editor is opened if needed and closed at the end unless it was open already or -KeepOpen.
param(
    [ValidateSet('time', 'alloc', 'deep')] [string] $Mode = 'alloc',
    [string] $Eval = (Join-Path $PSScriptRoot 'compile_eval.cs'),
    [int] $Runs = 5,
    [int] $Limit = 40,
    [switch] $Build,
    [switch] $KeepOpen
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot)
$proj = (Resolve-Path (Join-Path $root 'unity/SlimCs.Unity')).Path
$Eval = (Resolve-Path $Eval).Path  # script eval resolves a relative path against the project, not the current directory
function Cmd { unity command --project-path $proj @args }
function Ready { unity status --until-ready --project-path $proj --timeout 900 | Out-Null }
function Run-Eval { Cmd script eval --file $Eval --timeout 900 --result-only }

if ($Build) {
    dotnet build (Join-Path $root 'src/SlimCs') -c Release --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed' }
    Copy-Item (Join-Path $root 'src/SlimCs/bin/Release/netstandard2.1/SlimCs.dll') (Join-Path $root 'package/Runtime') -Force
}
$wasOpen = (unity status --format tsv --no-header 2>$null | Select-String -SimpleMatch $proj) -ne $null
if (-not $wasOpen) { unity open $proj | Out-Null }
Ready
if ($Build -and $wasOpen) { Cmd script eval --code 'UnityEditor.AssetDatabase.Refresh(); return 0;' | Out-Null; Start-Sleep 5; Ready }

# a new file each time: profiler_session returns the session already open for a path, with the frames it read then
function Capture([string] $kind) { Join-Path ([System.IO.Path]::GetTempPath()) ("slimcs-{0}-{1:yyyyMMdd-HHmmss}.data" -f $kind, (Get-Date)) }

function Record([string] $out, [bool] $deep) {
    # Edit mode records a frame per tick. 100 ms between ticks: the Profiler keeps 2000 frames, and at the default rate the
    # frame of the eval was pushed out before the recording stopped
    Cmd editor set_auto_tick --enabled true --interval-ms 100 | Out-Null
    $cs = if ($deep) { @() } else { @('--callstacks', 'GCAlloc') }
    Cmd diagnostics profiler_record --frames 0 --deep-profile $deep.ToString().ToLower() --output-path $out @cs | Out-Null
    # queued until the next frame: an eval run before that is not recorded
    for ($i = 0; $i -lt 120 -and -not ((Cmd diagnostics profiler_record_status) -match 'recording'); $i++) { Start-Sleep -Milliseconds 500 }
    $before = [int](((Cmd diagnostics profiler_record_status --result-only) | ConvertFrom-Json).framesRecorded)
    Run-Eval | Out-Host
    # the eval's frame reaches the recording a few frames later (a Deep Profile frame of seconds takes a while to integrate)
    for ($i = 0; $i -lt 120; $i++) {
        Start-Sleep 1
        if ([int](((Cmd diagnostics profiler_record_status --result-only) | ConvertFrom-Json).framesRecorded) -ge $before + 4) { break }
    }
    Cmd diagnostics profiler_record_stop | Out-Null
    $s = ((Cmd diagnostics profiler_session --capture $out --confirm true --timeout 900) -match '^sessionId:') -replace 'sessionId:\s*', ''
    "session $s" | Out-Host
    return $s
}

try {
    switch ($Mode) {
        'time' {
            Run-Eval | Out-Null  # warm-up (JIT); the Editor still gets faster over the next runs: compare builds by alternating
            for ($i = 0; $i -lt $Runs; $i++) { Run-Eval | Out-Host }
        }
        'alloc' {
            Run-Eval | Out-Null
            Record (Capture 'alloc') $false | Out-Null
            # the CLI's profiler_sample --callstacks lists 20 allocations: alloc_sites.cs reads them all through the Profiler API
            $r = Cmd script eval --file (Join-Path $PSScriptRoot 'alloc_sites.cs') --timeout 900 --result-only | ConvertFrom-Json
            $r | Out-Host
        }
        'deep' {
            # Deep Profile instruments the scripts when they are loaded: setting ProfilerDriver.deepProfiling alone does not
            # reload them (the Profiler window's toggle does), and an eval before the reload runs uninstrumented. Reload, and
            # wait until it happened: each eval adds an assembly to the domain, a reload drops them (the AppDomain Id stays 1)
            $asms = [int](Cmd script eval --code 'return System.AppDomain.CurrentDomain.GetAssemblies().Length;' --result-only)
            Cmd script eval --code 'UnityEditorInternal.ProfilerDriver.deepProfiling = true; UnityEditor.EditorUtility.RequestScriptReload(); return 0;' | Out-Null
            for ($i = 0; $i -lt 300; $i++) {
                Start-Sleep 1
                $n = Cmd script eval --code 'return System.AppDomain.CurrentDomain.GetAssemblies().Length;' --result-only 2>$null
                if ($LASTEXITCODE -eq 0 -and $n -and [int]$n -lt $asms) { break }
            }
            Ready
            # one compile (3 under Deep Profile made a frame of 10 s), and room for its frame: a frame over the Profiler's
            # memory budget is dropped without a word (the capture had every frame but that one)
            Cmd script eval --code 'UnityEditor.SessionState.SetInt("slimcs.reps", 1); UnityEngine.Profiling.Profiler.maxUsedMemory = 1 << 30; return 0;' | Out-Null
            Run-Eval | Out-Null
            $s = Record (Capture 'deep') $true
            $m = Cmd diagnostics profiler_markers --session $s --sort self --limit $Limit --exclude 'Application.Idle,Mono.JIT' --result-only --timeout 900 | ConvertFrom-Json
            $m | ForEach-Object { '{0,9:F1} self {1,9:F1} total {2,10} calls  {3}' -f $_.selfMs.sum, $_.totalMs.sum, $_.calls, ($_.name -replace '^.*?!', '') } | Out-Host
        }
    }
}
finally {
    if ($Mode -eq 'deep') { Cmd script eval --code 'UnityEditor.SessionState.EraseInt("slimcs.reps"); return 0;' 2>$null | Out-Null }
    if ($Mode -eq 'deep') { Cmd script eval --code 'UnityEditorInternal.ProfilerDriver.deepProfiling = false; UnityEditor.EditorUtility.RequestScriptReload(); return 0;' 2>$null | Out-Null; Start-Sleep 5; Ready }
    Cmd editor set_auto_tick --enabled true --interval-ms 16 2>$null | Out-Null
    if (-not $wasOpen -and -not $KeepOpen) { unity close $proj 2>$null | Out-Null; if ($LASTEXITCODE -ne 0) { unity close $proj --force | Out-Null } }
}
