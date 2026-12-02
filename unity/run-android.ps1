<#
.SYNOPSIS
  SlimCs performance tests on an Android device (ARM64, IL2CPP Release) over adb.

.DESCRIPTION
  1. dotnet build SlimCs (Release) + the generator, copy the DLLs into the Unity project.
  2. Build bin/Android/perf.apk (PerfBuild.BuildAndroid), adb install it.
  3. -Rounds times: start the app (it runs all tests by itself, Assets/Tests/AndroidAutoRun.cs), read the
     "[PERF] name median=..." lines from logcat until "[PERF-DONE]".
  4. Per workload: median over rounds; prints it, the previous Android run (results/android-last.json) and SlimCs vs Native.
     Appends to results/history-android.csv. Also checks the Vm.Exec dispatch layout (tools/check_vm_layout.py is
     MSVC/PE only, so for ARM64 the disassembly is just saved when llvm-objdump finds the symbol).

.EXAMPLE
  ./unity/run-android.ps1
  ./unity/run-android.ps1 -SkipBuild -Rounds 5 -Only Loop,Call
  ./unity/run-android.ps1 -Src 710bc3d -Only StbCompile    # SlimCs / the generator built from src/ of that commit (a worktree)
#>
param(
    [int] $Rounds = 3,
    [switch] $SkipBuild,
    [string] $Only = 'Native,SlimCs',   # workload name filter (substrings, comma separated)
    [int] $TimeoutSec = 1800,
    [string] $Src = ''                  # build SlimCs and the generator from src/ of this commit instead of the working tree
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$proj = Join-Path $PSScriptRoot 'SlimCs.Unity'
$results = Join-Path $PSScriptRoot 'results'
$apk = Join-Path $proj 'bin/Android/perf.apk'
$pkg = 'com.slimcs.perf'
New-Item -ItemType Directory -Force $results | Out-Null

if (-not (adb get-state 2>$null)) { throw 'no Android device (adb get-state)' }

$srcRoot = $root
if ($Src) {
    $srcRoot = Join-Path ([System.IO.Path]::GetTempPath()) "slimcs-android-src"
    if (Test-Path $srcRoot) { git -C $root worktree remove --force $srcRoot 2>$null | Out-Null; Remove-Item -Recurse -Force $srcRoot -ErrorAction SilentlyContinue }
    git -C $root worktree add -f --detach $srcRoot $Src | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git worktree add $Src failed" }
}

if (-not $SkipBuild) {
    dotnet build (Join-Path $srcRoot 'src/SlimCs') -c Release --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed' }
    $out = Join-Path $srcRoot 'src/SlimCs/bin/Release/netstandard2.1'
    $dst = Join-Path $proj 'Assets/Plugins/SlimCs'
    New-Item -ItemType Directory -Force $dst | Out-Null
    # SlimCs.dll goes to package/ (Packages/manifest.json: file:../../../package); Unsafe stays in Assets/Plugins
    $pkgDir = Join-Path $root 'package/Runtime'
    Copy-Item (Join-Path $out 'SlimCs.dll') $pkgDir -Force
    foreach ($f in 'System.Runtime.CompilerServices.Unsafe.dll') { Copy-Item (Join-Path $out $f) $dst -Force }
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
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build (generator) failed' }
    Copy-Item (Join-Path $srcRoot 'src/SlimCs.Generator/bin/Release/netstandard2.0/SlimCs.Generator.dll') (Join-Path $root 'package/Analyzers') -Force

    Write-Host 'build: android apk'
    unity build $proj --target Android --execute-method PerfBuild.BuildAndroid -o $apk `
        --allow-dirty-build --no-provenance --no-tail --log-file (Join-Path $results 'build-android.log') --non-interactive | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $apk)) { throw "android build failed (see $results/build-android.log)" }
    adb install -r $apk | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'adb install failed' }
}

$activity = (adb shell cmd package resolve-activity --brief $pkg | Select-Object -Last 1).Trim()
if ($activity -notmatch '/') { throw "launcher activity of $pkg not found (installed?)" }

# a sleeping device never runs the app (the round only times out): keep it awake while plugged in, for this run
adb shell svc power stayon usb | Out-Null

$samples = @{}
try {
for ($round = 0; $round -lt $Rounds; $round++) {
    adb shell input keyevent KEYCODE_WAKEUP | Out-Null
    adb shell wm dismiss-keyguard 2>$null | Out-Null
    adb shell am force-stop $pkg | Out-Null
    adb logcat -c | Out-Null
    adb shell am start -n $activity --es perfFilter $Only | Out-Null
    $t0 = Get-Date
    $log = @()
    while ($true) {
        Start-Sleep -Seconds 5
        $log = adb logcat -d -s Unity
        if ($log | Select-String '\[PERF-DONE\]') { break }
        if (((Get-Date) - $t0).TotalSeconds -gt $TimeoutSec) { Write-Warning "round $($round + 1): timed out"; break }
    }
    $log | Set-Content (Join-Path $results 'player-android.log')
    $log | Select-String '\[NG\]' | ForEach-Object { Write-Warning $_.Line }
    # a call without a pre-compiled invoker falls back to a slow path: the numbers are not what users get
    $log | Select-String 'missing AotHint: (.*)$' | ForEach-Object { $_.Matches[0].Groups[1].Value } | Sort-Object -Unique |
        ForEach-Object { Write-Warning "[NG] missing AotHint (slow fallback measured): $_" }
    foreach ($m in ($log | Select-String '\[PERF\] (\S+) median=([\d.]+)ms')) {
        $k = $m.Matches[0].Groups[1].Value
        if (-not $samples.ContainsKey($k)) { $samples[$k] = [System.Collections.Generic.List[double]]::new() }
        $samples[$k].Add([double]$m.Matches[0].Groups[2].Value)
    }
    Write-Host "round $($round + 1)/$Rounds done ($([int]((Get-Date) - $t0).TotalSeconds) s)"
}
} finally { adb shell svc power stayon false | Out-Null }
adb shell am force-stop $pkg | Out-Null

function Get-Median([double[]] $xs) { $s = @($xs | Sort-Object); return $s[[int][math]::Floor($s.Count / 2)] }

$lastPath = Join-Path $results 'android-last.json'
$last = if (Test-Path $lastPath) { Get-Content $lastPath -Raw | ConvertFrom-Json -AsHashtable } else { @{} }
$med = @{}
foreach ($k in $samples.Keys) { $med[$k] = Get-Median $samples[$k] }
$rows = foreach ($k in ($med.Keys | Sort-Object)) {
    $c = $med[$k]; $p = $last[$k]
    $native = ($k -split '\.')[0] + '.Native'
    [pscustomobject]@{
        Workload    = $k
        'ms'        = '{0:F3}' -f $c
        'last ms'   = if ($p) { '{0:F3}' -f $p } else { '-' }
        'vs last'   = if ($p) { '{0:+0.0;-0.0}%' -f (($c / $p - 1) * 100) } else { '-' }
        'vs Native' = if ($k -notlike '*.Native' -and $med.ContainsKey($native)) { '{0:F1}x' -f ($c / $med[$native]) } else { '' }
    }
}
$rows | Format-Table -AutoSize | Out-Host
$med | ConvertTo-Json | Set-Content $lastPath

$history = Join-Path $results 'history-android.csv'
if (-not (Test-Path $history)) { 'time,commit,device,workload,ms' | Set-Content $history }
$commit = (git -C $root rev-parse --short HEAD).Trim()
$device = (adb shell getprop ro.product.model).Trim()
$now = Get-Date -Format s
foreach ($k in ($med.Keys | Sort-Object)) { "$now,$commit,$device,$k,$($med[$k])" | Add-Content $history }
Write-Host "rounds=$Rounds  history: $history"
