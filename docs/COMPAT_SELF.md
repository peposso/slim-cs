# 互換性調査: SlimCs のソースを SlimCs で動かす

SlimCs 自身のソース（`src/SlimCs`、50 ファイル、約 23,000 行）を `SlimScript.Compile` に渡し、どこまで通るかを調べた。

## 結論（2026-12-03 時点）

- **全体は動かない。** VM と呼び出しの経路（`Vm.g.cs`、`PtrInvokers.cs` など 17 ファイル）は `unsafe`、ポインタ（`byte*`）、関数ポインタ（`delegate*`）、`Unsafe.As` で書かれている。SlimCs にはポインタがないので、ここは対象外。
- 対象にしたのは字句解析と構文解析（`Lexer.cs`、`Ast.cs`、`Parser.cs` など、ポインタをほぼ使わない部分）。
  - `Lexer.cs` は約 520 行目まで通る（下の「止まっているところ」）。
  - `Ast.cs` まで通り、`AstWalk.g.cs` で止まる。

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
| `ReadOnlySpan<char>` の `Slice`（スクリプトでは string） | メソッドがないエラー。`Substring` にする |
| `FormattableString.Invariant($"...")` | 補間文字列をそのまま使う（数値は現在のカルチャで書かれる） |

## 止まっているところ

| 書き方 | 箇所 | 必要なこと |
|---|---|---|
| `Span<char>` を `ReadOnlySpan<char>` に入れ、あとから中身を書き換える | `Lexer.LexNumber` | スクリプトでは `ReadOnlySpan<char>` は string、`Span<char>` は char[] なので、同じメモリを指す別名にならない。`ReadOnlySpan<char>` も配列の span（配列・開始・長さ）として扱う必要があり、既存のスクリプトへの影響が大きい |
| switch 文の型パターン（`case AssignExpr x:`） | `AstWalk.g.cs`（以降 `Parser.cs` にも多い） | switch 文で、型で分ける case を if の連鎖に置き換える |
