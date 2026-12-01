# 互換性調査: MiniScript (C#) を SlimCs で動かす

2026-12-02 に調べた。SlimCs がどこまで普通の C# を受け付けるかを確かめるのが目的で、実際に使う予定はない。

- 対象: [JoeStrout/miniscript](https://github.com/JoeStrout/miniscript) の `MiniScript-cs`。`Program.cs` と `MiniscriptUnitTest.cs` を除いた 9 ファイル、約 6,600 行。
- 方法: 9 ファイルをつなげて `SlimScript.Parse` に渡した。止まるたびにそのコピーを最小限に書き換え、また渡すことを繰り返した。
- 結果: 構文解析は最後まで通った。コンパイルは、型の中に入れ子で定義した型のところで止まった。そこから先はまだ調べていない。

## 対応していない書き方（見つけた順）

| # | 書き方 | 段階 | MiniScript での例 | 調査での回避 |
|---|---|---|---|---|
| 1 | 例外クラスのフィールドとメソッド。コンストラクタは引数をそのまま base に渡すことしかできず、`: base("Lexer Error")` のような書き方も通らない | 構文解析 | `MiniscriptException.location`、`Description()` | 引数をそのまま渡すだけのクラスに作り直した |
| 2 | static プロパティ | 構文解析 | `Result.Null { get { return _null; } }` など 10 個 | public static フィールドにした |
| 3 | クラスの中での `delegate` 型の宣言 | 構文解析 | `ExpressionParsingMethod`、`AssignOverrideFunc` | `Func<>` にするか、名前空間の直下に移した |
| 4 | `var` を変数名に使う | 構文解析 | `ValVar var = (ValVar)val;` | 名前を変えた |
| 5 | `sizeof(int)` | 構文解析 | ビット回転 | `4` にした |
| 6 | `lock` 文 | 構文解析 | `TempValString` のプール | 外した |
| 7 | ジェネリック型の中の入れ子型 | 構文解析 | `Dictionary<Value, Value>.KeyCollection` | `ICollection<Value>` にした |
| 8 | `delegate` の引数に `out` | 構文解析 | `EvalOverrideFunc(Value key, out Value value)` | その機能ごと削った |
| 9 | スクリプトで定義した例外クラスを、別のスクリプトの例外クラスが継承する | コンパイル | `LexerException : MiniscriptException` | すべて `Exception` を直接継承させた。catch の動きは変わる |
| 10 | 型の中に入れ子で定義した class / enum / struct | コンパイル | `TAC.Machine`、`TAC.Context`、`Intrinsic.Result`、`ValVar.LocalOnlyMode` など 13 個 | 未回避（ここで止めた） |

## 優先度

- **大**: 10、2、1 と 9。普通の C# のライブラリならほぼどれも使っている。
  - 10 は MiniScript の作りそのもので、これがないと先へ進めない。
- **小**: 4、5、6、8。それぞれ小さな修正で対応できる。
  - 6 の `lock` は `Monitor.Enter` / `Exit` と try / finally に置き換えれば済む。
- **3 と 7**: 型の名前をどう解決するかの問題なので、10 と一緒に対応できる。

## 次の手順

1. 10（入れ子の型）に対応する。
2. もう一度通し、コンパイルの先（型推論、オーバーロードの解決）と実行時の差を記録する。
3. 実行できたら、`MiniscriptUnitTest.cs` と MiniScript の付属テストを動かし、結果を .NET で動かしたときと比べる。

## 調査の進め方の改善

構文解析もコンパイルも最初のエラーで止まるので、今回は書き換えてやり直すことを 15 回ほど繰り返した。エラーを集めて先へ進むモードを作ると、この種の調査がずっと速くなる。たとえば、通らなかった文を飛ばして続ける。
