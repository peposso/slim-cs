# SlimCs 高速化ロードマップ（2026-11-29 レビュー）

この文書は 2026-11-29 時点のコード全体レビュー（VM 生成器 / コンパイラ / ランタイム / ベンチ）で
見つかった高速化余地を、今後の作業指針として優先度順にまとめたものです。
数値はすべて **Windows x64 / .NET 10 (CoreCLR) の `quick`・`prof`** によるもので、
最終判断は IL2CPP（`unity/run-perf.ps1`）で行ってください。

- 対象コミット: `6c3171e`（virtual / override / abstract、base.M の未コミット差分を含む）
- 関連: `docs/PERF_NOTES.md`（個別の知見）、`bench/ops_baseline.txt`（命令数ベースライン）
- レビュー時に `dotnet test -c Release` は 410 件成功。ソースは変更していない。

---

## 0. この文書の使い方

1. 下の「優先度」表から着手する。
2. 各項目の「検証」に書いた手順で **命令数（`prof --cmp`）→ IL2CPP 時間** の順に確認する。
3. 結果は `docs/PERF_NOTES.md` に追記し、この文書のチェックボックスを更新する。
4. 1 回の変更で VM のホット switch に足す case は **2〜3 個まで**。
   過去に case 追加だけで IL2CPP が +20% 悪化した例がある（`PERF_NOTES.md`）。

| 優先 | 項目 | 対象ワークロード | 期待 | コスト |
|---|---|---|---|---|
| A1 | `LdElem4 + Jcc` 融合 | QSort, AStar | −4〜12% | 小 |
| A2 | `MulAddI32` | Crc32, Dict | −6〜8% | 小 |
| A3 | I32/I64 変換の除去・融合 | Sieve | −15〜25% | 小〜中 |
| A4 | `LdChar`/`StrLen` 融合 | Fnv | −10〜20% | 小 |
| A5 | `LdOF4 + AddI32` 融合 | Stb | −3〜4% | 小 |
| B1 | 参照 1 個の構造体の非ボックス表現 | Stb | −10〜20% | 大 |
| B2 | スクリプトクラスの run アリーナ | BinTrees | −20〜30%? | 大 |
| C1 | トークン列キャッシュ（2 回パース対策） | Stb, Png | コンパイル −15〜25% | 小 |
| C2 | `LambdaHint` の全再コンパイル削減 | Png, MiniJson | コンパイル −30〜50% | 中 |

---

## 1. 計測結果サマリ

### 1.1 ベースライン（CoreCLR `quick`、1 回値。±10〜20% 動く）

| workload | native ms | SlimCs ms | 比 |
|---|---:|---:|---:|
| Loop | 0.235 | 2.330 | 9.9x |
| Fib | 0.230 | 2.579 | 11.2x |
| Float | 0.864 | 4.924 | 5.7x |
| Call（C#→script 1M） | 0.620 | 8.059 | 13.0x |
| Array | 0.509 | 7.804 | 15.3x |
| Lambda | 1.905 | 11.273 | 5.9x |
| Vector3 | 0.163 | 2.164 | 13.3x |
| MiniRay | 19.5 | 179.4 | 9.2x |
| BinTrees | 7.2 | 89.9 | 12.4x |
| QSort | 17.1 | 51.1 | 3.0x |
| Crc32 | 2.4 | 8.0 | 3.3x |
| Fnv | 1.3 | 6.8 | 5.2x |
| Sieve | 2.5 | 23.9 | 9.5x |
| Qoi | 0.64 | 10.0 | 15.8x |
| Png | 1.01 | 8.1 | 8.0x |
| Stb | 1.92 | 18.7 | 9.8x |

### 1.2 ボトルネックのモデル

現状のコストは大きく 3 つ。

1. **ディスパッチ（命令数）** — 数値ループは 1 命令あたり ~1.5〜2.5ns。
   同じ仕事をする命令を減らすのが最も確実。
2. **割り当て（ボックス / スクリプトクラス）** — `GC.GetAllocatedBytesForCurrentThread` の実測:
   - **BinTrees: 674,478 個/回、66.9MB/回**（TreeNode = `ScriptObject` 104B）
   - **Stb: 40,000 個/回、4.7MB/回**（`FakePtr<byte/int/short>` のボックス）
   - Png: 16,384 個/回（`Pixel`）
   `ScriptObject` は最小でも約 104B（header 16 + R0..R3 32 + Type 8 + RX 8 + VX 8 + V0..V3 32）。
