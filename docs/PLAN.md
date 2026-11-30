# SlimCs 計画（初期の設計メモ）

> 開発の初期に書いた計画です。API・数字・比較対象は当時のもので、今の仕様は [README](../README.md) と [USAGE.md](USAGE.md)、[LANGUAGE.md](LANGUAGE.md) を見てください。

IL2CPP 上で最速を目指す、C# サブセットのスクリプトインタプリタ。
C# の型システム（`System.Type`）をそのまま使う静的型付け言語とする。

## コンセプト

- **IL2CPP で動く**: Reflection.Emit / 動的コード生成を一切使わない。AOT 安全。
- **文字列を与えて実行、または Delegate を出力** がメイン用途。
- **トップレベル文から実行**: 上から順に実行する。クラス・struct・enum・関数は、どこに書いても使える（宣言はスクリプトのものとして扱い、ホストの型にはならない）。
- **最終 return は省略可**: 最後の式文の値が戻り値になる（`return` も書ける）。
- **ゼロアロケーション / ゼロボクシング**: 実行時に C# 以上の割り当て・型チェックをしない。
- 比較対象: ネイティブ C#、YukataScript、xLua、PuerTS ほか（「計測方針」参照）。

## 公開 API

```csharp
object? r = SlimScript.Run("var a = 1; a + 2");                    // => 3（Run は結果をボクシング）
Func<float, float> f = SlimScript.Compile<float, float>("x", "x * x + 1");
Action<Transform> a = SlimScript.CompileAction<Transform>("t", "t.position += Vector3.up;");
ScriptProgram p = SlimScript.Parse(src); p.Disassemble();           // デバッグ用

// 複数ソースを 1 本のスクリプトに（Add の時点で字句解析するので、バッファはすぐ使い回せる。ソースの文字列は保持しない）
var engine = new SlimScript();
ScriptProgram q = engine.Begin()
    .Add("Enemy.cs", buf.AsSpan(0, n))                              // ReadOnlySpan<char>
    .Add("Main.cs", new StreamReader(path))                         // TextReader
    .AddFile("Scripts/Util.cs")                                     // ファイル（UTF-8 / BOM で UTF-16・32。ArrayPool 経由で読む）
    .AddDirectory("Scripts/Game", "*.cs")                           // 下の *.cs を相対パスの順に（エラーの名前も相対パス）
    .Build();                                                       // エラーは SlimCsException.File / Line / Column

// C# 相互運用の登録（起動時に 1 回、コンパイルより前。スレッドセーフではない）
[assembly: SlimCs.SlimCsExport(typeof(UnityEngine.Vector3))]      // Source Generator がラッパーを生成
SlimCs.Generated.SlimCsBindings.Register();
#if ENABLE_IL2CPP && !UNITY_EDITOR
// SlimBindings.UseIl2CppMethodPointers: IL2CPP 上では既定で true (SlimBindings.IsIl2Cpp で自動判定)
SlimBindings.MissingAotHint = h => Debug.LogWarning(h);            // 遅い経路に落ちた呼び出しの修正用ヒント
#endif
```

- `Func<T1..T4, TR>` / `Action<T1..T4>` の **固定オーバーロード**（任意デリゲート型の `Compile<TDelegate>` は AOT インスタンス化を保証できないので作らない）。
- delegate は非ジェネリックメソッド（`Fn<T1,TR>.Invoke` 等）に bind する。ジェネリックメソッドへの delegate は CoreCLR で instantiating stub を経由して遅い。
- 引数は `Unsafe.Write` でフレームへ直接書き込む（ボクシングなし）。delegate 引数/戻り値の型の名前空間は自動で using される。
- フレームはプログラムごとに 1 個固定（速度優先）。再入時のみ新フレーム。**同一 delegate のマルチスレッド同時呼び出しは非サポート**。
- `SlimScript` のインスタンス（Parse / Begin / SetGlobal）はスレッドセーフではない（名前の表・グローバルを共有する）。static の Run / Compile は何も共有しない。

## プロジェクト構成

