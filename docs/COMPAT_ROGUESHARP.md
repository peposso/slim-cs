# 互換性調査: RogueSharp を SlimCs で動かす

SlimCs が中規模の普通の C# をどこまで受け付けるかの調査。[COMPAT_MINISCRIPT.md](COMPAT_MINISCRIPT.md) の続き。

- 対象: [FaronBracy/RogueSharp](https://github.com/FaronBracy/RogueSharp)（MIT）の `RogueSharp/` 46 ファイル、約 7,000 行（コメント込み）。ローグライク向けのマップ生成・視界・経路探索・ダイス。
- 方法: 全ファイルをつなげ、ドライバ（下）を足して `SlimScript.Compile` に渡す。同じドライバをネイティブでも動かし、結果を比べる。止まったら SlimCs を直した（最初の調査ではソースのコピーを書き換えて先へ進め、あとから SlimCs を直して書き換えをなくした）。

## 結果（2026-12-03 時点）

- ソースを書き換えずに、コンパイルできて、結果がネイティブと一致する。コンパイルは約 400 ms。
- ドライバ: 部屋型のマップ（50×30、乱数の種を固定）と洞窟型のマップの生成、視界（`ComputeFov` / `AppendFov`）、経路探索 3 種（`PathFinder`、`DijkstraPathFinder`、`GoalMap`）、ダイス（`Dice.Roll` / `Dice.Parse`、不正な式の例外）、`WeightedPool`。結果をハッシュにまとめて比べる。
- 速さ（.NET 10、2 回目以降の 7 回の最小値）: ネイティブ 10.6 ms、SlimCs 55 ms（5.1 倍）。2 次元配列の要素はインデクサの呼び出しなので、まだ速くしていない。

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

## 最初の調査でソースを書き換え、あとで SlimCs で対応したもの

| # | 書き方 | 箇所 | 対応 |
|---|---|---|---|
| 1 | 型引数が 2 つ以上のジェネリックメソッド | `Map.Create<TMap, TCell>` | 引数の型に出てくるジェネリック型のインスタンス（`IMapCreationStrategy<Map, Cell>`）から型引数の組を集めて展開 |
| 2 | LINQ のクエリ構文 | `DiceTerm.GetResults` | 構文解析の前に、トークンの上でメソッド呼び出しに書き換える（`from` / `where` / `orderby` / `select`） |
| 3 | 2 次元配列（`int[,]`、`TCell[,]`） | `GoalMap`、`Map`（約 30 か所） | `SlimCs.Array2<T>`（1 次元の配列と幅・高さ） |
| 4 | インターフェースで宣言するジェネリックメソッド | `IMap.Clone<TMap>()` | 本体のない宣言も展開。型引数が引数に出てこないものは、呼び出しの型引数ごとに `Clone<Map>` という名前の版を作る |
| 5 | スクリプトのメソッドの `params` | `GetCellsInRows` など | 呼び出しが要素を並べたら、配列にまとめて渡す |
| 6 | ジェネリック型の中のジェネリックメソッド | `Map<TCell>.Clone<TMap>()` | 型の展開のあとで、その中のジェネリックメソッドも展開 |

## 次にやるとよいこと

- 速さ: 2 次元配列の要素の読み書きを命令にする（今はインデクサの呼び出し）。hostprof で重い呼び出しを調べる。
- RogueSharp の付属テスト（RogueSharp.Test）も動かして、ドライバで通らない経路を確かめる。