3. **ホスト境界 / 再帰呼び出し** — Call 8ns/回、BinTrees の再帰は毎回 `CallF`（Save/Restore）を通る。

`prof` の「time」列は Hit 間ギャップ方式のため、割り当て命令や `Ext` の帰属がぶれる。
**命令数は `--cmp`、割り当ては `GC.GetAllocatedBytesForCurrentThread`、時間は IL2CPP** を正とする。

### 1.3 命令ペア（`prof` の動的命令比、融合候補）

```
MiniRay   MulAddF32>MulAddF32 8.6%; RetF>MovJmp12 5.8%; Mov4>CallGo 5.8%; CallW>RetF 5.8%
Fannkuch  AddI32Imm>JLtI32 7.4%; IncI32>AddI32Imm 7.4%; LdElem4>CpElem4 7.4%; CpElem4>StElem4 7.4%
NBody     LdElem8>LdElem8 9.5%; LdElem8>SubF64 9.5%; SubF64>LdElem8 6.3%; LdElem8>MulF64 6.3%
BinTrees  JmpIf>CallF 12.0%; ConstRef>MovRef 6.1%; LdOFRef>JmpNotNull 6.0%
AStar     JNeI32Imm>Const4 4.8%; LdElem4>JGeI32 2.6%; LdElem4>JEqI32Imm 2.0%
QSort     AddI32Imm>LdElem4 6.5%; LdElem4>JGtI32 6.5%; IncI32>LdElem4 5.7%; LdElem4>JLtI32 5.7%; LdElem4>JLeI32 3.9%
Crc32     ShrU32>XorI32 8.3%; AddI32>ShrU32 8.3%; MulI32>AddI32 8.3%; LdElem4>ShrU32 8.3%
Fnv       MulI64>IncI32 12.3%; XorI64>MulI64 12.3%; LdChar>I32ToI64 12.3%; StrLen>JLtI32 12.3%
Sieve     I32ToI64>AddI64 12.4%; I32ToI64>JLeI64 12.4%; I64ToI32>StElemU8 12.4%
Dict      CallD>AddI32Imm 12.2%; MulI32>AddI32 12.2%; AddI32>ShrU32 12.2%
MiniJson  JEqI32>JEqI32 9.1%; LdOFRef>CallD 8.3%; MovRef>CallGo 5.3%
Stb       LdOFRef>LdOF4 7.1%; LdOF4>AddI32 5.6%; JmpIf>MovRef 3.2%; AddI32>LdElemU8 2.8%
```

---

## 2. 優先度 A: VM 命令融合

### A1. `LdElem4` + 比較分岐（QSort / AStar）

- **パターン**: `LdElem4 tmp arr idx; J{Lt,Le,Gt,Ge,Eq,Ne}I32[Imm] tmp x target`
- **出る場所**: `while (a[i] < p)` / `while (a[j] > p)` / `if (a[i] == x)`。
  QSort で動的命令の約 16%（JLt 5.7 + JGt 6.5 + JLe 3.9）、AStar で約 4.6%。
- **案**: `J{Lt,Le,Gt,Ge,Eq,Ne}Elem4 arr idx x target` を追加。境界チェックは現行の
  `chk()` と同じ `a == null || (uint)i >= (uint)a.Length` を命令内で行う。
- **実装箇所**: `Compiler.EmitJump`（`_lastInc`/`_lastAdd` と同じ「直前 1 命令」判定）と
  `tools/gen_vm.py`。`LdElem8`/`LdElemU8` は必要になってから。
- **期待**: QSort −8〜12%、AStar −3〜5%（1 命令 ≈ 1.5ns の概算）。
- **罠（重要）**: 元の評価順は「ロード → 右辺評価 → 比較」。融合すると「右辺評価 → ロード＋比較」に
  なるため、右辺に副作用（同じ配列・インデックスを書き換える呼び出し）があると意味が変わる。
  **右辺が副作用のない単純スロットのときだけ**融合する（`IntoCondition` で AST を見てフラグを渡す）。
