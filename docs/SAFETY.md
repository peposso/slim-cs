# 安全性の課題と改善提案

作成: 2026-11-29 / 対象: `src/SlimCs`（行番号は作成時点のもの）

SlimCs は IL2CPP 上で動く C# サブセットのインタプリタで、ホストのプロセス内でスクリプトを実行する。
本文書は「落ちない・壊さない・誤用しにくい」ための現状調査と改善提案をまとめたもの。
優先度の判断基準は `AGENTS.md` に従い **速度 > シンプルさ > 拡張性 > 安全さ**。そのため提案は
「ランタイムのホットパスに触らない（コンパイル時のみ / opt-in）」ものを先に置いている。

---

## 対応状況（2026-11-30）

| ID | 状態 | 内容 |
|---|---|---|
| S1 | **対応済** | `Walk` を明示スタックにした。生成部は `Children` だけを出し、`Walk` は `Compiler.cs` に手書きで置く。パース直後に木の深さを反復で測り、`MaxExpressionDepth`（既定 128）を超えたら `SlimCsException` |
| S2 | **対応済** | 深さ上限に加え、`Bind` / `IntoCore` / `Statement` とパーサーの `Assignment` / `Statement` でスタックを確かめる（コンパイル時のみ）。確かめるのは 2 つで、コンパイル開始から 512 KB 以上使ったかと、`TryEnsureSufficientExecutionStack` の結果。前者が要るのは、IL2CPP ではこの API が常に true を返すため。前提として、コンパイルはスタックが 1 MB 以上のスレッドで行う。CoreCLR と IL2CPP（Win64 プレイヤー、`Probe.Stack`）の両方で、2 万段の式が例外で止まることを確認した。さらに、`Bind` / `IntoCore` の大きい case を別メソッドに分け、連鎖は背骨から先に束縛するようにした。これで 1 段あたりのスタックが減り、`[0]` の連鎖は束縛が再帰しなくなった |
| S3 | **一部対応** | static の `Run` は `MaxSteps = 10,000,000`（`SlimScript.RunMaxSteps`）、`MaxDepth = 1000`。インスタンスの既定は Debug / `UNITY_EDITOR` / `DEVELOPMENT_BUILD` で `RunMaxSteps`、リリースで 0。static の `Compile` 系は上限なしのまま（ホストのループで使い、ループに `Step` を足さない）。`Limits` 構造体は作らない（上限が要るならインスタンスを使う） |
| S4 | **対応済** | ホストの型の readonly フィールド（static を含む。readonly フィールドに入った struct のフィールドも）への代入・複合代入・`++` はコンパイルエラー。スクリプトのクラスの `readonly` は今も強制していない |
| S7 | **Debug のみ対応** | Debug ビルドでは、フレームが使用中のときに別のスレッドから `Rent` すると `InvalidOperationException`。判定は遅い経路だけで行い、Release ではコードが入らない（IL2CPP ではスレッド ID の取得が icall になるため） |
| S8 | 見送り | VM の外で投げうる処理（`LoadGlobals`、結果の読み取り、`BoxResult`）は、型の決まったコピーだけ。`Failed` は最初に `Return(f)` する。10 個ある `Invoke` を触る利点が薄い |
| S9 | 見送り | `Dispose` でコードを解放すると、残ったデリゲートやラムダが解放済みのメモリを実行する。ファイナライザに任せるほうが安全 |
| S12 | **対応済** | `tests/SlimCs.Tests/SafetyTests.cs`: 4 つの上限、readonly、Debug の同時実行、トークンをランダムに並べた fuzz（3 万件、0.6 秒）。fuzz で `ParserGenerics.CloseBrace` の範囲外（`class C < x >` の後に `{` が無い）を見つけて直した |
| S14 | 見送り | static API の実行時例外は、元の型のまま投げる。包むと、ホストが `IndexOutOfRangeException` などを型で catch できなくなる（既存テスト 19 件がこれに依存） |
| 付録 A | 対応済（別の変更で） | REPL は `new SlimScript().Parse(...)` |
| S5, S6, S10, S11, S13 | 未対応 | 優先度どおり |

