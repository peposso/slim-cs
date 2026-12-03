<#
.SYNOPSIS
  SlimCs performance tests on an IL2CPP player (StandaloneWindows64).

.DESCRIPTION
  rutt (default):
    1. dotnet build SlimCs (Release) and copy the DLLs into Assets/Plugins/SlimCs.
    2. Keep the previous player as bin/Perf/prev, build the new one into bin/Perf/cur
       (scripts-only build when a player already exists; -Full forces a full build).
    3. Extract Vm.Exec from the generated C++ to results/Vm_Exec.cpp.
    4. Run prev and cur alternately (ABBA order) for -Rounds rounds, so machine-state drift hits both equally.
       Per workload: median over rounds; prints cur vs prev and SlimCs vs Native.
    5. Appends to results/history.csv.
  utf: Unity Test Framework -runTests -testPlatform StandaloneWindows64 with Performance Testing (single run).

.EXAMPLE
  ./unity/run-perf.ps1                 # build + A/B 5 rounds
  ./unity/run-perf.ps1 -SkipBuild      # re-measure the existing prev/cur
  ./unity/run-perf.ps1 -Rounds 10 -Full
  ./unity/run-perf.ps1 -Base HEAD~1    # prev = SlimCs built from that commit (git worktree), cur = working tree
#>
param(
    [ValidateSet('rutt', 'utf')] [string] $Mode = 'rutt',
    [int] $Rounds = 3,
    [string] $Filter = '',
    [switch] $SkipBuild,
    [switch] $Full,
    [string] $Only = 'SlimCs,Native',  # rutt: workload name filter passed to the player (engines)
    [string] $Workloads = '',          # rutt: only these workloads (e.g. BinTrees,Fib), still filtered by -Only
    [switch] $All,                     # rutt: run every engine (slow: ~20 min)
    [string] $Base = '',               # rutt: build prev from src/ of this commit instead of keeping the previous cur
    [int] $IdleMinutes = 10,           # utf: stop Unity when its log has not changed this long (a hung run)
    [ValidateSet('Normal', 'AboveNormal', 'High')] [string] $Priority = 'Normal'  # the player's process priority (High did not reduce the spread: docs/PERF_NOTES.md)
)
$ErrorActionPreference = 'Stop'
if ($All) { $Only = '' }
# -Workloads A,B: names must contain one of them and (unless -All) one of -Only (the player ANDs ';'-separated groups)
if ($Workloads) { $Only = if ($Only) { "$Workloads;$Only" } else { $Workloads } }
$root = Split-Path $PSScriptRoot
$proj = Join-Path $PSScriptRoot 'SlimCs.Unity'
# an Editor with this project open holds Temp/UnityLockfile: the batch-mode build would fail later with a vague error
$lock = Join-Path $proj 'Temp/UnityLockfile'
if (-not $SkipBuild -and (Test-Path $lock)) {
    try { [System.IO.File]::Open($lock, 'Open', 'ReadWrite', 'None').Dispose() }
    catch { throw "A Unity Editor has $proj open (Temp/UnityLockfile is locked): close it first (unity close <project>)" }
}
$results = Join-Path $PSScriptRoot 'results'
$players = Join-Path $proj 'bin/Perf'
New-Item -ItemType Directory -Force $results | Out-Null

function Get-EditorPath {
    $ver = ((Get-Content (Join-Path $proj 'ProjectSettings/ProjectVersion.txt') | Select-String 'm_EditorVersion:') -split ':\s*')[1].Trim()
    return "C:/Program Files/Unity/Hub/Editor/$ver/Editor/Unity.exe"
}