- **検証**: `prof --cmp` で QSort の総命令数が ~16% 減ること、IL2CPP で QSort/AStar が悪化しないこと。

### A2. `MulAddI32`（Crc32 / Dict）

- **パターン**: `MulI32 tmp a b; AddI32 dst dst tmp`（LCG / ハッシュ）
- **既存**: `MulAddF32/F64` はあるが I32 版がない。
- **案**: `MulAddI32 dst a b c` = `dst = a * b + c`（ラップアラウンドは C# の unchecked と同じ）。
  `MulSubI32` / `SubMulI32` も同枠で。
- **期待**: Crc32 −6%、Dict −8% 程度（8〜12% の命令削減）。
- **検証**: `prof --cmp` の Crc32/Dict、IL2CPP 全体（Loop/Float が悪化しないこと）。

### A3. I32/I64 変換の除去・融合（Sieve）

最も効く可能性がある。Sieve の内側ループは

```
I32ToI64 (i) → AddI64 → I32ToI64 (n) → JLeI64 → I64ToI32 → StElemU8
```

で、変換が動的命令の ~37% を占める。

1. **インデックス変換の省略（VM 変更なし）**
   `StElemU8` / `LdElem*` はインデックスを `*(int*)(s + ip[i])` で読む。
   `(int)j` が配列インデックスにだけ使われるなら、`I64ToI32` を消して long スロットを
   そのまま渡せる（下位 32bit の切り捨てと一致）。
   → `CompilerArrays.EmitElem` で「インデックス式が I64→I32 キャストなら元スロットを使う」。
2. **I32 オペランド版の I64 命令**
   `AddI64I32 dst a b`（b は int スロットを符号拡張）と `JLeI64I32`。
   `j += i`, `j <= n` の 2 変換が消える。
3. **簡易 LICM**
   `for (long j = (long)i * i; j <= n; j += i)` の `(long)i` と `(long)n` は内側ループ不変。
   ループ内で同じ変換を検出したらループ前に 1 回だけ出す（IR なしでも可能な限定版）。

- **期待**: Sieve −15〜25%。
- **検証**: Sieve の命令数が 30% 以上減るか。`prof --cmp` は Sieve の n が固定なので比較可能。

### A4. `LdChar` / `StrLen` の融合（Fnv）

- **パターン**: `for (i...) { c = s[i]; h = (h ^ c) * p; }` と `i < s.Length`。
- **案**:
  - `LdCharI64 dst str idx`（char を long スロットへゼロ拡張で読む）で `LdChar + I32ToI64` を 1 命令に。
  - `StrLenJLtI32`（`JLtI32 idx len target` と `StrLen` の融合）で長さ読み＋分岐を 1 命令に。
- **期待**: Fnv −10〜20%（12.3% + 12.3%）。
- **注意**: `LdChar` は null/範囲チェックを持つので、融合版でも同じ位置で例外を出すこと
  （`VmHelpers.ThrowIndex` に `s - 24` を書く現行方式を維持）。

### A5. `LdOF4 + AddI32`（Stb）

- **パターン**: `x = o.f + y` / `x += o.f`。Stb で `LdOF4>AddI32` 5.6%。
- **案**: `AddOF4 dst obj off src`（`dst = *(int*)(payload+off) + src`）と `AddFld4`（ホストクラス版）。
  フィールド読みの null チェックは命令内に残す。
- **期待**: Stb −3〜4%。`LdOFRef>LdOF4`（7.1%）は 2 読みなので別命令にはしにくい。
- **注意**: 既存 `LdOF4` の Ext 版（`LdOF4X`）と対になる `AddOF4X` は作らない（case が増える）。

### A6. `LdElem8` の二項演算（NBody）

- **パターン**: `dx = x[i] - x[j]` の `LdElem8; LdElem8; SubF64`。
- **案**: `SubElem8 dst arrA iA arrB iB`（境界チェック 2 回を命令内で）。
  NBody の `LdElem8>LdElem8` 9.5% + `>SubF64` 9.5% の一部が消える。
- **期待**: NBody −3〜5%。ただし NBody は `Math.Sqrt`（CallW）と float 演算が支配的なので優先度は低め。

