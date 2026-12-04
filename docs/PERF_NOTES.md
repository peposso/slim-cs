# Performance notes

IL2CPP の高速化の知見をテーマ別にまとめたものは [IL2CPP_PERF.md](IL2CPP_PERF.md)。ここは時系列の記録。

ベンチ・生成 C++ の調査で判明したことを随時追記する。数値は Windows x64 / Unity 6000.3 IL2CPP（Release, OptimizeSpeed）または .NET 10。

## 計測の運用

- 日常: `dotnet run -c Release --project bench/SlimCs.Benchmarks -- quick`（約 4 秒）。
- 節目のみ IL2CPP: `./unity/run-perf.ps1`（5〜8 分、既定 SlimCs/Native のみ）。全エンジンは `-All`（約 20 分）。
- 同一コードでも ±5〜10% 揺れる。前回ビルドと ABBA 交互実行で比較し、10% 未満の差は判断しない。
- 1 サンプルが 0.1ms 程度だと揺れが大きい。1 サンプル数 ms 以上になるよう処理量を決める。
- ワークロードの処理量を変えた回は prev 比較が無意味（history.csv も別物になる）。

## VM / ディスパッチ

- IL2CPP は `switch(*ip)` を素直なジャンプテーブルにする。`[Il2CppSetOption(NullChecks/ArrayBoundsChecks, false)]` + ポインタアクセスで余計なチェックは消える（`unity/results/Vm_Exec.cpp` で確認）。
- コストの大半は「命令数 × ディスパッチ（約 1ns/命令）」。命令を減らすのが一番効く。
  - ループ回転（入口で 1 回だけ否定条件判定、末尾で条件ジャンプ）+ `IncJLtI32` 融合で IL2CPP Loop -27%。
  - `Mov; Mov → Mov2` で Fib -6.6%。
  - 値型リテラルはフレーム生成時に初期化する読み取り専用スロットに置く（ループ内 `Const` 命令を消す）。即値オペランド命令（`AddI32Imm` 等）も有効。
- calli direct-threaded（関数ポインタ表を順に呼ぶ）は switch より遅い: IL2CPP で 1.08〜1.6x、.NET で 1.3〜2.3x。**switch で確定**。
- 文字列リテラルを含むメソッドは IL2CPP で毎回 `s_Il2CppMethodInitialized` チェックが入る。ホットパスのメソッドからは文字列を別メソッドへ追い出す。

- 値オペランドは「スロット番号」ではなく **フレーム先頭からのバイトオフセット**（`*(T*)(s + off)`）。スケール計算が消え、構造体フィールドが `ローカル addr + フィールド offset` の普通のオペランドになる（`v.x * 2` はフィールド読み出し命令なしで `MulF32` 1 命令）。
- 4 バイト値（int/float/bool/char/enum32）の Mov/Const は必ず 4 バイト幅（`Mov4`/`Const4`/`Mov4x2`）。8 バイト書き込みは構造体フィールド配置で隣のフィールドやフレーム外を壊す。`Mov4x2` 化で .NET Fib 3.9ms → 2.1ms（副次効果）。

## C# 相互運用（M4）

- 生成ラッパー ABI: `static void W(byte* frame, object?[] refs, int* operands)`、VM は `CallW lo hi n ops...` で関数ポインタを直接 calli。未登録メンバーは `CallR`（リフレクション + ボクシング）にフォールバック。
- 構造体 receiver はアドレス渡し（ローカルへの mutating 呼び出しが反映される、コピー不要）。
- 構造体のサイズ・オフセットは `Marshal.SizeOf/OffsetOf` だと bool が 4 バイト扱いで狂う → ジェネレーターが `sizeof(T)` と実オフセットを登録する。
- 構造体コピー/ゼロ埋めは **正確なサイズ**（`Vector3` = 12 バイト）。8 バイト切り上げで書くと構造体内構造体（`Bounds.center` など）の隣を壊す。
- bool(1B)/char(2B) の構造体フィールドは直接オペランドにせず `LdU8/StU8/LdU16/StU16` 経由。
- .NET: `Vector3` 演算ループ（生成ラッパー経由）はネイティブ比 12.5x。
- IL2CPP `Vector3` ループ 100k 回: Native 0.30ms / **生成ラッパー 0.77ms (2.6x)** / YukataScript 3.3ms / **reflection+CreateDelegate 16.4ms (55x)**。
  - CreateDelegate 方式は `MakeGenericType` した Invoker が IL2CPP では fully-shared generic で動き、`Unsafe.Read<T>`/`W<T>`・delegate 呼び出しが rgctx 参照 + 実行時サイズ memcpy になるため遅い（.NET では生成比 1.75x 程度）。
  - コンストラクタは CreateDelegate できないのでリフレクションに落ちる。
  - **AOT ヒント**（`SlimCs.AotHint.SF2<Vector3, float, Vector3>()` をプレイヤーに含まれるコードから参照、実行不要）で該当インスタンス化を IL2CPP に事前コンパイルさせると 15.6ms → **2.4ms**（YS 3.7ms より速い、生成ラッパーの約 3x）。残差は delegate 呼び出し + 仮想 Invoke の 2 段間接。
  - DLC で増える型はヒントを本体に書けないので共有ジェネリック（遅い経路）のまま。
- **IL2CPP メソッドポインタ方式**: `MethodHandle.Value` = native `MethodInfo*`、先頭フィールド `methodPointer` を `delegate* unmanaged[Cdecl]<args..., IntPtr methodInfo, R>` で直接 calli（生成 C++ は `R f([T*/Object* this,] args..., const MethodInfo*)`）。ctor も呼べる（構造体は結果スロットに in-place 構築）。
  - Vector3 100k: 1.83ms / ctor ループ: 1.37ms（生成ラッパー 0.82 / 0.61、delegate+ヒント 2.5、YS 3.4）。
  - Invoker 内の `typeof(T) == typeof(IntPtr)` 分岐（ジェネリック補助メソッド `P.R<T>` 経由）を除いたら 21.7ms → 1.83ms（Unity 6000.3 で観測）。生成対象のインスタンス化なら `typeof` 比較は畳み込まれるはず（Unity 6.6 では確認済みとのこと）なので、主因は実行時にどのインスタンス化が選ばれたか／ジェネリック補助メソッド経由の rgctx の方かもしれない。いずれにせよ型分岐はコンパイル時に済ませる方針（参照型は VM の `RefToPtr`/`PtrToRef` で事前変換）。
  - 呼び出し種別ごとのクラス分割（モード分岐除去）・`Unsafe.Read/Write` 直書き・`Unsafe.As<Invoker>` でキャスト除去 → ほぼ変化なし（1.70 → 1.67ms）。生成 C++ は既に最小（引数 read ×n + C 関数 1 回 + 結果 write）。
  - 生成ラッパーとの残差（約 4ns/呼び出し）は主に (a) 仮想 `Invoke` の間接呼び出し、(b) 呼び先が別翻訳単位の実関数で **インライン化されない**（生成ラッパーは `a + b` が IL2CPP の `_inline` 版に展開され本体が埋め込まれる）、(c) 翻訳単位をまたぐ `IntPtr_op_Explicit` 呼び出し。ここが方式の下限に近い。
  - (c) は `Fn` を `void*` フィールドにすれば生成 C++ から消える（関数ポインタへの変換が C キャストになる）。ただし計測差なし（1.675 → 1.661ms）＝無視できるコストだった。
  - 型引数はネイティブ型（bool→byte, char→ushort, 参照型→IntPtr）。静的コンストラクタは直接呼びでは走らないので事前に `RunClassConstructor`。上書き可能な virtual は対象外。

## C# → スクリプト呼び出し（Delegate）

- `Interlocked.Exchange` によるフレームプールは 1 呼び出しあたりの支配的コストだった。プログラムごとに固定フレーム + 非アトミックな busy フラグ（再入時のみ新フレーム）で IL2CPP Call 20.2ms → 6.3ms（1M 回）。代わりにマルチスレッド同時呼び出しは非サポート。
- CoreCLR では「ジェネリックメソッドを指す delegate」は instantiating stub を経由して遅い。非ジェネリックメソッドを持つジェネリッククラス（`Fn<T1,TR>.Invoke`）に bind すると .NET Call 20.5ms → 8.5ms。IL2CPP でも per-call の `il2cpp_rgctx_method_init` を避けられる。
- `fixed` は IL2CPP（Boehm, 非移動 GC）ではほぼ無料。効果は小さいが、コード/フレームをアンマネージドメモリに置けば不要になる。
- `RuntimeHelpers.IsReferenceOrContainsReferences<T>()` / `Unsafe.SizeOf<T>()` は IL2CPP の値型インスタンスで定数分岐に展開される（生成 C++ で確認）。

## 落とし穴（正しさ）

- VM は生ポインタで動くので、`ScriptProgram`/`Frame` のファイナライザ（アンマネージドメモリ解放）が実行中に走らないよう `GC.KeepAlive(this/f)` が必要（CoreCLR は `this` を早期に dead 扱いする）。IL2CPP（保守的 Boehm）では問題化しにくいが必要。
- CoreCLR は `&((T*)null)->field` でも null チェックする → オフセット計算は `T v = default; &v.f - &v`。
- `SlimBindings` 登録はスレッドセーフでない。コンパイルより前（起動時 / ModuleInitializer）に済ませる。並列テストで登録とコンパイルが競合するとクラッシュした。
- 生成コードで `(Enum)*(int*)p` は乗算として構文解析される → `((Enum)(*(int*)p))`。
- ジェネリックな中継クラス（`[SlimCsRelay(typeof(IEqualityComparer<>))]` / `AddRelay(typeof(X<>), typeof(Y<>))`）は、
  スクリプトが構成型を初めて書いた時点で `MakeGenericType` して 1 回だけ閉じる（構成型ごとに id を登録し、以降は
  辞書引き）。インスタンス化は生成コードの factory ではなくリフレクション（`ConstructorInfo.Invoke`、コンストラクタは
  CreateDelegate できないため）。AOT では値型引数の構成型（`Relay_X<int>`）が実際に生成されるとは限らないので、
  `[SlimCsRelay(typeof(X<int>))]` で平らな中継クラスを静的に作れる（こちらは普通の AddRelay<TBase, TRelay> 経路）。

## IL2CPP / Unity の落とし穴

- Unity には `System.Runtime.CompilerServices.Unsafe` が標準で入っていない → DLL を同梱。
- Unity 6000.3 の IL2CPP は **関数ポインタ配列のフィールド**（`delegate*<...>[]`）で変換時に NullReferenceException で落ちる。`IntPtr[]` で持ち、呼び出し時にキャストする。
- Source Generator は netstandard2.0 + Microsoft.CodeAnalysis 3.8 で作り、DLL の .meta に `labels: [RoslynAnalyzer]`（全プラットフォーム無効）を付けて Assets に置く。
- YukataScript 同梱の生成済みラッパーは旧 UnityEngine 向けで、Unity 6 に存在しないメンバー登録で NRE → 存在しないものを飛ばすパッチ。
- RuntimeUnitTestToolkit を Unity 6 で使う場合、`BuildPlayerOptions.subtarget` を `Player` に明示しないと Dedicated Server 扱いになる。

## 他エンジン比較で分かったこと

- xLua（ネイティブ Lua 5.3）は C API 直叩きでも 1 呼び出しあたり約 80ns（P/Invoke + pcall）。数値ループは SlimCs の 1.5〜2x 遅い。
- C# 製インタプリタ（Lua-CSharp, Jint）は IL2CPP で SlimCs の 20〜70x 遅い。async/ValueTask や汎用値表現（LuaValue / JsValue）のコストが大きい。
- YukataScript は `Variable<T>` ヒープオブジェクト経由で 5〜7x 遅いが、Call（Process 1 回）は軽い。

## 配列

- 要素アクセスは格納幅ごとの命令（`LdElem4/8/U8/U16/Ref/S`）。配列は `Unsafe.As<int[]>` 等で再解釈するので float[] / enum[] も同じ命令。構造体配列は `byte[]` として `ref a[0] + i*size` をコピー（SZ 配列のデータ開始位置は要素型によらず同じ）。
- VM は IL2CPP の null / 範囲チェックを切っているので、`a == null || (uint)i >= (uint)a.Length` を明示。CoreCLR ではこの形で JIT 側のチェックが消える。
- CoreCLR quick: 1000 要素 × (読み+書き ループ + foreach) × 1000 回 = 8M 命令で 6.6ms（約 0.8ns/命令、Loop と同水準でディスパッチ律速）。native 比 13x。
- foreach は列挙子を使わず添字ループに展開（長さは 1 回だけ読む）。末尾は `IncJLtI32` に融合。

## メソッドポインタ Invoker の ABI 形状共有

- **AotHint のないインスタンス化は遅いだけでなく動かない**: fully-shared generic になった Invoker は calli 地点で `NotSupportedException: Cannot call native function pointer with generic arguments from fully shared generic code`（Unity 6000.3）。DLC 型は事実上メソッドポインタ方式が使えなかった。
- 対策: 型引数を C ABI 上の「渡し方」で正規化（`SlimBindings.ShareInvokerShapes`、既定 on）。
  - 引数: 整数 / bool / char / enum / 参照 → `long`（64bit レジスタ、呼び先は上位ビットを見ない）。float / double はそのまま。
  - 戻り値: 幅だけ揃える（byte / ushort / int / long）。
  - 構造体: float 1〜4 個 → `SlimCs.Abi.F1..F4`、double → `D1..D4`（ARM64 / SysV の HFA と同じ扱い）、浮動小数を含まない → サイズ別 `B{n}`。int と float が混在する構造体は Win x64 のみ `B{n}`（サイズだけで決まる ABI）、他は元の型のまま。
  - これで `AotHint.PSF2<F3, float, F3>()` 1 個が Vector3 と DLC の 3-float 構造体の両方を賄う。`AotHint.For(MethodBase)` が必要なヒントを文字列で返す。
- Invoker 作成時に 1 回 **試し呼び**（本物の関数ポインタの代わりに `IntPtr Nop(IntPtr p) => p` の native ポインタ）して NotSupportedException ならフォールバック経路へ。
  - Nop は第 1 引数を返す必要がある: MSVC x64 / SysV は構造体戻り値（sret）のアドレスを RAX で返す規約で、呼び出し側がそれを読む。`void Nop()` にしたら落ちた。
- IL2CPP Win x64 100k ループ: DLC 風 3-float 構造体（専用ヒントなし）共有あり **1.74ms**（ヒント付き Vector3 1.73ms と同等）／共有なし 17.9ms（フォールバック、以前は例外）。
- 未検証: ARM64 実機（HFA 判定、試し呼び）。
- **同梱ヒント**（`tools/gen_builtin_hints.py` → `BuiltinHints.g.cs`、1921 個）: 引数 0〜2 個 = {long, float, double, F2, F3, F4}、3 個 = {long, float, F3}、4 個 = {long, float}。戻り値は void / byte / int / long / float / double / F2〜F4（引数 3〜4 個はやや絞る）。PS / PV / PC / PN（class ctor）全種。
  - `PtrInvokers.Probe` から到達不能な分岐で参照して linker に残す。
  - コスト: GameAssembly.dll 33.87 → 34.42MB（**+0.55MB, +1.6%**）。
  - 効果: Unity 側の手書き形状ヒントを消しても Vector3 / DLC 風構造体は 1.70ms のまま。4 引数 `Mix(float, float, float, int)` は 100k 回 0.395ms（約 4ns/呼び出し）。
- 不足ヒントの報告: `SlimBindings.MissingAotHint`（コールバック、メソッドごとに 1 回）/ `SlimBindings.MissingAotHints`（一覧）。試し呼びで失敗したときに、修正用の C# 行（`SlimCs.AotHint.PSF2<...>() // 型.メソッド`）を渡す。

## Call（C# → スクリプト）の回帰

- M4 で入れた `GC.KeepAlive(this); GC.KeepAlive(f);` が IL2CPP では 1 呼び出しごとに **翻訳単位をまたぐ実関数呼び出し 2 回 + GC クラス初期化チェック** になり、Call 6.3 → 8.5ms に悪化していた。
- 呼び出し元はすべて Exec の後に `Return(f)`（`this._frame` と `f` を読む）を通るので両方とも到達可能のまま → KeepAlive は不要。削除して 8.5 → 6.4〜7.2ms（ABBA で -15%）。
- `ScriptProgram` に `Il2CppSetOption(NullChecks/ArrayBoundsChecks, false)`。
- Exec の try/catch（例外時にフレームの使用中フラグを戻す）を外す実験は -3%（誤差内）→ 残す。
- 教訓: `GC.KeepAlive` は IL2CPP ではインライン化されない実呼び出し。ホットパスに置かない。

## ref / out / in 引数

- 実引数のオペランドは普通の値引数と同じ（値スロットのオフセット / refs 添字）。各方式が参照渡しに変換する:
  - 生成ラッパー: `T a0 = Read(...); M(ref a0); Write(a0)`（スロットは bool/char を int に広げているので直接 ref にしない）。
  - メソッドポインタ: 値型は `LdAddr`（`s + off` を long スロットへ）でフレームアドレスを渡す。フレームはアンマネージドで動かない。bool/char は little-endian で下位バイトがそのまま対象（上位は常に 0）。参照型の ref/out は対象外（呼び先が GC 管理外メモリにポインタを書くため）→ フォールバック。
  - リフレクション: 呼び出し後に `args[i]` から書き戻し。
- `out var` はバインド時に宣言（文の先頭でバインドが済み、テンポラリ確保前なのでスロットが重ならない。重なりうる位置ではエラー）。スコープは C# と同じく外側の文。
- IL2CPP: `Accum(ref float, float)` / `TryHalf(int, out int)` / `Nudge(ref DlcVec, float)` を 10 万回ずつ（計 30 万呼び出し）で 1.29ms ≈ 4.3ns/呼び出し。すべて同梱ヒントの範囲（不足報告なし）。
- 配列要素の ref/out（`Swap(ref a[i], ref a[j])`）は一時スロットへコピーして渡し、呼び出し後に書き戻す（全方式共通、オペランド規約は不変）。C# との違いは同じ要素を 2 回渡したときや呼び先が配列を直接読むときのみ。IL2CPP で 4 呼び出し×10 万回 1.83ms（約 4.6ns/呼び出し）。

## ラムダ

- 本体は外側と同じコード列にインライン（`Jmp` で飛び越し）、`Vm.Exec(code, s, refs, pool, entry)` で入口から実行。キャプチャは同じフレームのスロットを直接読む。外へ出うるデリゲートは C# と同じキャプチャ（下の「C# と同じキャプチャ」）。
- スロット領域: ラムダの引数・ローカル・一時値・結果・デリゲートキャッシュは、外側（と兄弟ラムダ）が使わない領域に置く。1 パス目で各ラムダの自前サイズ（入れ子を除く）を測り、2 パス目で「外側の最大 → 各ラムダ → その子ラムダ」の順に並べる。後から呼ばれる（保存された）デリゲートでも外側の値を壊さない。
- フレームは `Refs` の最後の要素に自分自身を入れ、ラムダ（Refs を保持）がフレームとプログラムを生かす（アンマネージドの S / code を finalizer が解放しないため）。
- `MkLambda` はデリゲートをフレームの ref スロットにキャッシュ → 2 回目以降は割り当てゼロ。
- 受け口 `LamF1<T1, TR>.Invoke` 等はデリゲートと完全一致のシグネチャが必要（CreateDelegate）なので ABI 形状共有はできない。`MakeGenericType` したものは IL2CPP では fully-shared（**動くが 28ns/呼び出し**）。int / float / bool / long / double / object（参照型は IL2CPP が共有）の組み合わせ 408 個を同梱ヒントに追加 → **4.06ms / 1M 呼び出し（約 4ns）**。GameAssembly +0.29MB。
- C#→ラムダ（4ns）が C#→スクリプト（Call 約 7ns）より速いのは、Lam.Invoke にフレームの Rent/Return・try/catch がないため。
- CoreCLR quick: `List<int>.ForEach(x => s += x & 7)` 1M で 9.4ms（native 1.9ms）。

## ジェネリック型

