# 互換性調査: SlimCs のソースを SlimCs で動かす

SlimCs 自身のソース（`src/SlimCs`、50 ファイル、約 23,000 行）を `SlimScript.Compile` に渡し、どこまで通るかを調べた。

## 結論（2026-12-03 時点）

- **全体は動かない。** VM と呼び出しの経路（`Vm.g.cs`、`PtrInvokers.cs` など 17 ファイル）は `unsafe`、ポインタ（`byte*`）、関数ポインタ（`delegate*`）、`Unsafe.As` で書かれている。SlimCs にはポインタがないので、ここは対象外。
- 対象にしたのは字句解析と構文解析（`Lexer.cs`、`Ast.cs`、`Parser.cs` など、ポインタをほぼ使わない部分）。
  - `Lexer.cs`（682 行）はそのままコンパイルでき、`Parser.cs` を字句解析した結果（32,956 トークン）がネイティブと一致する。速さはネイティブの約 54 倍（`ReadOnlySpan<char>` の要素の読み出しが 1 文字ずつホストの呼び出しになる）。
  - `Lexer.cs` / `Ast.cs` / `Parser.cs` / `ParserGenerics.cs` / `ParserQuery.cs` は構文解析まで通る（2026-12-03）。コンパイルは、`Ast.cs` が参照するコンパイラ・ランタイムの型（`ScriptType`、`Local` など）を含めると、ランタイム全体（VM、Interop）まで必要になる。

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

## 止まっているところ

| 書き方 | 箇所 | 必要なこと |
|---|---|---|
| ランタイム全体のコンパイル（52 ファイル） | 18 ファイル: ポインター（`byte*`、`void*`、`delegate*<..>`、`&x`）、`ref` を返すメソッドとそれへの代入（`Unsafe.As<A, B>(ref x) = v`、`o.RefAt(f) = v`）、`ReadOnlySpan<char>` のプロパティ。残り 34 ファイルは他のファイルの型が見つからないだけ | VM のメモリーモデルに生のアドレスがないため、この 18 ファイルはスクリプトでは書けない。ホスト側に残し、境界を `SetGlobal` などで渡す形が現実的 |