### 融合を入れるときの運用

- `tools/gen_vm.py` の `add(...)` に追加 → `python tools/gen_vm.py` → `Op.g.cs`/`Vm.g.cs` 再生成。
- **一度に 2〜3 個まで**。`tools/check_vm_layout.py` で `Vm.Exec` が `top` レイアウトか確認。
- 計測は `prof --cmp`（命令数、安定）→ IL2CPP `run-perf.ps1`（時間、ABBA）。
- `bench/ops_baseline.txt` は `prof --save` で更新し、PR ごとに `--cmp` を貼る。

---

## 3. 優先度 B: 呼び出し・割り当て

### B1. 参照 1 個の構造体を非ボックス化（Stb の最大の構造的コスト）

- **事実**: Stb は 1 デコードで 40,000 個の `FakePtr<T>` ボックスを作る。
  `FakePtr<T>` は `T[] _array` + `int Offset` だけの構造体だが、
  `IsBoxed`（参照を含む構造体）なので毎回 `ScriptObject`（~104B）になる。
- **案（本命）**: 「参照フィールドが 1 個以下・非マネージド部が 8B 以下」の構造体を
  **ref スロット＋値スロットのペア**として表す新しい Kind（例: `Kind.RefPair`）。
  - `LdOFRef` / `LdOF4` を専用の 2 スロット操作に置き換える。
  - ホストへ渡す / `T[]` に格納する / `object` に入れる箇所だけ再ボックス化。
  - `is` / キャスト / 仮想呼び出しの対象外にする（`ScriptObject` 前提の箇所を洗い出す）。
- **案（代替・より一般）**: エスケープ解析によるローカルスカラー化。
  `InPlaceNames` / `InPlaceInfo` の解析基盤が既にあるので、
  「このボックスはフレーム外へ出ない」を判定できれば `new FakePtr` の割り当てを消せる。
- **期待**: Stb −10〜20%。IL2CPP では「割り当て＋ゼロ初期化＋GC 圧」が CoreCLR より効く可能性。
- **検証**: 割り当て個数（40k → 数個）と Stb の IL2CPP 時間。

### B2. スクリプトクラスの run アリーナ（BinTrees）

- **事実**: BinTrees 1 回で 674,478 個の TreeNode ボックス、66.9MB。
- **案**: `Frame` が `ScriptObject[]` のチャンクを持ち、run 内の `NewObj` をバンプ確保する。
  run 終了時にリセットするが、**スクリプトオブジェクトが run の外へ漏れない**ことが条件:
  - 戻り値の型がスクリプトクラス/その配列/object でない
  - ホスト呼び出しの引数・グローバル・デリゲート捕獲に入らない
  - スクリプト配列の要素としても run 内だけ
  型単位のエスケープ解析で「閉じた型」だけを対象にするのが安全。
- **期待**: BinTrees −20〜30% の可能性。ただし安全性の設計コストが大きい。
- **代替**: まずは `ScriptObject` の生成を `RuntimeHelpers.GetUninitializedObject` 相当で
  フィールド初期化を省く、`StructFields` の再帰 `Alloc` をやめる、など小粒から。

### B3. `FreshFrames`（キャプチャ付きスクリプト）のフレーム再利用

- `ScriptProgram.RentSlow` は `FreshFrames` が立つと **run ごとに `Frame` を new + 全ゼロ埋め**する。
- ラムダが run の外へ出ない（ホストに渡さない・返さない）ならフレームを再利用できる。
- まず「run 内でだけ使われるラムダ」を判定して `FreshFrames` を立てない絞り込みから。
- **期待**: キャプチャ付きスクリプトを毎フレーム呼ぶ用途で効く（今回のベンチでは 1 回呼びなので未計測）。

### B4. virtual 呼び出しの分岐連鎖（直近コミット `6c3171e`）

- `JTypeEq` の線形チェーンは派生クラス数に比例する。派生 1〜2 個なら現状が最速。
- 3 個以上 / ホットループ内なら **メソッドスロット方式**を検討:
  `ScriptType` に仮想メソッド番号を持たせ、`Methods[slot]` を 1 回ロードして `CallD`。
  `JTypeEq`×N + 直接 CallF とのクロスオーバーを IL2CPP で測る。