- 型名は `Name<A,B>[]` の文字列のまま持ち、解決時に `Name`N` を引いて `MakeGenericType`。`>>` はパーサーで `>` 2 つに分割。宣言判定は `<` 以降を型らしいトークンだけで閉じられるかで判断（`a < b` は従来どおり比較）。
- **値型引数のジェネリック型（`List<int>`）はメソッドポインタ方式から除外**: IL2CPP が実体化しなかったインスタンス化の methodPointer は fully-shared 版（引数がポインタ渡し）で、型付きの関数ポインタ呼び出しと ABI が合わない。参照型引数は通常の共有コードなので可。
- その代わり delegate 方式（open instance delegate、レシーバが第 1 引数）を使う。レシーバは参照型なので `object` のヒントで全クラス分を賄える → `SF1..3<object, …>` / `SA1..3<object, …>`（int / float / bool / long / double / object）301 個を同梱（+0.36MB）。
- デリゲート値の呼び出し `f(x)`（`Func<int,int>.Invoke`）も delegate 方式で可（以前は除外 → リフレクション）。
- IL2CPP 100k ループ（`l.Add(f(i))` + `l[i]` + `l.Count`、約 4 呼び出し/周）: リフレクション 87.8ms → delegate 方式 19.1ms → 同梱ヒント **3.3ms**（native 0.34ms、9.1x）。
- 同梱ヒント合計 2630 個で GameAssembly 33.87 → 35.29MB（+1.42MB）。

## ジェネリックメソッド

- 候補ごとに明示型引数か推論で `MakeGenericMethod`（制約違反は候補から外す）→ 通常のオーバーロード解決。
- **`MemberComparer` の罠**: 同じジェネリックメソッドの別インスタンス化は MetadataToken / DeclaringType が同じ → Invoker キャッシュで `Get<string>` が `Get<Counter>` に使われた。型引数も比較するよう修正。
- メソッドポインタは型引数がすべて参照型のときのみ（値型の未生成インスタンス化は fully-shared 本体で ABI 不一致）。値型は delegate 方式。
- IL2CPP: `go.GetComponent<Transform>()` + `Array.IndexOf(int[], int)` 10 万回で 7.4ms（native 4.5ms、1.7x。GetComponent 自体が重い）。

## 拡張メソッド・ラムダ戻り値の推論

- 拡張メソッドの索引: 全アセンブリの公開 static クラス（ExtensionAttribute 付き）を初回に 1 回走査して「名前空間|名前」で引く。CoreCLR テストで +80ms、IL2CPP（Win x64 プレイヤー）で初回コンパイル **11.5ms**、以降 0.6ms。
- `x.M(args)` はインスタンスメソッドが合わないときだけ `Ext.M(x, args)` として解決（C# と同じ優先順位）。
- ラムダ戻り値の推論: 引数型が確定したデリゲート引数について、ラムダを **トークン列から再構文解析したコピー** を一時スコープで Bind して結果型を得る（バインダは AST に型/ローカルを書き込むので本物は使えない）。`>>` の分割はトークン列を恒久的に 2 個にする（再構文解析で同じ結果になるように）。
- IL2CPP: `l.Where(x => (x & 1) == 0).Select(x => x & 7).Sum()`（1000 要素 × 100 回）1.30ms、native 0.52ms（2.5x。LINQ 自体のコストが支配的）。

## foreach（列挙子パターン）

- 添字ループにできない型だけ `GetEnumerator()` / `MoveNext()` / `Current` を合成 AST で呼ぶ（ダックタイピング、ループ回転、break 後も Dispose）。
- インターフェイス型のメンバー探索は継承元インターフェイスも見る（`IEnumerator<T>.MoveNext` は `IEnumerator` 側に宣言）。
- `HashSet<T>.Enumerator` のような参照を含む構造体の列挙子はフレームに置けない → `IEnumerable<T>.GetEnumerator()`（ボックス化 1 回）。
- IL2CPP: `foreach (var x in l.Where(...))`（1000 要素 × 100）2.06ms、native 0.45ms（4.6x）。MoveNext / Current は delegate 方式（同梱の `SF1<object, …>` ヒントで賄える）。

## try / catch / finally

- try（または throw）を含むプログラムだけ `Vm.ExecEh`（ディスパッチループ全体を try/catch で包み、例外時に命令位置で例外表を引く）。他は従来の `Vm.Exec` のまま。
- 例外表のエントリはコード本体（0 = スクリプト、ラムダは入口オフセット）ごと。ラムダ本体は外側の try 範囲の中にインライン配置されるので、所有者で絞らないとラムダ内の例外が外側の catch に飛ぶ。
- finally は 1 回だけコンパイルしたサブルーチン（`CallFin slot target` が戻り先をスロットに保存、`RetFin slot` で戻る）。通常終了・catch 終了・例外（実行後 `Rethrow`）・break / continue / return から呼ぶ。同じ AST を 2 回コンパイルすると Bind のキャッシュ（Local のスロット）がずれるので複製はしない。
- **重要: 普通の `Exec` の switch に命令を 4 つ足しただけで IL2CPP（MSVC）の Loop が +23%、Fib +14%、Float +9%**。C++ の中身はラベル番号以外同一。ExecEh 専用命令を `Exec` から外したら元に戻った（Loop 3.23 → 2.61ms）。ホットループの switch には使わない命令を入れない。
- 逆に ExecEh（ループ全体が C++ try 内）の TryLoop は 1.97ms と、同じ Loop の Exec（2.6ms）より速い。MSVC のコード配置次第で 20〜30% 動く。

## Wrapping the plain Exec loop in try { } catch { throw; } (IL2CPP, Win x64 / MSVC)

- Same switch body; only `try { while(true) switch... } catch (Exception) { throw; }` added around it.
- 2 runs (3 + 5 rounds, ABBA): Loop 2.56 -> 2.22ms (-13%), Fib -8..-16%, Float -17%, Ref -17..-27%, Call -4..-12%,
  Enum -3..-12%. Others within noise (Linq +2% / +25% across the two runs = noise).
- Matches the earlier observation that ExecEh (loop inside try) ran ~20% faster than Exec with identical cases.
- Cause, confirmed in the machine code (llvm-pdbutil publics -> llvm-objdump on GameAssembly.dll, prev vs cur):
  - without try: every case ends with `jmp tail` (132 of them). The tail at the end of the function loads the
    opcode, range-checks it, does `xor r11d, r11d` (a hoisted zero kept in r11 for a zero-initialised local),
    then `jmp top`, which does lea base / cltq / table load / `jmp *rcx`. That is 2 direct jumps + 1 indirect per op.
  - with try: the cases jump straight to the dispatch at the top (`movslq (rbx)` / cmp / table / `jmp *rcx`).
    That is 1 direct jump + 1 indirect per op, and there is no r11 re-zeroing. Locals that live across the EH
    region are kept in stack slots instead (rsp references 14 -> 38, all in cold paths).
  - Both versions have a single shared indirect jump, so this is not a threaded dispatch either way.
- Adding unrelated cases can flip MSVC back to the "tail block" layout; that is why +4 cases once cost +23%.
  Check the layout with the commands above (count `jmp` targets) after changing the switch.
- Takeaway: the hot dispatch function's code layout is worth 10-20%; re-measure whenever the switch changes.

## Tried: byte switch with a dense 0..255 table (to drop the dispatch range check) — rejected

- `switch ((byte)*ip)` plus `case 154: ... case 255:` falling into default. The `cmp 0x99 / ja` is gone, but MSVC
  then builds a two-level table (byte -> case index -> address: `movzbl tbl1(rax)` then `movl tbl2(,rax,4)`) because
  many values share one target. That adds a dependent load to every dispatch.
- IL2CPP: Loop +19%, Fib +20%, Float +32%, Call +16%. Reverted. The range check (cmp + an almost never taken ja) is cheaper
  than the extra load.
- `tools/check_vm_layout.py <player dir>` (run by run-perf.ps1 after each build) reports top / TAIL layout.

## Merge of the Gumi.CsLite2 extensions (globals, MaxSteps / MaxDepth, recursive lambdas, local functions, ...)

IL2CPP Win x64, 5 rounds. Before the merge -> after (with the SlotOf fix below):
- Call 6.7 -> 9.4ms, Lambda 4.4 -> ~13ms, Linq 1.05 -> 2.3ms, Enum 1.8 -> 3.0ms, Generic 3.2 -> 4.8ms.
- Loops / Vector3 / Dlc unchanged. Vm.Exec layout stays "top".
- Remaining cost (accepted for now) is the host -> lambda path: Busy check, Save / Restore for recursion,
  RunNested (try/catch + call-stack push), and the MaxSteps reload.

### Generic "is this a ref slot" checks on hot paths (Set / Get / Lam.W / Lam.Rd)
- `static readonly bool IsRef` in `SlotOf<T>`: IL2CPP does a class-init check on every read. Call +69%.
- `IsReferenceOrContainsReferences<T>() || default(T) == null`: fast on IL2CPP, but boxes on Debug / Mono (allocation tests fail).
- `IsReferenceOrContainsReferences<T>() || (nul && SlotOf<T>.IsNullable)`: the generic static field, even on a branch
  that is never taken, makes IL2CPP emit `il2cpp_rgctx_method_init(method)` plus rgctx lookups in every caller.
  Call +38%, Linq +49%.
- Final: the caller passes a precomputed bit (`ScriptProgram.Nul` / `Lam.Nul`: bit i = parameter i, bit 31 = result).
  Nothing T-dependent at run time except the intrinsic, which folds. Rule: no generic static fields or typeof(T) work in
  per-call generic code.

## Android ARM64 (G127D, IL2CPP Release, clang) — first run (unity/run-android.ps1)

- Everything runs and passes, including method-pointer calls with ABI-shape sharing (Ptr / Dlc / Ref / GenMethod).
  This was the main unverified item.
- VM-bound workloads are very stable across rounds (±0%). Workloads that call native code vary ±10-35% (Native baselines too).
- Median of 3 rounds, ms (SlimCs / Native):
  - Loop 10.48 / 0.42 (25x, Win 15x), Fib 10.03 / 0.68 (15x), Float 17.3 / 2.28 (7.6x), TryLoop 11.85 / 0.28 (42x).
  - Call 33.0 / 2.28 (14.5x), Lambda 40.8 / 4.4 (9x), Linq 8.1 / 2.0 (4x), Vector3 2.0 / 0.16 (13x).
  - Dlc (shared shape) 3.1 vs NoShare 60.
- VM dispatch costs relatively more than on Win x64 / MSVC (Loop 25x vs 15x native). The try-wrapper layout trick
  (MSVC) is unverified on clang. Next step: disassemble Vm_Exec from libil2cpp.so.

## Light host -> lambda path (Compiler.HostCopy, Op.Tier in tools/gen_vm.py)

- When a lambda body has only allow-listed instructions (Op.Tier != 0), no try (no EhEntry owned by it) and only
  internal jumps, the compiler emits a second copy that ends with Ret. Lam.Invoke runs that copy with a plain Vm.Exec.
  - tier 1 (pure): nothing in the body can run user code, so there is no Busy check, no Save, no push, no try.
  - tier 2 (calls host code: properties, indexers, operators, ToString, ...): Busy check + set and a catch that clears it.
    A call back into the lambda while it runs takes the general path.
- Allow-list, not deny-list: property / indexer / operator / conversion / ToString / static ctor all reach user code
  through ordinary-looking instructions. A new instruction is tier 0 until marked.
- Pitfall: a try made only of `catch` emits no EH instruction (just EhEntry rows and jumps), so it has to be checked separately.
- IL2CPP Win x64 (5 rounds): Lambda 14.1 -> 6.4ms (-54%), Linq 2.75 -> 1.71 (-38%), Enum 2.89 -> 2.16 (-25%).
  Generic is unchanged (in-VM CallL path, not host).
- Android ARM64 (3 rounds): Lambda 40.7 -> 22.5 (-45%), Linq 8.1 -> 5.4 (-33%), Enum 10.9 -> 9.0 (-17%).
  Float -16% and Fib -9% too, without any change to Vm.Exec: code placement in libil2cpp.so.

## In-VM calls of light lambdas, IL2CPP class-init checks in generic helpers, the Call path

- CallL of a lambda of this frame with HostTier != 0 (and not Busy) runs its Ret-terminated copy in a nested Vm.Exec
  (VmHelpers.CallLight). There is no call record (PushSlow) and no RetF -> ReturnSlow.
  Generic 5.07 -> 3.49ms on Win (pre-merge 3.2), Android 15.3 -> 12.2ms.
- **A static method of a generic class that has a static field costs a class-init check on every call on IL2CPP.**
  This holds even if the method does not touch the field. `SlotOf<T>.Hot()` (the class has `static readonly IsNullable`)
  showed `testb 0x135(class)` / `cmpl 0xe4(class)` / `il2cpp_runtime_class_init` in every Set<T>.
  Moved to `Slot.IsRef<T>(bool)` in a non-generic class with no static fields; the checks are gone.
- Call path: Rent drops the redundant FreshFrames test, Globals / MaxSteps become one `Prep` flag, and the catch body moved
  out of line (Failed). Small effect on Win (Call ~9.4 -> 8.7ms); Android 32.8 -> 27.4ms (-17%).
- What remains per call (Win asm): Fn.Invoke -> ScriptProgram.Invoke -> Exec (not inlined: has try) -> Vm.Exec,
  plus Get<T> not inlined by MSVC, plus two rgctx-init tests (generic methods).
- Android: Fib / Float / Loop / Vector3 move ±10-16% between builds with no change to Vm.Exec (libil2cpp.so placement).
  Compare VM-only changes over several builds there.
- How to look at a hot function: `python tools/check_vm_layout.py <player> out.asm <symbol prefix>`
  (the regex now also takes `_gshared` names).

## Call path flattened: Fn / Ac Invoke holds the whole call

- Before: delegate -> Fn.Invoke -> ScriptProgram.Invoke<T1,TR> -> Exec (try: not inlined) -> Vm.Exec, plus Set<T> / Get<T>
  (generic methods: rgctx init each; MSVC left Get out of line).
- Now Fn<..>.Invoke (a non-generic method of a generic class) does Rent, writes the arguments, sets up the try and runs
  Vm.Exec, then reads the result and calls Return. Parameter slots are cached in fields; there are no generic helper methods.
- IL2CPP Win: Call 9.5 -> 7.1ms (-25%, pre-merge 6.7). Android: 27.4 -> 21.6ms (-21%).
- Rule: in per-call host-facing code, avoid generic *methods* (rgctx) and extra call levels. Put the code in methods of
  the generic class itself.

## MiniRay (C ray marcher from wasm2cil, Workloads/MiniRay.cs)

- A translation of miniray.c. The native version is plain C# with System.Numerics.Vector3 + MathF. The script version
  uses local functions, captured globals and recursion (R -> R).
- Every 10th pixel of 600x220 (1320 pixels). The checksum equals the C original's (gcc -O2): 5136049.
- ms, median:
  | | native | SlimCs | ratio | compile |
  |---|---|---|---|---|
  | C, gcc -O2 (Win x64) | 15 | | | |
  | CoreCLR (.NET 10) | 18.1 | 229 | 12.6x | 12 |
  | IL2CPP Win x64 | 32.5 | 236 | 7.3x | 7.4 |
  | IL2CPP Android ARM64 (G127D) | 78.4 | 759 | 9.7x | 28.7 |
- CoreCLR without `[SlimCsExport(typeof(MathF))]` (MathF through delegate invokers): 320ms. MathF calls are hot here.
- Full image (step 1) in C: 1437ms.

## Classic programs (Workloads.cs): fannkuch-redux, n-body, binary-trees, A*

- Native C# and the same program as a script; the results are checked equal (fannkuch n=9: checksum 8629, max flips 30).
- ms, median (ratio SlimCs / native):
  | | n | CoreCLR | IL2CPP Win x64 | Android ARM64 |
  |---|---|---|---|---|
  | Fannkuch (int arrays, branches) | 9 | 13.8 / 83.8 (6.1x) | 14.1 / 82.7 (5.9x) | 28.0 / 312 (11.1x) |
  | NBody (double arrays, Math.Sqrt) | 200000 | 9.1 / 131 (14.4x) | 10.3 / 128 (12.4x) | 45.0 / 458 (10.2x) |
  | BinTrees (new host objects, recursion) | 12 | 7.3 / 94 (12.8x) | 26.3 / 342 (13.0x) | 74.8 / 1244 (16.6x) |
  | AStar (int arrays, local-function heap) | 40 | 8.8 / 29.8 (3.4x) | 5.3 / 33.5 (6.3x) | 11.5 / 133 (11.6x) |
- Script limits found while porting: local functions take at most 4 parameters; a script cannot end with `while (true)`
  (it needs a final return).
- Android: MiniRay moved +18% with no VM change in this build (only more exports): build-to-build placement again.

## Recursion: pooled saved regions (LambdaInfo.Save / Restore)

- BinTrees was slow because of recursion, not because of `new TreeNode` (that is already a generated CallW).
  Each recursive call of a local function goes CallF -> Save, which allocated `new byte[ValSize]` and
  `new object[RefSize]` every time.
- Now each LambdaInfo keeps a free list of LamSaved (all of one lambda have the same sizes). Restore puts the object back
  and clears its refs, so the pool does not keep script objects alive.
- BinTrees: CoreCLR 94 -> 70ms, IL2CPP Win 343 -> 183ms (-47%), Android 1244 -> 610ms (-51%).
  MiniRay (R recurses) -4% on Android. The others are unchanged.

## MiniRay as WebAssembly in WACS (pure C# wasm interpreter, 0.16.14)

- The module is miniray.c with a `run(step)` export (tools/wasm). It is built with wasi-sdk 34 using wasm2cil's flags
  (-O3 -ffast-math), has no imports, and is embedded as base64 in MiniRayWasm.cs. The checksum equals the C and
  SlimCs ones (5136049).
- Every 10th pixel, ms (median):
  | | native C# | SlimCs | WACS default | WACS super | WACS switch | WACS switch+super |
  |---|---|---|---|---|---|---|
  | CoreCLR | 17-19 | 224-303 | 2115 | 1951 | 1620 | 1630 |
  | IL2CPP Win x64 | 32.6 | 252 | 9041 | | | 4047 |
  | Android ARM64 | 78.3 | 849 | | | | 13399 |
  SlimCs is 6-7x faster than WACS's fastest mode on CoreCLR, 16x faster on IL2CPP and Android.
- WACS module load (parse + instantiate): CoreCLR 13-235ms, IL2CPP 37-88ms, Android 495ms.
  SlimCs compiles the script in 7-29ms.
- CoreCLR SlimCs MiniRay varied 224-303ms over this session without code changes (long runs warmed the CPU);
  it was 207ms earlier.
- The original miniray.wasm (wasm2cil repo) imports wasi_unstable and renders the full 600x220 image. A full image in
  WACS takes minutes, so the step version is what is measured.

## WACS transpiler (wasm -> .NET assembly)

- `wacs build miniray_step.wasm --emission aot-linked` (WACS.Cli 1.10.1) gives MiniRayLinked.dll: one static method per
  wasm function taking a ThinContext. The checksum matches (5136049).
- CoreCLR, every 10th pixel: native 16-20ms, WACS AOT 32-34ms (1.6-2x native), SlimCs 229-269ms. Module load: standard
  emission 208ms, aot-linked 0.8-100ms. It is 7-8x faster than SlimCs there, because the JIT compiles the transpiled IL.
- It does **not** run on Unity / IL2CPP with these packages. The generated assembly needs Wacs.Transpiler.Lib
  (net9.0 only), and the Unity linker fails to resolve System.Reflection.Metadata, System.Runtime.Intrinsics,
  System.Text.Json and Wacs.ComponentModel(.Parser). On IL2CPP the only WACS option is the interpreter
  (switch+super: 4.0s Win / 13.4s Android vs SlimCs 0.25s / 0.85s).

## WACS transpiler output on Unity IL2CPP (netstandard2.1 runtime + rewritten assembly)

- The transpiled assembly calls only 6 types of Wacs.Transpiler.Lib: ThinContext, ModuleInit, TypedDelegateInvoker,
  and Memory / Bulk / NanHelpers. Extracted into tools/wasm/WacsTranspilerRuntime (netstandard2.1, same assembly name
  and version), they compile with no changes.
- The transpiled assembly itself targets System.Runtime 9 and calls .NET 7+ APIs: RuntimeHelpers.CreateSpan (data
  segments), TryEnsureSufficientExecutionStack and Math.CopySign. tools/wasm/WacsNetStandard (Mono.Cecil) retargets it
  to netstandard 2.1 and redirects those calls to NetStandardCompat. CreateSpan becomes InitializeArray into a cached array.
- miniray, every 10th pixel, ms: IL2CPP Win native 32.7 / WACS AOT 75-80 (2.2-2.4x) / SlimCs 246.
  Android native 78.1 / WACS AOT 160 (2.0x) / SlimCs 858.
  Ahead-of-time wasm -> C# -> IL2CPP is 3-5x faster than SlimCs here. It is the option for shipped code without
  hot reload; SlimCs is the option when code has to be loaded at run time (the WACS interpreter is 16x slower).

## Opcode profile (SLIMCS_PROF, 2026-11-28)

`cd bench/SlimCs.Benchmarks; dotnet run -c Release -p:DefineConstants=SLIMCS_PROF -- prof` counts dynamic opcodes and prev>op pairs (`Prof.Hit` in Exec/ExecEh, generated only under the define).

- Every workload runs at about 1.1 ns/op on CoreCLR (MiniRay 208M ops / 239 ms; NBody 112M ops / 121 ms). **Dispatch-bound: the only lever is the op count**, not the op bodies.
- MiniRay: Mov12 12.5% + Mov4 12.3% (Vector3 / arg copies; Mov4>CallGo 4.1%), MulF32>AddF32 9.1% (multiply-add fusion candidate), CallGo+RetF 12.8%.
- NBody: LdElem8>MulF64 17% (`a[i]*x` fusion), AddF64>StElem8 8%, StElem8>LdElem8 10.7%.
- Fannkuch: LdElem4>StElem4 11.3% (`a[i]=a[j]` element copy), IncI32>AddI32Imm>JLtI32 6.6%.
- BinTrees: ConstRef>RefEq>JmpIfNot 5.4% each (`x == null` should be one JRefNull/JRefNotNull), JmpIf>CallF 10.7%.
- AStar: JNeI32Imm>Const4 4.5%, MulI32Imm>AddI32Imm 2.9% (`y*W+x` index).
- IL2CPP C++ (Vm_Exec.cpp): the op bodies are lean (no checks). Mov12 reloads `ip[1]`/`ip[2]` for its second store, because MSVC cannot rule out the store aliasing the code → read operands into locals once in multi-store ops.

### Fusions from the opcode profile (2026-11-28)

- `x == null` / `!= null` in a condition → JmpNull / JmpNotNull (was ConstRef + RefEq + JmpIf). BinTrees -11% ops.
- `a*b ± c`, `c - a*b` (float/double) → MulAdd / MulSub / SubMul (no FMA: same rounding, checksums unchanged). MiniRay -16% ops, NBody -17%.
- Fast declared-function call: result `Mov` + `Jmp end` → MovJmp4 / MovJmp / MovJmp12 / MovJmpRef.
- Mov2 / Mov4x2 / Mov12 read their operands into locals once (no ip[] reload after the first store).
- IL2CPP Win x64 (ABBA, 3 rounds): MiniRay -11.7%, Fannkuch -12.8%, Fib -12.2%, Call -10%, NBody -9.4%, BinTrees -3.6%. Layout still top.
  Linq +24% / TryLoop +29% use none of the new ops: code placement noise (see the Android ±10-16% note); recheck next run.
- Not done: arguments evaluated straight into the callee's parameter slots (slots are only known by fixup after the body compiles; an argument that calls the same function would clobber them).
- Vector3.SlimCs / Ctor rows fail on IL2CPP in both prev and cur ("Vector3 に 'zero' がありません"): pre-existing, unrelated.

### More fusions (2026-11-28, second round)

- `a[i] = b[j]` (int/float, long/double) → CpElem4 / CpElem8. Fannkuch -11% ops.
- `a[i] ±= v`, `a[i] ±= x*y` (int, float, double) → ElemAdd/ElemSub/ElemMulAdd/ElemMulSub, only when the right side has no effects
  (literals, locals, arithmetic without user operators or integer division, element reads): C# reads the old element first.
  NBody -32% ops.
- Mov12 pairs → Mov12x2 (also the argument moves of a fast function call, paired by size). `Jmp` to a lambda's RetF → RetJ
  (done after HostCopy, so the light copy keeps its Jmp to its own Ret). BinTrees -6% ops.
- Op counts vs the first profile: MiniRay 208M → 161M (-23%), NBody 11.2M → 6.3M (-44%), BinTrees 12.5M → 10.5M (-16%), Fannkuch -11%.
- IL2CPP Win x64 (prev = the first round of fusions): NBody -31% (first run) / -11% (second run). MiniRay -2% / +5.6%, Fannkuch +7.7% / -3.9%.
  Loop, Fib, Call, TryLoop, which use none of the new ops, moved ±10-23% between those two runs.
  **Build-to-build code placement noise on IL2CPP is ±15-20%: it hides op-count gains under ~10%.** Count ops (SLIMCS_PROF)
  to judge a fusion, and look at IL2CPP only for big changes.
- The switch is now 226 cases (Vm_Exec 0x33fa bytes, was 0x2e00). Layout still top.
- Fix: a script's `using` (and the parameter / result type namespaces) now wins over a registered simple name, so with both
  UnityEngine.Vector3 and System.Numerics.Vector3 exported, `Vector3` follows the script. The Vector3 / Ctor rows run again on IL2CPP.

## Everyday algorithms (Algorithms.cs, 2026-11-28)

| workload | n | CoreCLR | IL2CPP Win x64 | hot ops (SLIMCS_PROF) |
|---|---|---|---|---|
| QSort (recursive Hoare) | 200000 | 3.4x | 5.8x | LdElem4 + J{Lt,Gt}I32 pairs: the scan loops |
| Crc32 (table) | 1000000 | 6.7x | 6.1x | `crc >> 8` on uint is ShrU32, an **Ext** op (out of the hot switch) |
| Fnv (FNV-1a 64 over strings) | 100000 | 6.4x | 2.4x | LdChar, I32ToI64, XorI64, MulI64 (string concat dominates native) |
| Sieve | 2000000 | 14.2x | 10.4x | `long j` loop: I32ToI64 + LeI64 + JmpIf + I64ToI32 (no I64 compare-jump ops) |
| Dict (Dictionary<int,int> count) | 200000 | 24.2x | **56.9x** | `TryGetValue(k, out int c)` goes through **CallR** (reflection call site); `d[k] = ...` is CallD |

- Next candidates: a generated wrapper (CallW) for methods with out parameters, ShrU32 into the hot switch, I64 compare-jumps.

### Algorithms: fixes (2026-11-28)

- Delegate invokers for methods whose **last** parameter is ref/out (LF/LA shapes, static and class-instance methods):
  the variable's own slot is passed (`V.Ref<T>`: value slot, or the reference slot reinterpreted; bool/char slots get their
  high bytes cleared first). `Dictionary.TryGetValue`, `int.TryParse` no longer go through CallR (reflection).
  Dict: IL2CPP 241 → 26.4 ms (57x → 6.5x native), CoreCLR 24x → 8.7x.
- DivU32 / RemU32 / ShrU32 / LtU32 / LeU32 / U32ToI64 moved from Ext into the hot switch: Crc32 IL2CPP -23%, CoreCLR 6.7x → 4.1x.
- J{Lt,Le,Gt,Ge,Eq,Ne}I64 compare-and-jump: Sieve -11% ops, IL2CPP -21%.
- Switch: 238 cases (Vm_Exec 0x3588 bytes), layout still top. MiniRay / NBody / QSort unchanged within noise.

## C# `dynamic` on IL2CPP (2026-11-28, Win x64, Unity 6000.3)

Probe: Assets/Tests/DynamicProbe.cs (a DynamicObject + ExpandoObject), row `Dynamic.Dyn`, built with
`$env:SLIMCS_API_NETFX='1'; ./unity/run-perf.ps1 -Full -Only Dynamic.Dyn` (PerfBuild switches to API level .NET Framework;
Assets/Tests/link.xml keeps Microsoft.CSharp whole, it only exists in those builds).

- API level .NET Standard: `dynamic` does not compile (no Microsoft.CSharp).
- .NET Framework level: get member / set member / invoke member **work** (the binder's expression trees run on the
  System.Linq.Expressions interpreter). About 1.2 µs per dynamic operation (40000 operations in 46 ms).
- **Implicit conversion of a dynamic result** (`int hp = d.Damage(1)`, `(string)d.Name`) **fails**: NullReferenceException in
  CSharpConvertBinder → RuntimeBinder.BindCore (→ ExpressionTreeRewriter.VisitBoundLambda when stripping is off). The IL2CPP
  build log warns that generic methods of Microsoft.CSharp could not be generated ("cannot be expanded ... with 0 instantiations").
  Workaround: take the result as `object` (dynamic → object needs no binder), then a plain cast: `object o = d.Damage(1); int hp = (int)o;`.

## Script classes (2026-11-28)

`class Name { fields; Name(params) { } methods }` in a script (ScriptObject.cs, docs: ClassTests.cs). Design:

- One runtime type, `ScriptObject`; each script class has a compile-time `ScriptClassType : TypeDelegator` (equality by
  reference) so values of different classes do not mix. Delegate types / LambdaInfo.ParamTypes / NewArr use the erased type
  (`ScriptTypes.Erase`); LambdaInfo.SigParams / SigRet keep the static signature.
- Methods are local functions "Class.Method" with `this` first (CallGo fast path, recursion, light host path all reused);
  the parser rewrites bare member names to `this.X` unless a parameter / local of that name is in scope.
  Their delegates go into the ScriptType when the script runs (ClsMethod) for the host API
  (`prog.Type("Enemy").New(100)`, `obj.InvokeVoid("Damage", 30)`, `obj.Get<int>("Hp")`).
- Fields: the first 4 references and 32 value bytes are fields of ScriptObject itself (R0..R3, V0..V3, indexed from R0 / V0;
  the static constructor checks the runtime laid them out in order), the rest in RefSlot[] / byte[] (Ext ops *X).
  **One allocation for a small object** — with separate arrays BinTrees was 211 ms on IL2CPP (2 allocations per node),
  inline 191 ms; the host class TreeNode 184 ms.
- A constructor that only stores parameters / literals into fields is expanded at `new` (no call); stores of null / 0 / false
  are skipped (a new object is zero) and the object is built straight into the destination when no argument sits there.
  BinTrees ops: 17.2M (call) → 11.2M (host class: 10.5M).
- Stores into reference slots go through `Unsafe.As<RefSlot[]>(refs)[i].V` (gen_vm.py STORE_REF): IL2CPP put an
  ArrayElementTypeCheck (array covariance) on each of the 23 `refs[...] =` stores in Vm.Exec; a struct array has none
  (the write barrier stays). StElemRef keeps the check (script arrays may be covariant).

Limits: no static members, no inheritance / interfaces / properties, no object initializers, `List<Enemy>` holds
ScriptObject (members need a typed variable), methods have at most 3 parameters (+ this).

### Script classes, round 2 (2026-11-28)

- Inlining: a function / method with an `=> expr` body that only reads its parameters (no call, assignment, lambda, outside
  name) is compiled in place at each call: a fresh copy of the expression (Parser.ReparseBody), its parameters as aliases of
  the argument slots (Compiler.Alias; PopAliases keeps the statement's temps). MiniRay ops 160.9M → 140.1M (O() and U()),
  IL2CPP 218 → 205 ms. `SLIMCS_NOINLINE=1` or `=Name,Name` turns it off at compile time (for comparisons).
  - First version emitted the inline code *after* the call (both ran; the results were right): +10M ops. The op counter
    (SLIMCS_PROF) caught it, the tests could not — count ops after a codegen change.
- Properties: auto properties are fields; `=> expr` / accessor bodies are methods get_X / set_X(value) (a getter `=> expr` is
  inlined like any method). Host: `Get<T>` / `Set<T>` call the accessors.
- Host handles: `type.Action<T1>("Damage")`, `type.Func<TR>("Describe")` return the method delegate (no lookup per call),
  `type.Field<int>("Hp")` a ScriptFieldRef<T> with the resolved place.

## Time per op (SLIMCS_PROF, 2026-11-28)

`prof` now also times ops: Prof.Hit takes Stopwatch.GetTimestamp and charges the gap to the previous op, minus the Hit
overhead (Prof.Calibrate, ~20.7 ns on this machine). Ops of ~1 ns vanish in the overhead; what shows are the slow ops
(CoreCLR, net ns per op):

| op | ns | where |
|---|---|---|
| CallR | **398** | Dict: `foreach (var kv in dict)` — Dictionary.Enumerator is a struct holding references (kept boxed), so MoveNext / Current went through reflection |
| CallF / RetF / RetJ | 12–21 | recursion (the callee's region is saved and restored per call): BinTrees 77 %, QSort 98 % of the net time |
| NewObj | 17 | script object allocation (host `new TreeNode` via CallW: 11) |
| CallD | 15 | delegate invokers (TryGetValue, indexer) |
| Concat / ToStrI32 | 17.5 / 7 | Fnv (host string work) |

Fix for the first: foreach over any IEnumerable<T> (not arrays / strings, not Nullable elements) uses EnumMove / EnumMoveJ
(MoveNext through the interface) and EnumCur (Current through an EnumReader<T> made with MakeGenericType: no boxing).
Per element on CoreCLR: Dictionary 722 → 16.6 ns, dict.Values 605 → 11.6 ns, List<int> 15.8 (Count + indexer calls) → 9.7 ns
(and changing the list while it runs now throws, as in C#). IL2CPP Dict workload 25.3 → 11.7 ms (6.5x → 2.7x native).

### foreach: the collection's struct enumerator (2026-11-28)

As C# does, foreach over a collection whose public GetEnumerator() returns a struct IEnumerator<T> (List<T>.Enumerator,
Dictionary<K,V>.Enumerator, ...) uses that enumerator: boxed once in a reference slot, MoveNext / Current called on the box's
value in place (StructEnum<TEnum, T>: Unsafe.As over the payload, constrained calls). Otherwise IEnumerator<T> (IfaceEnum<T>).
Ops EnumBegin / EnumMove / EnumMoveJ / EnumCur / EnumEnd take the adapter from the pool.

IL2CPP Win x64, 100k Dictionary<int, int> + 100k List<int> (native 0.6 ms):

| | no AotHint | test's own AotHint | SlimCs built-in hints |
|---|---|---|---|
| struct enumerator | 7.8 ms | 2.68 ms | 3.2 ms |
| IEnumerator<T> | 6.1 ms | 2.87 ms | 3.35 ms |

- The adapters are made with MakeGenericType at script compile time: without a hint IL2CPP runs them as fully shared generic
  code (2.4-2.9x slower). **A hint anywhere in the player build specializes them for every use.** SlimCs.dll now carries hints
  for List / Dictionary / KeyCollection / ValueCollection / HashSet of common element types (AotHint.BuiltinEnumHints);
  `AotHint.StructEnum<TColl, TEnum, T>()` / `AotHint.Enum<T>()` for others.
- CoreCLR measured the struct path slower (Dictionary 21-23 vs 18-20 ns per element): MakeGenericType'd code starts at tier 0,
  the interface path runs precompiled BCL code. Do not judge this on CoreCLR.
- `SlimBindings.UseStructEnumerators = false` selects IEnumerator<T>.

### foreach on IL2CPP: pick the path at compile time (2026-11-28)

Which code IL2CPP has can be seen at run time: an instantiation it did not compile runs the fully shared body, and **all such
instantiations of a method share one MethodInfo::methodPointer** (Assets/Tests/FgsProbe.cs, row Probe.Fgs:
Dictionary<S1,S1>/<S2,S1>/<int,S2>.Enumerator.MoveNext one pointer; Dictionary<int,int> used by the player its own).
`Il2CppCode.HasOwnCode(m)` compares m's pointer with the same method over a private sentinel struct.

With SlimBindings.UseIl2CppMethodPointers, foreach over a struct enumerator picks:
1. NativeEnum<TR>: the player's own MoveNext / get_Current called by method pointer (`delegate* unmanaged[Cdecl]`, this =
   the box's payload, + MethodInfo*), TR = PtrInvokers.RetType shape (built-in hints for the shapes). No generic adapter code.
2. StructEnum<TEnum, T> when it has its own code (AotHint / built-in hints).
3. IfaceEnum<T>.

IL2CPP Win x64, Dictionary<long, int> + List<short> (100k each, used by the player, not in the built-in hints; native 0.81 ms):
StructEnum (shared) 12.1 ms, IfaceEnum (shared) 9.2 ms, **NativeEnum 3.2 ms**. With built-in-hinted types all three ~2.7-2.9 ms.

Pitfall: a managed function pointer (`delegate*<...>`) on IL2CPP is a MethodInfo* (the generated call reads the code pointer
out of it): calling a raw code pointer that way crashed the player. Use `delegate* unmanaged[Cdecl]` (as PtrInvokers).

### Method pointers for compiled generic instantiations (2026-11-28)

PtrInvokers refused every method of a generic type instantiated over value types (a not-compiled one has the fully shared
signature). Now it accepts the ones with their own code (Il2CppCode.HasOwnCode, methods and constructors): e.g.
Dictionary<int, int>.TryGetValue / set_Item, List<int>.Count / get_Item when the player uses those types.

| row (UseIl2CppMethodPointers) | Win x64 before → ptr | Android G127D before → ptr |
|---|---|---|
| Dict (TryGetValue + indexer, 200k) | 13.6 → 8.0 ms | 42.6 → 21.6 ms (native 12.1) |
| ListFor (`for` + l.Count / l[i], 100k) | 1.72 → 1.52 ms | 5.44 → 4.20 ms |
| Foreach (Dictionary<long,int> + List<short>, unhinted) | 10.2 → 2.5 ms | 39.5 → 9.6 ms (native 1.9) |

Android (ARM64) shows the same pointer pattern as Win x64 (Probe.Fgs: Dictionary<S1,S1>/<S2,S1>/<int,S2> share MoveNext and
Current; the player's Dictionary<int,int> / List<int> have their own), so the detection holds there too.

## UseIl2CppMethodPointers on by default (IL2CPP detection)

`SlimBindings.IsIl2Cpp`: on IL2CPP a managed function pointer (`&Method`, ldftn) is the method's `MethodInfo*`, equal to
`MethodHandle.Value`; CoreCLR / Mono give a code address. No call is made, so the probe is safe on every runtime.
`UseIl2CppMethodPointers` now defaults to it. Confirmed: Win x64 IL2CPP and Android G127D report `IsIl2Cpp=True`,
CoreCLR tests `False`. Perf rows still compile their plain `SlimCs` rows with pointers off (Workloads.Get) so history stays
comparable; the `*Ptr` rows show what the default now gives (Dict Win 7.9 ms / Android 21.6 ms vs 11.0 / 42.0 without).

## List<T>.Count / list[i] as VM ops

`LdListCnt` / `LdList4` / `LdList8` / `LdListRef` read `_size` and `_items` at offsets measured once per List<T> type
(`_size` by ClassFieldOffset, `_items` by scanning a fresh list for its array reference), bounds-checked against `_size`
(ArgumentOutOfRangeException like List). Other element sizes (bool, short, structs) keep the call.
ListFor (`for (i < l.Count) s += l[i]`, 100k ints): Win IL2CPP 1.68 → 0.93 ms (with or without pointers; native 0.12),
Android 5.44 / 4.20 (ptr) → 3.62 ms. Probe works on both (same Unity class library field names).

## Field offsets from UnsafeUtility.GetFieldOffset

In Unity, `UnsafeUtility.GetFieldOffset(FieldInfo)` is found by reflection (UnityEngine.CoreModule) and used first for
struct and class field offsets (SlimBindings.OffsetOf / ClassFieldOffset, List `_items`); the byte probes remain the
fallback outside Unity. For a class field it includes the object header, taken off by calibrating on a one-field class.
Win IL2CPP check (all equal to the probes): Vector3.y 4, .z 8, Bounds.m_Extents 12, List._size 8, ._version 12,
Dictionary._count 16, ScriptObject.V0 56.

## Recursive calls: cheaper region save / restore

LambdaInfo.Save / Restore (each recursive CallF / RetF copies the callee's frame region aside and back):
values by Unsafe.CopyBlockUnaligned instead of Span.CopyTo; references by a plain RefSlot loop when the region has at
most 4 (Array.Copy / Array.Clear have a fixed cost of type checks on IL2CPP), Array.Copy above that (an element loop
was 20% slower on BinTrees: two barriered stores per element). Null / bounds checks off for LambdaInfo.
Win IL2CPP, 3 rounds: BinTrees 189 → 151 ms, BinTreesHost 181 → 141 ms; QSort 55-64 → 46-55 ms (this row moves ±15%
between builds by itself). Next step: save only the slots live across the call (compile-time liveness) instead of
the whole region.

## Recursive calls: save only the slots in use, return path in one method

- A self-recursive CallF carries two more operands: the value bytes / references of the region in use at the call
  (`_val - base`, `_ref - base`: slots are handed out stack-wise, everything above is free). Save / Restore copy that
  prefix only; other calls (mutual recursion, calls from nested lambdas) pass -1 = the whole region.
- Save / Restore are AggressiveInlining (into CallFunction / ReturnSlow); a recursive return with a result of at most
  16 bytes keeps it in locals across the restore instead of calling ReturnRecursive (stackalloc).
- Win IL2CPP, 3 rounds: QSort 55 → 43 ms (3.6x native), Fib 2.70 → 2.44 ms; BinTrees 148 ms unchanged (its live prefix
  is most of the region: the remaining cost there is the call machinery and NewObj, not the copies).

## MiniJSON workload (unmodified OSS source as a script)

`MiniJsonBench.g.cs` (tools/gen_minijson_bench.py): MiniJSON parses then serializes 2000 records (strings with escapes,
nested objects / arrays, numbers). Findings:
- **IL2CPP cannot invoke string constructors** (`new string(char[])` by reflection or pointer: "All String constructors
  should be redirected to String.CreateString"). Scripts' `new string(...)` now call SlimCs.StringCtors.Create overloads.
- **A `try` anywhere (here: `using` in MiniJSON's Parser) made every function call slow**: the script ran on ExecEh and
  each call started a nested VM loop (CallF 49 ns, 25% of the time). Now calls stay in the loop: on an exception
  VmHelpers.HandleEh matches the handlers of the function running at the throw (found from the newest call record:
  slow record's Info, fast record's busy slot), then drops that call and searches its caller at the call site.
  Profiled net time 134 → 48 ms (CoreCLR); remaining time is 78% CallD (StringReader.Peek/Read, StringBuilder.Append,
  Convert.ToChar through delegates).

| MiniJson (Win IL2CPP) | ms | vs native |
|---|---|---|
| Native | 12.1 | |
| SlimCs (delegates) | 111 → 98 | 8.1x |
| SlimCs + method pointers (IL2CPP default) | 78 → 66 | 5.5x |
| CoreCLR | 48 (native 13) | 3.7x |

## Host calls: what the IL2CPP C++ showed (MiniJSON)

- **Missing built-in hint for char results**: `Convert.ToChar(int)` (PSF1<long, ushort>), also string[i] / char.ToUpper
  shapes, had no pre-compiled method-pointer invoker and fell back to delegates. `ushort` added to the built-in return
  shapes (arity 0-2). MiniJson ptr 72 → 54 ms (5.5x → 3.9x).
- **Delegate invokers' reference arguments** (`V.R<T>` / `V.W<T>` in shared generic code): `(T)r[op]` compiled to
  rgctx init + NullCheck + bounds-checked GetAt + Castclass with an rgctx type lookup, `r[op] = v` to
  ArrayElementTypeCheck. Now RefSlot reads / writes without a cast for reference types (structs with references keep
  the boxed path), checks off for V. MiniJson through delegates did not move (~107 ms): the cost there is the delegate
  invoke itself (open-instance delegates of virtual methods such as TextReader.Peek); method pointers are the IL2CPP default.
- **Method-pointer invoker body is already minimal** (IPCF0: one indirect call with the MethodInfo*); per call the VM
  adds CallD's virtual Invoke and a RefToPtr op per reference argument / receiver. A discarded object result
  (`sb.Append(c);`) no longer gets its PtrToRef op.
- MiniJson ptr now 3.1-3.2x native on Win IL2CPP (CoreCLR 3.7x).
- Receivers of method-pointer calls: `RecvPtr` (RefToPtr + null check → NullReferenceException instead of a native crash);
  a receiver that is the object result of the previous pointer call (`sb.Append(a).Append(b)`) skips the
  PtrToRef / RefToPtr round trip (`ChkPtr` on the raw pointer). Checked on Win IL2CPP ([CHECK] line of the perf player).
  MiniJson ptr 52 → 50 ms (its own code has few chains). run-perf.ps1 / run-android.ps1 now flag missing AotHints as [NG]
  (run-perf exits 2): such a row measured a slow fallback.
- Android G127D (ARM64): [CHECK] null receiver → NullReferenceException, chained Append correct; [OFFSET] UnsafeUtility
  offsets equal the probes (same values as Win). MiniJson: native 50.2 ms, delegates 345 ms (6.9x), pointers 160 ms (3.2x).

## Dispatch experiment: switch vs call threading (ThreadingProbe.cs)

(The probe code was removed after the experiment; see commit 6ab934c.) A 9-op register VM, one 7-instruction loop body, n = 1M (7M instructions), the same code for every dispatcher:
Switch (one switch loop), FnPtr (handler per instruction through C# `delegate*`, loop `ip = fn[ip](ip, r)`),
NativePtr (IL2CPP: the handlers' native methodPointer through `delegate* unmanaged`), Tail (each handler calls the next
handler itself, back to the loop every 256 steps).

| ms (vs native) | CoreCLR | Win IL2CPP | Android G127D IL2CPP |
|---|---|---|---|
| Native C# loop | 0.62 | 0.60 | 0.96 |
| Switch | 4.5 (7x) | 4.3-6.6 (7-11x) | 24.6 (26x) |
| FnPtr | 16.6 (26x) | 10.3-11.2 (17-19x) | 25.5 (27x) |
| NativePtr | - | 10.3-11.2 (17-19x) | 25.5 (27x) |
| Tail | 4.2 (7x) | 52.7 (88x) | 34.0 (35x) |

- Call threading never beats the switch: Win IL2CPP 2.4x slower (a call + return per instruction, ip / registers
  through memory), Android equal (both ~3.6 ns per instruction there: one hot indirect branch either way).
- On IL2CPP a managed function pointer is the MethodInfo*; the call is `il2cpp_codegen_get_direct_method_pointer(mi)`
  (one load) then a direct call: FnPtr and NativePtr are the same speed.
- Tail calls are only cheap on the CoreCLR JIT; IL2CPP's C++ keeps them as real calls (and the extra MethodInfo* argument).
- il2cpp.exe crashes (NullReferenceException in GenericsCollection.Inflater) on an array of `delegate*<...>`: use void*.
Conclusion: keep the switch VM; per-instruction work (fusions, fewer copies) is where time goes.

## QoiSharp (image codec, unmodified OSS) as a script (2026-11-28)

QoiSharp (MIT, tests/SlimCs.Tests/Projects/QoiSharp) encodes then decodes a 256x256 RGBA image: tools/gen_qoi_bench.py
generates QoiBench.g.cs, and the result equals the native one on every platform.

| | native ms | SlimCs ms | ratio |
|---|---|---|---|
| CoreCLR | 0.65 | 12.6 | 19.5x |
| IL2CPP Win x64 | 0.72 | 12.5 | 17.4x |
| IL2CPP Android | 2.65 | 49.8 | 18.8x |

- 11.8M ops (about 180 ops per pixel for encode, decode and the compare loop) at about 1.07 ns/op on CoreCLR. No op is
  slow; the mix is Mov4/Mov4x2 19%, AndI32Imm 8%, LdElemU8/StElemU8 17%. This is the interpreter's floor for byte-pixel
  loops (compare: MiniJson at 3.3-3.5x spends its time in host calls).
- `CalculateHashTableIndex(...) => ... % HashTableSize * 4` is not inlined: it reads the const `QoiCodec.HashTableSize`,
  a top-level name, so Inlinable rejects it. Folding consts would let it inline (about one call per pixel).
- Language support added so the source runs unmodified:
  - default parameters
  - overloaded script functions
  - `T[] a = { }`
  - `a[x..y]` (ScriptRanges.Slice)
  - value patterns (`is > -3 and < 2`)
  - Span/ReadOnlySpan<char> mapped to array/string, `.AsSpan()` dropped
  - `class E : XxxException` with forwarding constructors aliased to the base type
  - qualified `N.Type` names
  - `enum E : byte`
  - functions with 5-8 parameters

## Spans as (array, start, length) locals (2026-11-28)

A `Span<T>` / `ReadOnlySpan<T>` variable or parameter `s` is lowered by the parser into the locals `s`a` (the array; a
string for `ReadOnlySpan<char>`), `s`o` and `s`n`. Nothing exists at run time, so:

- `.Slice`, `[a..b]`, `AsSpan(...)` and `.Length` are int arithmetic: no allocation.
- `s[i]` is `SpanIx` (i checked against the length, plus the start) followed by the ordinary array op, so it costs one op
  more than `a[i]`.
- Writes reach the array.
- A span parameter is three parameters; an array argument passes length -1, and the callee prologue turns that into the
  rest of the array.
- Where a value is needed (a host call, `foreach`, a return value), the span is copied with ScriptRanges.Slice.

Measured on CoreCLR: `Sum(a.AsSpan(k, 16))` against `Sum(a[k..(k + 16)])`, 1M calls, each summing 16 bytes in the script:

| | time | allocated |
|---|---|---|
| span | 97.7 ms | 0 MB |
| copy | 142.9 ms | 40 MB |
- Constructors and methods take span parameters too. `Slice`, `[a..b]` and `AsSpan(start[, length])` check their bounds
  with `SpanChk` (ArgumentOutOfRangeException, as in C#). It is an op, not a host call: checking a slice costs one op.
- The same 16-byte window workload on IL2CPP (VmPerfTests Span / SpanCopy, 100k calls):

  | | native | span | copy |
  |---|---|---|---|
  | Win x64 | 0.99 ms | 11.3 ms | 15.3 ms |
  | Android | 1.55 ms | 37.5 ms | 56.2 ms |

  Copying costs +35-50% plus garbage. Both new ops (SpanIx, SpanChk) run correctly under IL2CPP.
- Not done: dropping `SpanIx` for a constant index. The length is only known at run time, so the check stays. Fusing
  `SpanIx` with LdElem would mean one op per element type (the op explosion we avoid); measure a real workload first.

## Byte-loop codegen: no-op widenings and a[p++] (2026-11-28)

A bytecode dump of QoiSharp (reflection over ScriptProgram._code with Op.Names / Op.Arity) showed two kinds of waste:

- **`LdElemU8 t; Mov4 x, t`**: byte / ushort / char -> int conversions emitted a Mov4. Slots hold these zero-extended, so
  the conversion is a plain copy. AnyAs / IntoAs now skip it (NumConvIsMove), and a byte local used as an int is read in
  place.
- **`a[p++]`**: it became `Mov4 t, p; IncI32 p; LdElem .. t`. Now the element op reads p and IncI32 follows. For a store,
  this happens only when the value and the target do not read p, and not for the element-copy fast path. Side effect: if
  the access throws, p has not stepped yet (C# would have stepped it); only a catch that reads p can see the difference.
- Class consts with literal values are folded at their uses (Parser._constVals): 6% fewer ops on Qoi.

| Qoi | before | after |
|---|---|---|
| CoreCLR | 13.0 ms (19.6x) | 9.7 ms (13.2x) |
| IL2CPP Win x64 | 10.5 ms | 8.1 ms (-23%) |

On IL2CPP Win x64, Span also gained -14%. The other rows moved within the ±15-20% build placement noise.

## BigGustave (PNG decoder, unmodified OSS) as a script (2026-11-29)

BigGustave (public domain, tests/SlimCs.Tests/Projects/BigGustave) is the decoder side: every file except the encoder's
PngBuilder.cs and PngStreamWriteHelper.cs (that helper derives from System.IO.Stream, which a script class cannot).
The driver (tools/png_driver.cs.txt) builds a 128x128 RGBA PNG whose rows use all five filters, with zlib from
DeflateStream and the library's Crc32; then `Png.Open` decodes it and the driver sums the pixels through GetPixel.

| | native | SlimCs | ratio |
|---|---|---|---|
| CoreCLR | 1.06 ms | 7.4 ms | 7.0x |
| IL2CPP Win x64 | 1.37 ms | 9.5 ms | 7.0x |
| IL2CPP Android | 3.59 ms | 35.2 ms | 9.8x |

Inflate runs on the host (DeflateStream), so the ratio sits between MiniJson's and Qoi's.

Language support added:
- tuples: `(int x, int y)` types are ValueTuple; element names map to ItemN script-wide; `var (a, b) = ...`.
  A tuple literal is a zeroed struct plus Item stores, because IL2CPP strips ValueTuple.Create.
- `readonly struct` as a class (immutable, so sharing cannot be told from copying)
- constructor overloads with `: this(...)`; several constructors share the field initializers in a hidden `..init`
- overloads that differ only by script class types (compared unerased)
- `out` / `ref` parameters of script functions: a `SlimCs.Ref<T>` cell per call, copied back after the call
- throw expressions, static constructors, object initializers on script classes, bare `default`, local `const`
- `unchecked` / `checked` (no-ops at the time; supported since 2026-12-02, see `checked` below), attributes (skipped), `override` (a plain method)
- interfaces as stub classes: usable only as null, with no dispatch
- `HasFlag` on script enums, `long` array lengths, functions with up to 12 parameters

Fixes:
- casts to a script class: `IsInstanceOfType` cannot check a ScriptClassType, so they compile to a move (or a cast to
  ScriptObject)
- the namespace / type caches now rebuild when more assemblies load; before, `System.IO.Compression` loaded later was
  never found

Android also moved Loop / Fib / Float by +19-28%. Today's changes do not touch those rows, and the Android script
compares with the last run, not ABBA, so this is likely code-placement noise; the Win ABBA run did not show it.

## SafeStbImageSharp (stb_image port: JPEG / PNG / zlib in pure C#) as a script (2026-11-29)

SafeStbImageSharp (public domain, tests/SlimCs.Tests/Projects/SafeStbImageSharp, all of src/) decodes a 128x128 JPEG
(quality 85, 4:2:0) and a 128x128 RGBA PNG, both made with Pillow and embedded as base64 in tools/stb_driver.cs.txt.
Inflate, Huffman decoding, the IDCT and YCbCr conversion all run as script.

| | native | SlimCs | ratio |
|---|---|---|---|
| CoreCLR | 1.90 ms | 19.8 ms | 10.4x |
| IL2CPP Win x64 | 1.50 ms | 22.3 ms | 14.8x |
| IL2CPP Android | 5.59 ms | 82.2 ms | 14.7x |

Language support added:
- `#if` / `#elif` / `#else` / `#endif` (only `SLIMCS` is defined: `#if !SLIMCS` hides host-only code from SlimCs)
- generic types and methods, monomorphized on the tokens (ParserGenerics)
- script extension methods
- inheritance with static dispatch
- mutable structs
- indexers, operator overloads, `delegate` declarations
- `T? Name(...)` return types, and `S?` parameters of a script struct
- a member wins over a type of the same name

**Mutable script structs** are a ScriptObject box per variable, field and element:
- A copy (Op.CloneS) is made where C# copies the value.
- A zero box is made where C# zero-initializes: fields, arrays (Op.FillS), locals without a value, `default`.
- `this` is the box itself, so a method changes its caller's value.
- We first planned `StrongBox<ValueTuple>`. A boxed host struct goes through the slow host field path and is cloned
  on every write, while ScriptObject has the fast LdOF / StOF ops.

**Copy elision** (CompilerStructs):
- Before it, CloneS was 71% of the time at 186 ns each, about 48k copies per run.
- A variable or parameter that is never changed in place keeps the box it was given. In place means a field store, a
  mutating set_Item, a call of a method that changes `this` (found by a fixed-point pass over the script's methods), or
  passing by ref.

## アロケーション監査 (2026-11-29)

対策の結果は末尾の「PERF_ROADMAP / GC.md の完了」。CoreCLR .NET 10 / `GC.GetAllocatedBytesForCurrentThread` / 1 呼び出しあたり（ウォームアップ後）。

| ケース | 割り当て |
|---|---:|
| 通常ループ / `Compile` 直呼び / ローカル関数 / ホスト delegate / `List.Add` / 配列 foreach / `CallD` | **0 B** |
| キャプチャ付きラムダ（ローカル呼び出し） | **560 B** |
| キャプチャ付きラムダをホストへ返す | **504 B** |
| 再入（script → host → script） | **338 B / 段** |
| foreach List / Dictionary / HashSet | **40 / 48 / 40 B / ループ** |
| script 関数の ref / out | **24 B / 呼び出し** |
| `CallR`（`Math.Max(int,int)`） | **約 2 KB / 呼び出し** |
| `Evaluate<int>`（object 結果） | **24 B** |
| `object` の box / script クラス `new` | **24 B / 104 B** |
| `s += "x"` ×100 | **12.6 KB（O(n²)）** |

- 主因: `FreshFrames` が「キャプチャ付きラムダがあれば毎回フレーム」、`Frame.Calls` の `CallRec[8]` が常時 208 B、
  `foreach` が列挙子を 1 ループ 1 box、script の ref/out が `Ref<T>` セル、`CallR` が引数配列 + box。
- 0 B の範囲（通常ループ、`CallD`、`List.Add`、配列 foreach）は設計どおり。回帰テストは `SmokeTests.NoAllocation` 等。
- 対策の優先: `Calls` 遅延 → 列挙子 box 再利用 → `Ref<T>` プール → `Evaluate<T>` 直接変換 → キャプチャ付きラムダの
  エスケープ解析（`FreshFrames` 回避）→ 再入フレームのプール → 文字列連結の StringBuilder 化。

- `x = v` and `x++` through `operator ++` replace the box, so they do not count.
- Callers skip the copy for parameters the callee never changes in place.
- It cut the copies to almost none. The rest is calls: the decoder's small helpers are not inlined.
- `{ return expr; }` bodies (indexer `get`, for example) now inline like `=> expr`.

**Compile time**: about 120 ms steady for 5.4k lines on CoreCLR (160 ms in quick).
- The in-place analysis walks the AST by reflection.
- Walking whole function bodies from the top-level statements cost 320 ms per compile. Now functions are analyzed on
  their own and the result is cached per body.

**IL2CPP**: Mono's System.Type throws "Derived classes must provide an implementation" for members a TypeDelegator
leaves out. ScriptArrayType now implements `GetArrayRank`.

## Small block-bodied functions inline (2026-11-29)

A function with a `{ ... }` body of up to 80 tokens is compiled in place at its calls (Compiler.InlineBlockCall),
nested up to 3 deep:
- Only plain statements qualify: no lambdas, try, foreach, switch, nested functions, span / out parameters, or calls
  of itself.
- The body is re-parsed from its tokens (Parser.ReparseBlock) to get a fresh AST.
- Parameters the body never writes are other names for the argument slots; written ones get locals.
- `return` writes the call's result slot and jumps past the body.
- The body's locals sit above the temps the caller's expression holds.
- Not inlined, and called instead: when a name the body reads would be captured by a caller's local of the same name,
  or does not resolve yet (a static declared further down).

| ops (SLIMCS_PROF) | before | after |
|---|---|---|
| Stb | 14.68M | 10.95M (-25%) |
| Qoi | 11.08M | 9.26M (-16%) |

CoreCLR: Stb 19.8 -> 17.6 ms. IL2CPP Win, cur vs prev, two runs: Stb -8%, QSort -21%. But Sieve +28% and Float
+31% moved too, with byte-identical bytecode (no calls). That is the known build code-placement noise, so the op counts
are the measure here.

## virtual / override / abstract (2026-11-29)

A call `x.M(...)`, where M is virtual in x's static class or a base, branches on the object's class with
`JTypeEq obj class target`:
- The script's classes are all known when it compiles, so each class deriving from the static class gets its nearest
  declaration of M ahead of time.
- Each override is a branch with a direct call of it (CallF, or inlined).
- Classes that use the declared method jump to the declared method's direct call.
- Any other class (one a different compile declared) goes through its method table: `ScriptType.VirtualOf`, then the
  delegate. Today a script cannot derive from another compile's class, so no test reaches this path.
- A virtual method that nothing overrides compiles as a plain call.
- An abstract method's body throws NotSupportedException.
- On IL2CPP Win every row still runs; the timings moved within the build placement noise.

## 命令数ベースライン (prof --save / --cmp)

IL2CPP はビルドごとのコード配置で ±15-20% 揺れるため、改善の判定は動的命令数で行う。
`dotnet run -c Release -p:DefineConstants=SLIMCS_PROF -- prof --cmp` で `bench/ops_baseline.txt` との差分 (%) を表示、
改善を確定したら `prof --save` で基準を更新してコミットする。命令数は決定的 (同じコードなら毎回同じ値)。

## A1/A2/A3 (PERF_ROADMAP): 添字の I64ToI32 省略・for のループ不変 int→long 変換の外出し・MulAddI32・J{Lt,Gt}Elem4

命令数 (`prof --cmp`): Sieve −36.9%、QSort −13.1%、Dict −12.2%、Crc32 −8.3%、AStar −7.6%、Qoi −3.7%、Png −1.9%、Stb −1.3%。
IL2CPP Win (ABBA 3 回の中央値): Sieve −28.6%、QSort −12.6%、AStar −10.6%。その他は ±10% のノイズ内。追加した case は 3 つ。
- `a[(int)j]` (j が long): 要素命令は添字スロットの下位 32bit を読むので、変換なしで j のスロットを渡す (リトルエンディアン前提)。
- for 文: 条件・更新式で long として読まれる int ローカルのうち、ループ内で書かれないものは、ループ前に 1 回だけ long へ変換する。
  ループ内に呼び出し・ラムダ・ref 引数・try があるときは対象外 (呼び出し先のラムダが書き換える可能性があるため)。
- `J{Lt,Gt}Elem4 arr idx x target`: 右辺に副作用がない場合だけ融合する (評価順が「右辺 → 要素の読み込み」になるため)。

## A4/A5 (PERF_ROADMAP): for 条件の `.Length` のループ外出し、AddOF4

命令数: Fnv −24.6%、Stb −7.3%、Qoi −5.9%、Png −3.3%。IL2CPP Win: Fnv −10%、Qoi −14%、Png −3%、Stb +3% (ノイズ内)。
- for 文の条件に出てくる `s.Length` / `a.Length` は、ループ内で書かれない string / 1 次元配列のローカルなら、ループ前に 1 回だけ読む。
  StrLen が消えると、間に挟まらなくなった `IncI32` と `JLtI32` が既存の IncJLtI32 に融合する (Fnv の内側ループで 2 命令減)。
  当初案の `StrLenJLtI32` は不要になった (VM の case を足さずに済んだ)。
- `AddOF4 dst obj off x` = `o.f + x` (スクリプトオブジェクトの int / uint インラインフィールド)。
  Stb の FakePtr `_array[Offset + i]` に効く。もう一方の項に副作用がない場合だけ融合する。
- Fnv の残り `LdChar → I32ToI64` (12%) は、char を long スロットへ読む命令が要る。足す case 1 つ分の価値があるかは保留。

## struct の box の使い回し (Compiler.Recycle) と戻り値 box (sret)

調べた結果: Stb の割り当て 4 万回/デコードは、ほぼ全部が `new` (NewObj) で、コピー (CloneS) は 2,453 回だけだった。
主な出どころは、インライン展開されない `FakePtr<T>.operator +` の `return new FakePtr<T>(p._array) { Offset = ... }`。
そのため「x = y の移動」や「コピーを上書きに変える」はほぼ効かず、`new` を既存の box の中に作るほうが本命だった。
- 対象: `x = new T(..)` / `x = F(..)` / `x = a + b` / `x op= v` / `T x = new ..`。x は script struct のローカル変数で、その場で変更される名前 (_inPlace) に入る (= box を誰とも共有しない)。
  - 名前ごとに 2 つの専用 ref スロット (x 自身と使い回し用 $sr) を関数の入口で確保し、スコープが終わっても再利用しない。
  - 値は $sr の box に作り (`RenewS`: 型が同じならゼロにして使う、違えば新しく作る)、そのあと x と $sr を入れ替える (x の古い box が次回の使い回し用になる)。
  - ネストした関数・ラムダの中で使われている名前、ref / out で渡す名前は対象外。
- 戻り値 box (sret): struct を返す関数ごとに、どの関数のフレーム領域にも属さない ref スロット (RB) を 1 つ置く (CallF の退避・復元の対象外)。
  - 呼ぶ側は、使い回し用 box を持っている場所でだけ、呼び出しの直前に RB へ入れる。
  - 呼ばれた側は `return new T(..)` を RB の box に作る (RenewS は元のスロットを null にする = 1 回だけ使う)。
  - `return G(..)` は自分の RB の box を G の RB へ渡し、自分の RB は空にする。
  - 取られなかった box は誰も持たない box なので、後で使われても安全。
- `readonly struct` は class として扱っている (box を自由に共有している) ので対象外。Png の Pixel (1.6 万回) はこれに当たる。
- 罠: 関数本体のホスト呼び出し用の複製 (HostCopy) が、後から埋める番号 (Fix) を複製していなかった。RenewS の RB 番号が 0 のまま残り、refs[0] を壊していた。複製するように修正した。
- 結果: Stb の割り当て 4.7 MB → 1.27 MB (NewObj 40,231 → 1,730)、命令数 +1% (入れ替えの MovRef)。
  CoreCLR quick: Stb 9.8x → 8.6〜9.2x。IL2CPP Win (変更前のビルドとの ABBA、7 回): 18.36 → 17.20 ms (−6.3%)。
- RenewS は、参照 4 個以下・値 32 バイト以下でネストした struct がないとき、VM 命令の中で直接ゼロにする (Renew の呼び出しを省く)。

## 値で持つ struct (BitsN)

フィールドが数値・bool・enum だけの struct (readonly かどうかは問わない) を、ScriptObject の box ではなく、固定サイズの値型 `BitsN` として持つ。
- `BitsN` は生成コード (tools/gen_bits.py → src/SlimCs/Bits.g.cs)。サイズは 1〜8 バイトと 16/24/32/48/64 バイトで、struct のサイズ以上で最小のものを使う。
  - 型はビルド時に存在するので、IL2CPP でも `BitsN[]` や box 化が使える (実行時に組み合わせる ValueTuple は AOT で問題がある)。
- 実装は ScriptClassType (TypeDelegator) の元の型を `BitsN` に差し替える (HoldAs)。サイズ・値型の判定・スロットの種類は、ホスト struct の経路にそのまま乗る。
  - フィールドは StructField (ScriptValueField という FieldInfo を自前で用意) として扱い、C# と同じ配置にする (各フィールドを自分のサイズの倍数の位置に置く)。
  - コンストラクタは「ゼロの this を受け取り、this を返す関数」に書き換える。
  - 配列は `BitsN[]` (LdElemS / StElemS)。コピーは MovBytes。CloneS や RenewS は通らない。
- 対象外: 基底クラスやインターフェースを持つもの、64 バイトを超えるもの、コンストラクタ以外のメソッドが this を変更するもの。
- 制約:
  - 同じサイズの別の struct は CLR 上で同じ `BitsN` なので、object を経由した `is` では区別できない。
  - `List<Pixel>` は `List<BitsN>` になる (IL2CPP では値型の総称型が共有されないので、ビルドされていない組み合わせは作れない)。
  - `Pixel?` は `Nullable<BitsN>`。
- 罠: インライン展開した関数本体の中で `p.X = v` (値 struct の引数への代入) が呼び出し元の変数を書き換えていた。
  値で持つ struct では引数がスロットの別名になるため。その場で変更される名前も「書かれる引数」に含めて、引数のコピーを作るようにした。
- 結果: Png (BigGustave の Pixel) の割り当て 2,527 KB → 351 KB (NewObj 16,392 → 6)、LdOF4 19.7 万回が LdU8 に置き換わった。命令数は +0.9%。
  - CoreCLR quick: Png 7.0x → 6.6x。IL2CPP Win (ABBA 7 回): 9.01 → 8.68 ms (−3.6%、ノイズの大きい回)。
- 追記: 8 バイト以下の値 struct は byte / ushort / int / long で持つ (3 バイトは int、5〜7 バイトは long に切り上げ)。BitsN は 9〜64 バイトだけ。
  - スロットの種類は I32 / I64 になり、コピーは Mov4 / Mov、配列は byte[] / ushort[] / int[] / long[] で、既存の要素命令がそのまま使える。
  - Png の命令数は BitsN 版から −0.6%。
  - 切り上げで変わるのは、バイト数が外から見える場面だけ (Buffer.BlockCopy や Span の読み替え、ホストから見た配列の型、sizeof)。スクリプト内の配列の動作 (Length・添字・コピー) は変わらない。
  - 罠: `(L)o` (object からの値 struct の取り出し) が、スクリプトのクラスへの参照キャストとして扱われていた。値 struct はその分岐から外した。

## ホストの総称型にスクリプトの型を入れる (ScriptGenericType)

`List<Enemy>` / `List<Pixel>` は、実行時には変換後の型 (`List<ScriptObject>` / `List<long>`) で作る。
コンパイル時は TypeDelegator の ScriptGenericType で型引数を覚えておき、次のものを元のスクリプトの型に戻す (Compiler.Unerase)。
- 対象: メンバーの型、メソッドの戻り値、インデクサ、`foreach` の要素、`out` 引数、ラムダの引数と戻り値。
- 戻すのは、宣言で型引数 (またはそれを含む型) になっているものだけ。そうしないと、`List<Pixel>.LongCount()` が返す本物の long まで Pixel になる。
- 総称メソッド (`Enumerable.Where<TSource>`) の型引数の推論は実体の型で行い、ラムダの本体を型付けするときだけスクリプトの型を見せる。
- IL2CPP Win: ValueList (`List<P>` = `List<long>`、`List<Q>` = `List<Bits128>`、ToArray、object 経由、foreach) が動いた (0.27 ms)。
- 実行時の型と命令は変わらないので、命令数は全ワークロードで 0%。

## Stb の残りの割り当て (box の使い回しのあと)

SlimCs 1,272 KB に対して、ネイティブ版 (同じデコーダーを C# で実行) も 443 KB を割り当てる (画像バッファなど)。
差の約 830 KB は、ほぼ box 約 7,500 個 (1 個約 104 B) で説明がつく。
- RenewS で使い回せる box がなかった回: 3,340。
- struct のコピー (CloneS): 2,451。
- 代入以外の場所での new (引数に直接書くものなど): 1,727。
FakePtr を値として持っても減らせるのはこれだけ (Stb の時間の数 % 程度) なので、設計コストに見合わない。
`prof` は Stb のあとに、ネイティブ版の割り当て量と RenewS のミス回数を出す (SLIMCS_PROF ビルドのみ)。
- 追記: `x++` / `--x` (script struct の演算子 ++ は、型付けのときに `x = op_Increment(x)` へ書き換わる) を、使い回しの対象の解析に入れた。
  書き換えが解析より後なので漏れていた。これで Stb の RenewS のミスは 3,342 → 271、割り当ては 1,272 KB → 1,000 KB (ネイティブ版は 443 KB)。
- 追記: 引数に直接書いた `F(new T(..))` は、その呼び出し場所専用の box で作り、呼び出しのあとスロットに戻す。
  F は、ラムダを持たないスクリプトの関数に限る (デリゲートやホストのメソッドは box を保持しうる)。
  Stb の残りの `new` は、ほぼデリゲート (`idct_block_kernel(new FakePtr ..)`, `resample(..)`) の引数なので、これでは減らない。

## LdOFElemU8 と、`new T(..) { F = v }` を返す式本体のインライン展開

- `LdOFElemU8 dst obj refField intField x` = `o.A[o.O + x]`。A は byte[]、O は int で、どちらも同じスクリプトオブジェクトのインラインフィールド (FakePtr<byte> のインデクサ)。
  LdOFRef → AddOF4 → LdElemU8 の 3 命令が 1 命令になる。もう一方の項に副作用がない場合だけ使う。Stb の命令数 −6.1%。
- 式本体のインライン展開 (Inlinable) で、引数と初期化子の値が展開可能な `new T(..) { F = v }` も対象にした。
  これまでは NewExpr があるだけで対象外になり、`Vec3 operator +(..) => new Vec3(..)` や FakePtr の `operator +` が毎回関数呼び出しになっていた。
  命令数: MiniRay −34.8%、Stb は合計で −8.1%。
- IL2CPP Win (変更前のビルドとの ABBA、3 回): MiniRay 195.2 → 150.1 ms (−23%)、Stb 17.92 → 15.74 ms (−12%)、Png 7.86 → 5.92 ms (−25%)、Qoi 9.88 → 8.13 ms (−18%)。
  - QSort −13% と NBody +7% は、命令数が変わっていないのでノイズ。

## インライン展開されていなかった関数 (PROF_CALLS で一覧)

`PROF_CALLS=Stb dotnet run -c Release -p:DefineConstants=SLIMCS_PROF -- prof` で、CallGo の呼び出し先を回数の多い順に出す。
位置を DUMP_AT に渡すと、ソースの行が分かる。Stb の上位はすべて、展開されるはずの小さな関数だった。
- インデクサやプロパティの `{ }` 本体の get / set: パーサーが本体のトークン範囲 (BlockStart / BlockEnd) を記録していなかった。
  FakePtr の set が 1 デコードで 21 万回呼ばれていた。
- コンストラクタの `{ }` 本体: 同じく記録していなかった。フィールドの初期化子や基底クラスの呼び出しが差し込まれるものは、パースし直すとそれが失われるので対象外にしている。
- 連鎖だけのコンストラクタ (`C(T[] d) : this(d, 0) { }`): `new` の型付けの時点で、連鎖先の呼び出しに置き換える。
  - 罠: 引数が `null` だと、連鎖先を選び直すときに別のオーバーロード (`C(C other, int)`) が選ばれていた。元の引数の型へのキャストを付けて、C# と同じものを選ばせる。
- 結果: Stb の命令数 −18.5%。IL2CPP Win (変更前のビルドとの ABBA、7 回): 17.43 → 14.18 ms (−18.6%)。
- 訂正: 前回の IL2CPP の Png −25% / Qoi −18% は、バイトコードが変わっていない (命令数が同じ) ので、ノイズだった。

## 式本体に呼び出しがある関数・ローカル関数のインライン展開 (PROF_CALLS の理由表示)

`PROF_CALLS=<workload>` の一覧に、展開されない理由を出すようにした (トークン数 / 節点数の超過、再帰、ref 引数、呼び出し側で止めた理由など)。
- 式本体 (`=> e`) に呼び出しや代入があると、まったく展開されていなかった (式としては Inlinable で弾かれ、ブロックの範囲もない)。
  `{ return e; }` と同じものとして、ブロック本体の展開に乗せる (大きさは式の節点数 40 以下で判定)。MiniJson の PeekChar / NextChar / IsWordBreak (計 38 万回) が対象。
- ローカル関数を、それを宣言した関数の中から呼ぶ場合は、本体が読む外側の名前は同じ変数なので、展開してよい (同名の別の変数を拾う心配がない)。Png の GetLeftByteValue など (6.4 万回)。
- 展開の深さの上限を 3 → 5 段にした (Stb の GetAndIncrease が 3 段目で止まっていた)。コンパイル時間は悪化しなかった。
- 命令数: MiniJson −17.9%、Png −3.5%、Stb −1.3%。
- IL2CPP Win (変更前のビルドとの ABBA、5 回): MiniJson 113.2 → 101.0 ms (−10.7%)、Png 7.45 → 6.79 ms (−9.0%)、Stb ±1%。
  - Native 側も −5〜7% 動いているので、実際の改善は命令数の減少分程度と見る。

## コンパイル時間: AST のたどり (Walk) が 8 割だった

dotnet-trace (`dotnet run -c Release -- ctime` を `dotnet-trace collect` で計測、`dotnet-trace report <file> topN`) で調べると、
Stb のコンパイル (約 640 ms) の大半は Compiler.Children (リフレクションで子の節点を取り出す反復子) だった。
- 内訳: Children 自身 42%、その中のロック (NodeFields の lock) 24%、反復子のオブジェクト生成による GC 16%。
  - 補足: report の GC.RunFinalizers / PollGC は別スレッドの待ちで、コンパイルの時間ではない。
- パース (2 回) は合計 16% だけで、トークン列のキャッシュ (ロードマップの C1) は約 6 ms しか減らない。C1 は見送り。
- 対策:
  1. たどる回数を減らす: トップレベルの変数が捕まっているかの判定でクラスのメソッドをたどらない (メソッドから見えないため)、
     InlineBlockCall の複数回のたどりを 1 回にまとめる、WidenInvariants は条件式に候補がない for 文の本体をたどらない。
     → 約 285 ms。
  2. Walk をリフレクションからコード生成にした (src/SlimCs/AstWalk.g.cs)。生成器は tests/SlimCs.Tests/AstWalkTests.cs にあり、
     AST の型を変えたら `UPDATE_AST_WALK=1 dotnet test --filter AstWalk` で生成し直す (ずれていればテストが落ちる)。
     → 約 205 ms (最初から −68%)。
- 生成されるバイトコードは同じ (全ワークロードで命令数の変化 0%)。
- IL2CPP Win (StbCompile の行、変更前のビルドとの ABBA、3 回): 1,478 → 255 ms (−82.7%)。リフレクションが遅い IL2CPP のほうが効果が大きい。

## run-perf.ps1 -Base / 5 引数の AotHint (2026-11-29)

- `run-perf.ps1 -Base <commit>`: prev を `git worktree` で取り出した `<commit>` の src からビルドする（stash / checkout 不要、作業ツリーの未追跡ファイルが混ざらない）。
- 同一コード同士 (`-Base HEAD`, 1 ラウンド) でも workload ごとに ±10-20% 出る: 判断は 3 ラウンド以上の中央値で。
- Stb の `Array.Copy(Array, int, Array, int, int)` は共有形 `PSA5<long x5>` で、BuiltinHints に 5 引数の形が無く遅い経路だった。
  gen_builtin_hints.py に 5 引数 (long のみ、戻り void/int/long) を追加。呼び出し回数が少なく時間差は測定ノイズ内。
- missing AotHint は cur のものだけ exit code に反映（-Base の prev が古いヒント集合なのは想定内）。

## `AddJLeI64` / `AddJLtI64`: long ループ変数の back-edge 融合 (2026-11-29)

- Sieve の内側ループ `for (long j = ...; j <= n; j += i)` は `StElemU8; AddI64; JLeI64` の 3 命令 → `StElemU8; AddJLeI64` の 2 命令。
  (ロードマップ A3-b の `AddI64I32` / `JLeI64I32` は、A3-a/c で変換がループ外に出たため不要になっていた。)
- IL2CPP Win (`-Base HEAD`, ABBA 7 回): Sieve 22.58 → 20.05 ms (-11%)。
- **case の位置で他の workload が動く**: 新しい case を `AddImmJ..I32` の直後に置くと QSort が 2 回連続 +15〜18%（Span / ListFor は -20〜30%）。
  ops リストの末尾に移すと QSort +7%、他はほぼ改善側。新しい融合命令はまず末尾に置いて計測する。

## QSort +7% の原因: case の機械語は同じで、関数の置き場所だけ違う (2026-11-29)

- `tools/vm_case_layout.py` で prev / cur の QSort 上位 11 命令の case を比較: サイズ・命令数・関数先頭からのオフセットはほぼ同一（+6B ずれが一部）。
- 違いは `Vm.Exec` の開始番地: prev `0x...940`（64B 境界）、cur `0x...a60`（32B ずれ）。リンカが前に置く関数の大きさで決まり、VM の変更では制御できない。
- （下の節で訂正）当初は関数アライメントの運と推定したが、番地を固定しても同程度に揺れたので、原因はこれと断定できない。
- 同じ番地ずれでも、case の並び（どの case が 64B 線をまたぐか）が workload ごとに勝ち負けを入れ替える（Span / ListFor は逆に -20%）。

## `Vm.Exec` の番地を固定（/ORDER）しても ±15% は残る (2026-11-29)

- `PerfBuild.ConfigureIl2Cpp` で `--linker-flags=/ORDER:@Assets/Editor/vm_order.txt` を渡し、`Vm.Exec` を .text の先頭（4 KB 境界、`0x180333000`）に置く。
  関数名は `extern "C"` の `Vm_Exec_m<hash>`（シグネチャが変わるとハッシュが変わる → vm_order.txt の更新が必要。外れても単に効かないだけ）。
- `run-perf.ps1` は cur / prev の開始番地 (`%64`) を表示する。
- 同一コード・同一番地 (`-Base HEAD -Full`, ABBA 7 回) でも Span +16%, Qoi +16%, Lambda -18%, GenMethod +15%。Native 同士も MiniRay +12%, NBody -12%。
  → この PC の揺れは関数配置では説明できない（熱・クロック・バックグラウンド等）。7 ラウンドでも単一 workload の 15% 未満の差は判定に使わない。
  効果の判定は「狙った workload が 2 回の独立した run で同じ向きに 10% 以上」を目安にする（Sieve の AddJLeI64 は -8.5 / -11 / -11%）。
- /ORDER はコスト 0 で変数を 1 つ減らすので残す。

## プレイヤーのプロセス優先度 High でも揺れは減らない (2026-11-29)

- `run-perf.ps1 -Priority High|AboveNormal|Normal`（既定 Normal）。同一バイナリ同士 (`-SkipBuild`, ABBA 7 回, 78 行) を続けて比較:
  - High: |差| 平均 4.15%, 最大 20.3%, 10% 以上 12 行
  - Normal: |差| 平均 3.55%, 最大 15.8%, 10% 以上 9 行
- 差はノイズ内で改善なし。他プロセスによる横取りが揺れの主因ではない（アイドルに近い PC）。残る候補は CPU のブースト / 熱、プレイヤー自身（GC・Unity のスレッド）。

## BinTrees の時間の内訳と、再帰の退避先の変更 (2026-11-29)

- CoreCLR prof (BinTrees n=12): CallF 35% (16.8 ns/op) / RetF 19% / RetJ 16% / NewObj 22%。割り当てより再帰呼び出しが重い。
- 退避を Frame の連続スタックにする案は IL2CPP で +32%（末尾の「試して効果がなかったもの」）。IL2CPP は Frame 側のコードに
  `Il2CppSetOption`（null / 範囲チェック無効）が無いことも一因と思われる（未検証）。

## incremental GC をオフにすると参照の多い workload が 2〜4 割速い (2026-11-29)

- `SLIMCS_GC_INCREMENTAL=0 ./unity/run-perf.ps1 -Full ...` で `PlayerSettings.gcIncremental = false` のプレイヤーを cur に（ビルド後 true に戻す）。
- IL2CPP Win, ABBA 7 回（cur = オフ, prev = オン）:
  - BinTrees.SlimCs 155.7 → 107.6 ms (-31%), BinTreesHost.SlimCs 157.3 → 92.8 (-41%)
  - Stb.SlimCs 13.7 → 10.0 (-27%), StbCompile 242 → 205 (-15%)
  - MiniJson.SlimCs 101.6 → 90.0 (-11%), MiniJson.SlimCsPtr 44.9 → 34.4 (-24%), Png -10%, Fib -11%, Qoi +9%（ノイズ内）
  - Native も BinTrees 28.0 → 22.7 (-19%), BinTreesHost -28%: 割り当て・参照書き込みのコストそのもの
- ネイティブも同じ傾向（BinTrees -19%, BinTreesHost -28%, Stb -13%, MiniJson -12%, Png -18%）。VM 固有の問題ではなく GC 設定のコスト。
  ネイティブ比で縮むのは BinTrees 5.6x → 4.7x, Stb 9.4x → 7.8x 程度（参照ストアがネイティブより多い分か。±15% の揺れを考えると断定できない）。
  MiniJson 7.6x → 7.6x, Png 4.5x → 5.0x は縮まない。
- 計測の既定は Unity の既定（オン）のまま。利用者向けには「GC スパイクが許容できるならオフで 2〜4 割速い」と案内できる。
- VM 側の改善の方向: オンのままでも、参照スロットへの不要なストア（同じ値の再書き込み、`null` クリア）を減らすと効く可能性がある。

## 呼び出しヘルパーの null / 範囲チェック無効化は効果なし (2026-11-29)

- `Enter` / `CopyKind` / `CopyArgsSaved` / `ReturnRecursive` と `Frame` / `LambdaInfo` に `Il2CppSetOption(NullChecks/ArrayBoundsChecks, false)`。
  生成 C++ で `Enter` に NullCheck が 24 個あったため。IL2CPP (ABBA 7 回): BinTrees 158.1 → 156.6 ms (-1%), Fib / Call / MiniRay / AStar もノイズ内。採用しない。

## `SubElemF64`: `a[i] - b[j]` を 1 命令に (2026-11-29)

- `LdElem8; LdElem8; SubF64` → `SubElemF64 dst arrA iA arrB iB`（範囲チェックは左が先、右の式に副作用がないときだけ）。
  `a[i + k]` の Off は `ArrIdx` の後に決まるので、Off があれば従来の 2 ロード + SubF64 に戻す（事前判定では常に 0 に見える）。
- NBody の内側ループ 31 → 25 命令。IL2CPP (`-Base HEAD`, ABBA 7 回 ×2): NBody 86.8 → 74.2 ms (-15%), 80.4 → 73.2 (-9%)。
  MiniRay +5% / +7%（同じ向きだが 10% 未満、未採否判断の範囲）。
  - MiniRay 上位 12 命令の case は prev / cur でオフセット・サイズ・機械語とも同一（`Vm.Exec` 開始番地も同じ、差は追加 case の 74 行だけ）。
    VM のコードでは説明できない（ホスト側の関数の配置かノイズ）。

## C1: Lex / Expand / Scan を 1 回に (2026-11-29)

- `Parser.Prepare`（Lex + ParserGenerics.Expand + Scan）を `Compile2` で 1 回だけ実行し、2 回のパースと LambdaHint の再試行はトークン列のコピーから。
  コピーは `Scans` にも登録する（`Reparse` がトークン列をキーに ScanInfo を引くため。登録しないとテスト 4 件が落ちた）。
- IL2CPP StbCompile (`-Base HEAD`, ABBA 7 回 ×2): 242.4 → 222.3 ms (-8%), 224.2 → 202.1 (-10%)。

## PERF_ROADMAP / GC.md の完了 (2026-11-29)

2 つの計画文書は、全項目が「済」か「見送り」になったので削除した。結果と理由はここに残す（各項目の計測はこのファイルの上の節）。

### PERF_ROADMAP（実行速度・コンパイル時間）

- 済: A1 `LdElem4 + Jcc` / A2 `MulAddI32` / A3 添字の変換省略・LICM・`AddJLeI64` / A4 `.Length` の外出し / A5 `AddOF4` /
  A6 `SubElemF64` / B1 box の使い回し + sret / B3（= GC P1-1, P1-2）/ C1 トークン列キャッシュ / C4 インライン 256 箇所まで /
  `_code` の二重保持の解消 / `Prof.Hit` のガード
- 見送り:
  - B2 run アリーナ: BinTrees の時間は CallF/RetF/RetJ が 70%、NewObj は 22%。アリーナは 1 run 分（67 MB）を抱え込む。
  - B4 virtual のメソッドスロット方式: Virtual workload（派生 4）で 1 呼び出し約 16.7 ns、大半は呼び出し自体で `JTypeEq` 連鎖は数 ns（下の「B4 / C2 を測るスクリプトで再判定」）。
  - B5 再帰の退避先の変更: IL2CPP +32%（下の一覧）。
  - C2 `LambdaHint` の再コンパイル削減: ベンチのスクリプトはどれも再試行 0 回。再試行 8 回の合成スクリプトでもコンパイル 2.3 ms。
  - C3 `PoolIndex` の Dictionary 化: 単体計測でノイズ内。型推論で `_pool` を巻き戻すので整合の手間が増える。
  - C5 `FindExtensions`: 初回だけ（IL2CPP 11.5 ms）。
  - Ext のホット sub-op（ToI16 / LdOF4X / LdOFRefX / StOF4X）を `case Op.Ext:` 内で実行: IL2CPP Stb +6% / +3%、Png +2% / +23%。取り消し。
  - `ToI8` / `ToI16` の省略: 一時スロットの生存の判定が要る。`LdOF4N`: case 追加の配置リスクに対し 1〜2% の見込み（ノイズ以下）。

### GC.md（割り当て）

- 済:
  - P0-1 `Frame.Calls` の遅延確保（キャプチャ付きラムダ 560 → 320 B）
  - P0-2 列挙子 box の再利用（foreach List / Dictionary / HashSet 0 B。`EnumEnd` がスロットを null にする）
  - P1-1 フレームの再利用: 関数だけが外側の変数を読み、無名ラムダが無く、関数を値として読まないとき（`_anonLambda` / `_fnValue`）。
    ラムダを入れた変数が `g(...)` でしか読まれないときも（`Local.LamOnly` / `_calleeRecv`）。AStar / MiniJson / Png / Qoi は 0 B / run。
    Stb はクラスのメソッドをデリゲートでフィールドに入れるので対象外。
  - P1-2 再入フレームのプール（最大 16、10 段の再入で 0 B）
  - P1-4 ループ内 `s += e` の StringBuilder 化（IL2CPP Concat ×2000: 0.662 → 0.049 ms、`CompilerConcat.StringBuilderLoop`）
  - P2-1 `Renew` の一時 List 廃止（88 → 0 B）/ P2-3 小さい数値・char の文字列キャッシュ / P2-5 `Prof.Allocates` + `PROF_SITES`、
    Unity の `[PERF] ... alloc=`（IL2CPP は `GetAllocatedBytesForCurrentThread` が 0 なのでヒープ増分、GC が走れば `gc`）
- 見送り:
  - P0-3 `Ref<T>` のプール: Rent / Return が静的呼び出しになり、IL2CPP で AotHint が無い T は `CallR`（約 2 KB / 回）に落ちる。
  - P0-4 `CallR` の引数配列: 最終手段の経路で、まれ。2 KB の大半は残る。
  - P0-5 `Evaluate<T>`: 24 B は結果が object のスクリプト自身の box。
  - P1-3 キャプチャ環境の分離: 残るのは Stb の形だけ。アクセスが 1 段間接になる代償に見合わない。
  - P2-2 object ローカル / P2-4 `SetGlobal` の box 再利用: 既存の box の中身を書き換えるので、以前の値を持つ側から見える値が変わる。
  - struct コピー（CloneS）の削減: Recycle の下では必要なコピー。Recycle をやめると Stb の割り当てが 5 倍（下の「Stb の struct コピー」）。
- 回帰テスト: `AllocTests`, `ConcatLoopTests`（漏れる経路で前の run の値を保つことも検査）。
- 監査の数字（変更前、CoreCLR / 1 呼び出し）: キャプチャ付きラムダ 560 B、ホストへ返す 504 B、再入 338 B / 段、foreach List 40 B、
  ref/out 24 B、`CallR` 約 2 KB、`s += "x"` ×100 12.5 KB、struct の Renew 88 B。

### 試して効果がなかったもの（再試行不要、旧 PERF_ROADMAP §8）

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

## IL2CPP の割り当て量: GC を止めて使用ヒープの増分 (2026-11-29)

- `Bench.AllocOf`: `il2cpp_gc_disable` → `il2cpp_gc_get_used_size` の差 → `il2cpp_gc_enable`（`[DllImport("__Internal")]`）。
  IL2CPP には累計割り当てのカウンタが無く（`GC.GetAllocatedBytesForCurrentThread` は常に 0）、GC が途中で走ると増分が意味を失うため。
- 粒度は 4 KB 程度（使用ブロック単位）。数百 B の割り当ては 0 B に見えうる。小さい割り当ての回帰は CoreCLR の `AllocTests` で見る。
- 例（Win IL2CPP, 1 回）: BinTrees 76.7 MB（CoreCLR 68.5 MB）、BinTreesHost 32.5 MB、MiniJson 13.5 MB / Ptr 11.7 MB、StbCompile 50.9 MB、
  Stb 1.1 MB、AStar 426 KB、Png 377 KB、Dict 328 KB、Concat 20 KB、Fib / Foreach / Lambda 0 B。

## Editor の Deep Profile（unity CLI だけで、2026-11-29。コンパイルの測り方と CLI の落とし穴は docs/UNITY_PROFILER.md）

**まとめて実行: `./tools/deepprofile/run.ps1`**（Editor を開き、記録して、割り当ての多いマーカーを出し、Deep Profile を戻して Editor を閉じる。`-KeepOpen` で開いたまま）。
名前解決の修正後は、コンパイル側の上位から `IsNamespace` / `FindType` が消えた。

手順（Editor は `unity open unity/SlimCs.Unity`、プロジェクトに `com.unity.pipeline` を追加済み）:

```
C="unity command --project-path <abs>/unity/SlimCs.Unity"
$C script eval --code 'UnityEditorInternal.ProfilerDriver.deepProfiling = true; return 0;'   # スクリプト再読み込み
$C editor set_auto_tick --enabled true          # Edit mode はフレームが進まないと記録が 0 フレーム
$C diagnostics profiler_record --frames 0 --deep-profile true --callstacks GCAlloc --output-path deep.data
#   profiler_record_status が recording になってから
$C script eval --file tools/deepprofile/bench_eval.cs --timeout 600
$C diagnostics profiler_record_stop
$C diagnostics profiler_session --capture deep.data --confirm true     # sessionId
$C diagnostics profiler_markers --session <id> --sort gc --result-only # マーカー別 GC（コンパイルも含む）
python tools/deepprofile/walk.py <id> <frame> <BENCH の sampleId>      # その区間だけ、割り当てたメソッド別
```

- Editor は Mono（IL2CPP の関数ポインタ呼び出し・NativeEnum・BuiltinHints が無効）なので、ホスト呼び出しの経路の割り当ては IL2CPP と違う。
  時間も Deep Profile の計測コストで歪む。使いどころは「割り当ての出どころ」。VM 内の命令別は `prof` の方が細かい。
- Stb 3 回（3.30 MB、IL2CPP の 1.1 MB / 回と一致）の割り当て元（self）:
  - `Vm.ExecEh` 直接 1.28 MB（スクリプトの `new` 配列 / オブジェクト / 連結）
  - `ScriptObject.CloneStruct` 885 KB + `ScriptType.Alloc` 646 KB: struct（FakePtr など）のコピーが box を作る
  - `LambdaInfo.Create` 265 KB + `Frame..ctor` 49 KB: Stb は FreshFrames（メソッドをデリゲートでフィールドに入れる）なので、
    run ごとにフレームとデリゲートを作り直す（約 105 KB / run）
  - `Convert.FromBase64` 86 KB（入力画像のデコード、ベンチの入力）、`Interop.Invoke` 66 KB（Editor ではリフレクション経路）
- AStar 3 回: 1.22 MB すべて `Vm.Exec` 直接（スクリプトの配列・リスト）。
- コンパイル（同じ記録の markers）: `IsNamespace` 36 回で 4.8 MB、`FindType` 3422 回で 4.4 MB、`GetExportedTypes` 0.66 MB、
  `AllMethods` イテレータ 1.83 MB。名前解決がアセンブリの型一覧を作り直している可能性（コンパイル時間 C5 と同じ根）。

## 名前解決: GetAssemblies を呼ばない版番号、名前空間は新しいアセンブリだけ走査 (2026-11-29)

- `FindType` はキャッシュの当たり判定のたびに `AppDomain.GetAssemblies()`（全アセンブリの新しい配列）を呼んでいた。
  `AssemblyLoad` イベントで上げる `_asmVersion` と比べるだけにした。`IsNamespace` は見つからない名前のたびに全アセンブリから作り直していた
  （Editor は `script eval` ごとにアセンブリが増える）ので、走査済みのアセンブリを覚えて新しい分だけ足す。
- CoreCLR: Stb のコンパイル 41.73 → 41.46 MB / 204 → 194 ms。IL2CPP (ABBA 7 回): StbCompile 223.3 → 221.4 ms（ノイズ内）、59.7 → 58.2 MB。
  アセンブリの多い Editor ほど効く（Deep Profile で `IsNamespace` 4.8 MB / `FindType` 4.4 MB だった）。
- Editor（Mono, 229 アセンブリ）の Stb コンパイル: 修正前 335〜367 ms → 修正後 278〜307 ms（約 -14%、`script eval` で 3 回ずつ）。
  Editor の Mono でも `GetAllocatedBytesForCurrentThread` は 0 なので時間で比較。

## Stb の struct コピー（CloneS）: 今の設計では必要なコピー (2026-11-29)

- CoreCLR でも CloneS は 2,835 回 / run（Editor の 3 run 11,352 回と同程度。prof の表示が上位 12 件だったので見落としていた。
  `PROF_SITES` は上位 40 件、`Prof.Allocates` に CloneS を追加）。1 箇所に集中せず、各 384 回以下で散らばる。
- 出どころは FakePtr（配列 + Offset の struct）の値コピー: `var d = data;`（その後 `++d`）、三項の結果を引数に、`r.line0 = r.line1`、`return _out_`。
- FakePtr は `++Offset`（GetAndIncrease / SetAndIncrease）で自分を書き換えるので「不変なら共有」は使えない。
  `++d` は d の box を上書き（Recycle）するので、d が data と box を共有すると data も変わる。
- 減らすには「コピー元がその後読まれないなら移す」生存解析が要り、引数は呼び出し元の変数の box そのもの（CopyParam で複製しない場合）なので
  その判定も要る。誤ると呼び出し元の値を書き換える。約 300 KB / run に対してリスクが大きく、見送り。
- 比較実験（一時的なスイッチ、取り消し済み）: Recycle を止め、「Recycle するから in-place」の判定も外すと（コピーは共有できる側に倒れる）、
  CoreCLR で Stb 998 KB → 4,842 KB / run、13.6 → 14.8 ms。MiniJson / Png は割り当て同じ。box の上書き再利用は今の方が明確に得。

## B4 / C2 を測るスクリプトで再判定 (2026-11-29)

- B4（派生 4 クラスの virtual `Area()` を 1000 要素 × 200 回、CoreCLR）: 3.34 ms、1 呼び出し約 16.7 ns。
  BinTrees の CallF/RetF 往復（約 35 ns）と同じ桁で、時間は呼び出しそのもの。`JTypeEq` の連鎖は数 ns なのでメソッドスロット方式の利得は小さい。見送りのまま。
- C2（`var fK = x => x * k + n;` を 8 個、それぞれ呼び出しで型が決まる = 再試行 8 回）: コンパイル 2.28 ms。
  再試行が効くのは大きなスクリプトで推論が何度も起きる場合だけで、ベンチには無い。見送りのまま。

## 再帰呼び出しの経路の GC 書き込みバリアを減らす (2026-11-29)

- 機械語の目安（`tools/check_vm_layout.py <player> out.asm <関数名>`）: CallFunction（Enter をインライン）68 命令 / call 3、CopyArgsSaved 140 / 4、
  PushRaw 71 / 6、ReturnSlow 153 / 13、Restore 102 / 7。再帰 1 往復で 300〜400 命令、20 回超の call。
  ReturnSlow の call のうち 3 回、Restore の 2 回は incremental GC の書き込みバリア（参照フィールドへのストア 1 回ごとの関数呼び出し）。
- 変更: ReturnSlow は `CallRec.Info` / `Sv` を null に戻さない（次の PushSlow が必ず上書きする）。PushSlow は値が変わるときだけ書く
  （同じ深さの再帰は同じ LambdaInfo と、LIFO で再利用される同じ LamSaved になる）。
- IL2CPP (`-Base HEAD`, ABBA 7 回 ×2): BinTrees 154.0 → 138.0 (-10%), 163.6 → 140.8 (-14%)、BinTreesHost -11% / -11%、Fib -6% / -5%。
  Virtual（新 workload、派生 4 クラスの virtual 呼び出し）+12% / +9% は、ホットループが `JTypeEq` + 速い `CallGo` で PushSlow / ReturnSlow を通らないので無関係（配置か揺れ）。
- Virtual: CoreCLR でネイティブ比 6.5x（0.445 / 2.882 ms）。
- 書き込みバリアの確認: ReturnSlow / Restore の call 先 `il2cpp_value_box+0x20` は pdb の publics で `Il2CppCodeGenWriteBarrier`（+0）。
  ほかは `memmove` と `il2cpp_codegen_initialize_runtime_metadata`。
- 追加で試したもの（取り消し）: Restore で退避側の参照を null に戻さない。IL2CPP BinTrees -3% / -6%、BinTreesHost -4% / -5%、Fib -6% / +8%。
  基準（2 回とも同じ向きに 10% 以上）に届かず、プールが古い参照を持ち続ける副作用もあるので不採用。
- Virtual の +10% は揺れだった: 同じ組み合わせの次の計測では -8% / -27%（符号が入れ替わる）。

## 呼び出しの経路の C++ の掃除（il2cpp-performance.md の手筋, 2026-11-29）

call 先は pdb の publics から正確に引いた（`il2cpp+0x…` のような表示は近くの公開シンボル。名前引きの方法は下の変更の調査で使ったもの）。
- **VmHelpers に静的フィールドを置かない**: P2-3 の文字列キャッシュ（`SmallInts` / `SmallChars`）を VmHelpers に置いたら、
  CallFunction / ReturnSlow などに `il2cpp_runtime_class_init`（クラスの初期化の判定）が入っていた。別クラス `SmallStrings` に移し、
  `[Il2CppEagerStaticClassConstruction]`（自前の同名属性、IL2CPP は名前で拾う）を付けた。
- **`object[]` への代入は `RefSlot` 経由**: CopyArgsSaved の `refs[p[i]] = …` に配列の共変チェック（`IsInst` の呼び出し）が付いていた。
- **短い領域コピーは 8 バイトずつ**: 長さが変数の `CopyBlockUnaligned` は `memmove` の呼び出しになる（Save / Restore の 64 B 以下）。
- **PushRaw をインライン化し `Top` をその場で読み書き**: プロパティが別関数の呼び出しのまま残っていた。伸長だけ NoInlining（GrowStack）。
- 機械語: CallFunction 68 → 47 命令（初期化の判定と metadata の呼び出しが消えた）、ReturnSlow 153 → 128、CopyArgsSaved の IsInst が消えた、PushSlow に PushRaw が入った。
- 時間は揺れの中（IL2CPP ABBA 7 回 ×2）: BinTrees -3.6% / -1.9%、BinTreesHost -4.1% / -3.4%、Fib +8.8% / +6.4%、MiniRay +4.7% / +2.6%、他は ±数 %。
  仕事は確実に減っているので入れたが、速くなったとは言えない。Fib の +7% は配置の可能性（未確認）。
- まだ残るもの: `Enter_inline` / `Save_inline` / `Restore_inline` は AggressiveInlining でも MSVC が展開せず関数呼び出しのまま（大きすぎる）。
  ReturnSlow から Restore が 3 回、Save / Restore の参照の写しに書き込みバリア。

## `SlimBindings.Payload` を静的フィールドの無いクラスへ: Vm.Exec のクラス初期化の判定 23 → 4 (2026-11-29)

- `Vm.Exec` の C++ に `il2cpp_codegen_runtime_class_init_inline(SlimBindings…)` が 19 か所。box の中身の参照を返すだけの
  `SlimBindings.Payload`（38 か所から呼ぶ）が、静的フィールドの多い SlimBindings にあったため（呼ぶたびに判定が付く）。
- 静的フィールドの無い `Boxes.Payload`（AggressiveInlining）に移し、VM / StructEnum / NativeEnum などから呼ぶ。`SlimBindings.Payload` は転送で残す。
- IL2CPP (`-Base HEAD`, ABBA 7 回 ×2): Foreach -18.7% / -5.3%、Foreach.SlimCsPtr -16.5% / -5.1%、Qoi -7.9% / -9.7%、Png -8.7% / -6.1%、
  Vector3.SlimCsPtr -8.8% / -7.0%、MiniRay -7.6% / -1.7%、Stb -3.4% / +0.4%。ほぼ全部が速い側。
- 教訓: **ホットパスから呼ぶ static メソッドは、静的フィールドを持たないクラスに置く**（または `[Il2CppEagerStaticClassConstruction]`）。
  クラスに静的フィールドを 1 つ足すだけで、そのクラスの全メソッドの呼び出し箇所に判定が入る（P2-3 の SmallStrings の件も同じ）。
- 続き: 数値の文字列化（ToStrI64 / F32 / F64）の `CultureInfo.InvariantCulture` も使うたびに判定が付く（Vm.Exec に 3 か所）。
  Eager の `SmallStrings` に一度だけ取り、`SmallStrings.LongToString` などで呼ぶ。Vm.Exec の判定は ScriptObject の 1 か所だけになった（機械語 0x3bfb → 0x3b84 B）。


## Generated wrappers vs method pointers, re-measured (2026-11-29, IL2CPP Win x64, 7 rounds)

| Workload | Generated (CallW) | Method pointer | Delegate | Native |
|---|---|---|---|---|
| Vector3 100k | 0.843 ms | 1.884 ms | 2.771 ms | 0.316 ms |
| Ctor | 0.591 ms | 1.315 ms | - | 0.313 ms |

- The generated wrappers are still 2.2x faster than the method-pointer path (the call target is inlined into the wrapper). Keep the generator for hot types.

## Lexer without intermediate strings (2026-11-29, CoreCLR)

- Names go through a NameTable looked up by the characters (one string per distinct name; keywords never make one),
  numbers are parsed from the span (a stack copy only when they have `_`), `\u` escapes from the span, and
  interpolation holes are lexed with their string (no hole source string, no re-lex at each of the two parses).
- Stb compile (`bench ctime`): 43.6 MB -> 42.4 MB allocated (-1.1 MB, -2.7%); time within noise (100-230 ms either way).
  The lexer is a small part of compile allocations: the rest is the parser / binder (AST, lists) run twice.
- Where Stb compile allocates (CoreCLR, after the change above): lex 3.4 MB, Prepare 0.4 MB, parse 5.0 MB x 2, bind/emit 12.9 MB x 2.
  The lexer now adds its tokens straight to the builder's list, sized for about 5 characters a token
  (it lexed into a list of its own that was then copied, both growing by doubling): 42.4 -> 38.0 MB (-10%).
- A SlimScript keeps one NameTable for all the scripts it parses (a name used by many scripts is one string).
- Left: the two parses (the binder annotates the AST, so pass 2 needs a fresh one: 5 MB) and the binder itself (13 MB a pass).
- Compile allocations by type (`bench ctypes`: GC AllocationTick samples through an EventListener; closures are named with
  their method and what they capture). Found and fixed, Stb compile 38.0 -> 28.9 MB (-24%):
  - A lambda capturing a pattern variable of a big `switch` (Bind: `case CastExpr ce` ... `bases.Exists(b => ... ce ...)`;
    Into: `case AssignExpr a` ... `Recycle(..., t => ... a ...)`) makes C# allocate the closure at the start of the whole
    switch, i.e. on every Bind / Into call (5.4 MB + 0.9 MB). Move such lambdas into a method of their own.
  - `Type.GetMethods` returns a new array of all the methods on every call: AllMethods(...).Where(name) per call site
    -> MethodsNamed cached by (type, flags, name) (1.5 MB).
  - The parser copied its declared-name set (and the span set) at every block / function / lambda to restore it at the end:
    ScopedSet logs the names added and takes them back (Mark / Restore) (~1.5 MB).
- Left (Stb): int[] 3.8 MB (hash buckets, lists), Token[] 2.9 MB (the lexer's list and the two parses' copies), AST nodes.
- `bench cstacks [top] [frames]`: the same samples with the SlimCs frames that allocate (an EventPipe session on the process
  itself through Microsoft.Diagnostics.NETCore.Client, the stacks resolved with TraceEvent's TraceLog). Fixed with it,
  Stb compile 28.9 -> 25.4 MB:
  - `MethodBase.GetParameters()` copies the array on every call: Compiler.Params caches it (with PickExact's Zip iterator gone).
  - The code / position lists grew by doubling: pass 1 sizes them from the token count (Stb: 2.0 code ints and 0.46
    position ints a token), pass 2 from what pass 1 reached.
  - The parser made a TupleNamesStmt (a Dictionary) for every re-parse: made on the first tuple type.
- Left (Stb, 25 MB): mostly the AST, built twice (NameExpr 1.8 MB, Token[] copies 1.6 MB, BinaryExpr, Member, ...).
  Only one parse would need the binder to keep its results out of the AST (it writes Type / Local / Method into the nodes
  and rewrites some: c.Args.Insert, c.Callee = ...).
- IL2CPP (Win x64), today's compile work (prev = 710bc3d, before it; cur = 8fb157f, Stb compile 42.4 -> 24.9 MB on CoreCLR):
  StbCompile 233 -> 211 ms (-9.5%, 5 rounds) and 254 -> 225 ms (-11.4%, 7 rounds); Stb run -1.2% / -1.5% (unchanged, as expected:
  the code is the same). Under Boehm the allocations cost more than on CoreCLR, where the time stayed within noise.
- One compile pass instead of two: not done. Pass 1 decides more than the constants: the outer frame's size and every
  lambda's frame size (pass 2 places the lambda frames from them: _lamVal / _lamSizes). One pass would need every slot
  operand relocated after the fact.
- `bench cstacks [top] [frames] <workload>` (AStar, MiniJson, Qoi, Png, Stb, Fnv, Sieve, Dict): the same for runs of a script
  (CoreCLR, 5 runs after one warm-up). What runs allocate is almost all the script's own data, not the VM:
  - Png 385 KB a run, Qoi 882 KB: byte[] the script makes (new byte[], host calls returning arrays, `a[x..y]` copies in ScriptRanges.Slice).
  - MiniJson 8.6 MB: the strings / StringBuilders / dictionaries of the JSON itself.
  - Stb 1.0 MB: the script's arrays, plus ScriptObject.CloneStruct 228 KB and ScriptType.Alloc 167 KB (script structs are
    ScriptObjects: a copy of a struct value is a new object). The one VM-side candidate: copies that are only read
    (passed to a method that does not change or keep them) could share the object.

## One parse instead of two (2026-11-30)

- Pass 2 binds pass 1's tree again instead of a fresh parse: Stb compile 24.9 -> 23.1 MB (CoreCLR).
  - Before pass 2: the binder's rewrites of the tree are undone (Compiler.Undo records them: overload renames, `Item1` for
    tuple names, hoisted `.Length` reads, casts around operands / indexes, struct copies around assigned values; a call's
    Args / Callee are kept as parsed by Compiler.Snap before the first rewrite), then ResetBinding (a Walk) clears the
    annotations pass 2 decides again (Type, Local, M, Func, OpMethod, ScriptOp / ScriptSet / ScriptGet / ScriptCtor, ...).
  - Rewrites pass 2 skips by itself (value structs' constructors, class layout: ScriptClassType is kept across the passes)
    stay as they are.
  - `SLIMCS_VERIFY_REUSE=1 dotnet test`: every compile also runs pass 2 on a fresh parse and throws when the code differs.
    Run it after changing the binder (only the allocation budget test fails then, from the extra compile).
- Found on the way: Compiler.Walk did not go into switch sections (labels / bodies: a tuple holding lists), so the
  analyses built on it (in-place struct changes, names captured by lambdas, ...) missed code inside a switch.
  AstWalkTests now generates the walk for lists inside tuples too.

## NVorbis (2026-11-30)

- NVorbis (a managed Ogg Vorbis decoder, 52 files / 7.3k lines, unmodified) compiles in ~0.4 s and decodes every
  file of its TestFiles/ to the same samples as on .NET (ProjectTests.NVorbis_Decodes keeps two of them).
- CoreCLR, the whole decode of a file (first run, so the native times include JIT):

  | File | Native | SlimCs | Ratio |
  |---|---|---|---|
  | 2test.ogg (316k samples) | 20 ms | 132 ms | 6.6x |
  | 3test.ogg (576k x2) | 50 ms | 340 ms | 6.8x |
  | issue28test.ogg (5.5M x2) | 257 ms | 2580 ms | 10x |
  | issue40test.ogg (2.6M x2) | 57 ms | 1065 ms | 19x |

- Calls through a script interface are the virtual-call branches (a type test per implementing class, then a direct
  call), so IFloor / IResidue (two or three classes each) cost a compare or two per call. The MDCT's `ref float` locals
  become array + index pairs (bounds-checked element accesses instead of Unsafe.Add pointer steps).

## Generated relays on IL2CPP (2026-11-30)

- `Relay.SlimCs` (unity/SlimCs.Unity/Assets/Tests/RelayBench.cs): the host calls a script class's overrides through the
  generated relay, `Step(int)` and `Bump(ref int)` 100k times each (Windows x64 IL2CPP, 3 rounds):
  Native 0.20 ms, SlimCs 4.3 ms (21x; about 21 ns per call), **alloc 0 B** (the ref call reuses the relay's Ref<int> cell;
  a new cell per call would be 24 bytes on CoreCLR).
- Each call is a cached delegate call into the VM (the script method's lambda) plus the relay's own virtual call; the
  native side is a direct virtual call the loop barely notices, so the ratio is mostly the VM entry per call.

## Host -> script call cost (2026-11-30)

- Breakdown (IL2CPP Windows x64, `RelayStep.*` in RelayBench.cs, 100k calls): native 0.14 ms, the script's method
  delegate called directly 1.40 ms (~14 ns), through the generated relay 1.49 ms. The relay adds ~1 ns; the rest is the
  delegate call into the VM (Lam*.Invoke: argument slots, Vm.Exec, the result). CoreCLR: ~6.7 ns per call, of which an
  empty Vm.Exec (a lone Ret) is 1.6 ns.
- Tried, no gain (reverted):
  - Delegate targets with `this` as a ScriptObject parameter instead of a type argument (LamMF2<int, int> rather than
    LamF2<ScriptObject, int, int>, with AotHint instantiations from the relay generator): CoreCLR same, IL2CPP +5% (noise).
    The shared generic code (il2cpp_rgctx_method lookups) is not where the time goes.
  - Skipping the reference store when the slot already holds the object (no GC write barrier for a repeated `this`),
    guarded by `typeof(T).IsValueType`: IL2CPP **6.5x slower** (1.50 -> 9.76 ms). In generic code shared over a reference
    type, typeof(T) facts are run-time lookups on IL2CPP; keep such tests out of hot generic paths (Slot.IsRef uses
    RuntimeHelpers.IsReferenceOrContainsReferences, which IL2CPP folds).

## Safety limits and their cost (2026-11-30)

- **Stack use of the binder:** `Bind` -> `BindCall` -> `Bind` uses about 4.5 KB of stack per level on CoreCLR x64 (`Bind` is one huge switch, so its frame is large). On a 1 MB stack, a chain of about 215 `.ToString()` calls overflows, and so does a sum of about 250 terms. `MaxExpressionDepth` defaults to 128 for this reason. If the frame ever needs to shrink, the first step is to move the large `case` bodies of `Bind` out to methods of their own.
- **Less stack per level (later the same day).** Three changes, all compile time only:
  - `Bind` only dispatches now. The bodies of its large kinds (call, tuple, throw, unary, assign, conditional, `?.`, cast, name) moved to `BindOf*` methods marked `NoInlining`.
  - `IntoCore` was split the same way into `IntoOf*` methods.
  - `Bind` binds a chain's spine first, from its far end up (`BindSpine`: the left operand of a binary, the receiver of a call, a member or an index). This means a long chain is bound without recursion.

  Deepest chain that compiles on a 1 MB CoreCLR stack with the limit lifted (before → after):

  | Chain | Before | After |
  |---|---|---|
  | `+1` | 230 | 540 |
  | `.ToString()` | 195 | 310 |
  | `[0]` | 275 | 3000+ |
  | `?:` | 355 | 2275 |
  | `x = x = ...` | 355 | 1165 |

  The limit on `+1` and `.ToString()` chains is now in emission (`IntoCore` → `Into` → `Any` → `AnyAs` → `Binary`, and `EmitCall` / `EmitCallRaw`). Emission must stay in order, so it cannot be done bottom-up the way binding is.

  The emitted bytecode is unchanged. To check, a temporary hook compiled each of the 856 test programs a second time without `BindSpine`, in the same process, and compared the instructions: all were identical. Hashes taken in different processes are not comparable, because the code embeds per-process values; even two runs of the same commit differ.
- **IL2CPP: `TryEnsureSufficientExecutionStack` does nothing.** In Unity 6000.3, libil2cpp's `RuntimeHelpers::SufficientExecutionStack()` is `return true;`. The first run of `Probe.Stack` (Assets/Tests/StackProbe.cs) therefore crashed the player. `EnoughStack` now also measures how far the stack has moved since the compile began: `Compile3` records the address of a local, and the check throws once the compile has used more than `Compiler.StackBudget` (512 KB). Compiling therefore needs a thread with at least a 1 MB stack. A 256 KB budget was tried and rejected: 54 nested parentheses already use that much on a Debug CoreCLR.
- **IL2CPP frames are smaller than CoreCLR's.** Deepest chain that compiles within the 512 KB budget (Win64 IL2CPP player, Probe.Stack):

  | Chain | IL2CPP | CoreCLR Release |
  |---|---|---|
  | `+1` | 1300 | 310 |
  | `.ToString()` | 520 | 175 |
  | `?:` | 1550 | 610 |
  | `x = x = ...` | 1360 | 580 |
  | `[0]` | 4000+ | 3000+ |

  Chains of 20000 levels stop with a `SlimCsException` both on a 1 MB thread and on the main thread.

  Android ARM64 IL2CPP (after the emission split): `+1` 1630, `.ToString()` 830, `?:` 2040, `x = x = ...` 2040, `[0]` 4000+. Chains of 20000 levels stop with a `SlimCsException` on a 1 MB thread and on the main thread here too.
- **Emission frames split as well.** Four changes, all compile time only:
  - The rare branches of `Binary` moved to their own methods: `??` (`Coalesce`), `&&` / `||` (`Logic`), and the fused float and int forms (`FusedFloat`, `FusedInt`).
  - `EmitCallRaw` keeps only the receiver part; the call itself moved to `EmitCallTail`.
  - `EmitCall`'s ref arguments and copies back moved to `RefArgOperand` and `CopyBack`.
  - All the new methods are marked `NoInlining`.

  Deepest chain within the 512 KB budget (CoreCLR Release):

  | Chain | Before | After |
  |---|---|---|
  | `+1` | 310 | 460 |
  | `.ToString()` | 175 | 370 |

  Test results and bench results are unchanged. The MiniRay compile time measured 23 to 31 ms over four runs, the same spread as before.
- **`RuntimeHelpers.TryEnsureSufficientExecutionStack`** runs once for each `Bind`, `IntoCore` and `Statement` call, and in the parser's `Assignment` and `Statement`. It is compile time only. The quick bench compile times stayed within noise (+0 to 1 ms on MiniRay's 26 ms).
- **`Walk`** now uses an explicit `List<object>` stack, one per call. This is compile time only, and the `AllocTests` compile budget still passes.
- **Thread check:** reading `Environment.CurrentManagedThreadId` is an icall on IL2CPP, so it is not placed in `Rent`'s hot path. The check is compiled only in Debug builds, and it runs only on the slow path (`RentSlow`, when the frame is busy).

## MoonSharp on IL2CPP (2026-11-30, Win64, Loop / Fib / Call)

- MoonSharp 2.0 (NuGet, lib/net40-client) runs unmodified on IL2CPP. Loop 376 ms, Fib 479 ms, Call 950 ms
  (SlimCs 2.4 / 2.9 / 7.0 ms; Lua-CSharp 66 / 62 / 679 ms). Its bytecode VM over DynValue (a class: allocations per number) is ~6x slower
  than Lua-CSharp on loops; per call both pay hundreds of ns (DynValue / LuaValue argument arrays, async machinery).
- `./unity/run-perf.ps1 -Workloads Loop,Fib,Call` passes a PowerShell array, which reaches the player as "Loop Fib Call"
  and matches only the first name: quote it (`-Workloads 'Loop,Fib,Call'`).

## Engine comparison: Float, WACS and HybridCLR (2026-11-30, Win64 IL2CPP)

- Float (`s += 1.0 / (x * x)`, 1M, double): C# 0.96 ms, SlimCs 3.8, xLua 9.7, YukataScript 31, PuerTS 71, Lua-CSharp 87,
  Expression.Compile 330 (loops built with Expression.Loop / Block; Loop 208, Fib 204 ms: the IL2CPP expression interpreter),
  WACS 274, Jint 313, MoonSharp 644.
- WACS (wasm; module hand-assembled by tools/wasm/small_wasm.py, switch runtime + super-instructions): Loop 239 ms,
  Fib 395 ms, Float 274 ms, Call 9.7 s (about 10 us per C# -> wasm call through CreateInvokerFunc).
- HybridCLR 9.1.0 (il2cpp_plus v6000.3.x-9.1.0) in its own project, unity/HybridClr.Unity (it replaces the project's
  libil2cpp). The hot-update assembly is loaded with Assembly.Load and called through delegates. Median of 5 runs:
  Loop 19 ms, Fib 16 ms, Float 31 ms, Call 34 ms (that project's C#: 0.24 / 0.29 / 1.1 / 2.1 ms, the runs were noisy,
  13-21 ms for Loop). SlimCs is 6-8x faster on the loops and ~5x on calls from C#.
- Setting up HybridCLR in batch mode: the editor API is `HybridCLR.Installer` / `HybridCLR.Commands` /
  `HybridCLR.Settings` (not `HybridCLR.Editor.*`), the settings singleton is `HybridCLRSettings.instance`, the default
  repo URLs are gitee (set them to GitHub), GenerateAll needs a scene in Build Settings, and it leaves
  `UserBuildSettings.createSolution` on (the player build then writes a VS solution instead of an exe).
- Call through System.Data (a computed column `x * x + 1`: write x, read y) is 999 ms per 1M on IL2CPP, and Unity's
  `GameObject.SendMessage("G", x)` (a method by name, the result through a field) 125 ms.

## Compile time of the Fib function per engine (2026-11-30, Win64 IL2CPP, 100 compiles per run)

- xLua 5.5 us, YukataScript 8.7 us, Lua-CSharp 11 us, Expression trees 16 us, Jint (PrepareScript) 27 us,
  MoonSharp 37 us, SlimCs (static Compile) 153 us, WACS (parse + instantiate) 2.6 ms. PuerTS is left out (Eval
  compiles and runs). SlimCs is the slowest of the script engines here: the static Compile builds a new SlimScript
  each time and resolves `int` / the operators through System.Type; how much of the 153 us is the engine's setup is
  not measured yet.
- A longer script (Engines.cs CompileLong.*; 25 Fib-like functions, each calling the previous one, because
  YukataScript's lexer stops at 1000 tokens with "over"; YukataScript gets 25 loops, it has no functions here):
  xLua 0.05 ms, YukataScript 0.12, Lua-CSharp 0.28, Expression trees 0.48, Jint 0.73, MoonSharp 0.78, SlimCs 12 ms.
  With 50 functions: SlimCs 26 ms (CoreCLR Release 28 ms), the others 0.1-1.8 ms. SlimCs grows linearly (25 -> 50
  functions: 12 -> 26 ms), but at ~0.5 ms per function, 3x the single Fib (153 us): calls between functions and the
  function declarations cost more than a loop body. 15-250x slower than the other engines' compilers; not profiled yet.
- WACS with the same 25 functions as wasm (tools/wasm/small_wasm.py's second module): 6.8 ms per parse + instantiate
  (the 4-function module: 2.2 ms, so most of a load is the runtime's setup).

## Compile time: inlining chains (2026-11-30)

- Profile of compiling 25 chained loop functions (bench `clong`, dotnet-trace): 60% in InlineBlockCall. A small function is
  compiled in place at each call, InlineDepth (5) deep, so F24 compiled the bodies of F23..F19 too: 6 bodies per function,
  2.4 MB allocated per compile.
- A body with a loop is now inlined at the first level only (LambdaInfo.HasLoop; not inside an inlined body). 25 functions:
  CoreCLR 2.4 -> 1.1 ms, IL2CPP 12.2 -> 6.4 ms. Of the benchmark scripts only Stb's code changed (67050 -> 65949 words;
  its run time +1.8%, noise); bench `chash` prints a hash of each workload's bytecode to check that.
- Not inlining loop bodies at all: 25 functions 0.75 ms on CoreCLR, but Virtual / Qoi / Png / Stb ran 5-11% slower
  (Virtual +10.9% and +18.6% in two runs): kept the first level.
- `"x".EndsWith("..")` without StringComparison compares with the culture (ICU: 6.5% of the compile in Hoist). The 27 calls
  on literals in the compiler are ordinal now (the bytecode of every workload is the same).
- dotnet-trace shows `Monitor.Enter_Slowpath` under the caches' locks (Params: 16%), but removing the lock changed nothing:
  tracing sends monitor enters to the slow path (contention events). Do not trust lock time in a trace.
- Then: a body with a loop is not inlined at all (the first-level rule above was kept for Virtual / Qoi / Png / Stb being
  5-11% slower, but `chash` shows Virtual's and Qoi's bytecode is the same either way: that was noise, and the same day an
  unchanged binary measured +26% / +44% on Virtual). The bytecode changes only for AStar, MiniJson, Png, Stb, which run
  within +-3.5% (IL2CPP, 3 rounds). Lesson: check `chash` before believing an A/B difference.
- Walk takes its stack from a per-thread pool (a new List per walk before; walks nest through their callbacks).
- 25 chained functions: CoreCLR 1.07 -> 0.68 ms, IL2CPP 6.2 -> 4.7 ms (12.2 ms before the inlining changes). Where the rest
  goes (CoreCLR, Stopwatch around the phases; the EventPipe sampler stops threads at GC polls and lock calls, so its
  self times sit on PollGC / Monitor and cannot be used): parse 0.09 ms, pass 1 0.23, pass 2 0.17. Pass 2 cannot be skipped
  (lambda / function frames are placed after the outer frame's size, known at the end of pass 1).
- Closures in the compiler's hot paths: Recycle took an `Action<int>` (a closure made for every declaration / assignment
  of a local, whether it recycled or not); now CanRecycle + RecycleSwap and the caller emits the value. 25 functions:
  CoreCLR 0.66 -> 0.49 ms (more than the allocation alone: the closure bodies were not inlined either), IL2CPP 5.1 -> 4.5 ms.
- Parser.Parse copies the token list only when it has a `>>` (CloseTypeArgs splits those in place); the lexer reserves a
  token per 3 characters (was 5: short tokens grew the list once).
- The single Fib function (Compile.SlimCs) stays at ~140 us on IL2CPP: a fixed cost per compile, not per function.
- IL2CPP-only: MemoryExtensions.SequenceEqual / StartsWith on char spans (the lexer matched every punctuation token against
  the Puncts list with `src.Slice(i).StartsWith(q.AsSpan())`, names / keywords with SequenceEqual) take a slow generic
  path there: lexing the 90-character Fib script was 81 us of a 132 us compile (CoreCLR: 2.4 us). Char loops instead
  (NameTable.Same, Lexer.At). Found with Stopwatch phase timers in an IL2CPP player (the CoreCLR profile cannot show it).
  IL2CPP: single Fib compile 140 -> 53 us, 25 functions 4.5 -> 1.7 ms, the Stb script 227 -> 136 ms.
- Compiler.Info's cache: a field on Stmt instead of a ConditionalWeakTable entry (a GC handle per entry): CoreCLR single Fib
  28 -> 21 us (no visible change on IL2CPP).

## Compile-time allocations (2026-12-01)

- Stb compile on CoreCLR 22.1 -> 17.6 MB, IL2CPP 25.6 -> 18.7 MB and 133 -> 119 ms (bytecode of every workload unchanged):
  - Compiler.Undo took closures. A lambda that captures a parameter makes its closure object at the method's entry,
    so BindOfAssignExpr / BindBinary / BindCall / BindMember allocated one on every call, rewrite or not. Now UndoRec
    records (kind, node, old value) applied by a switch; the list is kept per thread for the next compile.
  - BindIndex: a LINQ lambda capturing ix (arrays too); loops now.
  - Member descriptors are shared per compiler instance (Mem(kind, key, static); never changed once made).
  - Parser.Parse never copies the token list: splitting `>>` in place is idempotent for a later parse (800 KB on Stb).
  - PickExact: an index loop (foreach over an IList boxed its enumerator) and a tie list only from the second tie.
  - FindOperator: the public static methods named op_X per type, cached (GetMethods per binary operator before).
  - InlineBlockCall: its name sets / list are reused (read before the body compiles) and its walk callback is one delegate.
- What is left is mostly the tree and tokens (in proportion to the script) and the code arrays.

## Compile time on IL2CPP, below the passes (2026-12-01)

- Phase timers in an IL2CPP player (25 chained functions, 1.5 ms): lex 160-220 us, parse 230, pass 1 ~500, pass 2 ~500
  (each 3-4x CoreCLR). Inside a pass: statements 65%, HoistFunctions 22%, the top-level variable analysis 7%.
- Changes (IL2CPP, -Base HEAD, 3 rounds: 25 functions 1.62 -> 1.31 ms, Stb compile 129 -> 109 ms; bytecode unchanged):
  - Lexer: ASCII table for letter / digit / white space (char.IsLetter & co. go through the Unicode categories) and the
    punctuation looked up by its first char (49 candidates tried per token before). Lex 200 -> 85 us.
  - Parser.Is reads the token once (Cur three times was three list reads and struct copies).
  - MakeGenericType cached per thread (Compiler.Generic): the delegate type of every script function was made in each pass.
  - `GetMethod("Invoke")` of delegate types cached per thread (Compiler.InvokeOf).
  - IsSupported / IsBoxed / IsNullable of runtime types cached as flags per thread (IsValueType, IsByRefLike,
    Nullable.GetUnderlyingType are runtime calls on IL2CPP); script types are not cached (made per compile).
  - BlockInlinable's walk of a function body is kept on the FuncDeclStmt (the same in both passes).
- Admin rights are needed for ETW CPU sampling of the player (wpr / xperf), so the timers were the only profiler here.

## IL2CPP のメソッドポインタ経路の安全確認（2026-12-01）

- 高速経路は `*(IntPtr*)MethodHandle.Value`（`MethodInfo` の先頭 = `methodPointer`）に依存する。起動時に呼ばずに確かめる: static メソッドへのデリゲートの `method_ptr`（生成コンストラクタが `il2cpp_codegen_get_method_pointer` = `virtualMethodPointer` を入れる。static では `methodPointer` と同じ）をリフレクションで読み、先頭の 1 語と比べる。不一致・フィールドなしは遅い経路（`SlimBindings.MethodPointerAtHead`）。
- `RuntimeMethodHandle.GetFunctionPointer` は IL2CPP では `MethodInfo*` をそのまま返すので比較には使えない（libil2cpp `RuntimeMethodHandle.cpp`）。
- Unity 6000.3 の IL2CPP プレイヤーで true を確認（`player-cur.log` の `[SlimCs] IL2CPP method pointers: True`）。
- Unity の mscorlib にも `ModuleInitializerAttribute` があるが internal。ジェネレーターはアクセスできる場合だけ付け、Unity では `RuntimeInitializeOnLoadMethod` だけを付ける。

## NativeAOT（.NET 10、2026-12-01）

- 試験アプリ（16 項目）で動作を確認。Fib 1M 2.5 ms、Loop 1M 2.3 ms（IL2CPP の 2.9 / 2.4 ms と同程度）。メソッドポインタ経路は IL2CPP 判定が false なので使わない。
- ライブラリ側の修正: `MemberInfo.MetadataToken` が NativeAOT では例外になる（MemberComparer は起動時に判定して `Equals` / 名前のハッシュに切り替え）。`SizeOfT<T>` の `MakeGenericMethod` はネイティブコードがない（プリミティブ・enum・BitsN は計算で出す）。
- 残る制約はアプリ側の設定で解決する: 使う型の rd.xml、値型のジェネリックメソッド（`Enumerable.Where<int>` など）のインスタンス化。

## foreach の列挙子を例外時にも Dispose (2026-12-01)

- 以前は例外がループを抜けると Dispose しなかった（try / finally を入れるとスクリプト全体が遅い ExecEh ループになるため）。
- 正常経路は変えない。コンパイラが foreach ごとに (所有者, コード範囲, 列挙子スロット, アダプタ, 型) を `ScriptProgram.Loops` に、ラムダ本体（とホスト用コピー）の範囲を `LamRanges` に記録し、例外の経路でだけ `LoopCleanup` が後始末する:
  - `Failed`（スクリプト外へ）、`RunNested` / 軽い経路の catch（ホストから呼ばれたラムダ）、`HandleEh`（スクリプトの catch。ハンドラを囲むループは残す）。
  - 位置は Vm が例外を投げうる命令で書く `s - 24` と、呼び出し記録の戻り先。ホスト経由で呼ばれたラムダ内の位置は、そのラムダが書かれた位置として扱う。
  - スロットの中身が記録した型のときだけ Dispose（スロットは一時値に再利用されうる）。IDisposable な列挙子は通常の Dispose 後にスロットを null に戻す（命令 1 つ、ループ 1 回につき 1 度）。
- 例外を記録しない命令（`ToStrRef` など）で投げた場合は位置が古く、取りこぼしうる（エラー位置の表示と同じ制約）。
- 追記: ホストのコードを呼ぶ命令（`HOST`: Enum* / Box / Unbox / ToStrRef / LdElemBox / StElemBox）も `s - 24` に位置を書くようにした（tools/gen_vm.py の POS）。エラー位置と上の取りこぼしが直る。インターフェース経由の呼び出しの横に int の書き込みが 1 つ増えるだけ。

## 割り当て計測の落とし穴: 補間文字列の中でカウンタを読む (2026-12-01)

- 「.NET で `Vector3.Distance(p, d)` が割り当てる」報告は計測の誤り。`Console.WriteLine($"{r} {GC.GetAllocatedBytesForCurrentThread() - b} B")` は `{r}`（float の整形）と文字列ハンドラを先に評価してからカウンタを読むので、その分（3776 B）が数えられる。カウンタは別の変数に先に読む。
- UnityEngine.Vector3（Export なしの delegate 経路 ISF2）も System.Numerics.Vector3 も、初回実行 144 B、2 回目以降 0 B。

## C# と同じキャプチャ: Lua の upvalue 方式 (2026-12-01)

- 以前は全ラムダが 1 フレームのスロットを共有していたので、`x => () => x` を 2 回呼ぶと 2 つのデリゲートが同じ x を見た（関数の戻り値、ループ内で保存したラムダも同じ）。
- 変数は今まで通りスロットのまま（読み書きの命令は不変）。1 回の実行で何度も始まるスコープ（関数・ラムダの本体: 呼び出しごと、ループ本体: 1 周ごと）のうち、外へ出うるラムダが使う変数があるものだけ:
  - その変数は固定スロット（後の変数や一時値に再利用させない: `_pinVal` / `_pinRef`）。キャプチャされる引数は入口で固定スロットへ写す。
  - スコープの始まりに `EnvClose`: 前の回の Env（デリゲートが持つ）を閉じる（値を Env へ写す）。
  - `MkClosure`: 今の回の Env に結び付けたデリゲート。Env が変わっていなければキャッシュを使う。
  - 呼び出し: Env が今の回のもの（スロットにある）なら今まで通り（軽い経路も使える）。閉じた Env なら値をスロットへ入れ替えて実行し、戻す（`Lam.RunSwapped`。VM 内の CallL はホスト経由の呼び出しに回す）。
  - 再帰の戻り（`LambdaInfo.Restore`）: 内側の開いた Env を閉じてから領域を戻し、外側の Env を開き直す。
- 外へ出ないラムダはクロージャにしない（割り当てなし、従来通り）: デリゲートを保存しないホストのメソッドへの直接の引数（`List.ForEach` / `Find` / `Sort` ...、LINQ の `Sum` / `Count` / `Any` / `First` ... ; `Where` / `Select` は結果が持つので対象外）、呼ぶだけのローカル（`Func<..> g = ..; g(..)`）、値として使わないローカル関数。トップレベル（ループの外）の変数は対象外（実行ごとのフレーム: FreshFrames）。
- 生成は最初の 1 回だけリフレクション（Activator + CreateDelegate）、以後はひな型の Lam を MemberwiseClone して `Std()`（Func / Action を直接 new）。作るたびにリフレクションだった最初の版は、ForEach の例（関数 1 回）で 785 ns・304 B。
- CoreCLR（Repl, 10 万回）: 外へ出るクロージャ 1 つ作成 約 160 ns・296 B（Lam の複製 + デリゲート + Env + Env[]。C# は約 88 B）。`ForEach(x => s += x)`・呼ぶだけのローカルは 0 B（従来と同等）。ベンチのバイトコードは不変（chash。Ext 命令は末尾に追加して番号を変えない）。
- 環境が 1 つだけのクロージャは `Env[]` を作らない（`Lam.Envs` は Env か Env[] を持つ object）: 1 つ 296 -> 264 B（`ClosureAllocation` テスト）。残りは Lam の複製（約 104 B: 呼び出しで使う不変のフィールドを Lam に持たせて Info を辿らないため）、デリゲート 64 B、Env 96 B。
- Env のあふれ（32 B を超える値の byte[]、3 つ以上の参照の object[]）を 1 フィールドにまとめた: Env 96 -> 88 B、クロージャ 1 つ 264 -> 256 B。
- レビュー対応（2026-12-01）:
  - トップレベル（Env なし）でキャプチャされる変数も固定スロットにする（`_capturedNames` で Pin）。以前はブロック / if / try / switch / for の条件・更新式の変数のスロットを、後の変数が再利用して値が壊れた。
  - `_proto` はフレーム（Code / S / Refs / Pool）を持たない: 最初のクロージャのフレームと、それが参照するオブジェクトを保持し続けていた。
  - Env 1 つのクロージャを、閉じた後に呼ぶ（`RunSwapped`）経路で配列を作らない: 32 -> 0 B/呼び出し。
  - `Func<..> g = ..; g(..)`（呼ぶだけのローカル）の判定が、フラグを読む前にリセットしていたため効いていなかった。直してクロージャを作らなくなった。
  - IL2CPP（Windows、1 ラウンド）: `Closure` ワークロード（10 万回: 作成 + 呼び出し 2 回 + 古いクロージャの呼び出し 1 回）で Native 8.6 ms、SlimCs 30.9 ms（3.6 倍、約 220 ns/回の差）。結果は Native と一致。
  - `List<int>` に対する LINQ の `Sum` などは、IEnumerable として列挙するため、C# でも 1 回に 40 B（列挙子の箱詰め）を割り当てる。クロージャの割り当てではない。
- chash の注意（2026-12-01）:
  - chash は全ワークロードを `n` -> `long` でコンパイルしていたため、MiniRay（引数 `step`）と NBody（戻り値 `double`）は以前からエラーで、比較の対象外になっていた。今は署名を順に試す。`CHASH_DUMP=<dir>` でバイトコードを書き出せる。
  - MiniRay と NBody のバイトコードには、ホストのメソッドを指す値（プロセスごとに変わる）が入る。PngBench、StbBench と同じく、ハッシュが違っても中身が同じことがある。CHASH_DUMP で書き出して差分を見る。
  - トップレベルで固定するスロットを、最初は「関数の中で使う名前」まで含めていた。そのため関数のローカル変数と同じ名前のトップレベル変数まで固定され、BinaryTrees のスロットが 8 B ずれた。トップレベルのラムダが使う名前だけ（`EscapingNames(top)`）にしたところ、バイトコードは元と同じになった。
- chash は、2^24 以上の値（ホストのメソッドやフィールドのアドレス。プロセスごとに変わる）を、最初に現れた順の番号に置き換えてからハッシュする。これで全 14 ワークロードが毎回同じ値になり、クロージャ変更前（9a83d42）と一致することを確認した。float 定数の値の変化は見えなくなる。
- フレームとコードのネイティブメモリ（AllocHGlobal）のうち 16 KB 以上は、GC.AddMemoryPressure で GC に知らせる。小さいものは知らせない（クロージャのあるスクリプトは実行ごとにフレームを作るので、呼び出しのコストが見合わない）。ただし IL2CPP（Unity 6000.3 の libil2cpp）では `GarbageCollector::AddMemoryPressure` が空の関数で、効果がない（CoreCLR / Mono のエディタでだけ効く）。ファイナライザは IL2CPP（Boehm GC）でも走る。これで問題ないと判断した: Boehm には世代がなく、どの GC もヒープ全体を調べて、捨てられたフレームやプログラムのファイナライザを回す。Unity は GC が頻繁に起きる。昇格したフレームがフル GC まで残りうるのは CoreCLR（と Mono）のほうで、AddMemoryPressure はそちらのため。ScriptProgram.Dispose でネイティブメモリ（コード、プログラムが持つフレーム）をすぐに解放できる。解放後のデリゲートは呼び出しの最初に `LambdaInfo.Disposed` を見て ObjectDisposedException を投げ、解放済みのメモリには触れない。ホストからの呼び出し 1 回に 1 つ読み込みと分岐が増えるが、`Func<int,int>` を 500 万回呼ぶ計測で 5.7 -> 5.9 ns 程度（ばらつきの範囲）。
- 静的キャッシュがスクリプトの型を持つと、プログラム全体が回収されない。`Conversions`、`_invokes`（デリゲートの Invoke）、`MethodsByName` がそうだった。スクリプトの型はキャッシュしないか、実体の型をキーにする（`ScriptTypes.IsScript`）。`GenericConstructionsDoNotKeepTheProgram` で、7 種類のスクリプトについて確かめる。
- 差分テスト（ClosureFuzzTests、2026-12-01）: ランダムなプログラム（ブロック / if / switch / try / for の条件と更新式 / foreach / while / do、関数が返すクロージャ、入れ子）を SlimCs と Roslyn でコンパイルした C# の両方で動かして比べる。最初の 300 本で 7 本が違い、原因は 2 つだった:
  - 「呼ぶだけのローカル」（`Func<int> g = () => v; ... g()`）が、外へ出るラムダの中で呼ばれていてもクロージャにしていなかった。そのラムダが後で呼ぶと、その時点のスロット（最後の周の値）を読んだ。
  - 内側のループの最後の周の Env が、ループを抜けた後も開いたままだった。外側のループの次の周で、そのスロットを一時値として使うコード（Env の変数より前にあり、固定される前にコンパイルされたもの）が値を壊し、次の EnvClose が壊れた値を写した。ループを抜けたら閉じ（`CloseAfterLoop`）、関数の入口ではその関数のすべての Env を閉じる（`EnvCloseFn`: ループの途中の return 対策）。
  - 同じ理由で、前の回のクロージャを呼ぶ RunSwapped も、スロットにあった一時値を上書きしうる。入れ替える前の中身をレイアウトごとの予備の Env に退避して戻す（割り当ては最初の 1 回だけ）。
  - 直した後は 3000 本すべて一致。常設のテストは 300 本（約 2 秒）。
  - try の中のループが例外で抜けた場合も、その Env が開いたまま残り、外側のループの次の周で同じように壊れた（手で書いたプログラムで再現）。catch に入るとき、その try の中で始まったループの Env を閉じる（`CloseInCatch`）。
  - 差分テストの生成に break / continue、try〜catch と throw（ループの中からも）、ループの途中の return（`Early`、`SumUp`）を足した。3000 本すべて一致。ただし上の例外の形は、ランダム生成では 3000 本でも出なかった。固定のテストで確かめている。
  - IL2CPP（Windows、1 ラウンド）: Closure ワークロードは 34.9 ms（前回 30.9 ms、ネイティブ側も -6.5% と揺れているので、ほぼ同じ）。結果はネイティブと一致。
- キャプチャされる変数の専用領域（2026-12-02）: 関数 / ラムダ / トップレベルごとに、キャプチャされる変数と Env の参照スロットを、領域の先頭にまとめて予約する。1 回目のパスで合計を数え（`_capSizes`、`_topCap`。ラムダの領域の大きさ `_lamSizes` と同じ仕組み）、2 回目のパスで予約する。ほかの変数や一時値はそこを使わないので、前にコンパイルされたコード（外側のループの、宣言より前の式）の一時値がキャプチャされる変数を壊すことが、構造上なくなった。予約が足りないとき（パスの間で判定が違ったとき）は、今までの固定スロットに戻る。
  - ループを抜けたとき / catch / 関数の入口で Env を閉じる処理と、RunSwapped の退避は残した（害はなく、領域の外の理由で必要な場合がある）。閉じる処理を外して確かめると、上の回帰テストは領域だけで通った。
  - 閉じる処理を外したときに、別の古いバグが見えた: VM の CallL は、デリゲートの Target が自分のフレームのラムダなら VM の中で実行していた。`+=` で合成したデリゲートやイベントの Target も最後のデリゲートのものなので、最後の 1 つしか呼ばれていなかった（クロージャなしでも `all += a; all += b; all()` が b だけ）。Lam に自分のデリゲート（`Self`）を持たせ、それと同じときだけ VM で実行する。
  - Lam から読まれていなかった `Entry` と `Eh` を外し、`Self` の分を相殺した。クロージャ 1 つ 256 -> 248 B。
  - IL2CPP（3 ラウンド）: Closure -2.5%、Generic -10.5%、Lambda -7.0%（遅くはなっていない）。
- yield（イテレーター、2026-12-02）: イテレーター関数を呼ぶと `MkIter` が ScriptIter<T> を作り、関数の領域（引数が入った状態）を写して返す。本体は MoveNext で、止まった位置から VM のループを回す（`IterYield` で値と再開位置を記録して RetF で抜ける）。止まるたびに領域を写し出し、再開時に写し入れる。そのときに関数が実行中（Busy）か、関数の中にクロージャの Env があれば、元の中身を退避して後で戻す（再帰の Save / Restore と同じ）。どちらでもなければ退避は省く（IL2CPP で -27%）。
  - IL2CPP（3 ラウンド）: `foreach` で 10 万要素の `Iter` ワークロード 8.4 ms（Native 0.52 ms、16 倍。1 要素約 84 ns: 領域の写し 2 回 + VM のループの出入り + インターフェイス経由の MoveNext / Current）。
  - ScriptIter<T> は MakeGenericType で作る。IL2CPP でも int で動いた（フルジェネリック共有）。
- async / await（2026-12-02）: yield と同じ仕組み（ScriptCo: 関数の領域を写し出して止まり、写し入れて続ける）。async 関数を呼ぶと `MkAsync` が状態（ScriptAsync<T>）を作り、最初に止まるまでその場で実行して Task を返す。`await e` はスクリプトのコードとしてコンパイルする（穴の式 HoleExpr を受け手にした GetAwaiter / IsCompleted / OnCompleted / GetResult の呼び出し）ので、拡張メソッドの GetAwaiter や struct の awaiter も C# と同じに扱える。OnCompleted に渡す続きは状態の `Go`（実行中に呼ばれたら、止まった後にもう一度回す）。Task は本体がフレームから出た後に完了させる（続きがスクリプトを再び動かしうるため）。
  - 止まった関数を途中から続けるとき、例外ハンドラの持ち主はループの開始位置ではなく関数の入口（ExecEh の owner 引数）。以前はイテレーターの中の try / catch も、再開した後は見つからなかった。
  - リフレクションで呼んだホストのメソッド（struct の受け手、awaiter の GetResult）が投げた例外は TargetInvocationException に包まれる。catch の照合（HandleEh）で中身を取り出す。
  - IL2CPP（1 ラウンド）: 完了済みの Task を await する async 関数を 1 万回呼んで 32.4 ms（Native 2.1 ms、15 倍。1 回約 3.2 µs）。状態の生成（Activator.CreateInstance）、領域の写し、TaskCompletionSource、struct の awaiter の呼び出しが重い。改善の余地あり。
  - SynchronizationContext のないところで、続きがスレッドプールで走るのに、メインスレッドが VM の中にいると、同じフレームを 2 つのスレッドが触って壊れる（テストで再現）。Unity のメインスレッドでは起きない。USAGE.md に書いた。
- async ラムダ（2026-12-02）: デリゲートの戻り値で決まる（void: async void、Task / Task<T>）。渡し先が決まらないとき（`Task.Run(async () => ...)`）は、コピーをコンパイルして Task / Task<T> を推論する（C# の自然な型）。
  - async ラムダは呼び出しが返った後も続きが動くので、「呼ぶだけのローカル」や `ForEach` の引数でも、常にクロージャにする。状態は呼ばれた時点の Env を覚え、続きを実行するたびに RunSwapped と同じ入れ替えをする（ループの周ごとの変数を、ループが終わった後の続きが正しく読む）。
  - オーバーロード: async ラムダは void / Task / Task<T> を返すデリゲートだけに合う。ブロックが `return 値;` を持てば Task<T>、持たなければ Task / void。Task と void の両方に合えば Task を選ぶ。ジェネリックメソッドの型引数は、async ラムダのコピーから推論する。
  - 型引数を入れた後の引数の型が同じ候補（`Task.Run<T>(Func<T>)` と `Task.Run<T>(Func<Task<T>>)` が、どちらも `Func<Task<int>>`）は、C# と同じくより具体的なジェネリック定義を選ぶ（Better / MoreSpecific）。以前は先に見つかった方で、`Task<Task<int>>` が返っていた。
- 任意の型を返す async 関数（2026-12-02）: 戻り値の型の `[AsyncMethodBuilder]` からビルダーを探し、C# と同じ順に呼ぶ（Create、Start(ref 状態) が MoveNext を呼ぶ、Task、SetResult / SetException、止まるたびに AwaitUnsafeOnCompleted / AwaitOnCompleted(ref awaiter, ref 状態)）。状態（ScriptAsync）は IAsyncStateMachine。ビルダーは箱に入れてリフレクションで呼ぶ（箱のまま呼ぶと、メソッドが変えた中身が箱に残る）。ジェネリックメソッドはコンパイル時に型引数（awaiter の型、状態の型）まで決めて、プールに置く（AwaitSite）。
  - UniTask のように、最初に止まったときの AwaitOnCompleted で Task の中身（promise）を作るビルダーがあるので、止まったときの続きの登録はビルダーに任せる（awaiter.OnCompleted を自分で呼ばない）。呼ぶのは領域を写し出した後（Step の外）。ビルダーがその場で MoveNext を呼んでも、実行中なら「止まった後にもう一度回す」仕組みで安全。
  - Task / Task<T> / void は今までの速い経路（TaskCompletionSource、awaiter.OnCompleted をスクリプトのコードで呼ぶ）。
  - IL2CPP（1 ラウンド）: ValueTask<int> と Unity の Awaitable<int> を返す、すぐ完了する async 関数を 1000 回ずつ呼んで 13.8 ms（Native 0.98 ms、14 倍）。MakeGenericMethod で閉じたビルダーのメソッドも IL2CPP で動いた。
- async の呼び出しを軽く（2026-12-02、IL2CPP 3 ラウンド）: Async（Task<int> を返す、すぐ完了する）34.6 -> 5.5 ms（-83%、1 回約 0.55 µs、Native の 2.6 倍）、AsyncB（ValueTask<int> と Awaitable<int>）12.0 -> 5.5 ms（-54%）。
  - 一番効いたのは、Task / Task<T> の await を Task そのものへの呼び出しにしたこと（`t.IsCompleted`、`ScriptAwait.OnCompleted(t, go)`、`ScriptAwait.Check(t)`、`t.Result`）。TaskAwaiter は参照を含む struct なので、IsCompleted / GetResult がリフレクション（MethodInfo.Invoke）で呼ばれていた。ビルダーのある関数でも、止まるときだけ GetAwaiter を呼んでビルダーに渡す。
  - 状態はひな型の MemberwiseClone（Activator をやめた）。最初の実行は呼び出しの領域でそのまま走らせ、止まったときだけ写し出す（すぐ完了すれば写しは 0 回）。
  - Task はすぐ完了したら Task.FromResult / Task.CompletedTask（TaskCompletionSource は止まったときに初めて作る）。
  - ValueTask / ValueTask<T> はビルダーを使わず Task の経路で動かし、最後に包む（すぐ完了したら new ValueTask<T>(結果)）。

- IL2CPP + async の builder: AsyncMethodBuilderAttribute は名前で探し、BuilderType はコンストラクタ引数（GetCustomAttributesData）から読む。UniTask は同名の internal コピーを持ち、IL2CPP のリンカーは誰も呼ばないプロパティの getter を削るため。Awaitable の入れ子の builder は link.xml の `UnityEngine.Awaitable*` で残す。

## LINQ をループに展開すると速くなるか（2026-12-02、計測のみ）

`Algorithms.cs` の `LinqOps`（int[1000] を 200 回）。IL2CPP Windows player、単位 ms。左は今の呼び出し、右は同じ処理をスクリプトでループに手書きしたもの。

| 演算 | LINQ 本家 (native) | SlimCs: 本家呼び出し | SlimCs: 手書きループ |
|---|---|---|---|
| Aggregate | 2.53 | 4.13 | 0.53 |
| Select+Sum | 1.13 | 2.20 | 0.68 |
| Select+ToArray (配列確保して添字書き込み) | 1.83 | 2.89 | 0.75 |
| Where+Count | 0.47 | 2.29 | 1.15 |
| Where+ToArray (List に Add して最後に ToArray) | 1.30 | 3.59 | 2.10 |
| Where+ToList | 1.12 | 3.39 | - |
| Sum / First | 2.31 / 0.17 | 2.21 / 0.24 | - |

- IL2CPP ではラムダを呼び戻す本家の LINQ 自体が遅く、手書きループは native の LINQ より速いことが多い（Aggregate 0.53 vs 2.53）。
- 要素数の変わる `Where+ToArray` も List 経由で 3.59 → 2.10 と速くなった。int の場合、本家の集め方より、要素ごとのコールバックのコストのほうが効いている。
- ラムダのない `Sum` と、早く抜ける `First` は、展開しても得るものがない。
- .NET (JIT) でも同じ傾向だった（Aggregate 15.3 → 7.9、Select+ToArray 13.0 → 6.5、Where+ToArray 21.8 → 17.7、単位は `quick` の ms）。

Where+ToArray の集め方を比べた（同じ条件、IL2CPP、ms）。

| 集め方 | SlimCs |
|---|---|
| 本家 `Where().ToArray()` | 3.98 |
| `List` に Add して `ToArray` | 2.23 |
| `ArrayPool.Shared.Rent(元の長さ)` に添字で詰める → `new T[c]` + `Array.Copy` → `Return` | 1.56 |

- 元の要素数がわかる（配列 / `ICollection`）なら、ArrayPool 版がいちばん速い。
  - スクリプトから見ると、要素ごとの処理が `List.Add` の呼び出しではなく添字への書き込みになるのが効いている。
  - 元の要素数がわからない `IEnumerable` では List 版を使う。
- 参照型を詰めたバッファは、`Return(buf, clearArray: true)` で消さないと、プールの中に参照が残る。

### LINQ をループに展開した（Compiler.TryLinqLoop、CompilerLinq.cs）

IL2CPP、ms。「前」はこれまでの呼び出し。

| 演算 | 前 | 展開後 | 手書きループ |
|---|---|---|---|
| Aggregate | 4.34 | 0.59 | 0.52 |
| Select+Sum | 2.83 | 0.99 | 0.65 |
| Select+ToArray | 3.07 | 0.85 | 0.75 |
| Where+Count | 2.37 | 1.38 | 1.27 |
| Where+ToArray (ArrayPool) | 3.55 | 1.65 | 1.47 |
| Where+ToList | 3.84 | 2.01 | - |
| First(pred) | 0.23 | 0.06 | - |

- Aggregate、Select+ToArray、First では、ネイティブの LINQ より速い。
- int の `Sum` は long で足して最後に範囲を確かめるので、int のまま足す手書きループより少し遅い（0.99 vs 0.65）。
- 外側のループの変数（ベンチの `r`）は、以前はラムダに読まれるのでクロージャ用の変数になり、繰り返しのたびに `EnvClose` が走っていた。展開したラムダをクロージャの解析から外したので、今は走らない（`CompilerClosures.ExpandedAt`）。

## `checked`（2026-12-02）

- `checked(e)` / `checked { }` の中では、次の演算があふれると OverflowException を投げる。
  - int / uint / long / ulong の `+ - *`、`-x`、`++` / `--`、複合代入
  - 整数への明示的な数値変換（浮動小数点数からも。NaN もあふれ扱い）
- `unchecked` で元に戻せる。関数の本体は呼び出し側の checked を引き継がない（インライン展開しても同じ）。
- 命令は Ext に置いた（`ChkAddI32` ... `ChkConv`）。ホットな switch は変わらない。
- Ext 経由でも、LINQ の int `Sum`（checked な足し算）は IL2CPP で 0.84 ms になり、以前の long で足す方式（0.92〜0.99）より速い。手書きの checked ループ（0.85）と同じ。checked でない int の足し算は 0.65。
- byte / sbyte / short / ushort / char への複合代入（`b += 10`、配列の要素、フィールド）と `++` / `--` も、元の型に戻すところで確かめる（`ChkConv`）。
- 未対応：定数式のあふれをコンパイル時のエラーにすること。

## ホストの static フィールドの読み取りで GC（2026-12-02）

- ホストの型の static フィールド（`TimeSpan.Zero`、`DateTime.MinValue` など）は、生成ラッパーがなければ `CallR`（`FieldInfo.GetValue`）で読む。値型はそのたびにボクシングされ、1 回 24 B を確保していた（CoreCLR で 10 万回読むと 2.4 MB）。参照型（`string.Empty`）は確保しない。スクリプトのクラスの static フィールドは、top-level の変数なので確保しない。
- 対応: `static readonly` は、コンパイル時に 1 回読んで定数にする。プリミティブは `Const`、struct はプールの箱から `Unbox` でコピーするので、確保は出ない。代わりに、その型の初期化がコンパイル時に走る。
- 残り: readonly でない値型の static フィールドは、生成ラッパーがなければ今もボクシングする。値型の static フィールドを毎フレーム読むなら、ラッパーを生成しておく。
- 追記（同日）: readonly でない static フィールドも、IL2CPP では番地を直接読み書きする（`Op.LdSt*` / `StSt*`、`SlimBindings.StaticFieldAddress`）。
  - 番地は `FieldHandle.Value`（IL2CPP の FieldInfo: name, type, parent, offset）から `parent->static_fields + offset`。Il2CppClass の中の static_fields の位置はバージョンで変わるので、自前の static フィールドの本当の番地（`&`）から offset を引いた値と一致する語を、クラスの先頭 64 語から探す（比べるだけで、たどらない）。見つからなければ従来の経路。
  - 参照型への書き込みは `Unsafe.AsRef<object?>(番地) = v`（`Op.StStRef`）。IL2CPP は `ref object` への代入に `Il2CppCodeGenWriteBarrier` を付ける（生成 C++ で確認、IL2CPP 自身の static への代入と同じ）。
  - 対象外: スレッド static（offset < 0）、ジェネリック型、参照を含む struct。
  - Android ARM64（G127D、IL2CPP Release）でも static_fields の位置が見つかり、結果は一致: リフレクション経由 434.3 ms → 2.87 ms（151 倍）、Native 0.234 ms。
  - IL2CPP Win x64、10 万回の読み（struct のフィールド + float）と int の ++: リフレクション経由 90.3 ms / 17.6 MB 確保 → 0.66 ms / 0 B（136 倍）。Native は 0.059 ms。

## MiniScript の統合テストを IL2CPP で（2026-12-03）

- MiniScript-cs（約 6,600 行、書き換えなし）が自分の統合テスト（TestSuite.txt）を走らせる時間を、ネイティブと SlimCs で比べた。結果は両方とも失敗 0、出力 595 行で一致。
- ワークロード `MiniScript.Native` / `MiniScript.SlimCs`。`tools/gen_miniscript_bench.py <miniscript のチェックアウト>` で `Assets/Tests/MiniScriptBench.g.cs` を作る（MiniScript をリポジトリに入れないので、生成物はコミットしない。なければ登録されない）。

| | ネイティブ | SlimCs | 比 |
|---|---|---|---|
| .NET 10（Release） | 109 ms | 168 ms | 1.54 倍 |
| IL2CPP Win x64 | 111 ms | 171 ms | 1.54 倍 |

- 比は .NET と IL2CPP でほぼ同じで、IL2CPP だけで遅い経路（static フィールドのときのようなリフレクションへの落ち込み）は見つからなかった。足りない AotHint の警告も 0。
- 普通の C# で書かれた大きめのプログラム（文字列・List・Dictionary・仮想呼び出し・例外が多い）では、ネイティブの 1.5 倍程度が今の水準。コンパイルは .NET で約 500 ms。
- 計測の注意（同日追記）: 表の値は 2 回目の 1 回だけの時間で、10 ms ほどぶれる。同じ条件で 7 回の最小値を取ると SlimCs は約 145 ms（ネイティブ約 108 ms、1.35 倍）、コンパイルは 3 回の最小値で約 230〜260 ms。enum を型の追跡に統合した前後（6631fea と 7df5035）を交互に 3 回ずつ測ると差はなかった（139〜147 ms 対 145〜153 ms）。1 回だけの時間で「速くなった」と判断しないこと。

## ホストのジェネリック型の呼び出しの経路（2026-12-03）

- `tools/hostprof`（SlimCs を `SLIMCS_PROF` でビルドして実行）で、ホストの呼び出しごとに経路と実行回数を数えた。経路は `CallW`（生成ラッパー）、`CallD`（invoker。IL2CPP ではメソッドポインタ）、`CallR`（`MethodInfo.Invoke`。引数を箱に入れて object[] を作る）。
- スクリプトの型を型引数にした List / Dictionary / Queue / Stack / HashSet / LINQ（`List<ScriptObject>`、`Enumerable.Where<ScriptObject>` など）は、すべて `CallD` に乗っていた。
- `CallR` に落ちていたのは `KeyValuePair<K, V>.Key` / `.Value` だけだった。参照を含む KeyValuePair は箱のまま持つ型（`IsBoxed`）で、箱を受け取れるのはリフレクションだけだったため。`foreach (var kv in dict)` で必ず通る。
  - 1 回あたり `CallD` の約 40 倍の時間（小さなベンチで 640 回が全時間の 13%）。MiniScript の統合テストでは 1.1 万回、全時間の 6.5%。
- 対応: 箱を object のまま受け取る `BoxedPair.Key<K, V>(object)` / `Value<K, V>` に付け替えて、`CallD` で呼ぶ（`Compiler.EmitCallTail`）。値が箱の型（`Dictionary<string, (int, string)>` の Value）のときは従来どおり。
- 結果（MiniScript の統合テスト）:
  - .NET 10: 145〜153 ms → 136〜139 ms（7 回の最小値、3 回）。
  - IL2CPP Win x64: 165.6 ms → 146.0 ms（−11.8%、ABBA 5 回の中央値）。ネイティブ 110.5 ms の 1.32 倍。足りない AotHint はなし。
- 残りのホスト呼び出しの時間は `CallD` が全体の 2〜3 割。MiniScript で多いのは `Queue.Count` / `Peek`、`Stack.Count` / `Peek`、`Stopwatch.Elapsed`。`List<T>` の添字と Count はすでに命令にしている（`ListRead`）ので、Queue / Stack の Count / Peek も同じようにできる。

## コンパイラの整理で速度を落とさない確かめ方（2026-12-03）

- タプルの要素名を型に持たせたとき（`ScriptGenericType.Names`）、`l.Sum(t => t.b)` のループ展開が外れ、ラムダを作ってホストの `Sum` を呼ぶコードになっていた。テストはすべて通っていたので、結果だけでは気付けない。
  - 原因: LINQ の展開（`CompilerLinq.ElemOf` / `PlainElem`）が `ScriptGenericType` を一律に「スクリプトの型」として除外していた。名前だけを持つ型は、実行時にはホストの型そのものなので、展開の対象に戻した。
- 確かめ方: 変更の前後で `ScriptProgram.Disassemble()` の出力を比べる。整理だけの変更なら、命令列は 1 命令も変わらないはず。`tools/bytecode_diff.sh [rev]` が、指定したリビジョン（既定は HEAD）と作業中のツリーで、サンプルのスクリプトと MiniScript（`tools/gen_miniscript_bench.py` で生成してあれば）の命令列を比べる。
  - MiniScript 全体（`"string suite = \"\";\n" + MiniScriptBench.Script` を `Parse`）で 36,246 行が一致した。同じ命令列での実行時間の差（126 ms と 135 ms）は計測のぶれ。

## 効かなかったこと: Queue / Stack の Count / Peek を命令にする（2026-12-03）

- hostprof で MiniScript の `CallD` 46.4 万回のうち、`Queue` / `Stack` の `Count` / `Peek` が 24.2 万回（約 52%）だった。`CallD` は全時間の 22.4%。
- `List<T>` と同じく、フィールドを直接読む命令にした（`Count` は `LdListCnt`、`Peek` は新しい `LdPeek4` / `LdPeek8` / `LdPeekRef`）。
- 結果: .NET 10（7 回の最小値）は 124.7 → 123.5 ms、IL2CPP Win x64（ABBA 7 回）は 146.5 → 147.9 ms（+1.0%）。どちらも揺れの中なので取り消した。
- 分かったこと: 呼び出しの回数が多くても、1 回の `CallD` は安い。hostprof の「`CallD` の時間」は呼び出し先のメソッドの時間を含むので、その割合から命令にしたときの効果は見積もれない。次に命令を足すときは、呼び出しの回数ではなく、先に小さなベンチで 1 回あたりの差を測る。

## 箱に入れて持つ構造体の呼び出しを invoker に（2026-12-03）

- 参照を含む構造体（`ReadOnlyMemory<char>`、`KeyValuePair<string, X>`、`Dictionary` の列挙子など）は箱に入れて持つ。これが関わる呼び出しは、すべてリフレクション（`CallR`、速い経路の約 40 倍）だった。
- invoker はもともと、引数の箱を取り出して写しを渡し（`V.R`）、結果を箱に入れる（`V.W`）。足りなかったのはレシーバだけで、構造体のレシーバを値の枠から読んでいた。`V.Self<T>` で箱の中身を指すようにした（書き換えるメソッドは箱を書き換える。リフレクションと同じ）。
- リフレクションに残すもの: `Nullable` のレシーバ（箱の中身が `T`）、箱入りの構造体の `ref` 引数、箱入りの構造体のコンストラクタ。
- `KeyValuePair` 用の `BoxedPair` は要らなくなり、消した。
- 結果: SlimCs の上で動かした Lexer（`ReadOnlySpan<char>` が `ReadOnlyMemory<char>`）がネイティブの 54 倍 → 16 倍。MiniScript は IL2CPP Win x64（ABBA 7 回）で 148.5 → 148.6 ms（+0.1%、`kv.Key` は値型の型引数の invoker になったが変わらず）。

## IL2CPP: span 引数をメソッドポインタへバイト列で渡す（2026-12-03）

- `int.Parse(span)` / `BitConverter.TryWriteBytes(buf.AsSpan(2, 4), k)` / `BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(2))` のようなホストメソッドに、スクリプトの span（配列 / 文字列 + 位置 + 長さ）を span 自身のバイト列で渡す（SpanArgs, SpanArgExpr）。配列の span は同じメモリなので、呼び先の書き込みが見える。
- バイト列の取り方: C# 9 には `&span` がないので、`delegate*<ref Bits192, Bits192>` を `delegate*<ref Span<T>, Bits192>` にキャストして呼ぶ（どちらも参照 1 つ）。IL2CPP の GC は動かないので、ピン留めなしのポインタでよい。
- span の大きさは、`Span<byte>` のフィールド数を見て決める。2 つなら 16 バイト、3 つ（portable の slow span）なら 24 バイト。Unity 6 の IL2CPP は 2 フィールドで 16 バイト。
- 初回だけ、Probe(ReadOnlySpan<byte>) を同じ経路で呼んで結果を確かめる（SpanArgs.Usable）。だめなら従来の経路に戻る（文字列で渡す）。「ポインタ無効」はキャッシュしない（スイッチは途中で変わりうる）。
- ハマりどころ:
  - IL2CPP では `typeof(Span<T>).IsByRefLike` が false になる。span かどうかは generic 定義で判定する（PtrInvokers.IsSpan）。
  - Unity の corlib では `byte[] → Span<byte>` の暗黙変換でもオーバーロードが合ってしまう（スライスのコピーが渡り、書き込みが消える）。span 引数を持つメソッドが選ばれたら、SpanCall を優先する。
  - invoker の形の AotHint では、参照・enum が long、bool が byte に正規化される（SpanArgsKeep）。
- SpanArg ワークロード（2000 回）: IL2CPP で native の 16.9x。結果は native と一致。
- 続き: 引数に直接書いた `m.Slice(a, b)`（m は ReadOnlyMemory<char>）は、m と範囲をそのまま `SpanArgs.Of(m, a, b)` に渡す。ReadOnlyMemory<char> は参照を持つので箱に入れて持つ構造体で、Slice の結果ごとに箱が 1 つできていた（2000 回で 676KB）。0B / 12.0 → 10.2ms（native の 14.4x）。
- IsByRefLike を使っていた判定（IsSupported, IsBoxed, フィールド、ManagedCtors）は PtrInvokers.RefLike にまとめた。IL2CPP では span を定義で、それ以外は IsByRefLikeAttribute で見分ける（TypeDelegator は GetCustomAttributesData を実装していないので除く）。

## コンパイル時間: 自己コンパイル（src/SlimCs の 52 ファイル）を速く（2026-12-04）

計測: `dotnet run -c Release -- cself [n]`（bench、CompileSelf.cs）。割り当ては `-- cstacks 40 3 cself`。CPU は `dotnet-trace collect` → `convert --format speedscope` → スタックを集計した（`report topN` は呼び出し元が出ず、ファイナライザのスレッドも混ざる）。

- 結果（.NET 10、Release）: 定常 970 → 約 420 ms、初回 5.3 → 1.6 s、割り当て 160 → 138 MB。バイトコードは同じ。Stb のコンパイルは揺れの範囲。
- 効いたもの:
  - **スクリプトの型（TypeDelegator）の判定**: `KindOf` / `IsBoxed` / `RefLike` / `IsPointer` は実行時の型だけキャッシュしていて、スクリプトのクラス（`ScriptClassType`）は毎回 `IsEnum` / `IsValueType` / `IsByRefLike` を typeImpl 経由で聞いていた（`RefLike` だけで 12.8%）。型のオブジェクト自身のフィールドに持たせた（`HoldAs` で消す）。Kind も Flags のビットに入れた。
  - **ロック**: `Params`（GetParameters のキャッシュ）、`FindType`、`ClassFieldOffset`、`TupleNames` の共有 Dictionary の lock が `Monitor.Enter_Slowpath` で 1 割を超えていた（スレッドは 1 本でも）。読みはスレッドごとの Dictionary を前に置いた。`FindType` の「見つからない」はアセンブリの版（`_asmVersion`、`ClearTypeCache` でも進める）つきで覚える。
  - **`PoolIndex`**: `List.IndexOf` の線形探索（6.6%）。Dictionary の索引を足した（`InferLambdaReturn` の巻き戻しは `TruncatePool`）。
  - **`RuntimeType.IsPointer` は安くない**: `PickExact` の 1/3。`IsSupported` がポインタを弾くので外した。
  - **割り当て**: `ParserGenerics.MethodTuples` の `Exists(x => SameArgs(x, args))` のクロージャが、走査するトークンごとに作られていた（ループ本体のスコープで作られる、16%）。`RenameMember` の `GetGenericArguments()`（メンバーのたびに配列）、`FindProperty` の `GetProperties()`。
- 初回と定常の差（1.6 s と 0.42 s）は主に CoreCLR の段階的 JIT（5 回ほどで速くなる）。IL2CPP / Mono には無い差。
- 続き（603e280）: `ResolveType` の結果をコンパイルごとに覚える（見つかった型だけ。クラス / using / 別名 / enum が増えたら消す）、`ScriptGenericType.Of` のキーを文字列から (型, 引数, 名前, 別名) の構造体に、`MethodTuples` の `Name<` 探しをリストごとの索引に（追記分だけ走査）、トークンのリストを 3 文字に 1 トークンで確保。割り当て 138 → 124 MB、定常 約 400 ms。
- IL2CPP Win x64 の StbCompile（`-Base feabd84`、ABBA 7 回）: 105.6 → 104.8 ms（-0.8%、揺れの範囲）。今回効いた箇所（スクリプトのクラスの型判定、ジェネリックの展開、ロック）は大きなスクリプト・クラスの多いスクリプトでの話で、Stb（関数中心、約 5k 行）のコンパイルにはほぼ出てこない。

## Python.NET（pythonnet 3.0.5 + CPython 3.11）との比較（2026-12-04）

- **IL2CPP では動かない**: `PythonEngine.Initialize` が `DelegateManager` → `CodeGenerator` で `AssemblyBuilder.DefineDynamicAssembly`（Reflection.Emit）を必ず呼び、`PlatformNotSupportedException` になる。無改変では IL2CPP のエンジン比較に入れられないので、Unity 側には入れていない。
- .NET 10 での比較（同じ形のワークロード、5 回の最小値、Python は `def f(n)` を `PyObject.Invoke`、Fib は `& 0xFFFFFFFF` で 32 ビット）:

| | Loop | Fib | Float | Call（100 万回） | Compile（Fib、1 回） |
|---|---|---|---|---|---|
| Python.NET | 28.5 ms | 39.4 ms | 43.1 ms | 253 ms | 0.024 ms |
| SlimCs | 2.9 ms | 3.4 ms | 5.5 ms | 10.9 ms | 0.108 ms |

- 実行は SlimCs が 8〜23 倍速い。Call の差は 1 回ごとの `PyFloat` 生成と GIL つきの呼び出し。コンパイルは CPython（C 製）が約 4.5 倍速い。

## コンパイル時間: プロファイルの偏りと計測のばらつき（2026-12-04）

- dotnet-trace（EventPipe）のサンプルは安全点でしか取れないため、`Type.IsArray` / `IsByRef` などのランタイム呼び出しや `PollGC` に時間が寄る。上位に出ても、それが本当に重いとは限らない。
  - 試した変更: `PickExact` の by-ref ビットを `Params` と一緒にキャッシュ、`IsNamespace` / `MethodsNamed` のロックをスレッドごとのキャッシュに置き換え。
  - 結果: cself を60回、後半40回の中央値で HEAD と交互に比べても差は出なかった（±5% の揺れの中、むしろ +3%）。戻した。
- 残したもの（割り当てが確実に減る）:
  - `Parser.NestedNames` の改名表を、全トークン分の `Token?[]` から疎な Dictionary に変更。cself の割り当ては 124 → 119 MB。
  - `ScriptBuilder.AddCore` のトークン容量は倍々で広げる。ファイルごとに必要量ちょうどまで広げると、ファイルを足すたびに全トークンをコピーし直す。
- このマシンでは cself の1回の値が ±10% 揺れる。判定は、交互に走らせた中央値の比較でないと当てにならない。
- re-parse（関数をインライン展開するたびに本体を解析し直す: `Parser.Reparse*`）が、毎回クラスの宣言名の集合をコピーしていた。関数ごとに1つの `ScopedSet` を使い回し、解析で増えた名前を `Restore(0)` で取り除く形にした。cself の割り当ては 119 → 117 MB。自己コンパイル（SLIMCS）では、`LambdaExpr` がホストの型でスクリプトの `ScopedSet` を持てないので、これまでどおりコピーする。
- cself の工程別（1回あたり、ストップウォッチで計測）: 構文解析 約35 ms、1回目のコンパイル 約170 ms、巻き戻し＋2回目 約115 ms。残り（字句解析・Prepare）は約25 ms。
  - 2回目は、1回目で決まった定数の数、ラムダ・捕捉の領域の大きさ、推論した結果の型を使って出力し直す。
  - 1回で済ませるには、出力済みのコードのスロット番号をずらす必要がある。オペランドがスロットかどうかは gen_vm.py の本体にしか書かれていない。可変長の呼び出し、Ext、例外表、ラムダの情報にもスロット番号が入る。全体の約3割を削れる見込みがあるが、大きな作り直しになる。
- 2回目でホストのメンバーの束縛（BindHostMember）を1回目の結果から使い回してみたが、差は出なかった（cself の中央値 375 ms で同じ）。戻した。インライン展開した本体は回ごとに解析し直すので使い回せず、プロファイルで重く見えたのも安全点の偏りだった。
- cself は、後半2/3の経過時間と CPU 時間の中央値を出す（Process.TotalProcessorTime は 15.6 ms 刻み）。
- 結果の型が決まっているスクリプト（`Compile<T>`、`Compile<void>` 相当）を 1 回のコンパイルで済ませた（2026-12-05、CompilerRelocate.cs）。cself の中央値 wall 405-430 → 280-350 ms、CPU 516-594 → 359-469 ms（同じビルドで `SLIMCS_TWOPASS=1` と交互に 3 回ずつ）。
  - スロット番号を領域ごとの番号で振る: 値は `VT + (r << 16)`（VT = 2^28）、参照は `RT + (r << 16)`（RT = 2^30）。領域は定数、トップレベルの捕捉、トップレベル、追加の参照（呼び出し箇所の予備の箱）、ラムダ i の捕捉 / 本体。最後に 2 回目のパスと同じ順に並べ、番号を付け替える。
  - 命令のオペランドは、即値とネイティブのポインター（gen_vm.py が `Op.Imm` / `Op.ExtImm` に出す）以外を値で判定して付け替える。ジャンプ先・大きさ・個数・プールの番号は VT より小さいので変わらない。命令の外にあるスロット（LambdaInfo、EnvLayout、例外表、列挙ループ、引数、名前、グローバル）も付け替える。付け替えは何度やっても同じ結果になる（付け替えた番号は VT より小さい）。
  - CallF の「使用中の範囲」は長さではなく終わりのスロットを持たせ、実行時に ValBase / RefBase を引くようにした（1 パスでは捕捉の領域が本体の前に来るため）。
  - 結果の型を推論する `Run()` は 2 回のまま（推論した型で出力が変わる）。領域が 64KB / 65536 参照を超えた場合も 2 回に戻る。
  - 検証: 全テスト、`SLIMCS_TWOPASS=1 SLIMCS_VERIFY_REUSE=1`、`Run()` のテストを推論した型を指定して 1 パスでコンパイルし直す一時的なモード（`return` で終わらないスクリプトを除いて全件一致）。
- 結果の型を推論するスクリプト（`Run()`、`Parse`）も 1 回のコンパイルにした（2026-12-05）。セルフコンパイルを `Parse` で: 2 パス 390-407 ms → 1 パス 295-335 ms。
  - 結果になりうる値（`return e;`、最後になりうる式文）は、それぞれ自分の型のまま結果の場所に書く。最後に決まった型（DecideResult）がすべての値の型と同じならそのまま使い、違えば（int と string のように混ざって object に箱詰めする場合）2 パスでやり直す。
  - LINQ のループ化（CompilerLinq）は、2 パスでは 1 回目の結果（ExpandedAt）を見て、ループになったラムダを捕捉の解析から外していた。1 回だと、解析の時点ではまだ分からず、捕捉された扱いの変数にループごとの EnvClose が残った（LinqLoopTests.NoDelegates で発覚）。
    - 先に構文だけでループ化を予想する（`Predicted`。MatchLinqChain の構文上の条件）。予想が外れたら（予想したラムダがデリゲートとしてコンパイルされた、または予想外のループ化で解析結果が変わった）、分かった状態でもう一度 1 パスでコンパイルする。
    - 最初は「展開があって捕捉もあればやり直す」にしたら、セルフコンパイルで毎回やり直しになり、2 パスより遅かった（約 465 ms）。予想を入れて解消した。
  - 検証: テスト全体で 1 パスと 2 パスの命令列（オペランドを除く）を比べ、違ったのは 1 本だけ（1 パスのほうが MovRef が 2 つ少ない）。
- 1 パス化の後のセルフコンパイル（`Parse`、約 250 ms）の内訳（2026-12-05、一時的なストップウォッチと GC の統計）:
  - GC の停止が約 70 ms（gen0/1/2 が 1 回のコンパイルで 5/3/1 回、確保 81 MB）。`DOTNET_GCgen0size=0x20000000` で GC をほぼ止めると約 155 ms: GC がらみが約 100 ms。
    - LOH（トークン列 12 MB など）が gen2 を起こしているのではない: `DOTNET_GCLOHThreshold` を上げても変わらなかった。gen0 の予算で GC が起き、生きている構文木とトークン列を昇格させる分が重い。ゴミを 1 MB 減らしても（2 パス用の Undo / Snap を 1 パスでは記録しない）時間は変わらなかった。
  - 構文解析 約 35 ms。字句解析と前処理 約 30 ms（字句解析 4、partial の結合 2、Expand 7、Scan 12）。
  - インライン展開: 3957 回、本体のコンパイルを含めて 56 ms（入れ子は二重に数える）。そのうち再構文解析は 4349 回で 7 ms だけ。展開の使い回しで減らせるのは数 % と見て、手を付けていない。
- Editor（Mono）の Deep Profile でコンパイルを見た（2026-12-05、`tools/unityprofiler/compile_eval.cs`。手順は docs/UNITY_PROFILER.md: Stb の `Compile<int, long>` を 3 回、"BENCH compile" の中で。`unity command script eval --file <絶対パス>`。相対パスはプロジェクト基準で解決されて見つからない）。
  - CoreCLR の EventPipe と違って全メソッドに計測が入るので、安全点の偏りがない（ただし計測のコストで小さいメソッドが重く見える）。self の上位: `List<Token>.get_Item` 1014 万回、`Parser.Cur` 332 万回、`Parser.Peek` 169 万回、`List.get_Count` 482 万回、`Compiler.EnoughStack` 29 万回 166 ms（1 回 0.56 us: 計測のコストだけでは説明できない）。
  - `EnoughStack`: ノードごとの `RuntimeHelpers.TryEnsureSufficientExecutionStack`（ネイティブ呼び出し）を、コンパイル開始から 64 KB 使うまでは呼ばないようにした。Editor の Stb コンパイル 3 回: 約 560 → 約 475 ms（旧 / 新を 2 往復）。
  - パーサーがトークンを `List<Token>` のインデクサーでなく、リストの内部配列（`Compiler.ListLayout` で調べた `_items` の位置）から直接読むようにした（`Parser._a` / `_n`、`>>` を分けて挿入したときに取り直す）。Editor: 約 455 → 約 365 ms（3 往復、各 4 回の中央値）。CoreCLR（cself）は差なし（揺れの範囲）。
  - 合わせて Editor の Stb コンパイルは約 2 割 + 2 割。Editor の時間は回を重ねると縮む（JIT とキャッシュ）ので、A / B は交互に何往復も取る。
- Unity Profiler の手順を docs/UNITY_PROFILER.md と `tools/unityprofiler/run.ps1`（time / alloc / deep）にまとめた（2026-12-05）。Deep Profile なしでも GC.Alloc のコールスタックが取れる（`--callstacks GCAlloc`。CLI は 20 件までなので全件は `alloc_sites.cs` が Profiler API で読む）。
  - Stb のコンパイル 1 回あたり（Editor）: 17.8 万回の割り当てで約 15 MB。確保元の上位は `Parser.Primary` 11.8%、`ScriptBuilder.AddCore`（トークン列）11.8%、`Parser.Binary` 4.3%、`Parser.Statement2` 4.2%、`Compiler.RewriteCallee` 3.4%、`Parser..ctor`（再構文解析ごとのパーサー）2.6%。
  - Deep Profile（Stb 1 回）で BCL の中まで見えた: `String.op_Equality` 280 万回（中身の比較 `SequenceEqual` まで行くのが 134 万回）、`IntPtr.op_Explicit` 865 万回、`Dictionary.FindEntry` 35 万回。呼び出し元はまだ追っていない。
- Deep Profile で `String.op_Equality` が Stb 1 回のコンパイルで 280 万回 / 1.5 秒（BENCH 2.2 秒のうち）に見え、その中の `SequenceEqual` 134 万回と `IntPtr.op_Explicit` 865 万回も同じ根だった（`tools/unityprofiler/callers.cs` で呼び出し元: `Parser.Postfix` の `Cur.Text == "."` など、長さ 1 の記号どうしが中身の比較になる）。先頭の文字から比べる `Token.Eq` にパーサーの 446 か所を置き換えたが、Editor の time で差が出なかった（4 往復: 旧 306 / 373 / 367、新 335 / 340 / 332 ms）ので戻した。Deep Profile は小さなメソッドを何段も呼ぶ BCL の中を重く見せる（docs/UNITY_PROFILER.md に書いた）。
- `tools/unityprofiler/run.ps1` の記録を CLI の `profiler_record` から ProfilerDriver の直接操作に変えた: Editor は待機中も毎秒 3000 フレームほど回り（set_auto_tick によらず）、Profiler の履歴 2000 フレームが 1 秒足らずで入れ替わって、対象のフレームが押し出されていた。eval が `EditorApplication.delayCall` で次のフレームに Profiler を止める。
- トークンを 24 → 16 バイトにした（2026-12-05、Lexer.cs の Token）。ふつうのトークンは文字列だけを持ち、リテラル / 補間文字列（Tk の最後の 2 つ）は文字列と値の組（Lit）を持つ。`Text` は比較 1 回で読める。
  - 最初は、リテラルの Text を値の型から導く形（`v switch { int _ => "int", ... }`）にしたら、CoreCLR の cself が 3-12% 遅くなった。Text はほぼすべてのトークンで読まれるので、分岐 2 回と型の switch が効いた。
  - Lit 版: セルフコンパイルの確保 80 → 75 MB。CoreCLR の cself（4 往復）は旧 364-397 → 新 316-338 ms。Editor の Stb コンパイル 3 回（3 往復、各 4 回の中央値）は旧 376 / 320 / 370 → 新 313 / 283 / 370 ms。
  - 5 回しか回さない小さな計測（Parse を 1 回 + 5 回）は、段階的な JIT が済む前の値が混じり、旧版だけで 417-581 ms とばらついて判定に使えなかった。cself（15 回、後半 2/3 の中央値）で比べる。
- `Expr.Enum`（int がどのスクリプト enum の値か）を全ノードから外した（2026-12-05）。LitExpr / CastExpr は自分のフィールド、それ以外はスレッドごとの辞書（`Compiler.ExprEnums`、いちばん外のコンパイルが終わると空にする）。全ノードが 8 バイト小さくなる。CoreCLR の cself（4 往復）: 旧 330-405 → 新 313-377 ms（毎回新が速い、5-9%）。
  - 最初は辞書を ConditionalWeakTable にしたら遅くなった（旧 272-353 → 新 302-378 ms）。EnumOf は enum でない式にも呼ばれるので、空なら引かない普通の辞書にした。
- パーサーの `_nullStructs` / `_constVals` / `_staticGetters` を使うときに作るようにした（再構文解析ごとにパーサーを作るので）。セルフコンパイルの確保 73 → 72 MB（Expr.Enum を外して 75 → 73 MB の後）。
- コンパイルの最後の `_code.ToArray()` をやめた（2026-12-05）: ScriptProgram はコードをネイティブメモリへコピーするので、リストの内部配列（`ListLayout` で位置を調べる）と長さをそのまま渡す。セルフコンパイルの確保 71 → 69 MB（その前の `Compiler.Qual`: "Class.M" の名前をクラスとメンバーごとに 1 回だけ作る、で 72 → 71 MB）。
  - 静的フィールドの初期化子で `ListLayout` を呼んだら、別ファイル（CompilerList.cs）の `ListLayouts` がまだ null で、Compiler の型初期化が失敗した（partial クラスの静的初期化の順番）。初回に使うときに調べる。
  - トークン列の容量の見積もり（文字数 / 3）は、セルフコンパイルでは 1 トークン約 4.3 文字（コメント抜き）なので 3 割ほど多い（約 2 MB）。小さく見積もって足りないとリストが倍に伸びて損が大きいので、そのままにした。
- IL2CPP（StandaloneWindows64、`unity/run-perf.ps1 -Base 31d0a83 -Workloads Compile -Rounds 5`、2026-12-05）: 今日のコンパイル時間の改善（1 パス化、推論した結果も 1 パス、EnoughStack、トークン配列の直接読み、Token 16 バイト、Expr.Enum、Qual、ToArray なし ほか）をまとめて、朝のコミットと比べた。
  | Workload | 今 ms | 朝 ms | 差 |
  |---|---|---|---|
  | Compile.SlimCs | 4.17 | 5.85 | -28.7% |
  | CompileLong.SlimCs | 10.78 | 15.32 | -29.7% |
  | StbCompile.SlimCs | 62.6 | 105.1 | -40.4% |
- 同じ IL2CPP の比較で実行時間（全ワークロード、5 ラウンド）: SlimCs の実行は変わらない。遅く見えた 11 個を 9 ラウンドで測り直すと、Enum -21% / Iter -18% / RelayStep -19% のように符号が逆になるものが多く（Native も ±10-25% 揺れる）、2 回とも遅かったのは Stb（+5.7%, +7.7%。Native も +12%）と LWhereToArrayPool（+16%, +7%）だけ。Stb は 1 パスと 2 パスで生成コードが同じ（値 16056 / 参照 2092 バイト・個、コード 64751 語、命令列も一致）なので揺れと見る。
  - LWhereToArrayPool: 生成コードが朝のコミットと完全に同じ（LinqOps の 14 本を朝 / 今 / 今の 2 パスで逆アセンブルして比べた）なので、2 回とも遅かったのは揺れ。LINQ をループにする 6 本（First, SelectSum, SelectToArray, WhereCount, WhereToArray, WhereToList）は命令列が同じでスロット番号だけ違う: 2 パスは 1 回目でループになる前のラムダが `r` を捕捉すると数え、2 回目に使わない捕捉領域（値 8 バイト + 参照 1 個）を取っていた。1 パスはループ化を先に予想するので取らない（フレームが小さい）。
