# 互換性調査: MiniScript (C#) を SlimCs で動かす

SlimCs がどこまで普通の C# を受け付けるかを確かめるための調査。実際に使う予定はない。

- 対象: [JoeStrout/miniscript](https://github.com/JoeStrout/miniscript) の `MiniScript-cs`。`Program.cs` と `MiniscriptUnitTest.cs` を含む 11 ファイル、約 6,700 行。
- 方法: 全ファイルをつなげて `SlimScript.Parse` に渡す。止まったら SlimCs 側を直し、もう一度渡す。

## 結果（2026-12-02 時点）

- MiniScript のソースは書き換えずに、構文解析もコンパイルも通る。コンパイルは約 450 ms。
- 付属のユニットテスト（`UnitTest.Run()`）はすべて通る。
- 付属の統合テスト（`TestSuite.txt`、`Program.cs` の `--test --integration`）は、すべて .NET での結果と一致する。
- 統合テスト全体の時間（2 回目、出力なし）: .NET で 109 ms、SlimCs で 145 ms。

## 残っている差

| 内容 | 例 | 原因 |
|---|---|---|
| enum の値が、名前ではなく数値で表示されることがある | `Dictionary<K, E>` の値など、`E[]` / `List<E>` 以外のコレクションの要素を、そのまま文字列にしたとき | enum は int のまま扱い、enum 型で宣言した変数・フィールド・引数・戻り値、`E[]` / `List<E>` の要素、`var` で受けた値、`E.A`、`(E)x`、`?:` に名前の印を付けている |
| delegate 型の既定値は、Func の型ごとに覚える | 同じ引数の型で既定値の違う delegate 型が 2 つあると、先に宣言したほうの既定値が使われる | delegate 型は `Func<...>` の別名にしている |

## 対応した書き方

最初の調査（構文解析だけ）で見つけた 10 件と、そのあとコンパイルと実行で見つけたもの。

| # | 書き方 | 対応 |
|---|---|---|
| 1, 9 | フィールドやメソッドを持つ例外クラス、例外クラスの継承 | `Exception` を継承したクラスは、組み込みの中継クラス `ScriptExceptionRelay` を使うスクリプトのクラスになる。`catch (MyError e)` はスクリプトのクラスで判定する。`throw;` もできる |
| 2 | static プロパティ | getter に本体があれば関数 `Class.get_Name` になる。`{ get; set; }` は static フィールドになる |
| 3 | クラスの中での `delegate` 型の宣言 | トップレベルと同じく `Func` / `Action` の別名にする。既定値も使える |
| 4 | `var` を変数名に使う | 名前か `(` が続くときだけキーワードとして扱う |
| 5 | `sizeof(int)` | 組み込みの値型は定数にする |
| 6 | `lock` 文 | `Monitor.Enter` / `Exit` と try / finally に置き換える |
| 7 | ジェネリック型の中の入れ子型（`Dictionary<K, V>.KeyCollection`） | 型を書ける場所すべてで使える |
| 8 | `delegate` の引数に `out` / `ref` | 引数を `Ref<T>`（値を入れる箱）にする。呼び出し側はスクリプト関数と同じく箱を渡す |
| 10 | 入れ子の型を `Outer.Name` と書く | 名前が重ならなければ `Name` に置き換える |
| - | enum の値の `ToString()`、文字列の連結、補間、`object` として渡す（`string.Format`） | 実行時は int のまま。enum 型で宣言した変数・フィールド・引数、`E.A`、`(E)x` を文字列や object にするときだけ、名前の表を引く（`ScriptEnums.Name`） |
| - | static フィールドを、それより前に宣言したクラスや関数から使う | static フィールドを、スクリプトの最初で宣言する |
| - | static フィールドの初期化の順序 | 初期化はスクリプトの最初でまとめて行う。ほかのクラスを使うクラスは、使われるクラスの後に初期化する |
| - | スクリプトのオブジェクトの `GetType()` / `GetHashCode()` / `Equals()` | クラスで宣言していなければ object のものを呼ぶ |
| - | ホストから見たスクリプトのオブジェクトの `ToString` / `Equals` / `GetHashCode` | クラスで宣言していれば、それを呼ぶ（`string.Format`、`HashSet`、Dictionary のキー） |
| - | スクリプトのオブジェクトの配列に LINQ（`arr.OrderBy(a => a.key, cmp)`） | ラムダの引数を、要素のスクリプトの型として扱う |
| - | スクリプトのメソッドを delegate の値として変数に入れる（`D d = Method;`） | ラムダに置き換える |
| - | virtual メソッドの既定値の引数 | 呼び出し先が分かれる前に補う |
| - | スクリプトのクラスを `IEqualityComparer<T>` としてホストに渡す | アダプタを足した |

## 次にやるとよいこと

- 統合テストを SlimCs のテストに組み込む。MiniScript のソース（約 6,700 行）と TestSuite.txt をリポジトリに入れることになるので、ライセンス（MIT）の表記を確かめてからにする。
- IL2CPP で動かして時間を測る。
