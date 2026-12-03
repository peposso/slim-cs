# 互換性調査: SlimCs のソースを SlimCs で動かす

SlimCs 自身のソース（`src/SlimCs`、50 ファイル、約 23,000 行）を `SlimScript.Compile` に渡し、どこまで通るかを調べた。

## 結論（2026-12-03 時点）

- **全体は動かない。** VM と呼び出しの経路（`Vm.g.cs`、`PtrInvokers.cs` など 17 ファイル）は `unsafe`、ポインタ（`byte*`）、関数ポインタ（`delegate*`）、`Unsafe.As` で書かれている。SlimCs にはポインタがないので、ここは対象外。
- 対象にしたのは字句解析と構文解析（`Lexer.cs`、`Ast.cs`、`Parser.cs` など、ポインタをほぼ使わない部分）。
  - `Lexer.cs`（682 行）はそのままコンパイルでき、`Parser.cs` を字句解析した結果（32,956 トークン）がネイティブと一致する。速さはネイティブの約 54 倍（`ReadOnlySpan<char>` の要素の読み出しが 1 文字ずつホストの呼び出しになる）。
  - `Lexer.cs` / `Ast.cs` / `Parser.cs` / `ParserGenerics.cs` / `ParserQuery.cs` は構文解析まで通る（2026-12-03）。コンパイルは、`Ast.cs` が参照するコンパイラ・ランタイムの型（`ScriptType`、`Local` など）を含めると、ランタイム全体（VM、Interop）まで必要になる。
- **`src/SlimCs/*.cs` の 52 ファイルを 1 つのスクリプトとしてコンパイルできる**（2026-12-03、`SelfCompileTests`、約 2 秒）。分け方:
  - SlimCs のプリプロセッサは `SLIMCS` を定義する。`#if !SLIMCS` で囲んだ部分はスクリプトからは読まれない（通常の .NET / Unity のビルドには影響しない）。
  - 囲んだもの: VM と呼び出しの経路（`Vm.g.cs`、`Invokers.g.cs`、`DelegateInvokers.cs`、`Lambda.cs`、`Iterator.cs`、`ScriptProgram.cs`、`Interop.cs`、`ScriptObject.cs`、`SlimScript.cs`、`VmHelpers`）、IL2CPP / JIT 専用の経路（`PtrInvokers*`、`SpanArgs.cs`、`NativeEnum.cs`、`ManagedCtors.cs`、`BuiltinHints.g.cs`）、ランタイムと共有するデータ型（`Ast.cs`、`Op.g.cs`、`Bits.g.cs`、`AbiShapes.g.cs`、`Ref.cs`、中継クラス、`SourceMap` / `Token` / `NameTable` など）。生成ファイルは生成スクリプト側で囲む。
  - スクリプト側に残るのはコンパイラと構文解析器（`Compiler*.cs`、`Parser*.cs`、`Lexer`）。囲んだ型は、ロード済みの SlimCs.dll の型をそのまま使う（`SlimScript.ShowInternalTypes(asm)` で internal の型・コンストラクタも見える）。
  - 宣言のポインター型（`T*`、`void*`、`delegate*<..>`）は `IntPtr` として読む。式の中のポインター操作（`*p`、`&x`、`fixed`）は `#if !SLIMCS` の中に置く。
  - 実行はまだ試していない（コンパイルが通るところまで）。

## SlimCs で直したもの