function Update-SlimCsDll([string] $srcRoot = $root) {
    dotnet build (Join-Path $srcRoot 'src/SlimCs') -c Release --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($srcRoot)" }
    $out = Join-Path $srcRoot 'src/SlimCs/bin/Release/netstandard2.1'
    $dst = Join-Path $proj 'Assets/Plugins/SlimCs'
    New-Item -ItemType Directory -Force $dst | Out-Null
    # SlimCs.dll goes to package/ (Packages/manifest.json: file:../../../package); Unsafe stays in Assets/Plugins
    $pkgDir = Join-Path $root 'package/Runtime'
    Copy-Item (Join-Path $out 'SlimCs.dll') $pkgDir -Force
    foreach ($f in 'System.Runtime.CompilerServices.Unsafe.dll') {
        Copy-Item (Join-Path $out $f) $dst -Force
    }
    # WACS (wasm interpreter, MiniRayWasm.cs) and its dependencies, from the NuGet cache (restored by bench/SlimCs.Benchmarks)
    $nuget = Join-Path $env:USERPROFILE '.nuget/packages'
    $wacsDst = Join-Path $proj 'Assets/Plugins/Wacs'
    New-Item -ItemType Directory -Force $wacsDst | Out-Null
    foreach ($f in 'wacs/0.16.14/lib/netstandard2.1/Wacs.Core.dll', 'fluentvalidation/11.10.0/lib/netstandard2.1/FluentValidation.dll', 'microsoft.extensions.objectpool/9.0.0/lib/netstandard2.0/Microsoft.Extensions.ObjectPool.dll') {
        Copy-Item (Join-Path $nuget $f) $wacsDst -Force
    }
    # WACS transpiler output: the netstandard2.1 runtime part of Wacs.Transpiler.Lib + the rewritten MiniRay assembly (tools/wasm)
    dotnet build (Join-Path $root 'tools/wasm/WacsTranspilerRuntime') -c Release --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build (WacsTranspilerRuntime) failed' }
    Copy-Item (Join-Path $root 'tools/wasm/WacsTranspilerRuntime/bin/Release/netstandard2.1/Wacs.Transpiler.Lib.dll') $wacsDst -Force
    Copy-Item (Join-Path $root 'tools/wasm/netstandard/MiniRayLinked.dll') $wacsDst -Force
    Copy-Item (Join-Path $nuget 'wacs.hostbindings.abstractions/0.3.0/lib/netstandard2.0/Wacs.HostBindings.Abstractions.dll') $wacsDst -Force
    dotnet build (Join-Path $srcRoot 'src/SlimCs.Generator') -c Release --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet build (generator) failed ($srcRoot)" }
    # the .meta next to it (tracked) labels it RoslynAnalyzer
    Copy-Item (Join-Path $srcRoot 'src/SlimCs.Generator/bin/Release/netstandard2.0/SlimCs.Generator.dll') (Join-Path $root 'package/Analyzers') -Force
}

function Export-VmCpp {
    $cppDir = Get-ChildItem (Join-Path $proj 'Library/Bee/artifacts') -Recurse -Directory -Filter il2cppOutput -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $cppDir) { Write-Warning 'il2cppOutput not found'; return }
    foreach ($file in Get-ChildItem $cppDir.FullName -Recurse -Filter *.cpp | Select-String -Pattern '\bVm_Exec_m[0-9A-F]+ \(' -List) {
        $lines = Get-Content $file.Path
        for ($i = 0; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match '\bVm_Exec_m[0-9A-F]+ \(' -and $lines[$i] -notmatch ';\s*$' -and $lines[$i] -notmatch '^\s') {
                $end = $i
                while ($end -lt $lines.Count -and $lines[$end] -ne '}') { $end++ }
                $lines[$i..$end] | Set-Content (Join-Path $results 'Vm_Exec.cpp')
                Write-Host "C++: results/Vm_Exec.cpp ($($end - $i + 1) lines, from $($file.Filename))"
                return
            }
        }
    }
    Write-Warning 'Vm_Exec not found in il2cppOutput'
}