**計測（CoreCLR / 1 MB スタック）:** `Bind` と `BindCall` の再帰は 1 段あたり約 4.5 KB 使う（`Bind` は巨大な switch で、フレームが大きい）。上限なしで落ちる深さは、`+1` が約 250、`.ToString()` が約 215、`[0]` が約 300、`?:` が約 400。既存のテストのスクリプト（NVorbis、Stb などを含む）は、上限 40 でもすべて通る。

---

## 0. 前提（脅威モデル）

**スクリプトはホスト自身が書いた信頼済みコード**とする（2026-11-29 確認）。
したがって本文書が対象にするのは、悪意あるスクリプトによる脱出ではなく **事故** である。

| 対象 | 例 | 対応する課題 |
|---|---|---|
| 生成ミス・typo によるプロセス死 | 500 項の式でスタックオーバーフロー | S1, S2 |
| 書き間違いによる無限ループ・固まり | `while(true)`、`Run` の上限忘れ | S3 |
| ホストの不変条件の破壊 | readonly フィールドへの代入 | S4 |
| API の誤用によるデータ競合・リーク | 同一 delegate の同時呼び出し、フレーム未返却 | S7, S8, S9 |
| コンパイラのバグ | フレームのオフセット計算ミス | S11 |

一方、**private メンバーへのアクセスは仕様**（「a script is the host's own code」。
`CompilerInterop.cs:277`）であり、修正対象ではない。型サンドボックス（S6）は
「将来、MOD / ユーザー生成スクリプトを動かす場合」の課題として末尾に残す。

---

## 1. 現状の安全機構（既にあるもの）

実測で動作を確認済み。

| 機構 | 場所 | 実測結果 |
|---|---|---|
| `MaxSteps`: ループ回数の上限 | `SlimScript.MaxSteps` → `Op.Step`（`Vm.g.cs:638`） | `MaxSteps=1000` で `SlimCsException: ループの繰り返しが上限...` |
| `MaxDepth`: ラムダ再帰の上限 | `LambdaInfo.MaxDepth` → `Lambda.Save`（`Lambda.cs:60`） | `MaxDepth=20` で `SlimCsException: ラムダの呼び出しが深すぎます (上限 20)` |
| `MaxNesting`: パーサの入れ子上限 | `Parser.cs:230` | `(`×200 で `SlimCsException: 入れ子が深すぎます (上限 64)` |
| 配列・null の明示チェック | `Vm.g.cs` の `LdElem*` / `ArrLen` など、`VmHelpers.ThrowIndex` | `a[2]` / `a[-1]` / null 参照で例外 |
| `SetGlobal` の型固定 | `SlimScript.cs:36-45` | 別の型で再登録すると `InvalidOperationException` |
| 実行時例外の行番号 | `ScriptProgram.Failed` | インスタンス API では `(2,5): DivideByZeroException: ...` |

弱点は「既定値」と「カバレッジ」: 静的 API は上限なし、パーサ以外の再帰は未防御、テストが無い。
private メンバーへのアクセスとサンドボックスの不在は仕様（前提 0 参照）。

---

## 2. 調査方法

`src/SlimCs` を参照する一時コンソール（net10.0）で以下を実行した。
スタックオーバーフローはテストホストごと落ちるため、xUnit ではなく別プロセスで確認している。

```csharp
// 1. 深い式（S1）
SlimScript.Run("1" + string.Concat(Enumerable.Repeat("+1", 500)));

// 2. 深いメンバー連鎖（S2）
new SlimScript().Parse("var s = \"x\"; s" + string.Concat(Enumerable.Repeat(".ToString()", 600)));

// 3. 静的上限・行番号（S3）
SlimScript.Run("var z = 0;\n1 / z");                       // 行番号なし
new SlimScript { MaxSteps = 1000 }.Parse("while(true){}").Run(); // 例外になる（インスタンスのみ）

// 4. readonly フィールド（S4）
SlimScript.Run("var d = new System.DateTime(2020,1,1); d._dateData = 0; d.Year"); // => 1

// 5. private メンバー（S5）
SlimScript.Run("using System.Collections.Generic; var l = new List<int>(); l._size = 5; l.Count"); // => 5

// 6. 型サンドボックス（S6）: コンパイルのみ確認（実行はしていない）
new SlimScript().Parse("System.Diagnostics.Process.Start(\"cmd\")"); // 成功
new SlimScript().Parse("System.Environment.Exit(1)");                 // 成功
SlimScript.Run("var t = 1.GetType(); t.Assembly.FullName");          // => System.Private.CoreLib, ...
```

