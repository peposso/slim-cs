# Unity Profiler で SlimCs を測る

Editor（Mono）の Unity Profiler を、`unity` CLI だけで動かして SlimCs のコンパイルや実行を測る手順と、結果の読み方。
CoreCLR の EventPipe（`bench cstacks` など）と違い、安全点での偏りがない。また Unity の利用者が実際に動かす Mono で測れる。

- **道具:** `tools/unityprofiler/`
  - `run.ps1`: 下の3つのモードを1コマンドで回す。
  - `compile_eval.cs`: 測る対象。Stb の `Compile<int, long>` を "BENCH compile" サンプルの中で実行する。
  - `alloc_sites.cs`: 割り当てを確保元ごとに集計する。
- **ほかの道具:** スクリプトの実行時の割り当ては `tools/deepprofile/run.ps1`（Stb / AStar / Png を実行する）。IL2CPP プレイヤーでの時間は `unity/run-perf.ps1`。
- **経緯と結果:** `docs/PERF_NOTES.md`

## まとめて実行

```powershell
./tools/unityprofiler/run.ps1 -Mode time  -Build   # SlimCs をビルドして Editor に入れ、時間だけ測る（Profiler なし）
./tools/unityprofiler/run.ps1 -Mode alloc          # GC.Alloc のコールスタック（Deep Profile なし）: 確保元メソッド別の割り当て
./tools/unityprofiler/run.ps1 -Mode deep           # Deep Profile: メソッド別の self / total 時間と呼び出し回数
./tools/unityprofiler/run.ps1 -Mode alloc -Eval <abs>/my_eval.cs   # 別の対象（"BENCH ..." サンプルを作る eval スクリプト）
```

- **Editor の開閉:** 開いていなければ開き、終わったら閉じる（`-KeepOpen` で開いたまま）。`unity/run-perf.ps1` は Editor がプロジェクトを開いていると build できないので、閉じてから使う。
- **`-Build`:**
  - `src/SlimCs` を Release でビルドし、`package/Runtime/SlimCs.dll` を置き換える。Editor は `Packages/manifest.json` の `file:../../../package` から読む。
  - 置き換えた DLL はコミットしない（「ビルドして push」のときだけ別コミット）。

## 3つの測り方

| モード | 分かること | 歪み | 1回の時間 |
|---|---|---|---|
| time | Editor（Mono）での実時間 | なし（揺れが大きい） | 数秒 |
| alloc | 割り当ての確保元（全件、コールスタック付き） | コールスタックの記録で遅くなるが、量は正確 | 1分 |
| deep | メソッド別の時間と呼び出し回数（BCL の中まで） | 呼び出しごとに計測コスト: 小さいメソッドほど重く見える | 2〜3分 |

### time: A / B の取り方

- Editor の時間は、同じビルドでも回を重ねるごとに縮む（JIT とキャッシュ。1回目 990 ms → 数回後 560 ms の例がある）。
- 1往復の比較は当てにならない。新旧のビルドを交互に入れ替えて（`-Build` で DLL を差し替える）、各4回の中央値を2〜3往復取る。
- 揺れは ±15% ある。

### alloc: 割り当てのコールスタック（Deep Profile なし）

手順（`run.ps1 -Mode alloc` がやること）:

1. ウォームアップとして対象を1回実行する。
2. `editor set_auto_tick --enabled true --interval-ms 100` にする。
   - Edit mode は tick がないとフレームが進まない。
   - 既定の 16 ms だと Profiler の履歴（2000 フレーム）がすぐ埋まる。対象のフレームが停止前に押し出されて、記録に残らなかった。
3. `diagnostics profiler_record --frames 0 --callstacks GCAlloc --output-path <新しいファイル>` で記録を始める。
   - 開始直後は `queued` で、次のフレームから記録される。`profiler_record_status` が `recording` になるまで待ってから実行する。待たずに実行すると「No Profiler frames were recorded」になる。
4. 対象を実行し、記録済みフレーム数が数フレーム増えるのを待ってから `profiler_record_stop` で止める。
5. `profiler_session --capture <file> --confirm true` で読み込む。
6. `script eval --file alloc_sites.cs` で集計する。
   - 一番長い "BENCH" サンプルを探す。
   - その配下の GC.Alloc サンプルを全部たどる。バイト数はメタデータ 0 番にある。
   - コールスタックの中で最初の `SlimCs.dll!` のフレームを確保元とし、そこと呼び出し元2つまでで集計する。

注意:

- **CLI は20件まで:** `profiler_sample --callstacks true` は割り当てを20件しか返さない。全件（Stb 3回で 53 万件）は、Profiler API（`RawFrameDataView.GetSampleCallstack` / `ResolveMethodInfo`）から読む。`alloc_sites.cs` がそれをしている。
- **型名は出ない:** 確保した型名は GC.Alloc サンプルに無い。メソッドと呼び出し元から見当をつける。型別の量は CoreCLR の `bench ctypes` / `cstacks cself` で見る。
- **出力ファイルは毎回新しく:** 出力ファイルのパスは毎回新しくする。`profiler_session` は、同じパスなら開いてある古いセッション（前に読んだフレーム）を返す。`run.ps1` は時刻入りの名前にしている。

### deep: Deep Profile

手順（`run.ps1 -Mode deep` がやること）:

1. `ProfilerDriver.deepProfiling = true` に加えて `EditorUtility.RequestScriptReload()` を実行する。
   - フラグを立てるだけでは、スクリプトが再読み込みされない（Profiler ウィンドウのトグルは再読み込みまでする）。再読み込み前に実行すると、計測が入らない（BENCH の中にメソッドが1つも出ない）。
   - 再読み込みが終わったかは、ドメイン内のアセンブリ数で判定する。eval のたびに1つ増え、再読み込みで減る。AppDomain の Id は 1 のまま変わらない。
2. 対象は1回だけにし、`Profiler.maxUsedMemory = 1 << 30` にする。
   - Stb の3回を Deep Profile にすると、10 秒のフレームになった。Profiler のメモリ上限を超えたフレームは、何も言わずに捨てられる（キャプチャにはそのフレームだけ無かった）。
   - `compile_eval.cs` は `SessionState` の `slimcs.reps` で回数を変える。
3. 記録は alloc と同じ手順で、`--deep-profile true` を付ける。`profiler_markers --sort self` でメソッド別に並べる。
4. 最後に Deep Profile を切り、もう一度再読み込みする。

読み方:

- **`self` と `calls` の両方を見る:**
  - 計測コストは1回の呼び出しあたりほぼ一定で、1回 0.04 µs ほど。`self / calls` がこれより桁違いに大きいメソッドは、本当に重い。
  - 例: `Compiler.EnoughStack` は1回 0.56 µs だった。ノードごとにネイティブ呼び出し（`TryEnsureSufficientExecutionStack`）をしていた。
- **呼び出し回数の多いものは、Mono / IL2CPP で呼び出しのコストがそのまま効く:**
  - 例: `List<Token>.get_Item` が 1000 万回だった。CoreCLR はインライン化するので、差は Editor でしか見えない。
- **BCL の中も見える:**
  - 例: 2026-12-05 の時点で、Stb 1回のコンパイル中に次の数字が出ている。どれも呼び出し元を追う価値がある。
    - `String.op_Equality` 280 万回のうち `SequenceEqual`（中身の比較）が 134 万回
    - `IntPtr.op_Explicit` 865 万回
    - `Dictionary.FindEntry` 35 万回
- **呼び出し元の見方:**
  - `profiler_frame --session <id> --frame <n>` で BENCH の `sampleId` を得て、`profiler_sample --sample-id <id> --max-children N` で木を下る。
  - 割り当てだけなら `tools/deepprofile/walk.py`。

## 手で動かすときのコマンド

```bash
P="$(pwd -W)/unity/SlimCs.Unity"; C() { unity command --project-path "$P" "$@"; }
unity open "$P"; unity status --until-ready --project-path "$P" --timeout 900
C script eval --file "$(pwd -W)/tools/unityprofiler/compile_eval.cs" --timeout 900 --result-only   # 絶対パスで
C diagnostics profiler_summary --session <id> --sort cpu --spikes 3 --result-only    # どのフレームに対象があるか
C diagnostics profiler_frame   --session <id> --frame <n> --result-only              # topSelf / topGc と sampleId
C diagnostics profiler_markers --session <id> --sort self|total|gc|calls --filter <名前> --result-only
C diagnostics profiler_sample  --session <id> --frame <n> --sample-id <id> [--callstacks true] --result-only
unity command --project-path "$P" --query profiler --detail full                     # コマンドの一覧と引数
```

- **パスは絶対パスで:** `script eval --file` の相対パスは、カレントディレクトリでなくプロジェクトのルートを基準に解決される。
- **eval スクリプトの書き方:**
  - SlimCs の型は `AppDomain.CurrentDomain.GetAssemblies()` から名前で探す（eval のアセンブリは SlimCs を参照していない）。
  - 測る区間を `UnityEngine.Profiling.Profiler.BeginSample("BENCH <名前>")` / `EndSample()` で囲む。`alloc_sites.cs` はこの名前で区間を見つける。
