# アロケーション（GC）最小化の提案

作成: 2026-11-29 / 対象: `src/SlimCs`（行番号は作成時点のもの）

SlimCs は「ゼロアロケーション / ゼロボクシング」を掲げているが、確認できたのは
**単純なループと `Compile` 直呼び**の範囲だけだった。本文書は実際に割り当てを測定し、
どこで GC が発生しているか・どう直すかを優先度付きでまとめたもの。

- 計測: CoreCLR .NET 10 / Windows x64 / Release / `GC.GetAllocatedBytesForCurrentThread()`
- 方法: 1 回ウォームアップ後、同じ呼び出しを 10 回繰り返した差分（1 呼び出しあたりのバイト数）
- IL2CPP の数値は環境で変わる（特に `CallD` / `CallR` の選択）。末尾の「IL2CPP での測り方」を参照

---

## 1. 実測結果（1 呼び出しあたり）

| ケース | 割り当て | 判定 |
|---|---:|---|
| 通常ループ（`for` + 算術） | **0 B** | 現状で達成 |
| `Compile<int,int>` の連続呼び出し | **0 B** | 現状で達成 |
| ローカル関数 `G(x)` ×100 | **0 B** | 現状で達成 |
| ホスト delegate 呼び出し ×10 | **0 B** | 現状で達成 |
| `List.Add` ×10 / `dict[i]=i` ×10 | **0 B** | 現状で達成 |
| 配列 `foreach` | **0 B** | 現状で達成 |
| `CallD`（delegate invoker） | **0 B** | 現状で達成 |
| キャプチャ付きラムダ（ローカルで 100 回呼ぶ） | **560 B** | `FreshFrames` |
| キャプチャ付きラムダをホストへ返す | **504 B** | `FreshFrames` |
| 再入（script → host → 同じ script）10 段 | **338 B / 段** | 再入フレーム |
| `foreach List<int>`（要素数 0〜100 で不変） | **40 B / ループ** | 列挙子 box 1 個 |
| `foreach Dictionary<int,int>` | **48 B / ループ** | 列挙子 box 1 個 |
| `foreach HashSet<int>` | **40 B / ループ** | 列挙子 box 1 個 |
| script 関数の `ref` / `out` 引数 | **24 B / 呼び出し** | `Ref<T>` セル |
| `CallR`（リフレクション、`Math.Max(n,1)`） | **約 1,984 B** | 最終手段のコスト |
| `Evaluate<int>`（結果が object 型） | **24 B** | 結果の box |
| `object o = i`（ループ内） | **24 B / box** | 仕様（boxing） |
| script クラス `new` | **約 104 B / 個** | 仕様（1 オブジェクト） |
| struct（参照フィールド入り）`new` ×10 | **88 B / 個** | `Renew` の一時 List |
| `s += "x"` ×100 | **12,576 B**（O(n²)） | 文字列連結 |

**0 B を確認できた範囲は設計どおり**。問題は「フレームを作り直す経路」「1 ループ 1 box」
「呼び出しごとのセル/配列」「文字列連結」に集中している。

---

## 2. 内訳（なぜそのバイト数か）

### 2.1 `FreshFrames`（キャプチャ付きラムダ）: 504〜560 B/呼び出し

`ScriptProgram.FreshFrames`（`ScriptProgram.cs:155`）は、**プログラム内に 1 つでも
外側変数を読むラムダがあると、毎回の run で新しい `Frame` を作る**。
`Compiler.cs:892` で `l.LamDepth < _lamDepth` を見た時点で立てるだけで、
デリゲートが本当に外へ漏れるかは見ていない。

1 個の `Frame` が確保するもの:

| 内容 | 目安 |
|---|---:|
| `Frame` オブジェクト本体 + ファイナライザ登録 | 約 80 B |
| `Refs`（`object?[refs + 1]`） | 32〜128 B |
| **`Calls = new CallRec[8]`**（`ScriptProgram.cs:68`、`CallRec` = 24 B） | **208 B** |
| `MkLambda` が作る `Lam` + `Delegate` | 約 100 B |
| `Marshal.AllocHGlobal` ×2（GC ではないが malloc + free） | — |

さらに `FreshFrames` は `_frame` を保持しないので、**run ごとに Frame がファイナライザ行き**になる。
1M 回呼ぶと 1M 回のファイナライズ + 2M 回の malloc/free が発生する。