計測値（CoreCLR / Windows x64 / 1 MB スタック）:

| 入力 | 結果 |
|---|---|
| `+1` × 300 | OK |
| `+1` × 500 | **Stack overflow（exit `0xC00000FD`）** |
| `.ToString()` × 300 | OK |
| `.ToString()` × 600 | **Stack overflow** |
| `[0]` × 300 | コンパイルエラー（正常） |
| `[0]` × 600 | **Stack overflow**（不正な式でも落ちる） |

IL2CPP でも同じ再帰構造なので落ちる（スタックサイズは環境依存）。IL2CPP では
`StackOverflowException` を catch できず**アプリが即終了**する。

---

## 3. 課題一覧

| ID | 課題 | 影響 | 優先度 |
|---|---|---|---|
| S1 | `Compiler.Walk` の無制限再帰で深い式がプロセスを落とす | 生成コード・外部入力でアプリ即死 | P0 |
| S2 | `Bind` / `Emit` も左深い木で再帰（S1 修正後に次の壁になる） | 同上 | P0 |
| S3 | 静的 API（`SlimScript.Run` / `Compile`）は上限なし・行番号なし | `while(true)` で無限ループ、障害調査が困難 | P0 |
| S4 | readonly フィールドへ代入できる | ホストの不変条件破壊（`DateTime` 等） | P0 |
| S5 | private メンバーへ常時アクセス可能 | 仕様（意図的）。任意で厳格化できると typo 検出に役立つ | P3（任意） |
| S6 | 型・メンバーのサンドボックスが無い | 信頼済みコードなので対象外。外部スクリプト対応時に必要 | 対象外 |
| S7 | スレッド非対応が「静かな」データ競合 | 例外なしでフレーム破壊 | P1 |
| S8 | 例外経路で `_busy` が戻らない可能性 | 以後毎回フレーム確保（メモリ増・速度低下） | P2 |
| S9 | アンマネージドメモリがファイナライザ任せ | MOD 再読み込みで解放が遅れる | P2 |
| S10 | コンパイル時のリソース上限が無い | 巨大スクリプトで OOM | P2 |
| S11 | VM のメモリ破壊を検出する手段が無い | コンパイラのバグ = 原因不明のネイティブクラッシュ | P2 |
| S12 | 上限機構のテスト・fuzz が無い | 回帰に気づけない | P2 |
| S13 | IL2CPP メソッドポインタ経路の安全モードが無い | ABI 不一致で例外なしクラッシュ | P3 |
| S14 | 静的 API の実行時例外に行番号が無い | デバッグ効率 | P3 |

---

## 4. 提案

### P0-1. `Walk` の非再帰化 + 式の深さ上限（ランタイムコスト 0）

**変更点**

1. `src/SlimCs/AstWalk.g.cs` の `Walk` を明示スタックに変更する。
   `tests/SlimCs.Tests/AstWalkTests.cs` の generator も同じ形に更新する（`UPDATE_AST_WALK=1` で再生成）。
   - 訪問順（pre-order / フィールド順）を保つため、子は逆順に push する。
   - `Stack<object>` の確保はコンパイル時のみ。必要なら `List<object>` + index で再利用。
2. パース直後に **反復** で AST 最大深さを測り、`MaxExpressionDepth`（既定 512、`SlimScript` で設定可）を
   超えたら `SlimCsException`（位置付き）を投げる。
   - 対象: 左深い `BinaryExpr`、`MemberExpr` 連鎖、`IndexExpr` 連鎖、`CallExpr` の receiver 連鎖、
     `UnaryExpr` 連鎖、ラムダの入れ子。
   - これで `Bind` / `Emit` の再帰も上限内に収まる。