- 併せて `CompilerStructs.VirtualCall` の「派生クラス→実装」対応表を
  `(owner, method)` 単位でキャッシュする（現状は呼び出し箇所ごとに `_classList` 全走査）。
- **base.M 差分のレビュー結果**: 実装は正しい（`MethodOwner` が基底を遡る、`HasThis` で非仮想、
  `VirtualCall` を通らない）。`Bind(self)` の `Type` が未設定のまま `Into` に渡る経路がないかだけ確認。
  追加テスト（`base.F() + 10` の連鎖、`base.G()`）は妥当。

### B5. 再帰呼び出し（`CallF`）のコスト

- BinTrees の再帰は毎回 busy=1 で `CallF`（Save/Restore + CallRec push）を通る。
  `EmitFuncCall` は自己再帰なら live スロットだけ Save しており、既に最適化済み。
- 追加で効きそうなのは `PushSlow` の `CallRec` を call stack の int 3 個に畳むこと（`Depth`/配列インデックス削減）。
  効果は数 % 程度、優先度は低い。
- フレーム領域を再帰深さごとに分ける案は、ラムダのスロットがフレーム絶対オフセットで
  キャプチャも直接参照するため現実的でない（設計変更が必要）。

---

## 4. 優先度 C: コンパイル時間

Stb の内訳（JIT が温まった状態）: **parse1 24ms / pass1 29ms / parse2 10ms / pass2 25ms**。

### C1. トークン列キャッシュ（2 回パース対策）

- `Compiler.Compile3` はソースを 2 回パースする（バインダが AST を書き換えるため）。
- `Lexer.Lex` + `ParserGenerics.Expand` + `Parser.Scan` を 1 回だけ実行し、
  パースごとに `List<Token>` をコピーして渡す（`Parser` は `>>` 分割でリストを書き換えるので共有不可）。
- `ScanInfo` の `ConditionalWeakTable<List<Token>, ScanInfo>` も共有トークン列でヒットする。
- **期待**: コンパイル −15〜25%（parse2 と Scan の再計算が消える）。

### C2. `LambdaHint` による全再コンパイルの削減

- `Compiler.Compile2` はラムダの引数型が 1 つ決まるたびに parse + 2 パスを最初からやり直す。
- Png（`MkLambda` 3.3%）や MiniJson のコンパイル時間はこれの可能性が高い。
- 対策:
  - トークン列キャッシュ（C1）を効かせる。
  - パス 1 で見つけたヒントをパス 2 に持ち越す / ラムダ型を事前スキャンする。
  - 最悪でも「ヒント辞書が増えたら再パースだけはしない」ようにする。
- **期待**: ラムダ多用スクリプトでコンパイル −30〜50%。

### C3. `PoolIndex` の線形探索

- `List<object?>.IndexOf` は pool 388 件 × 数万回で O(n²)。
- `Dictionary<object,int>` 化は理論上効くが、私の計測ではノイズに埋もれた（median 180ms vs 182ms）。
  **大規模スクリプト用の保険**として低リスクで入れてよい。null キーだけ別扱いにする。
- 注意: `Type`/`Delegate`/`string`/boxed 値の等価性は `IndexOf` と同じ
  `EqualityComparer<object>.Default` なので、意味は変わらない。

### C4. `InlineBlockCall` の予算化

- `InlineTokens = 80`（1 関数の本体サイズ）と `InlineDepth = 3` はあるが、
  **呼び出し箇所ごとに `Parser.ReparseBlock` する**ため、呼び出し回数の上限がない。
- 小さな関数を大量に呼ぶコードでコンパイル時間・コードサイズが膨らむ。
- 関数ごとに「最大 N 箇所」または「合計 M トークン」の予算を入れる。
  Stb の −25% は維持しつつ病的ケースを防ぐ。

### C5. `FindExtensions` の全アセンブリ走査

- CoreCLR 初回 +80ms / IL2CPP 11.5ms（既知）。初回のみなので許容。
- `using` 名前空間ごとの遅延構築にするとさらに縮むが、優先度は低い。

---

## 5. 小さい改善（まとめて 1 回の計測で）