| パス | 内容 | TFM |
|---|---|---|
| `src/SlimCs` | ランタイム（Lexer / Parser / Binder+Compiler / VM / Interop） | netstandard2.1（Unity 互換, C# 9, unsafe） |
| `src/SlimCs.Generator` | Source Generator（ラッパー + 構造体レイアウト） | netstandard2.0, Microsoft.CodeAnalysis 3.8（Unity では RoslynAnalyzer ラベル） |
| `src/SlimCs.Repl` | REPL / `slimcs file.cs` / `slimcs --dis file.cs`（バイトコード表示） | net10.0 |
| `tests/SlimCs.Tests` | xUnit テスト | net10.0 |
| `bench/SlimCs.Benchmarks` | BenchmarkDotNet + `quick`（Stopwatch, 数秒） | net10.0 |
| `unity/SlimCs.Unity` | IL2CPP 計測用 Unity 6000.3 プロジェクト（他エンジン同梱） | – |
| `unity/run-perf.ps1` | IL2CPP 計測（前回ビルドと ABBA 交互、差分ビルド、C++ 抽出、history.csv） | – |
| `tools/gen_vm.py` ほか | VM 命令 / Invoker 群のコード生成 | – |
| `docs/PERF_NOTES.md` | 性能の知見 | – |

## アーキテクチャ

```
source string
  → Lexer（トークン列）
  → Parser（再帰下降 + 優先順位法）→ AST
  → Compiler（1 パスで型付け・名前/オーバーロード解決・スロット割り当て・型特化命令選択・peephole）
      ※ 2 パス: 1 回目で定数を集め、2 回目に定数スロットを確保して出力
  → ScriptProgram（命令列 int* + 定数初期値 + フレームサイズ、アンマネージドメモリ）
  → Vm.Exec（1 メソッドの巨大 switch）
```

### 値の表現（フレーム）

YukataScript は変数ごとに `Variable<T>` ヒープオブジェクトを持つ。SlimCs は **連続フレーム**。

- **値領域** `byte*`（アンマネージドメモリ）: 先頭が結果領域、続いて読み取り専用の定数スロット、ローカル、一時値。
  - オペランドは **バイトオフセット**（`*(T*)(s + off)`）。スロットは 8 バイト境界。
  - プリミティブは 8 バイトスロット（int/float/bool/char/enum32 は 4 バイト幅で読み書き、bool/char は int に拡張）。
  - **アンマネージド構造体はインライン配置**（`Vector3` = 12 バイト → 16 バイト領域）。フィールドは `ローカル addr + offset` の普通のオペランド（`v.x * 2` は 1 命令）。bool/char フィールドのみ `LdU8/StU8/LdU16/StU16`。
  - コピー/ゼロ埋めは正確なサイズ（構造体内構造体の隣を壊さない）。
- **参照領域** `object?[]`: 参照型（string、クラス、配列…）。参照を含む構造体は未対応。
- 配置はすべてコンパイル時に確定。実行時の型チェックなし。

### 命令とディスパッチ

- レジスタ型バイトコード（`int[]`）。`tools/gen_vm.py` が `Op.g.cs` / `Vm.g.cs` を生成。
- **switch ディスパッチで確定**（IL2CPP で C++ ジャンプテーブル。calli threaded は 1.08〜1.6x 遅かった）。
- 型特化命令（`AddI32`, `MulF64`…）、即値オペランド版（`AddI32Imm`, `AndI32Imm`…）、比較 + ジャンプ融合（`JLtI32[Imm]`…）。
- superinstruction / peephole: ループ回転 + `IncJ{Lt,Le}I32[Imm]`、`Mov2` / `Mov4x2`。
- VM ホットパスに `[Il2CppSetOption(NullChecks/ArrayBoundsChecks, false)]`、文字列リテラルは別メソッドへ（IL2CPP の初期化チェック回避）。

### C# 相互運用

コンパイル時に `System.Type` で名前・メンバー・オーバーロード・ユーザー定義演算子を解決し、呼び出し方式を選ぶ（上から優先）。
すべて同じオペランド配置 `[result?][receiver?][args...]`（値はバイトオフセット、参照は refs 添字、構造体 receiver はアドレス渡し）。

| VM 命令 | 方式 | 特徴 |
|---|---|---|
| `CallW lo hi n ops` | **Source Generator ラッパー** `static void W(byte* s, object?[] r, int* o)` | 最速（呼び先がインライン化される）。型ごとにコード生成が必要 |
| `CallD inv n ops` | **IL2CPP メソッドポインタ**（`MethodInfo::methodPointer` を `delegate* unmanaged[Cdecl]` で直接） | コード生成不要・ctor 対応。Invoker のインスタンス化を `AotHint` でプレイヤーに含めること |
| `CallD inv n ops` | **reflection + CreateDelegate**（型付き delegate を包む Invoker） | 非 IL2CPP 環境向け。ctor 非対応 |
| `CallR site n ops` | **リフレクション**（`MethodInfo.Invoke`） | 最終手段。ボクシングあり |