function Build-Player([string] $dir, [bool] $scriptsOnly, [string] $log) {
    $extra = if ($scriptsOnly) { @('--args', '-scriptsOnly') } else { @() }
    Write-Host ("build $(Split-Path $dir -Leaf): " + $(if ($scriptsOnly) { 'scripts only' } else { 'full' }))
    unity build $proj --target StandaloneWindows64 --execute-method PerfBuild.BuildRutt -o (Join-Path $dir 'test.exe') @extra `
        --allow-dirty-build --no-provenance --no-tail --log-file $log --non-interactive | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "build failed (see $log)" }
}

$script:MissingHints = @()

function Invoke-Player([string] $dir, [string] $log) {
    $p = Start-Process (Join-Path $dir 'test.exe') -ArgumentList (@('-batchmode', '-nographics', '-logFile', "`"$log`"") + $(if ($Only) { @('-perfFilter', $Only) } else { @() })) -PassThru
    # less preemption by other processes (docs/PERF_NOTES.md: same-code runs still vary +-15%); Normal / AboveNormal / High
    try { $p.PriorityClass = $Priority } catch { Write-Warning "priority $Priority not set: $_" }
    $p.WaitForExit()
    $r = @{}
    foreach ($m in (Get-Content $log | Select-String '^\[PERF\] (\S+) median=([\d.]+)ms')) {
        $r[$m.Matches[0].Groups[1].Value] = [double]$m.Matches[0].Groups[2].Value
    }
    # a call without a pre-compiled invoker falls back to a slow path: the numbers are not what users get, say so loudly
    $hints = @(Get-Content $log | Select-String 'missing AotHint: (.*)$' | ForEach-Object { $_.Matches[0].Groups[1].Value } | Sort-Object -Unique)
    # DlcVec is the Dlc workload's type a downloaded script brings: no pre-compiled invoker on purpose (the fallback is what it measures)
    $expected = @($hints | Where-Object { $_ -match 'DlcVec' })
    $hints = @($hints | Where-Object { $_ -notmatch 'DlcVec' })
    if ($expected.Count -gt 0 -and -not $script:DlcNoted) { Write-Host "(Dlc: $($expected.Count) calls without AotHint, as intended)"; $script:DlcNoted = $true }
    # prev (e.g. -Base) may lack hints added since: report it, but only cur decides the exit code
    $tag = Split-Path $dir -Leaf
    foreach ($h in $hints) { Write-Warning "[NG] ${tag}: missing AotHint (slow fallback measured): $h" }
    if ($hints.Count -gt 0 -and $tag -eq 'cur') { $script:MissingHints += $hints }
    if ($p.ExitCode -ne 0) {
        Get-Content $log | Select-String '^\[NG\]' | ForEach-Object { Write-Warning $_.Line }
        Write-Warning "player reported failures: $dir (log: $log)"
        if ($tag -eq 'cur') { $script:PlayerFailed = $true }
    }
    return $r
}

function Get-Median([double[]] $xs) {
    $s = @($xs | Sort-Object)
    return $s[[int][math]::Floor($s.Count / 2)]
}

if ($Mode -eq 'rutt') {
    $cur = Join-Path $players 'cur'
    $prev = Join-Path $players 'prev'
    if (-not $SkipBuild) {
        $exists = Test-Path (Join-Path $cur 'test.exe')
        $scriptsOnly = $exists -and -not $Full
        if ($Base) {
            # prev from a clean checkout of $Base: no stash, no stale files from the working tree
            $sha = (git -C $root rev-parse --verify "$Base^{commit}")
            if ($LASTEXITCODE -ne 0) { throw "unknown commit: $Base" }
            $wt = Join-Path ([System.IO.Path]::GetTempPath()) "slimcs-base-$($sha.Substring(0, 10))"
            if (Test-Path $wt) { git -C $root worktree remove --force $wt 2>$null; Remove-Item -Recurse -Force $wt -ErrorAction SilentlyContinue }
            git -C $root worktree add --detach $wt $sha | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "git worktree add failed ($Base)" }
            try {
                Write-Host "prev = $Base ($($sha.Substring(0, 7)))"
                Update-SlimCsDll $wt
                Build-Player $prev ((Test-Path (Join-Path $prev 'test.exe')) -and -not $Full) (Join-Path $results 'build-prev.log')
            } finally {
                git -C $root worktree remove --force $wt | Out-Host
            }
        } elseif ($exists) {
            if (Test-Path $prev) { Remove-Item -Recurse -Force $prev }
            Copy-Item -Recurse $cur $prev
        }
        Update-SlimCsDll
        Build-Player $cur $scriptsOnly (Join-Path $results 'build.log')
        Export-VmCpp
        # machine-code layout of the dispatch loop (docs/PERF_NOTES.md): warn when MSVC fell back to the slow tail block
        python (Join-Path $root 'tools/check_vm_layout.py') $cur (Join-Path $results 'Vm_Exec.asm') | ForEach-Object { "cur  $_" } | Out-Host
        if ($LASTEXITCODE -eq 2) { Write-Warning 'Vm.Exec dispatch uses the slow tail-block layout (expect +10-25% on VM-bound workloads)' }
        # the start offset within a 64B line moves cases across lines: a prev/cur difference here alone gives +-10-20% on some workloads
        if (Test-Path $prev) { python (Join-Path $root 'tools/check_vm_layout.py') $prev | ForEach-Object { "prev $_" } | Out-Host }
    }

    $hasPrev = Test-Path (Join-Path $prev 'test.exe')
    $samples = @{ cur = @{}; prev = @{} }
    for ($round = 0; $round -lt $Rounds; $round++) {
        # ABBA: alternate which player goes first
        $order = if (-not $hasPrev) { @('cur') } elseif ($round % 2 -eq 0) { @('prev', 'cur') } else { @('cur', 'prev') }
        foreach ($which in $order) {
            $dir = if ($which -eq 'cur') { $cur } else { $prev }
            $r = Invoke-Player $dir (Join-Path $results "player-$which.log")
            foreach ($k in $r.Keys) {
                if (-not $samples[$which].ContainsKey($k)) { $samples[$which][$k] = [System.Collections.Generic.List[double]]::new() }
                $samples[$which][$k].Add($r[$k])
            }
        }
        Write-Host "round $($round + 1)/$Rounds done"
    }

    $stamp = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    $commit = (git -C $root rev-parse --short HEAD 2>$null)
    $history = Join-Path $results 'history.csv'
    if (-not (Test-Path $history)) { 'time,commit,workload,cur_ms,prev_ms' | Set-Content $history }
    $rows = foreach ($k in ($samples.cur.Keys | Sort-Object)) {
        $c = Get-Median $samples.cur[$k]
        $p = if ($hasPrev -and $samples.prev.ContainsKey($k)) { Get-Median $samples.prev[$k] } else { $null }
        $native = ($k -split '\.')[0] + '.Native'
        $vsNative = if ($k -notlike '*.Native' -and $samples.cur.ContainsKey($native)) { '{0:F1}x' -f ($c / (Get-Median $samples.cur[$native])) } else { '' }
        "$stamp,$commit,$k,$c,$p" | Add-Content $history
        [pscustomobject]@{
            Workload    = $k
            'cur ms'    = '{0:F3}' -f $c
            'prev ms'   = if ($p) { '{0:F3}' -f $p } else { '-' }
            'cur/prev'  = if ($p) { '{0:+0.0;-0.0}%' -f (($c / $p - 1) * 100) } else { '-' }
            'vs Native' = $vsNative
        }
    }
    $rows | Format-Table -AutoSize | Out-String | Write-Output
    Write-Host "rounds=$Rounds  history: $history"
    if ($script:PlayerFailed) { Write-Warning "cur: player tests failed (see player-cur.log)"; exit 3 }
    if ($script:MissingHints.Count -gt 0) {
        Write-Warning ("measured with slow fallbacks (missing AotHints): " + (($script:MissingHints | Sort-Object -Unique) -join ', '))
        exit 2
    }
    exit 0
}