- **`Ext` のホット部分を `case Op.Ext:` 内でインライン化**:
  Stb は `LdOF4X` 75k / `LdOFRefX` 32k / `StOF4X` 31k / `ToI16` 36k が `VmExt.Run` 経由（4〜7ns）。
  case を増やさず `case Op.Ext:` の中で「sub < 4 ならインライン、それ以外は `VmExt.Run`」を試す。
- **`ToI8`/`ToI16` の冗長変換除去**: 直後の `StElemU8` / `StU8` が切り捨てるのでキャストを省略。
- **`LdOF4` の null チェック省略**: スクリプトクラスのメソッド内 `this.f` は非 null 保証。
  `LdOF4N` を検討（case 増加とのトレードオフ）。Stb の LdOF4 は 120 万回/回なので効けば 1〜2%。
- **`_code` の二重保持**: `ScriptProgram` は `int[] _code` と `_codePtr` の両方を持つ（Stb で 280KB×2）。
  `Disassemble` 用なのでデバッグ時以外は `ToArray` を捨てる。
- **`Prof` の安全化**: `Ops`/`Ticks`/`Pairs` は 1024 固定。Ext サブ命令を個別計測するなら
  `Prof.Hit` に `op < 1024` ガードを入れ、900+sub などのマッピングを使う（レビュー時に一時使用）。
- ~~`bench/ops_baseline.txt` は未追跡~~ → コミット済み。

---

## 6. 検証手順（必須）

1. **命令数**: `dotnet run -c Release --project bench/SlimCs.Benchmarks -p:DefineConstants=SLIMCS_PROF -- prof --cmp`
   - 命令数はコード配置ノイズの影響を受けないので、融合の効果判定はまずこれ。
2. **割り当て**: `GC.GetAllocatedBytesForCurrentThread` と `GC.CollectionCount(0)`。
   `quick` の `Work` に一時的に挟む（レビュー時はそうした）。
3. **IL2CPP**: `./unity/run-perf.ps1`（ABBA、前回ビルドと交互）。
   - `-All` は 20 分程度。まず `-Only` で対象だけ。
   - 同一コードでも ±5〜10% 動く。**10% 未満の差は判断しない**。
4. **レイアウト**: `tools/check_vm_layout.py <player dir>` で `Vm.Exec` が `top` か確認。
5. **テスト**: `dotnet test -c Release`（現状 410 件）。

### ワークツリーで試す場合

```powershell
git worktree add ..\SlimCs-exp HEAD
cd ..\SlimCs-exp
# 変更 → dotnet run -c Release --project bench/SlimCs.Benchmarks -- quick
# 終わったら
git worktree remove --force ..\SlimCs-exp
```

---

## 7. 実装チェックリスト

- [x] A1 `LdElem4 + Jcc`（副作用なしの右辺のみ）
- [x] A2 `MulAddI32`
- [x] A3-a インデックスの `I64ToI32` 省略
- [x] A3-b → 変換は A3-a/c で消えていたので、代わりに `AddJLeI64` / `AddJLtI64`（Sieve -11%）
- [x] A3-c 簡易 LICM（変換のループ外 hoist）
- [x] A4 `StrLenJLtI32` → `.Length` のループ外出しで代替 (`LdCharI64` は未実装)
- [x] A5 `AddOF4` (`AddFld4` は未実装)
- [x] A6 `SubElemF64`（`a[i] - b[j]`、NBody 内側ループ 31 → 25 命令、IL2CPP −9〜15%）
- [x] B1 → 汎用の box の使い回し (Recycle) と戻り値 box (sret) で代替 (Stb の割り当て −73%)
- [ ] B2 run アリーナ → 見送り（BinTrees の NewObj は時間の 22%、CallF/RetF/RetJ が 70%。§8）
- [ ] B3 `FreshFrames` の絞り込み
- [ ] B4 virtual のメソッドスロット方式（派生 3 個以上のとき）
- [x] C1 トークン列キャッシュ（`Parser.Prepare` を 1 回、パースごとにコピー。IL2CPP StbCompile −8〜10%）
- [ ] C2 `LambdaHint` 再コンパイル削減
- [ ] C3 `PoolIndex` の Dictionary 化
- [ ] C4 インライン予算
- [ ] 小改善（Ext インライン、変換除去、`LdOF4N`、`_code` 解放）