- 構造体のサイズ/オフセットはジェネレーターが `sizeof(T)` と実オフセットで登録（`Marshal.SizeOf` は bool を 4 バイト扱いするため）。
- IL2CPP メソッドポインタ方式: 型引数は native 型（bool→byte, char→ushort, 参照型→IntPtr）。参照型は VM の `RefToPtr` / `PtrToRef` で事前変換し、Invoker 内で型分岐しない。静的コンストラクタは事前に `RunClassConstructor`。上書き可能な virtual は対象外。

## 言語サブセット

### 対応済み
- リテラル: `int long float double bool string char null`（16 進、サフィックス、エスケープ）
- `var` / 型指定（キーワード型・任意の型名）のローカル変数宣言、代入、複合代入、`++ --`
- 算術・比較・論理・ビット演算、三項演算子、数値キャスト、enum ⇔ 整数キャスト
- `if / else`, `while`, `do-while`, `for`, `break`, `continue`, `return`、最後の式文を戻り値に
- 外部引数（Compile 時の引数名）
- `using`、型名・名前空間の解決、`a.b`（フィールド/プロパティ/const/enum）、`a.M(x)` / `T.M(x)`、`new T(...)`
- ユーザー定義演算子（二項 + 単項マイナス）、参照型の `==` / `!=`（参照比較）、構造体フィールドへの代入・複合代入・`++`
- 1 次元配列: `T[]` 型、`new T[n]` / `new T[] { ... }`、`a[i]`（代入・複合代入・`++`）、`a.Length`
- インデクサ（`list[i]`、`s[i]` など。get/set）
- `foreach`: 配列・string・`Count`/`Length` + int インデクサを持つ型（`List<T>` 等）は添字ループに展開。それ以外は C# と同じダックタイピング（`GetEnumerator()` → `MoveNext()` / `Current`、IDisposable なら Dispose）。参照を含む構造体の列挙子（HashSet 等）は `IEnumerable<T>` 経由。非ジェネリック IEnumerable からの型付き変数はチェック付きキャスト
- `try` / `catch (T e)` / `catch` / `finally`、`throw e;` / `throw;`。finally は break / continue / return でも実行。ラムダ内の try、ラムダから外側の catch への伝播も可
- 拡張メソッド構文（`l.Where(x => x > 2).Select(x => x * 10).Sum()`、`using` した名前空間のみ。インスタンスメソッドが合わないときに探す）
- ラムダの戻り値からの型推論（`Select(x => x.ToString())` で TResult = string。式ラムダのみ）
- ジェネリックメソッド: 明示 `go.GetComponent<Transform>()` / `Array.Empty<int>()`、推論 `Array.IndexOf(a, 3)` / `Enumerable.Sum(list)`（T・T[]・List<T>/IEnumerable<T> などから。ラムダ以外の引数で決めてからラムダを型付け: `Enumerable.Where(l, x => x > 1)`）
- ジェネリック型名（`List<int>`、`Dictionary<string, List<int>>`、`Func<int, int>`、`List<int>[]`）。宣言・`new`・foreach・out 宣言・ラムダ引数で使える。`Func<int, int> f = x => x * 2; f(3)` のようにデリゲート型ローカルへラムダを代入できる（初期化・代入・return）
- ラムダ（`x => e` / `(a, b) => { ... }` / `(int x) => e`）を C# のデリゲート型引数に渡す（`list.Sort((a, b) => b - a)` 等）。外側の変数は参照キャプチャ。デリゲート値の呼び出し `f(x)`
- C# メソッド呼び出しの `ref` / `out` / `in` 引数、`out var x` / `out T x`（変数・配列要素・構造体変数のフィールド。`in` は値渡しも可）

