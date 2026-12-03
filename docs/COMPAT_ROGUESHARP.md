# 互換性調査: RogueSharp を SlimCs で動かす

SlimCs が中規模の普通の C# をどこまで受け付けるかの調査。[COMPAT_MINISCRIPT.md](COMPAT_MINISCRIPT.md) の続き。

- 対象: [FaronBracy/RogueSharp](https://github.com/FaronBracy/RogueSharp)（MIT）の `RogueSharp/` 46 ファイル、約 7,000 行（コメント込み）。ローグライク向けのマップ生成・視界・経路探索・ダイス。
- 方法: 全ファイルをつなげ、ドライバ（下）を足して `SlimScript.Compile` に渡す。同じドライバをネイティブでも動かし、結果を比べる。止まったら、SlimCs を直すか、ソースのコピーを書き換えて先へ進め、書き換えた箇所を記録した。

## 結果（2026-12-03 時点）

- 下の 6 か所をソースで書き換えれば、コンパイルできて、結果がネイティブと一致する。コンパイルは約 350 ms。
- ドライバ: 部屋型のマップ（50×30、乱数の種を固定）と洞窟型のマップの生成、視界（`ComputeFov` / `AppendFov`）、経路探索 3 種（`PathFinder`、`DijkstraPathFinder`、`GoalMap`）、ダイス（`Dice.Roll` / `Dice.Parse`、不正な式の例外）、`WeightedPool`。結果をハッシュにまとめて比べる。
- 速さ（.NET 10、2 回目以降の 7 回の最小値）: ネイティブ 9.7 ms、SlimCs 45 ms（4.7 倍）。

## SlimCs で直したもの

| 書き方 | 直す前 |
|---|---|
| ジェネリック型を宣言より前で使う | 展開したコピーが、別のファイルの `namespace` の途中に入って構文エラー。コピーを入れる位置を番号で覚えていたが、型の使用箇所を 1 トークンにまとめる処理で番号がずれていた。切り出した場所に印のトークンを置く形にした |
| ジェネリックなインターフェース（`interface IMap<TCell>`） | 展開されなかった |
| 名前が同じで型引数の数が違う型（`IMapCreationStrategy<TMap>` と `<TMap, TCell>`） | 後の宣言が前の宣言を上書きしていた |
| 配列のフィールドを初期化子だけで書く（`int[][] d = { ... }`） | ローカル変数と static フィールドだけが対応していた |
| 引数のあるコンストラクタしかない struct の `new S()`、struct のコンストラクタの `: this()` | オーバーロードが見つからないエラー。C# と同じくゼロの値にした |
| クラスの中の `Equals(a, b)`、`GetType()` | `object.Equals(a, b)`、`this.GetType()` として扱うようにした |
| `object` / インターフェースの変数の `GetType()` | スクリプトのオブジェクトなら `ScriptObject` が返り、クラスの変数の `GetType()`（スクリプトの型）と一致しなかった |
| 反復子（`yield`）の中にインライン展開された関数の `return` | 「反復子では return ではなく yield break」のエラー |
| `Activator.CreateInstance<T>()`（T がスクリプトのクラス） | 実行時に `ScriptObject` を作ろうとして失敗。`new T()` にした |

## ソースを書き換えたもの（未対応）

| # | 書き方 | 箇所 | 書き換え |
|---|---|---|---|
| 1 | 型引数が 2 つ以上のジェネリックメソッド | `Map.Create<TMap, TCell>` | 削除（ドライバは 1 つの版を使う） |
| 2 | LINQ のクエリ構文 | `DiceTerm.GetResults` の `from i in ... select new TermResult { ... }` | `.Select(i => ...)` |
| 3 | 多次元配列（`int[,]`、`TCell[,]`） | `GoalMap`、`Map`（約 30 か所） | 配列の配列 |
| 4 | インターフェースで宣言するジェネリックメソッド | `IMap.Clone<TMap>()` | 削除 |
| 5 | スクリプトのメソッドの `params` | `GetCellsInRows` / `GetCellsInColumns`、`KnownSeriesRandom` | `params` を外し、呼び出し側で配列を作る |
| 6 | ジェネリック型の中のジェネリックメソッド | `Map<TCell>.Clone<TMap>()` | 呼び出し側（`CaveMapCreationStrategy`）に非ジェネリックで移した |

## 次にやるとよいこと

- ゲームのコードでよく使うものから対応する: 多次元配列（3）、`params`（5）、クエリ構文の単純な形（`from` / `where` / `select`、2）。
- 1・4・6 はジェネリックメソッドの展開方法（型引数の組み合わせを、使われた箇所から集める）を見直す必要がある。