### 2.2 再入フレーム: 338 B/段

`Rent()` は `_busy` のとき `RentSlow()` で新しい `Frame` を作る（`ScriptProgram.cs:193-207`）。
script → C# → 同じ script のコールバックは珍しくない（Unity のイベント、プロパティ、
`List.Sort` の比較関数など）ので、ここも上と同じ 1 Frame を毎回捨てている。

### 2.3 `Frame.Calls` の 208 B は常に確保される

`CallRec[8]` は「遅い呼び出し（再帰・`CallL`・`CallF`）が来たとき」にしか使わないのに、
`Frame` のフィールド初期化で必ず確保している。1 回も再帰しないスクリプトでも 208 B を払う。

### 2.4 `foreach` の列挙子 box: 40〜48 B/ループ

`CompilerArrays.cs:358` は「`IEnumerable<T>` なら列挙子方式」を選ぶ（`List<T>` は
CoreCLR で Count + インデクサより速いため）。その `EnumBegin` は
`Func<object, object>`（`DelegateInvokers.cs:95-102`）で**構造体列挙子を object に box**する。
要素数に関係なく **ループ 1 回につき 1 box**。

### 2.5 script 関数の `ref` / `out`: 24 B/呼び出し

`CompilerLambda.cs:366-391` が「out / ref 引数ごとにセルを 1 個作る」とおり、
`SlimCs.Ref<T>`（`Ref.cs:5`）を `new` する。ホスト呼び出しの ref/out はフレームアドレス
（`LdAddr`）で 0 B なので、**script 関数の ref/out だけがセルを確保している**。

### 2.6 `CallR`: 約 2 KB/呼び出し

`Interop.cs:334` が呼び出しごとに `new object?[args]` を作り、値引数と戻り値を box する。
`CallD`（0 B）や生成ラッパーに比べて 2 桁重い。`CallR` は
「引数 4 個超・byref・ジェネリック・インターフェースの構造体戻り値」などで落ちる最終手段。

### 2.7 文字列連結: O(n²)

`Op.Concat`（`Vm.g.cs:155`）は 2 文字列を連結するだけ。ループ内の `s += e` は
毎回新しい文字列を作るため、100 回で 12.5 KB、1000 回で約 1.2 MB になる。

### 2.8 struct の `Renew`: 88 B/個

`ScriptObject.Renew`（`ScriptObject.cs:72-89`）は、struct フィールドを退避するために
**毎回 `new List<ScriptObject?>()`** を作る（`ScriptObject.cs:82`）。box 自体を再利用しても
この List が残る。

---

## 3. 提案（優先度順）

### P0-1. `Frame.Calls` を遅延確保（-208 B / フレーム）— **済 (2026-11-29)**: キャプチャ付きラムダ 560 → 320 B（`AllocTests`）

`public CallRec[] Calls = new CallRec[8];` を `CallRec[]? Calls;` にし、`PushSlow` の先頭で
`??= new CallRec[8]` する。`Unwind` / `ReturnSlow` は `Calls!` を読む（`PushSlow` の後だけなので安全）。

- 効果: `FreshFrames` 504→約 300 B、再入 338→約 130 B。再帰しないスクリプトは 0 B。
- リスク: 小さい。`Depth == 0` のとき `Calls` を触らないことを確認する。
- テスト: 既存のゼロアロケーション試験に「キャプチャ付きラムダ」を追加して 300 B 以下を確認。

### P0-2. 列挙子 box の再利用（-40〜48 B / ループ）— **済 (2026-11-29)**: List / Dictionary / HashSet の foreach 0 B

実装: `StructEnum` が空き box を 1 個持つ（`Interlocked.Exchange` で取得、`End` で返す）。使用中なら新しく box。
`EnumEnd` はスロットを null にする（2 回目の End が他のループの box を Dispose しない）。busy フラグは不要だった。

`StructEnum<TEnum,T>`（`DelegateInvokers.cs:83-92`）が box を 1 個保持し、`Begin` で
新しい列挙子を**その box の値へ上書き**する。

- `EnumBegin<TColl,TEnum>` の `Func<object,object>` を
  `Action<TColl, object>`（`Unsafe.As<byte,TEnum>(ref Payload(box)) = get(coll)`）に変える。
- box はアダプタ（プログラムの pool 内、実行中 1 個）に持たせる。
- 入れ子・再入で同じアダプタが同時に使われる場合は、`LamSaved` と同じように
  「使用中なら 2 個目を確保」する（`BusySlot` 方式）。