3. 回帰テスト: 深い式・深いメンバー連鎖・深い添字・深いラムダ（境界値の前後）。

**コスト**: ランタイム 0。コンパイル時 +1 パス（O(n)）とスタック確保のみ。

**備考**: `MaxNesting`（既定 64）はパーサの入れ子用で、二項演算子・メンバー連鎖はパーサでは
再帰しない（ループで解析する）ため防げない。深さ上限は別ノブにする。

---

### P0-2. 静的 API の安全な既定

**変更点**

1. `SlimScript.Limits`（`MaxSteps` / `MaxDepth` / `MaxNesting` / `MaxExpressionDepth`）を追加し、
   static オーバーロード（`Run(string, in Limits)` など）を用意する。
2. `SlimScript.Run` / `Evaluate` の**既定だけ** `MaxSteps = 10_000_000`、`MaxDepth = 1000` にする。
   `Compile` / `CompileAction` は `MaxSteps = 0` のまま（ベンチ・ゲームのループに `Step` 命令を足さない）。
3. 静的 API でも `Source` / `PosMap` を `ScriptProgram` に渡し、実行時例外を位置付き
   `SlimCsException` にする（`ScriptProgram.Failed` の `Engine == null` 分岐を廃止）。

**コスト**: 制限 ON のときだけループあたり 2 int（`Op.Ext Step`）。OFF は現状と同一。
例外のラップは例外経路のみ。

**注意**: `MaxSteps` は 1 回の run あたりで、ホスト → ラムダ呼び出しごとにリセットされる
（`Lambda.cs:178`）。総予算が必要なら別カウンタを追加する。

---

### P0-3. readonly フィールド代入の禁止（バグ修正）

**変更点**: `Bind(AssignExpr)` / `StoreToMember` で `FieldInfo.IsInitOnly` を拒否する。
`readonly struct` のフィールド、static readonly も対象。C# 準拠。

**根拠**: 現状 `IsInitOnly` は `NeedsWriteBack`（`CompilerInterop.cs:1139`）でしか参照されていない。
`DateTime._dateData = 0` が通り、`Year` が 1 になることを確認。

**コスト**: バインド時のみ。

---

### P3-1（任意）. 非公開メンバーをポリシー化

**位置づけ**: 信頼済みコードでは private アクセスは仕様なので必須ではない。
typo（`_size` のつもりが `size` 等）をコンパイル時に落としたい場合の任意機能。

**変更点**: `SlimScript.AllowNonPublicMembers`（既定 `true` = 現状互換）を追加。
`false` のとき `BindingFlags.Public` のみで解決する。適用箇所:
`CompilerInterop.cs:278`、`CompilerInterop.cs:702`、`NativeEnum.cs:31`。

**根拠**: 現状は「a script is the host's own code」として private を含めて解決している
（`CompilerInterop.cs:277`）。`List<int>._size = 5` で `Count == 5` になることを確認。

---

### P1-2（対象外）. サンドボックス — 将来、外部スクリプトを動かす場合のみ

**位置づけ**: スクリプトは信頼済み（前提 0）なので今回は実装しない。
MOD / ユーザー生成スクリプトを動かす要件が出た時点で、下記をそのまま設計に使う。

**変更点**

- `SlimScript.Policy` を追加:
  - `Func<Type, bool>? AllowType`
  - `Func<MemberInfo, bool>? AllowMember`
  - 既定の拒否リスト（下記）
- フック箇所:
  - 型名解決: `CompilerInterop.FindType`（`CompilerInterop.cs:69`）
  - メンバー解決: `AllMethods` / `FindField` / `FindProperty`
  - 引数・戻り型: `Compiler.IsSupported`（`Compiler.cs:280`）