### スクリプトの struct の仕様
スクリプトで宣言した `struct`（`readonly struct` も同じ）は、フィールドの種類で持ち方が決まる。値の意味（コピー・引数渡し）はどちらも C# と同じ。
- **unmanaged な struct**（フィールドが数値・bool・enum だけ、64 バイト以下、基底クラス・インターフェースなし、コンストラクタ以外のメソッドが `this` を変更しない）:
  バイト列として、値のスロットに直接置く。実体の型は、8 バイト以下なら `byte` / `ushort` / `int` / `long`、それより大きければ `Bits128`〜`Bits512`。
  - **サイズは切り上げる**: 3 バイトは int、5〜7 バイトは long、9 バイト以上は 16 / 24 / 32 / 48 / 64 バイト。余ったバイトは常に 0。
  - 配列 `T[]` の実体は、その型の配列（例: 5 バイトの `Pixel[]` は `long[]`）。スクリプト内の `.Length`・添字・コピーは要素単位で、C# と同じ。
  - バイト数が見える操作だけは C# と異なる: `sizeof(T)` / `Unsafe.SizeOf<T>()`、`Buffer.BlockCopy` や `MemoryMarshal.Cast` などのバイト単位の操作、ホストから見た配列の型。
  - `object` に入れると実体の型の box になる。同じ実体の型の別の struct（や `long` そのもの）とは、`object` を経由した `is` では区別できない。
    `List<T>` などのホストの総称型は、実体の型で作られる（`List<Pixel>` は実行時には `List<long>`）。コンパイル時には型引数を覚えていて、
    `T` で宣言されたメンバー（インデクサ、`foreach`、`out T`、`Func<T, ..>` のラムダの引数、`ToArray()` の `T[]` など）はスクリプトの型に戻る。
    スクリプトのクラスも同じ（`List<Enemy>` の要素は `Enemy`）。
- **それ以外の struct**（参照型のフィールドを持つ、など）: 変数ごとに ScriptObject の box を持ち、C# でコピーが起きる場所でコピーする（変更されない値のコピーは省く）。

- スクリプトのクラス（継承・virtual / override / abstract・プロパティ・演算子・static・`: this()` / `: base()`）、struct、enum、ジェネリック型（型引数ごとに展開）
- トップレベル / ローカル関数（再帰・オーバーロード・既定値の引数・`ref` / `out`）、スクリプトの拡張メソッド
- `switch` 文と `switch` 式（定数・関係演算子・`and` / `or` / `not`・型のパターン・`var x`・`when`）、文字列補間、タプルと分解、範囲と span、`?.` / `??`、`is` / `as`、`#if`
- ラムダの自然型（`var f = (int n) => ...`、引数の型は最初の呼び出しからも決まる）、ブロックラムダの戻り値推論
- ラムダの戻り値の型だけが違うオーバーロード（`Sum(x => ..)` の int / double 版など）はラムダの本体の型で選ぶ
- スクリプトの `interface`: メンバー（メソッド・プロパティ・インデクサ）はすべて抽象で、呼び出しは実体のクラスで振り分ける（virtual と同じ仕組み。
  インターフェースの継承、基底クラスでの実装、自動実装プロパティでの実装も可）。明示的な実装 `int IFoo.M()`（同名のメンバーがあれば捨てる）。
  インターフェースの中の `event` は捨てる。クラスの `event` はデリゲートのフィールド（`+=` / `-=` は `Delegate.Combine` / `Remove`）
- ホストのインターフェースを書いたクラス（`class C : IComparer<T>` / `IReadOnlyList<T>` / `IEnumerable<T>` / `IDisposable`）は、
  ホストへ渡すときにアダプター（`ScriptAdapters`、スクリプトのメソッドを呼ぶ）で包む: `Array.Sort(a, cmp)`、`IReadOnlyList<int> l = r`
- ホストのクラス / インターフェースを基底にするスクリプトのクラス: 登録した中継クラス（`SlimScript.AddRelay<TBase, TRelay>`、C# で書く）のオブジェクトを
  隠しフィールドに持つ。ホストへはそれを渡し、ないメンバーと `base.M()`（中継の `BaseM()`）はそれを通す。中継のオーバーライドは
  `ScriptRelays.Find` でスクリプトのメソッドを呼ぶ。`is Enemy` のようなホストの型の判定は未対応