- 効果: List / Dictionary / HashSet の `foreach` が 0 B。要素数に依存しない。
- リスク: 入れ子ループの取り違え。`busy` フラグ + テストで担保。

### P0-3. `Ref<T>` セルのプール（-24 B / ref・out 呼び出し）

**見送り (2026-11-29)**: Rent / Return は静的メソッド呼び出しになり、IL2CPP で T ごとの AotHint が無いと `CallR`（約 2 KB / 回）に落ちる。24 B を減らして 2 KB を足す危険がある。

`Ref<T>` に `[ThreadStatic]` のフリーリスト（`Rent` / `Return`）を追加し、
`CompilerLambda.ExpandRefArgs` の `new Ref<T>()` を `Rent()` に、`After` の最後に
`Return()` を足す。

- 効果: script 関数の ref/out が 0 B（ウォームアップ後）。再帰では必要数だけ増える。
- リスク: セルが外へ漏れないこと（現状も `x`r.Value` として閉じている）。
  例外で Return されなくても GC されるだけ（プールが減るだけ）。
- 別案: script 関数の ref/out をホスト呼び出しと同じ「フレームアドレス渡し」に変える
  （0 B + 速いが、呼び出し規約の変更で影響大）。

### P0-4. `CallR` の引数配列をキャッシュ（-40 B / 呼び出し）

**見送り (2026-11-29)**: `CallR` は最終手段で、出ること自体がまれ（AotHint の不足は `MissingAotHint` で通知済み）。配列を減らしても 2 KB の大半は残る。

`Interop.cs:334` の `new object?[n]` をコールサイト（`CallSite` はプログラム内で静的）に
持たせ、使用中フラグが立っていなければ再利用する。再入時のみ新規確保。

- 効果: 2 KB → 約 1.94 KB。**本命は `CallR` を減らすこと**:
  コンパイル時に「`CallR` に落ちた」ことを `SlimBindings.MissingInvoker`（`MissingAotHint` と同様）
  で通知し、ホストが `SlimCsExport` / AotHint を足せるようにする。
- リスク: 再入で同じ配列を使い回すと壊れる → busy フラグ必須。

### P0-5. `Evaluate<T>` の直接変換（-24 B / 呼び出し）

**見送り (2026-11-29)**: 24 B は結果が object 型のスクリプト自身が値を box する分で、`Evaluate<T>` 側では消えない。

`ScriptProgram.Evaluate<TReturn>`（`ScriptProgram.cs:239-250`）は型が違うと
`BoxResult` → `ConvertResult` と box を経由する。`ResultType` ごとにフレームから
直接読んで数値変換する（int→double、enum→int など）ヘルパーを追加する。

- 効果: `Evaluate<int>` が object 結果のスクリプトで 24 B → 0 B。
- リスク: 変換規則を `Compiler.ConvertResult` と二重実装しないよう、共通の表を使う。

### P1-1. キャプチャ付きラムダのエスケープ解析（560 B → 0 B）

**第 1 段 済 (2026-11-29)**: 宣言された関数だけが外側の変数を読み、無名ラムダが 1 つもなく、関数が値として読まれない
（`h = G`、`l.Add(G)` などの emit がない）プログラムは `FreshFrames` にしない。デリゲートが run の外に出る経路はこの 2 つだけ
（`MkLambda` は無名ラムダと関数宣言でしか出ない。ホストが script を呼び返すのはデリゲート経由のみ）。
- ベンチ: AStar / MiniJson / Png / Qoi が `FreshFrames` でなくなった（Stb は残る）。関数が外側の変数を読むスクリプトは 0 B / run。
- テスト: `AllocTests.FunctionReadingOuterVariableReusesTheFrame` と、漏れる 4 経路（関数を値に、関数を呼ぶラムダ、ホストへ渡す、
  キャプチャ付きラムダ）が前の run の値を保つ `EscapingDelegatesKeepTheirRun`（判定を壊すと 4 件とも落ちることを確認）。
- IL2CPP (`-Base`, 7 回): AStar / MiniJson / Png / Qoi / Foreach / Dict に悪化なし（ノイズ内）。

**第 2 段 済 (2026-11-29)**: 宣言の初期化子でラムダを入れた変数（`Local.LamOnly`）が `g(...)` の呼び出し先としてしか読まれないなら、
そのラムダは run の外に出ない（`_calleeRecv` で呼び出しの読みを区別、それ以外の読みで `_anonLambda`）。`Func<int,int> g = x => x + k; g(i)` が 0 B。
- 漏れる経路（別変数へコピー、ホストへ渡す、呼ぶラムダを返す、再代入して返す）は `EscapingDelegatesKeepTheirRun` に追加。
- 残り: Stb はクラスのメソッドをデリゲートでフィールドに入れる（`idct_block_kernel = stbi__idct_block`）ので対象外のまま。
  オブジェクトが run の外に出ないことの解析が要る（P1-3 か、フィールド経由の到達解析）。


`FreshFrames` を「**外へ漏れるキャプチャ付きラムダがあるとき**」だけ立てる。

- 判定: ラムダ値が (a) ホスト呼び出しの引数、(b) フィールド / 配列 / クラスのメンバーへの保存、
  (c) `return`、(d) 外側変数（キャプチャ対象）への代入、のいずれかに到達したら「漏れる」。
  ローカル変数に入れて `CallL` で呼ぶだけなら「閉じている」。
- 実装: バインダでラムダ値の由来（ローカル → ラムダ）を伝播し、上記の使用で `_captures` を立てる。
  関数呼び出しに渡す場合は、呼び先が script 関数で inlining されるなら漏れない、など
  保守的に判定する（迷ったら漏れる扱い）。
- 効果: `Func<int,int> f = x => x + k; f(i)` のような形が 560 B → 0 B。
  `Where(x => x > k)` のようにホストへ渡すものは対象外（安全側）。
- リスク: 判定ミスは「フレーム再利用でラムダが壊れる」重大バグ。テストを厚くする。

### P1-2. 再入フレームのプール（338 B/段 → 約 0 B）

**済 (2026-11-29)**: `ScriptProgram._spare`（最大 16）。10 段の再入で 0 B（`AllocTests.ReentrantRunsReuseSpareFrames`、途中で例外が出ても再利用できる）。
上限 8 では 10 段で 2 個ずつ新規確保（272 B）になったので 16。

`!FreshFrames` のとき、`RentSlow()` の再入用 Frame をプログラムごとのフリーリストから取る。

- `Frame` は `Unwind(0)` で `Top` / `Calls` / `Depth` を戻し、`Return` でプールへ。
  `Refs` は次の run が上書きする（現状の `_frame` 再利用と同じ前提）。
- `FreshFrames` のときはプールしない（デリゲートが `Refs` を保持するため）。
- 効果: script → C# → script のコールバックが 0 B。malloc/free とファイナライザも消える。
- リスク: 非キャプチャのラムダでも「ホストがデリゲートを持ち続ける」ケースは現状と同じ
  スロット共有になる（既存の設計前提）。並列呼び出しは非サポートのまま。

### P1-3. 漏れるキャプチャ付きラムダ: キャプチャ環境の分離（504 B → 100 B 級）

**見送り (2026-11-29)**: P1-1 / P1-2 で AStar / MiniJson / Png / Qoi は 0 B になり、残るのはメソッドをデリゲートでフィールドに入れる Stb の形だけ。キャプチャ変数のアクセスが 1 段間接になる代償に見合わない。

`FreshFrames` の構造的な解決。キャプチャされる変数だけを
「run ごとの小さな環境（値配列 + 参照配列）」に置き、Frame 自体は再利用する。

- ラムダは環境だけを保持する（Frame 全体を生かさない）。
- キャプチャ変数のアクセスが 1 段間接になる（速度とのトレードオフ）。
- 効果: 1 run あたりの管理メモリが減り、`Marshal.AllocHGlobal` とファイナライザが消える。
- リスク: 大きい。P1-1 で足りない場合の第 2 段。

### P1-4. 文字列連結の StringBuilder 化（O(n²) → O(n)）

**済 (2026-11-29)**: `CompilerConcat.StringBuilderLoop`。ループの外で宣言した文字列ローカル s への `s += e`（文）だけがループ内の s の出現で、
ループに return / try / ラムダがなく、ループが try の中になく、s をラムダ・関数が使わないとき、ループの間 StringBuilder に Append（e は `"" + e` で
今の連結と同じ文字列化）し、ループの後で s に戻す。AST は一時的に書き換えて、コンパイル後に元に戻す（インラインで再コンパイルされても安全）。
- CoreCLR: `s += "x"` ×100 が 12.5 KB → 768 B。IL2CPP: `Concat`（2000 回）0.662 → 0.049 ms、AotHint の不足なし。
- テスト: `ConcatLoopTests`（書き換える形 8、書き換えない形 5: ループ内で s を読む / ラムダが読む / try / return / ループ 2 つ）。

ループ内の `s += e` を、ループの間だけ `StringBuilder` に溜めて最後に `ToString()` する。

- 条件: ループ内で `s` が (a) `+=` の左辺、(b) 代入の左辺、以外で読まれない
  （`s.Length`、メソッド引数、別変数への代入、return などがない）。条件を満たさなければ現状のまま。
- 効果: `s += "x"` ×100 が 12.5 KB → 約 0.3 KB。ログ / HUD / JSON 生成で効く。
- リスク: 観測点の見落とし（`try` / `finally` / ラムダ内）。最初は「ループ直下の単純な形」に限定する。

### P2-1. `ScriptObject.Renew` の一時 List を廃止（88 B → 約 40 B）

**済 (2026-11-29)**: struct フィールド 4 個までローカルに退避（5 個以上だけ List）。struct フィールド入り struct の作り直し ×10: 880 → 0 B（`AllocTests.StructWithStructFieldRenewedInPlace`）。

`ScriptType` に再利用可能な `ScriptObject?[]`（`StructFields.Count` 長）を持たせ、
再帰呼び出しでは深さごとに 1 本使う（`LamSaved` の `_free` と同じ方式）。

### P2-2. `object` ローカルの box 再利用（24 B/box → 0 B）

**見送り (2026-11-29)**: 既存の box の中身を書き換えるので、以前の値を持っている側（リスト・フィールド・ホスト）から見える値が変わる。エスケープ解析と opt-in が要り、効果は 24 B / box。

script struct の `Renew` と同じ発想で、「外へ漏れない `object` ローカル」の box を
`BoxInto`（旧 box の型が同じなら中身を上書き）で再利用する。エスケープ解析が必要。
`ReferenceEquals` の観測があると意味が変わるため、既定オフの opt-in が無難。

### P2-3. 小さい数値・char の文字列キャッシュ

**済 (2026-11-29)**: `VmHelpers.IntToString`（-128..255）/ `CharToString`（0..255）。`AllocTests.SmallNumberAndCharStrings` で 0 B。

`Op.ToStrI32`（`Vm.g.cs:158`）は毎回 string を確保する。`-128..255` 程度の
文字列をキャッシュすると、HUD / ログの数値で効く。`ReferenceEquals` でのみ観測可能な差。
`ToStrChar`（`Vm.g.cs:163`）も 256 文字分キャッシュできる。

### P2-4. `SetGlobal` の box 再利用

**見送り (2026-11-29)**: P2-2 と同じく、前の `SetGlobal` の値をスクリプトが保持していると中身が変わって見える。

`SlimScript.cs:41` は参照を含む struct / `Nullable<T>` を毎回 box する。
`g.Type.IsValueType && Nullable.GetUnderlyingType(g.Type) == null && g.Obj != null` なら
`Payload` に上書きする（`>8 バイト` の経路と同じ）。`Nullable` はレイアウトが違うので除外。

### P2-5. 割り当ての可視化

**済 (2026-11-29)**: `Prof.Allocates`（NewObj / MkLambda / EnumBegin / CallR / Concat / NewArr / RenewS）の実行回数をコード位置ごとに数える（`PROF_SITES=<workload>` で表示）。回帰テストは `AllocTests` / `ConcatLoopTests`。IL2CPP の割り当ての計測は未（`ProfilerRecorder`）。

- 既存の `SLIMCS_PROF` の `Prof.Sites`（`Prof.cs:26-33`）を拡張し、
  `NewObj` だけでなく `MkLambda` / `EnumBegin` / `Ref` セル / `CallR` の回数を
  コードオフセット別に数える。
- xUnit のゼロアロケーション試験を拡張: キャプチャ付きラムダ、`foreach List` /
  `Dictionary`、script の ref/out、`Evaluate<int>`。
- IL2CPP は `ProfilerRecorder` の `GC Allocated In Frame` で前後比較する
  （`GC.GetAllocatedBytesForCurrentThread` は Unity では使えない場合がある）。

---

## 4. 実装順（推奨）

1. **P0-1**（`Calls` 遅延）— 1 行級。全フレームに効く。
2. **P0-2**（列挙子 box 再利用）— ホットな `foreach` が 0 B になる。
3. **P0-3**（`Ref<T>` プール）— ref/out を使うスクリプトが 0 B。
4. **P0-5**（`Evaluate<T>`）— 小さいが確実。
5. **P0-4**（`CallR`）— 引数キャッシュ + 未対応呼び出しの通知。
6. **P1-1**（エスケープ解析）— 一番大きい（560 B → 0 B）。テストを厚く。
7. **P1-2**（再入プール）→ **P1-4**（文字列）→ **P1-3**（環境分離）。
8. **P2**（Renew、box 再利用、数値文字列、可視化）。

P0 はすべて「確保する場所を変える」だけで、VM の命令列とホットパスに命令を足さない。
P1-1 はコンパイル時の解析のみで、ランタイムは「フレームを確保しない」方向に変わる。

---

## 5. 計測用コード（再現）

```csharp
static int _i;
static void M(string name, Func<int> f)
{
    _i = f();                                   // warm up
    long before = GC.GetAllocatedBytesForCurrentThread();
    for (int k = 0; k < 10; k++) _i = f();
    long after = GC.GetAllocatedBytesForCurrentThread();
    Console.WriteLine($"{name}: {(after - before) / 10.0:N1} B/call");
}