- 既定拒否:
  - 型: `System.Type` / `Assembly` / `MemberInfo` / `Module` / `Delegate` / `IntPtr` / `GCHandle` / `SafeHandle`
  - 名前空間: `System.IO` / `System.Diagnostics` / `System.Reflection` / `System.Threading` /
    `System.Net` / `System.Security` / `System.Runtime.InteropServices`
  - 型: `System.Environment` / `System.Activator` / `System.GC`

**根拠**: `FindType` は public 型なら何でも解決する（`CompilerInterop.cs:83`）。BCL はすべて public なので、
`File` / `Process` / `Environment.Exit` / `Assembly.Load` がコンパイル可能。
`1.GetType().Assembly` で `Type` 経由の脱出も確認。

**限界**: ホストが `SetGlobal<object>` で渡した値からは `GetType()` で抜けられる。
そのため「危険な戻り型の遮断」が本体。完全な分離が必要ならプロセス分離を推奨
（.NET の AppDomain は非推奨）。

**コスト**: コンパイル時のみ（型解決はキャッシュ可能）。

---

### P1-3. スレッド親和性の検出

**変更点**: `ScriptProgram.Rent()` で `Environment.CurrentManagedThreadId` を記録し、違えば
`InvalidOperationException`。`#if DEBUG` または `SlimScript.CheckThreadAffinity`（既定 Debug のみ）。
ホットパスは int 比較 1 回。

**代替**: `Interlocked.CompareExchange` で競合時のみ新フレーム（安全だが割り当てが増える）。

**根拠**: `_busy` は `bool`（`ScriptProgram.cs:143`）。同一 delegate の同時呼び出しは
例外なしでフレームを壊す（`PLAN.md` にも「非サポート」とだけ記載）。

---

### P2-1. 例外経路のフレーム返却

**変更点**

- `Fn.Invoke` / `Ac.Invoke` の `Prepare` を try 内へ移す。
- `BoxResult` / `Return` を catch 側で確実に返す（ホットパスは try の外に置く現設計を維持）。
- `Frame` ctor が途中で失敗したら確保済みブロックを `FreeHGlobal` する。

**根拠**: `try` が `Vm.Exec` のみ（`SlimScript.cs:152-157`）。`Prepare`（`LoadGlobals`）や
`BoxResult`、`Failed` 自身が投げると `_busy` が立ったままになり、以後毎回新 Frame を確保する。

---

### P2-2. `Dispose` とコンパイル時上限

**変更点**

- `ScriptProgram.Dispose()`（`_codePtr` の解放 + `GC.SuppressFinalize`）。Frame も同様。
- `MaxSourceLength` / `MaxCodeBytes` / `MaxFrameBytes`（例: 1 MB / 64 MB / 1 MB）を追加し、
  超えたら `SlimCsException`。

**根拠**: アンマネージドメモリはファイナライザ任せ（`ScriptProgram.cs:215`、`ScriptProgram.cs:38`）。
MOD の再読み込みで解放時期を制御したい。巨大スクリプトは OOM まで走る。

---

### P2-3. デバッグ時のメモリ検証

**変更点**

- DEBUG ではフレーム末尾に 16 バイトのカナリアを置き、実行後に検証する。
- `SlimScript.Validate` で全命令のオペランド範囲を検証する低速モード（テスト専用）。

**根拠**: VM は IL2CPP の null / 配列境界チェックを切っている（`ScriptProgram.cs:132-133`）。
コンパイラのオフセット計算バグはネイティブヒープ破壊になり、原因不明のクラッシュになる。

---

### P2-4. fuzz + 回帰テスト

- `MaxSteps` / `MaxDepth` / `MaxNesting` / `MaxExpressionDepth` のテストを追加（現状 0 件）。
- ランダム入力（文字列・トークン列）で「`SlimCsException` 以外を投げない・クラッシュしない」ことを確認。
  今回の S1 はこの類のテストで検出できる。
- `dotnet build SlimCs.slnx` を CI に追加する（現状 REPL のビルドエラーで失敗する。付録 A）。

---

### P3. 診断・IL2CPP

