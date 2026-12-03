# 言語

C# の文法のサブセットです。スクリプトの先頭からトップレベルの文として実行し、クラスや関数はどこに書いても使えます。

**主な対応範囲**
- 変数（`var` / 型指定）、すべての演算子、`if` / `while` / `do` / `for` / `foreach` / `switch` 文 / `break` / `continue` / `return`
- `switch` 式（定数・`< 0` などの関係演算子・`and` / `or` / `not`・`Circle c` などの型のパターン・`var x`・`when`）
- 数値リテラル（16 進・2 進・`_` 区切り・サフィックス）、文字列（エスケープ、`@"..."`、`$"..."` の補間と書式）
- クラス（フィールド、コンストラクタ、`: this(...)` / `: base(...)`、メソッド、プロパティ、static メンバー、継承、`virtual` / `override` / `abstract`、演算子のオーバーロード、ホストのインターフェースの実装）
- struct（C# と同じ値の意味）、enum、スクリプトのジェネリック型（クラス・struct・インターフェース。使われる型引数ごとに展開。名前が同じで型引数の数が違う型も別の型）。ジェネリックメソッドは、使われる型引数の組ごとに展開（型引数が 2 つ以上、インターフェースで宣言するもの、ジェネリック型の中のものも）
- interface（実体のクラスで振り分け。明示的な実装も可）、`event`、ホストのインターフェース（`IComparer<T>` / `IReadOnlyList<T>` など）として渡す
- 配列の要素を指す `ref` ローカルと `Unsafe.Add`
- 関数（トップレベルとローカル、再帰、オーバーロード、既定値の引数、`ref` / `out` / `in`）、拡張メソッド（`this` 引数）
- ラムダとクロージャ（キャプチャは C# と同じ: 関数の呼び出しごと・ループの 1 周ごとに別の変数。`for` の変数はループに 1 つ。トップレベルのブロック・if・try・switch の変数も、ブロックを出た後まで値を保つ）、C# のデリゲートとの相互変換、LINQ
- `try` / `catch` / `finally` / `throw`、`using` 文、`is` / `as` / `is T x` / `is not`、`?.` / `??`
- タプルと分解（`var (a, b) = (1, 2)`、`(int a, string b) = t`、`(a, b) = (b, a)`、`foreach (var (k, v) in dict)`。分解できるのはタプルと `KeyValuePair` で、`Deconstruct` メソッドには対応していない）。文の先頭のタプル型の宣言（`(int, string)[] a = ...`）、範囲と span（`a[1..4]`、`Span<T>` / `ReadOnlySpan<T>`。`ReadOnlySpan<char>` の中身は `ReadOnlyMemory<char>` で、文字列や char の配列を写さずに指し、フィールドにも持てる。`ReadOnlySpan<char>` を取るホストのメソッドには文字列にして渡す）
- `using` / `namespace`、`#if` / `#elif` / `#else` / `#endif` / `#region` など
- C# の型・メソッド・プロパティ・インデクサ・ジェネリックメソッド（明示・推論）
- 2 次元配列（`int[,]`、`new T[w, h]`、`a[x, y]`、`GetLength`、foreach。中身は `SlimCs.Array2<T>` なので、ホストの `T[,]` を受け取るメソッドには渡せない。3 次元以上は未対応）
- `params` の引数、LINQ のクエリ構文（`from` 1 つと `where` / `orderby` / `select`。`let` / `join` / `group` / 2 つ目の `from` は未対応）

- `yield return` / `yield break`（`IEnumerator` / `IEnumerable` とその `<T>` を返す関数。Unity のコルーチンにも使えます）。未対応: `try` の中の `yield`、スクリプトの struct を要素にすること

- `async` / `await`（`Task` / `Task<T>` / `void`、および `[AsyncMethodBuilder]` を持つ型（`ValueTask`、`UniTask`、Unity の `Awaitable` など）を返す関数と、async ラムダ）。`await` できるのは C# と同じく `GetAwaiter()` を持つ型すべて（Task、ValueTask、UniTask、Unity の Awaitable など）。未対応: catch の中の `await`。async のローカル関数が外側のループの変数を捕まえると、続きはその周ではなく今の周の変数を読む（async ラムダは C# と同じ）

**対応していないもの:** 多次元配列、`catch ... when`、`goto`、`unsafe` / ポインタ、`record` など。
動作の実例は [tests/SlimCs.Tests](../tests/SlimCs.Tests) にあります。
