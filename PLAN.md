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
- フレームはプログラムごとに固定（速度優先）。同一 delegate のマルチスレッド同時呼び出しは非サポート。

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

数値は Windows x64 / Unity 6000.3 IL2CPP（Release, OptimizeSpeed）の中央値。性能の知見は `docs/PERF_NOTES.md`。

- [x] **M1 最小 VM**: Lexer / Parser / 1 パス Binder+Compiler / switch VM（`tools/gen_vm.py` → `Op.g.cs`・`Vm.g.cs`）。int/long/float/double/bool/char/string、制御構文。
- [x] **M2 ベンチ基盤・ディスパッチ方式確定**
  - 日常: `dotnet run -c Release --project bench/SlimCs.Benchmarks -- quick`（約 4 秒）。節目のみ IL2CPP: `./unity/run-perf.ps1`（前回ビルドと ABBA 交互、差分ビルド、`Vm_Exec.cpp` 抽出、history.csv。既定 SlimCs/Native のみ、全エンジンは `-All`）。
  - 最適化: 定数スロット、即値命令、ループ回転 + `IncJ{Lt,Le}I32[Imm]`、`Mov2`/`Mov4x2`。
  - **switch ディスパッチで確定**（calli direct-threaded は IL2CPP で 1.08〜1.6x 遅い。実験コードは削除済み）。
- [x] **M3 Delegate 出力**: `Compile<…>` / `CompileAction<…>`（引数 4 個まで）。delegate は非ジェネリックメソッドに bind（CoreCLR の instantiating stub 回避）。
  - フレームはプログラムごとに 1 個固定（Interlocked 廃止、再入時のみ新フレーム）、コード/フレームはアンマネージドメモリ。**同一 delegate のマルチスレッド同時呼び出しは非サポート**。
- [~] **M4 C# 相互運用**
  - 値オペランドはフレーム先頭からのバイトオフセット。アンマネージド構造体はフレームにインライン配置し、フィールドは `addr + offset` の直接オペランド（bool/char フィールドは `LdU8/StU8/LdU16/StU16`）。4 バイト値は 4 バイト幅で移動、構造体は正確なサイズでコピー。
  - 言語: `using`、`a.b`、`a.M(x)`、`T.M(x)`、`new T(...)`、ユーザー定義演算子、enum、型名による宣言、参照型の `==`（参照比較）。delegate 引数/戻り値の型の名前空間は自動 using。
  - 呼び出し方式（上から優先）:
    1. **Source Generator ラッパー**（`src/SlimCs.Generator`、`[assembly: SlimCsExport(typeof(T))]` → `SlimCs.Generated.SlimCsBindings.Register()`、VM `CallW`）。構造体の正確なレイアウトも登録。
    2. **IL2CPP メソッドポインタ**（`SlimBindings.UseIl2CppMethodPointers`、IL2CPP player のみ）。native `MethodInfo::methodPointer` を `delegate* unmanaged[Cdecl]` で直接呼ぶ。コード生成不要・ctor 対応。速度には `AotHint.PSF2<...>()` 等で Invoker のインスタンス化をプレイヤーに含める必要あり。
    3. **reflection + CreateDelegate**（`CallD`、`AotHint.SF2<...>()` で高速化）。ctor 非対応。
    4. **リフレクション**（`CallR`、ボクシングあり）。
  - IL2CPP Vector3 演算 100k 回: Native 0.29 / **生成 0.78** / **メソッドポインタ 1.66** / delegate+ヒント 2.4 / YukataScript 3.3 / delegate（ヒントなし）15.6 ms。`new Vector3` ループ: Native 0.29 / 生成 0.56 / メソッドポインタ 1.12 ms。
  - 未着手: DLC 型の扱い（同サイズのダミー構造体で Invoker を汎用化する案、ARM64 の HFA 要検証）、AotHint の自動生成、ref/out 引数、インデクサ、配列、拡張メソッド、ジェネリックメソッド、foreach。
- [x] **M5 の基盤**: Unity 6000.3 プロジェクト（SlimCs.dll / SlimCs.Generator.dll を Plugins に配置）、RuntimeUnitTestToolkit / Performance Testing の 2 系統。
- [x] **他エンジン比較**（`unity/SlimCs.Unity/Assets/Tests/Engines.cs`、N=1M、ms）

  | | Native | **SlimCs** | YukataScript | xLua (Lua 5.3) | PuerTS (QuickJS) | Lua-CSharp | Jint |
  |---|---|---|---|---|---|---|---|
  | Loop | 0.16 | **2.4** | 16.0 | 4.7 | 50 | 60 | 99 |
  | Fib | 0.20 | **3.4** | 16.4 | 5.0 | 61 | 52 | 271 |
  | Float | 0.79 | **4.0** | 25.0 | 7.9 | 67 | 74 | 263 |
  | Call（C#→script 1M 回） | 1.0〜1.3 | **6.3** | 14.7 | 78.8 | 69 | 577 | 619 |

  - Call のみ: DynamicExpresso 293、Expression(interpret) 242。
  - 注: Lua/JS は int32 がないため Fib の挙動が異なる。YS は `&` が 0 を返す・double 複合式で NRE のため `% 8`・一時変数で回避。
  - サードパーティのパッチ: YukataScript（関数ポインタ配列フィールドで IL2CPP 6000.3 が落ちる、旧 UnityEngine 向け生成ラッパーの欠落メンバー）→ `ThirdParty/YukataScript/PATCHES.md`。PuerTS はビルド前に il2cpp グルーを自動生成。
  - 未対応: HybridCLR（IL2CPP を差し替えるため別プロジェクトが必要）、Okojo（.NET 10 専用）。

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