var f = SlimScript.Compile<int, int>("k",
    "Func<int, int> f = x => x + k; int s = 0; for (int i = 0; i < 100; i++) s += f(i); s");
M("capture -> local lambda", () => f(3));       // 560 B

var g = SlimScript.Compile<List<int>, int>("l", "int s = 0; foreach (var x in l) s += x; s");
M("foreach List", () => g(new List<int> { 1, 2, 3 })); // 40 B

var h = SlimScript.Compile<int, int>("n", "int F(ref int x) { x++; return x; } int s = 0; for (int i = 0; i < n; i++) s += F(ref s); s");
M("script ref x100", () => h(100));             // 2,400 B = 24 B/call
```

---

## 6. 前提・注意

- 数値は **CoreCLR** のもの。IL2CPP では `CallD` の共有ジェネリックや `CallR` の比率が変わる。
  特に `ForeachFast` は IL2CPP で `NativeEnum`（メソッドポインタ）が選ばれると box の数が変わる
  （`NativeEnums.Create` が失敗したときだけ `StructEnum` に落ちる）。
- `Frame` はファイナライザでアンマネージドメモリを解放する。`FreshFrames` の削減は
  GC バイト数だけでなく **ファイナライザと malloc/free の回数**にも効く。
- 並列呼び出しは現状も非サポート（`PLAN.md`）。プール系の提案はこの前提に依存する。
- 既存のゼロアロケーション試験（`SmokeTests.NoAllocation` / `LambdaTests.NoAllocationAfterFirstCall` /
  `ArrayTests` / `GeneratedBindingTests`）を壊さないこと。
- 速度優先の判断基準（`AGENTS.md`）に従い、box 再利用や StringBuilder 化のような
  「意味が変わりうる最適化」は opt-in / 条件付きにする。

---

## 7. IL2CPP での測り方

**実装済 (2026-11-29)**: `Bench.Run` が `[PERF] ... alloc=` を出す。IL2CPP では `GC.GetAllocatedBytesForCurrentThread` が常に 0 なので、
`GC.GetTotalMemory` の増分（4 KB 単位の粗い値）、途中で GC が走ったら `gc`。例（Win IL2CPP）: Fib / Foreach / Lambda 0 B、Concat 20 KB、
BinTrees / MiniJson gc。`Select-String unity/results/player-cur.log "alloc="` で見る。

`unity/SlimCs.Unity` で `Unity.Profiling.ProfilerRecorder` を使う:

```csharp
var rec = new Unity.Profiling.ProfilerRecorder(
    Unity.Profiling.ProfilerCategory.Memory, "GC Allocated In Frame");
rec.Start();
// ... 計測したい呼び出し ...
var bytes = rec.LastValue; // そのフレームの割り当て
```

または `Profiler.GetTotalAllocatedMemoryLong()` の前後差（ノイズが大きいので複数回の中央値）。
`run-perf.ps1` は時間のみなので、割り当ての回帰は xUnit（CoreCLR）で見るのが現実的。