| 書き方 | 直す前 |
|---|---|
| null 許容の `!`（`null!`、`x!.Foo`） | 構文エラー（SlimCs のソースに約 680 か所） |
| `new string?[n]`、`int?[]? f`（配列の後ろの `?`） | 構文エラー |
| `ref struct` | 構文エラー。普通の struct として扱う（スタック専用の制約は確かめない） |
| `stackalloc T[n]` | 構文エラー。配列にする（span はスクリプトでは配列） |
| 例外フィルタ `catch (E e) when (c)` | 構文エラー。`catch (E e) { if (!c) throw; ... }` にする。違い: フィルタが false のとき、同じ `try` の後ろの `catch` は試されない |
| `x ?? throw new MyError(...)`（`Exception` を継承したスクリプトのクラス） | `throw` 文では投げられたが、`throw` 式では型のエラーになっていた |
| 入れ子の型のメンバーが、外側のクラスの static メンバーと同じ名前 | 外側の static が呼ばれていた（C# では内側のメンバーが優先） |
| 補間文字列の穴の中の span 引数（`$"{src.Slice(1, 2)}"`） | 穴の中だけ引数が見つからなかった |
| `ReadOnlySpan<char>`（`Span<char>` を入れて、あとから中身を書き換える、`ref struct` のフィールドに持つ） | 文字列として扱っていたので、別名にならず、フィールドにも持てなかった。中身を `ReadOnlyMemory<char>` にした（文字列・char の配列を写さずに指す。`MemoryExtensions` のよく使うメソッドは `SlimCs.Spans.CharSpans`、ホストのメソッドには文字列にして渡す） |
| `FormattableString.Invariant($"...")` | 補間文字列をそのまま使う（数値は現在のカルチャで書かれる） |
| `Span<char> buf = default` | 長さを配列から計算していて、配列が null のとき NullReferenceException。空の span にした |
| `ulong v <= int.MaxValue` | 型のエラー。C# と同じく、値が合う定数は ulong に変換する |
| `decimal.TryParse(span, ..., out var m)`（span を文字列にして渡すとき） | `out var` の宣言のエラー |
| switch 文のパターン（`case T x:`、`case T x when c:`、`case var x:`、`case > 3:`、`case A or B:`） | 構文エラー。比較を順に並べる形のまま、ラベルを判定式として持つ（変数は switch の値のスロットの別名。値型はアンボックスした別のローカル） |
| メンバーの `new` 修飾子（`public new bool Add(...)`） | 構文エラー |
| 名前付き引数（`F(1, top: true)`、`string.Join(values: .., separator: ..)`） | 構文エラー。スクリプトの関数・メソッド、ホストのメソッドで、引数の順に並べ替え、省いたものは既定値 |
| タプルの位置パターン（`(op, n) switch { ("+", 2) => .., (_, > 2) => .. }`） | 構文エラー。`Item1` / `Item2` ... のパターンにする |
| プロパティパターン（`x is T { P: pat } m`、`{ Count: > 0 }`、入れ子、`var x`、`_`、`{ } m`） | 構文エラー。`is` / switch 式 / case ラベルで使える |
| `x is int or long`、`x is float ? a : b` | 構文エラー |
| オブジェクト初期化子の中のコレクション初期化（`Args = { a, b }`） | 構文エラー。メンバーの `Add` を呼ぶ |
| `typeof(Nullable<>)`、`typeof(Dictionary<,>)` | 構文エラー |
| `class X : HashSet<string>` / `List<T>` / `Dictionary<K, V>` を継承するスクリプトのクラス | 中継クラスが必要だった。組み込みの中継クラス（CollectionRelays.cs）を使う。`base.Add(x)` は中継クラスの `Add`、`this[i]` は中継クラスのインデクサ |
| ホストのコレクションを継承したクラスの型推論・拡張メソッド（`string.Join("-", names)`、`names.Select(..)`） | `object` の版を選ぶ / メソッドがない。中継クラスの型として推論し、拡張メソッドは中継クラスを受け手にする |
| `x is var v`、`x is not T c`、`x is not T { .. }`、式の値パターン（`a.B.Count is 1 or 2`） | 構文エラー |
| `a?[i]`、`T[]?` のローカル変数、`typeof(void)`、名前付きタプル（`(a: 1, b: 2)`） | 構文エラー |
| ジェネリックのデリゲート宣言（`delegate TR F<T, TR>(T a)`） | 構文エラー。ジェネリック型と同じく使う型引数ごとにコピー |
| `unsafe` / `extern` / `volatile` 修飾子、式本体の静的コンストラクター（`static K() => ..;`） | 構文エラー |
| `partial class` | 「既にあります」。トークンの段階で最初の宣言に本体と基底をまとめる（ParserPartial.cs） |
| `namespace X { }` の中でホストの `X` の型を短い名前で書く | 見つからない。`namespace X` は `using X` も兼ねる |
| ホストのイベント（`obj.E += h`、`-=`） | メンバーがない。`add_E` / `remove_E` の呼び出し |
| `c ? new A() : new B()`（共通の基底クラス / インターフェイス）、`c ? null : 3`、`c ? x : default` | 型が合わない。共通の基底（なければ最も派生したインターフェイス）、`int?`、`default(T)` |
| switch 式の値型の変数（`int i => ..`）、型の `or`（`A or B =>`、`x is A or B`）、`case T _:` | 参照型だけ / 値のパターン扱い / 変数扱い |
| `x is var v`、`x is int k`（x が int）、`o is 0` / `o is false`（o が object）、`x is (string n, int k)`（`T?` も） | 構文エラーや型エラー |
| `case X x when x.T is Y y:` の `y`、`out var` を本体で使う | 見つからない |
| 8 要素以上のタプル（`Rest`）、要素名の推論（`(a, b.c)` の `a` / `c`）、`T?` のタプルの要素名、ホストのメンバーの `[TupleElementNames]` | 型が見つからない / `ItemN` だけ |
| タプルのリテラルを引数の型に合わせる（`Add((s, null, 1))`、`(string, NewExpr, int)` を `(string, Expr, int)` に） | 合うものがない |
| `Array.ConvertAll(xs, F)` / `(xs, int.Parse)`（メソッドグループから別のデリゲート型への推論・変換）、`list.ConvertAll(p => p.Name)`（受け手の要素名） | 合うものがない |
| 同じ名前の静的メソッドとインスタンスメソッド | `this` が見つからない / 合うオーバーロードがない |
| `f ??= x => ..`、`_ = e;`、`(a, b) = ..` を if の本体に、フィールドへの分解代入 | ラムダの型が決まらない / 見つからない / 内部エラー |
| 引数が 13 個以上の関数 | 12 個まで（ソース側で `Compiler.Compile` の引数を 12 個にまとめた） |
| ジェネリックメソッドの中から別のジェネリックメソッドを型引数つきで呼ぶ（`PickExact<T>(..)`） | 呼び出し先のコピーができない。メソッドのコピーも型引数の収集対象にする |

## 止まっているところ

| 書き方 | 箇所 | 必要なこと |
|---|---|---|
| スクリプトのジェネリックメソッドにホストの型を推論させる（`PickOverload(getters, ..)` で T = MethodInfo） | `T` は object のコピーになる | スクリプトのジェネリック型の型引数しか集めないため。ソース側で `PickOverload<MethodInfo>(..)` と明示した |
| .NET でホストの `ReadOnlySpan<char>` だけを取るメソッドを呼ぶ | 合うものがない | ref struct はデリゲート経由で渡せない。`NameTable` に `string` / `ReadOnlyMemory<char>` の版を足した |
| 自己コンパイルしたコンパイラを実行する | 未着手 | スクリプトの `Compiler` が作る `ScriptProgram` はホストの型。動かすには `Compile` の入口をスクリプトから呼ぶ口が要る |