# utf
Update-SlimCsDll
$unityExe = Get-EditorPath
& $unityExe -batchmode -quit -projectPath $proj -executeMethod PerfBuild.ConfigureIl2Cpp -logFile (Join-Path $results 'configure.log') | Out-Null
$argsList = @('-batchmode', '-projectPath', $proj, '-runTests', '-testPlatform', 'StandaloneWindows64',
    '-testResults', (Join-Path $results 'tests.xml'), '-perfTestResults', (Join-Path $results 'perf.json'),
    '-logFile', (Join-Path $results 'utf.log'), '-testCategory', '!Rutt')
if ($Filter) { $argsList += @('-testFilter', $Filter) }
$p = Start-Process $unityExe -ArgumentList $argsList -PassThru
# a test run that hangs (e.g. the runner never starts) prints nothing and never exits: stop it when the log goes quiet
$utfLog = Join-Path $results 'utf.log'
$idle = [TimeSpan]::FromMinutes($IdleMinutes)
while (-not $p.WaitForExit(10000)) {
    if ((Test-Path $utfLog) -and ((Get-Date) - (Get-Item $utfLog).LastWriteTime) -gt $idle) {
        Write-Warning "utf.log not updated for $IdleMinutes min: stopping Unity (pid $($p.Id))"
        Get-Content $utfLog -Tail 20 | Out-Host
        & taskkill /T /F /PID $p.Id | Out-Null
        $p.WaitForExit()
        exit 3
    }
}
$json = Join-Path $results 'perf.json'
if (Test-Path $json) {
    $r = Get-Content $json -Raw | ConvertFrom-Json
    $r.Results | ForEach-Object {
        foreach ($g in $_.SampleGroups) {
            '{0,-16} median={1,10:F3}ms min={2,10:F3}ms max={3,10:F3}ms' -f $g.Name, $g.Median, $g.Min, $g.Max
        }
    }
}
Write-Host "exit code: $($p.ExitCode)  (logs: $results)"
exit $p.ExitCode