- `SlimCsException` に該当行 + キャレットを付ける（`Failed` は位置を持っているので表示だけ）。
- `SlimBindings.SafeMode`（`UseIl2CppMethodPointers=false` / `UseDelegateInvokers=true` /
  `UseStructEnumerators=false`）を追加。デバッグビルドや、ポインタ経路を疑うときに使う。
- 起動時に `SlimBindings.MissingAotHints` を検査する（メソッドポインタの ABI 不一致は
  例外なしクラッシュになるため。`PtrInvokers.Probe` の試し呼びで一部は検出済み）。

---

## 5. 実装順（推奨・信頼済みコード前提）

1. **P0-1**（Walk 非再帰 + 深さ上限）— 単独で「アプリ即死」を消せる。テスト追加。
2. **P0-3**（readonly フィールド）— 小さく、既存コードへの影響が読みやすい。
3. **P0-2**（静的 API の既定）— `Run` の無限ループと行番号を同時に解決。
4. **P1-3**（スレッド親和性の検出）— Debug のみ、誤用の早期発見。
5. **P2 以降**（例外経路の返却、Dispose、上限、カナリア、fuzz、SafeMode）。
6. **P3-1**（非公開メンバーのポリシー化）— 必要になったら。既定は現状互換。
7. ~~P1-2（サンドボックス）~~ — 信頼済みコードのため対象外。外部スクリプト対応時に再検討。

P0 はすべて「コンパイル時のみ」「制限 ON のときだけ」のコストで、ベンチの数値には影響しない見込み。
実装後は `bench/SlimCs.Benchmarks -- quick` と `unity/run-perf.ps1` で確認する。

---

## 6. 未検証・注意

- スタックの深さ上限（500 項で落ちる）は CoreCLR の 1 MB スタックでの実測。IL2CPP / モバイルでは
  スタックサイズが異なるため、`MaxExpressionDepth` は余裕を持たせる。
- S6 の「コンパイル可能」は型解決の確認であり、危険なメソッドは実行していない。信頼済みコードの
  前提では対応不要（将来の外部スクリプト対応時の資料として残す）。
- `MaxSteps` はループのみを数える。再帰は `MaxDepth` で止める。両方 0 / 未設定の組み合わせに注意。
- `Prof` の配列は 1024 固定（`Prof.cs:11-13`）。命令番号が増えた場合の範囲チェックは別途。

---

## 付録 A. 既存の不具合（今回の調査で判明）

**`SlimCs.slnx` がビルドできない**

```
src/SlimCs.Repl/Program.cs(6,19): error CS0120:
静的でないフィールド、メソッド、またはプロパティ 'SlimScript.Parse(string)' で、
オブジェクト参照が必要です
```

`SlimScript.Parse` はインスタンスメソッドだが、REPL が静的呼び出しをしている。
`PLAN.md:21` も `SlimScript.Parse(src)`（静的）と記載しており、API 表記と実装がずれている。
修正は「静的 `Parse` を追加」または「REPL を `new SlimScript().Parse(...)` に変更」のどちらか。

---

## 付録 B. 関連ファイル

| ファイル | 内容 |
|---|---|
| `src/SlimCs/AstWalk.g.cs` | S1 の `Walk`（generator: `tests/SlimCs.Tests/AstWalkTests.cs`） |
| `src/SlimCs/Compiler.cs` | `Compile3`（上限の受け渡し）、`Bind`、`Step` |
| `src/SlimCs/CompilerInterop.cs` | 型・メンバー解決（S5, S6）、readonly 判定（S4） |
| `src/SlimCs/ScriptProgram.cs` | フレーム、`Rent`、`Failed`、`Dispose`（S7〜S9） |
| `src/SlimCs/SlimScript.cs` | 公開 API、`MaxSteps` / `MaxDepth` / `MaxNesting`（S3） |
| `src/SlimCs/Lambda.cs` | 再帰の深さ制限（S7） |
| `src/SlimCs/Vm.g.cs` | 命令実装・明示チェック（S11） |
| `docs/PERF_NOTES.md` | 性能面の知見（安全対策の速度影響はここへ追記する） |