- ジェネリックなホストの型を基底にする場合（`class ByName : IEqualityComparer<Person>`）: 中継クラスをオープンジェネリックで書き、
  `SlimScript.AddRelay(typeof(IEqualityComparer<>), typeof(EqualityComparerRelay<>))` で登録する。スクリプトが構成型を初めて書いた時点で
  `MakeGenericType` して 1 回だけ閉じる（コードは作らない。AOT では値型引数の構成型を `typeof(IEqualityComparer<int>)` を属性に書いて
  静的に用意する）。`[assembly: SlimCs.SlimCsRelay(typeof(X<>))]` のジェネレーターもこの形の登録を書く
- `ref` ローカル（`ref T x = ref a[i]`）と `Unsafe.Add(ref x, k)`: 配列と添字の組に置き換える（配列の要素だけ指せる。別の配列への `x = ref b[j]` も可）。
  `Unsafe.Add` で動かす `ref T` 引数は (配列, 添字) の 2 引数になる
- 名前が重なる入れ子のクラスは `外側+名前` に改名（`Floor0.Data` と `Floor1.Data`）。基底クラスと同名のフィールドは隠す（別の場所）
- 式中のジェネリック型（`Memory<byte>.Empty`）、`Memory<T>.Span[i]` の読み取り、`out _`、`x ?? throw e`、`c ? a : throw e`、`=> throw e`、
  タプルのリテラルの要素ごとの変換（`(0, 0)` を `(long, int)` に）、スクリプトのメソッドグループからデリゲート（`Go(Twice)`、`F = Add`）

### 次に対応
- 多次元配列（`new int[2, 3]`）、`catch (E e) when (...)`

### 後回し
- `async` / `await`・`yield`（中断と再開）、foreach 列挙子の例外時 Dispose、文の先頭のタプル型の宣言（`(long, int) t = ...`）

### 作らない
- Reflection.Emit / 実行時のコード生成に頼るもの、`unsafe` / ポインタ、`goto`

## マイルストーン

1. **M1 最小 VM** — 完了
2. **M2 ベンチ基盤・ディスパッチ方式確定** — 完了（switch）
3. **M3 Delegate 出力** — 完了
4. **M4 C# 相互運用** — 進行中（ARM64 検証が残り）
5. **M5 Unity / IL2CPP 検証** — 基盤完了。AotHint 自動生成、HybridCLR 比較、モバイル実機（ARM64）計測が残り
6. **M6 言語拡張** — クラス・struct・switch 式・文字列補間・タプルなどは完了。残りは多次元配列、`catch when`、async / yield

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
  - メソッドポインタ Invoker の **ABI 形状共有**（構造体 → `SlimCs.Abi.F3` / `B8` 等、整数・参照 → long）。ヒントなし DLC 風 3-float 構造体で 1.74ms（ヒント付き Vector3 と同等）。未ヒントの形状は作成時の試し呼びで検出してフォールバック（以前は実行時例外）。よく使う形状 1921 個を同梱（引数 4 個まで、+0.55MB）。範囲外は `SlimBindings.MissingAotHint` で修正用のヒント行を報告。
  - ref / out / in 引数: 生成ラッパーは型付きローカル経由で書き戻し、メソッドポインタは値型のフレームアドレス（`LdAddr`）を直接渡す、リフレクションは引数配列から書き戻し。参照型の ref/out はメソッドポインタ対象外（GC が見えないメモリにオブジェクトポインタが書かれるため）。IL2CPP で約 4.3ns/呼び出し。
  - ラムダ: 本体は同じコード列にインライン（Jmp で飛び越し）、同じフレームで実行（キャプチャはスロット直参照）。各ラムダ専用のフレーム領域を 2 パス目で外側より上に配置。デリゲートはフレームにキャッシュ（2 回目以降割り当てゼロ）。IL2CPP で C#→ラムダ 約 4ns/呼び出し（同梱ヒント、なしだと 28ns）。
  - 配列（`LdElem*/StElem*/NewArr/ArrLen`、明示的 null/範囲チェック）、インデクサ、foreach（添字ループ展開）。CoreCLR で約 0.8ns/命令。
  - 未着手: ARM64 実機での ABI 形状共有の検証、AotHint の自動生成。
