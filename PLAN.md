# SlimCs 計画

IL2CPP 上で最速を目指す、C# サブセットのスクリプトインタプリタ。
手法は [YukataScript](https://github.com/Akeit0/YukataScript) を下敷きにし、C# の型システム（`System.Type`）をそのまま使う静的型付け言語とする。

## コンセプト

- **IL2CPP で動く**: Reflection.Emit / 動的コード生成を一切使わない。AOT 安全。
- **文字列を与えて実行、または Delegate を出力** がメイン用途。
- **トップレベル文のみ**: クラス定義・メソッド定義は作らない。上から順に実行する。
- **最終 return は省略可**: 最後の式文の値が戻り値になる（`return` も書ける）。
- **ゼロアロケーション / ゼロボクシング**: 実行時に C# 以上の割り当て・型チェックをしない。
- 比較対象: ネイティブ C#、YukataScript、HybridCLR。

## 公開 API（案）

```csharp
object? r = SlimScript.Run("var a = 1; a + 2");                 // => 3
Func<float, float> f = SlimScript.Compile<float, float>("x", "x * x + 1");
Action<Transform> a = SlimScript.CompileAction<Transform>("t", "t.position += Vector3.up;");
```

- `Func<T1..Tn, TR>` / `Action<T1..Tn>` の **固定オーバーロード**（n ≤ 8 程度）で提供する。
  任意デリゲート型の `Compile<TDelegate>` は IL2CPP で AOT インスタンス化が保証できないため作らない。
- 中身はコンパイル済みプログラムのジェネリックインスタンスメソッドへのデリゲート。
  型引数は呼び出し側で静的に決まるので IL2CPP が実体を生成する。
- 引数はフレームのスロットへ直接書き込む（ボクシングなし）。
- スレッドセーフ: フレームは呼び出しごとにプールから取得する。

## プロジェクト構成

| パス | 内容 | TFM |
|---|---|---|
| `src/SlimCs` | ランタイム（Lexer / Parser / 型検査 / コンパイラ / VM） | netstandard2.1（Unity 互換, C# 9, unsafe） |
| `src/SlimCs.Repl` | 簡易コンソール兼 REPL。`slimcs file.scs` でファイル実行、引数なしで REPL | net10.0 |
| `tests/SlimCs.Tests` | xUnit テスト | net10.0 |
| `bench/SlimCs.Benchmarks` | BenchmarkDotNet。ネイティブ C# をベースラインに比較 | net10.0 |

## アーキテクチャ

```
source string
  → Lexer (Span ベース, 割り当て最小)
  → Parser (再帰下降 + Pratt) → AST
  → Binder (名前解決・型付け・オーバーロード解決, System.Type ベース)
  → Compiler (レジスタ割り当て・型特化命令選択・superinstruction 化)
  → Program (命令列 + 定数 + フレームレイアウト)
  → VM (switch ディスパッチ)
```

### 値の表現（フレーム）

YukataScript は変数ごとに `Variable<T>` ヒープオブジェクトを持つが、間接参照とキャッシュミスが多い。
SlimCs は **連続フレーム** にする。

- **unmanaged スロット**: `ulong` 単位の領域。`int/float/double/bool/enum` と unmanaged 構造体（`Vector3` 等）をインライン配置。
- **managed スロット**: `object[]`。参照型と、参照を含む構造体（`StrongBox<T>` 等で保持）。
- 各ローカル・一時値の配置はコンパイル時に確定。実行時の型チェックなし。

### 命令とディスパッチ

- **レジスタ型バイトコード**。オペランドはスロット番号（`ushort`）や即値。
- 主要命令は **1 メソッド内の巨大 `switch`**（IL2CPP で C++ ジャンプテーブルになる）。
- **型特化命令**: `AddI32`, `AddF32`, `LtI32` … オペランド形も特化（`r,r,r` / `r,r,imm`）。
- **superinstruction**: `IncI32`, `LtI32_JmpIfFalse`, `AddI32_Imm` など頻出パターンを融合。
- **C# 呼び出しのみ calli**: 生成ラッパーを `delegate*<…>` で呼ぶ。
  `Action`/`Func` デリゲート・インターフェース呼び出し・ジェネリック仮想メソッドはホットパスで使わない。

### C# 相互運用（ラッパー）

- YukataScript 同様、メソッド・プロパティ・演算子ごとに静的ラッパーを生成し、フレームから直接読み書きする。
  ```csharp
  static void Vector3_op_Addition(ref Frame f, ushort* o)
      => f.Ref<Vector3>(o[0]) = f.Ref<Vector3>(o[1]) + f.Ref<Vector3>(o[2]);
  ```
- 生成手段: Roslyn Source Generator（Unity でも使える）またはエディタ拡張。登録対象の型をホストが指定する。
- 未登録のメソッドは `MethodInfo.Invoke` にフォールバック（遅い・ボクシングあり、警告を出す）。
- ジェネリクスは登録された具体型のみ。

### IL2CPP 向け最適化

- `[Il2CppSetOption(Option.NullChecks / ArrayBoundsChecks, false)]` を VM ホットパスに付与（属性は自前定義で可）。
- ポインタ / `Unsafe` アクセスで境界チェックを回避。
- ホットパスのクラスは `sealed`、共有ジェネリクス（参照型の型引数）を避ける。
- `foreach` は配列・`List<T>`・範囲をインデックスループに落とす。

## 言語サブセット

### Phase 1 で対応
- リテラル: `int long float double bool string char null`
- `var` / 型指定のローカル変数宣言、代入、複合代入、`++ --`
- 算術・比較・論理・ビット演算、三項演算子
- `if / else`, `while`, `for`, `break`, `continue`, `return`
- 最後の式文を戻り値に
- 外部引数（Compile 時の引数名）

### Phase 2
- C# の型・メソッド・プロパティ・フィールド・演算子呼び出し（ラッパー経由）
- `new`（構造体・クラス）、配列、インデクサ
- `using` による名前空間インポート
- `foreach`（配列 / List / 範囲は特化）
- キャスト、`is` / `as`、暗黙の数値変換
- 拡張メソッド

### 後回し
- ラムダ式（C# へのデリゲート渡し）
- `async/await`・コルーチン（中断と再開）
- 文字列補間、`switch` 文 / 式、`out var`、タプル

### 作らない
- クラス・構造体・メソッド定義

## マイルストーン

## 進捗

- [x] M1: Lexer / Parser / 1 パス Binder+Compiler / switch VM（`tools/gen_vm.py` で `Op.g.cs`・`Vm.g.cs` を生成）。int/long/float/double/bool/char/string、制御構文、86 テスト。
- [x] 他エンジン比較（IL2CPP / Win64, Unity 6000.3, 中央値 ms, N=1M）: `unity/SlimCs.Unity/Assets/Tests/Engines.cs`

  | | Native | **SlimCs** | YukataScript | xLua (Lua 5.3) | Lua-CSharp | Jint |
  |---|---|---|---|---|---|---|
  | Loop | 0.16 | **2.4** | 16.0 | 5.2 | 59 | 97 |
  | Fib | 0.20 | **3.7** | 17.8 | 5.4 | 53 | 272 |
  | Float | 0.80 | **4.1** | 27.7 | 8.6 | 76 | 263 |
  | Call (1M 回の C#→script 呼び出し) | 1.3 | **6.3** | 15.6 | 78.8 | 577 | 619 |

  - 注: Lua/JS は int32 がないため Fib はオーバーフロー挙動が異なる。YS は `&` が 0 を返す・double 複合式で NRE のため `% 8`・一時変数で回避。
  - YS は Unity 6000.3 の IL2CPP が関数ポインタ配列フィールドで落ちるためパッチ（`ThirdParty/YukataScript/PATCHES.md`）。
  - 追加: PuerTS(QuickJS, IL2CPP backend) Loop 50 / Fib 61 / Float 67 / Call 69。Call のみ: DynamicExpresso 293、Expression(interpret) 242。
  - Call 高速化: フレームをプログラムごとに固定（Interlocked 廃止、再入時のみ新フレーム）、コード/フレームをアンマネージドメモリへ、VM から文字列リテラル排除。**マルチスレッド同時呼び出しは非サポート**。
  - 未対応: HybridCLR, Okojo(.NET 10 専用)。
- [~] M4: C# 相互運用。構造体インライン配置（バイトオフセット、フィールドは直接オペランド）、メンバー/呼び出し/new/演算子/using/enum、
  3 方式: Source Generator ラッパー（`CallW`）/ reflection+CreateDelegate（`CallD`）/ リフレクション（`CallR`）。IL2CPP Vector3: 生成 2.6x、Delegate 55x、YS 11x（対ネイティブ）。
- [x] M5 の基盤: Unity 6000.3 プロジェクト（SlimCs.dll を Plugins で参照）、RuntimeUnitTestToolkit / Performance Testing の 2 系統、差分ビルド、C++ 抽出、history.csv。
- [x] M3 の一部: `Compile<…>` / `CompileAction<…>`（引数 4 個まで）、`Interlocked` による 1 フレームキャッシュ、実行時割り当てゼロ。
- [x] M2: ベンチ基盤とディスパッチ方式の確定。
  - .NET: BenchmarkDotNet。IL2CPP: `unity/run-perf.ps1`（前回ビルドと ABBA 交互計測、差分ビルド、`Vm_Exec.cpp` 抽出、history.csv）。
  - 最適化: 定数スロット、即値命令、ループ回転 + `IncJ{Lt,Le}I32[Imm]`、`Mov; Mov → Mov2`。
  - **方式確定: switch ディスパッチ**。calli direct-threaded（`SlimCs.Experimental.CalliVm`）は IL2CPP で Loop 1.6x / Float 1.5x / Fib 1.08x 遅く、.NET でも 1.3〜2.3x 遅い。
  - IL2CPP ネイティブ比（最終）: Loop 13x / Fib 18x / Float 5.7x / Delegate 呼び出し 15x。
- [x] 他エンジン比較（IL2CPP / Win64, Unity 6000.3, 中央値 ms, N=1M）: `unity/SlimCs.Unity/Assets/Tests/Engines.cs`

  | | Native | **SlimCs** | YukataScript | xLua (Lua 5.3) | Lua-CSharp | Jint |
  |---|---|---|---|---|---|---|
  | Loop | 0.16 | **2.4** | 16.0 | 5.2 | 59 | 97 |
  | Fib | 0.20 | **3.7** | 17.8 | 5.4 | 53 | 272 |
  | Float | 0.80 | **4.1** | 27.7 | 8.6 | 76 | 263 |
  | Call (1M 回の C#→script 呼び出し) | 1.3 | **6.3** | 15.6 | 78.8 | 577 | 619 |

  - 注: Lua/JS は int32 がないため Fib はオーバーフロー挙動が異なる。YS は `&` が 0 を返す・double 複合式で NRE のため `% 8`・一時変数で回避。
  - YS は Unity 6000.3 の IL2CPP が関数ポインタ配列フィールドで落ちるためパッチ（`ThirdParty/YukataScript/PATCHES.md`）。
  - 追加: PuerTS(QuickJS, IL2CPP backend) Loop 50 / Fib 61 / Float 67 / Call 69。Call のみ: DynamicExpresso 293、Expression(interpret) 242。
  - Call 高速化: フレームをプログラムごとに固定（Interlocked 廃止、再入時のみ新フレーム）、コード/フレームをアンマネージドメモリへ、VM から文字列リテラル排除。**マルチスレッド同時呼び出しは非サポート**。
  - 未対応: HybridCLR, Okojo(.NET 10 専用)。
- [x] M5 の基盤: Unity 6000.3 プロジェクト（SlimCs.dll を Plugins で参照）、RuntimeUnitTestToolkit / Performance Testing の 2 系統、差分ビルド、C++ 抽出、history.csv。
- [x] M3 の一部: `Compile<…>` / `CompileAction<…>`（引数 4 個まで）、`Interlocked` による 1 フレームキャッシュ、実行時割り当てゼロ。
- [~] M2: Loop / Fib / Float / Call のベンチ（.NET: BenchmarkDotNet、IL2CPP: `unity/run-perf.ps1` で前回ビルドと ABBA 交互計測）。
  - ループ回転 + `IncJLtI32` 系 superinstruction で IL2CPP Loop -27%。IL2CPP ネイティブ比: Loop 14.5x / Fib 18.8x / Float 5.7x / Call 13x。
  - 生成 C++ は switch → ジャンプテーブル、境界・null チェックなしを確認済み（`unity/results/Vm_Exec.cpp`）。calli threaded との比較は未着手。
- 実装メモ: 値型リテラルはフレーム生成時に初期化される読み取り専用スロットに置く（2 パスコンパイルで確定）。

1. **M1 最小 VM**: int/float/bool、算術、if/while/for、最終式の値。
   REPL で動く。xUnit で式・制御構文を網羅。
2. **M2 ベンチ基盤**: 数値ループ / `fib` 相当（反復版）/ 浮動小数演算で
   ネイティブ C# と比較。ディスパッチ方式（switch / calli threaded / 型特化 AST）のマイクロベンチ比較を行い方式を確定。
3. **M3 Delegate 出力**: `Compile<…>` / `CompileAction<…>`、フレームプール。
4. **M4 C# 相互運用**: ラッパー生成（Source Generator）、`Vector3` 等の演算、メソッド呼び出し、`new`。
5. **M5 Unity / IL2CPP 検証**: Unity サンプルプロジェクトを追加し、IL2CPP ビルドで計測。
   生成 C++（`Library/Bee/artifacts/.../il2cppOutput/`）を確認してホットパスを調整。YukataScript / HybridCLR と比較。
6. **M6 言語拡張**: Phase 2 の残り、foreach 特化、拡張メソッド。

## 計測方針

### 比較対象

前提: **iOS など JIT が一切禁止された環境**。JIT・実行時コード生成に依存するエンジンは比較対象外。

| 対象 | 種別 | .NET ベンチ | IL2CPP 実機 |
|---|---|---|---|
| ネイティブ C# | 上限の目安（ベースライン） | ○ | ○ |
| YukataScript | C# 製・静的型付け | ○ | ○ |
| HybridCLR | IL2CPP 内蔵の IL インタプリタ（C++） | – | ○ |
| Lua-CSharp | C# 製 Lua VM | ○ | ○ |
| xLua（**素の Lua 5.3/5.4**） | ネイティブ Lua インタプリタ | – | ○ |
| PuerTS（**QuickJS バックエンド**） | ネイティブ JS インタプリタ | – | ○ |
| Okojo | C# 製 JS レジスタ VM（.NET 10+ 専用） | ○ | – |
| Jint | C# 製 JS ツリーウォーク | ○ | ○ |
| Expression（`Compile(preferInterpretation: true)`）/ DynamicExpresso | 式のみ（文なし） | ○ | ○ |

除外: LuaJIT、V8（jitless 含む）、YantraJS、Jurassic、Roslyn Scripting、JIT モードの `Expression.Compile()`。

### ワークロード（2 系統）

1. **純粋計算**: 数値ループ、反復 fib、配列操作、浮動小数演算。
2. **C# 相互運用**: `Vector3` 演算、`Transform` 操作相当、C# メソッド大量呼び出し、Delegate 出力の反復呼び出し。SlimCs の主戦場。

DynamicExpresso / Expression は式のみなので、ループは C# 側で回し生成 `Func` を繰り返し呼ぶ形でのみ比較する。

### 計測

- BenchmarkDotNet（.NET / Mono）で日常的に回帰確認。ネイティブ C# を `Baseline = true`。
- `[MemoryDiagnoser]` で実行時の割り当てゼロを確認。
- IL2CPP の数値は Unity 実機ビルドで別途計測（BenchmarkDotNet は IL2CPP 非対応）。