---

## 8. 試して効果がなかったもの（再試行不要）

- **再帰呼び出しの退避先を `LamSaved` から Frame の連続スタックへ**（B5、2026-11-29）
  - 値は native メモリ、参照は `object?[]` に LIFO で積む（free list / fixed / `CallRec.Sv` なし）。
  - CoreCLR prof: BinTrees の CallF 16.8 → 20.0 ns/op、RetF 18.3 → 17.7（変化なし）。IL2CPP (ABBA 7 回): BinTrees 157 → 207 ms (**+32%**)。取り消し。
  - 退避オブジェクトの再利用は既に効いていて、呼び出しのコストは別の所（ヘルパー呼び出しそのもの・分岐）にある。
  - B2（run アリーナ）は prof で NewObj が BinTrees 時間の 22% しかないため未着手（CallF/RetF/RetJ が 70%）。

- **定数の 2 のべき乗での int の割り算・剰余をシフトの命令にする**（`DivPow2I32` / `RemPow2I32`、2026-11-29）
  - MiniRay の DivI32 は 488 万回 (5.7%)。命令数は同じで、1 命令の中身が idiv からシフトになる。
  - IL2CPP Win (ABBA 7 回): 143.37 → 143.65 ms (+0.2%)。割り算のコストは、1 命令ごとのディスパッチに比べて目立たない。
  - VM の case が 2 つ増えるだけなので、採用しない。
- **大きな関数の呼び出しを軽くする**（検討のみ）
  - MiniRay の D は 1 回の呼び出しで約 1,000 命令を実行し、呼び出しの命令は 5 つ程度 (0.5%)。軽くしても効果がない。

- **`ScriptObject` のインライン容量削減**（`InlineRefs` 4→2, `InlineBytes` 32→16、オブジェクト 104B→72B）
  - ワークツリーで実装して BinTrees / Stb / Png / Qoi を ABBA 風に計測。
  - BinTrees の中央値 73〜82ms（変更後） vs 75〜81ms（変更前）、Stb は 23.7ms vs 20.7ms と
    **安定した改善なし**。割り当て「回数」が支配的で、サイズ削減では効かない。
  - 逆に参照 3〜4 個のクラスは RX 配列が増えるため、採用しない。
- **`PoolIndex` の Dictionary 化**（単体計測）
  - median 180ms vs 182ms でノイズ内。C3 として保険に入れるのは可だが、単独の改善としては期待しない。
  - なお、この計測は JIT 階層化の影響を受けたため、ウォームアップを増やした専用ハーネスで再測する価値はある。

---

## 9. 付録: レビュー時に使った一時計測（再現用）

### 命令ペアの取り方

```powershell
dotnet run -c Release --project bench/SlimCs.Benchmarks -p:DefineConstants=SLIMCS_PROF -- prof --cmp
```

`Prof.Pairs[_prev*1024 + op]` が「直前命令→現命令」の動的回数。
Ext サブ命令まで見たい場合は `VmExt.Run` の先頭で
`#if SLIMCS_PROF Prof.Hit(900 + *ip); #endif` を一時挿入する（`Prof.Hit` の範囲ガードが必要）。

### 割り当ての取り方

```csharp
var f = SlimScript.Compile<int, long>("n", src); f(n); // warmup
long b0 = GC.GetAllocatedBytesForCurrentThread();
var r = f(n);
long b1 = GC.GetAllocatedBytesForCurrentThread();
// (b1 - b0) / 1024.0 / 1024.0 MB
```

`ScriptType.Alloc()` に一時的な型別カウンタを入れると、どのクラス/構造体が何個作られているか分かる
（レビュー時: `FakePtr<byte>=29,848`, `FakePtr<int>=6,913`, `FakePtr<short>=3,481` / 1 run）。

### 注意

- `quick` の 1 回値は JIT 階層化で大きく動く。**ウォームアップ後に同一プロセスで中央値**を取る。
- `prof` の time 列は Hit 間ギャップの帰属なので、割り当て・`Ext` の内訳には使わない。
  命令数（`--cmp`）と割り当てバイト数、IL2CPP 時間を分けて見る。