- [x] **M5 の基盤**: Unity 6000.3 プロジェクト（SlimCs.dll / SlimCs.Generator.dll を Plugins に配置）、RuntimeUnitTestToolkit / Performance Testing の 2 系統。
- [x] **他エンジン比較**（`unity/SlimCs.Unity/Assets/Tests/Engines.cs`、N=1M、ms）

  | | Native | **SlimCs** | YukataScript | xLua (Lua 5.3) | PuerTS (QuickJS) | Lua-CSharp | Jint |
  |---|---|---|---|---|---|---|---|
  | Loop | 0.16 | **2.1〜2.6** | 16.1 | 5.1 | 51 | 60 | 102 |
  | Fib | 0.20 | **2.4〜2.6** | 18.7 | 5.5 | 58 | 53 | 267 |
  | Float | 0.80 | **4.1〜4.4** | 26.6 | 8.9 | 64 | 75 | 270 |
  | Call（C#→script 1M 回） | 1.1 | **6.4〜6.6** | 16.3 | 76.8 | 63 | 574 | 608 |

  - Call のみ: DynamicExpresso 277、Expression(interpret) 241。（2026-11-27 計測、SlimCs は複数回の幅）
  - 注: Lua/JS は int32 がないため Fib の挙動が異なる。YS は `&` が 0 を返す・double 複合式で NRE のため `% 8`・一時変数で回避。
  - サードパーティのパッチ: YukataScript（関数ポインタ配列フィールドで IL2CPP 6000.3 が落ちる、旧 UnityEngine 向け生成ラッパーの欠落メンバー）→ `ThirdParty/YukataScript/PATCHES.md`。PuerTS はビルド前に il2cpp グルーを自動生成。
  - 未対応: HybridCLR（IL2CPP を差し替えるため別プロジェクトが必要）、Okojo（.NET 10 専用）。


## 計測方針

### 比較対象

前提: **iOS など JIT が一切禁止された環境**。JIT・実行時コード生成に依存するエンジンは比較対象外。

| 対象 | 種別 | 状況 |
|---|---|---|
| ネイティブ C# | 上限の目安（ベースライン） | 計測済み |
| YukataScript | C# 製・静的型付け | 計測済み（ソース同梱 + パッチ） |
| xLua（素の Lua 5.3） | ネイティブ Lua インタプリタ | 計測済み（C API 直叩き） |
| PuerTS（QuickJS） | ネイティブ JS インタプリタ | 計測済み（IL2CPP backend） |
| Lua-CSharp | C# 製 Lua VM | 計測済み |
| Jint | C# 製 JS ツリーウォーク | 計測済み |
| Expression（interpret）/ DynamicExpresso | 式のみ | Call のみ計測済み |
| HybridCLR | IL2CPP 内蔵の IL インタプリタ | 未（IL2CPP を差し替えるため別 Unity プロジェクトが必要） |
| Okojo | C# 製 JS VM（.NET 10+ 専用） | 未（Unity 非対応） |

除外: LuaJIT、V8（jitless 含む）、YantraJS、Jurassic、Roslyn Scripting、JIT モードの `Expression.Compile()`。

### ワークロード

1. **純粋計算**: Loop（`sum += i & 7`）、Fib（反復）、Float（`1/x²` 総和）。N = 1M。
2. **C# 相互運用**: Call（C# → スクリプト 1M 回）、Vector3（`p = p + d * 0.5f; d.y -= 0.01f`、100k 回）、Ctor（`p = p + new Vector3(i, 0, 1)`、100k 回）。
3. 配列: Array（1000 要素の読み書き + foreach、quick のみ）。
4. 未: `Transform` 操作相当、C# メソッド大量呼び出し、IL2CPP での配列計測。

### 計測の運用

- **日常**: `dotnet run -c Release --project bench/SlimCs.Benchmarks -- quick`（ビルド込み約 4 秒）。
- **節目のみ IL2CPP**: `./unity/run-perf.ps1`（差分ビルド込み 5〜8 分。既定は SlimCs / Native のみ 3 ラウンド。`-Only` で絞り込み、全エンジンは `-All` で約 20 分）。
  - 前回ビルドを `bin/Perf/prev` に残し、prev / cur を ABBA 交互に実行して PC 状態の揺れを相殺する。
  - 同一コードでも ±5〜10% 揺れる。10% 未満の差は判断しない。
  - 生成 C++ の `Vm.Exec` を `unity/results/Vm_Exec.cpp` に抽出。結果は `unity/results/history.csv` に追記。
- 実行時割り当てゼロは xUnit（`GC.GetAllocatedBytesForCurrentThread`）で確認。
- 長い計測はバックグラウンドで回す。
