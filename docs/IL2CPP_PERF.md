# IL2CPP での高速化の知見（SlimCs）

SlimCs を IL2CPP（Unity 6000.3、主に Windows x64 / MSVC、一部 Android ARM64 / clang）で速くするときに分かったことを、
テーマ別にまとめる。時系列の記録と細かい数字は [PERF_NOTES.md](PERF_NOTES.md)。
別プロジェクト（Gumi.CsLite2）の一般的な知見は `Gumi.CsLite2/il2cpp-performance.md` にあり、ここではこのプロジェクトで確かめたものを書く。

## 1. 測り方

- **IL2CPP で決める。** CoreCLR では差が出ない・逆になる変更が多い。
  - 再帰の退避先を Frame の連続スタックにする案: CoreCLR は変化なし、IL2CPP は BinTrees +32%。
  - 参照の書き込みを減らす・クラスの初期化の判定を消す変更は、CoreCLR ではほぼ効かず IL2CPP で効く。
- **揺れが大きい。** 同じバイナリ同士でも workload ごとに ±10〜25% 動く（Native も動く）。
  - `./unity/run-perf.ps1 -Base <commit>`（prev を worktree からビルド、ABBA 交互）を 7 ラウンド × 2 回。
  - 採否の目安: **狙った workload が 2 回とも同じ向きに 10% 以上**。それ未満は「揺れの中」として記録する。
  - 試して効かなかったこと: `Vm.Exec` を .text の先頭に固定（`/ORDER`、揺れは残る）、プロセス優先度 High（変化なし）。
  - 1 回の符号が逆になったら揺れ（Virtual が +10% → 次の計測で −8% / −27%）。
- **対象を絞る**: `-Workloads BinTrees,Fib`（他エンジンを走らせない）。Editor がプロジェクトを開いていると run-perf は止まる（`Temp/UnityLockfile`）。
- **割り当て**: IL2CPP は `GC.GetAllocatedBytesForCurrentThread` が常に 0。`[PERF] ... alloc=` は GC を止めて
  `il2cpp_gc_get_used_size` の差を取る（4 KB 単位）。細かい回帰は CoreCLR の `AllocTests` で見る。
- **割り当ての出どころ**: Editor の Deep Profile を unity CLI で回す `./tools/deepprofile/run.ps1`（Editor は Mono なので経路は IL2CPP と一部違う）。

## 2. 生成された C++ / 機械語の見方

- 生成 C++: `unity/SlimCs.Unity/Library/Bee/artifacts/WinPlayerBuildProgram/il2cppOutput/cpp/SlimCs__N.cpp`。
  `Vm.Exec` は run-perf が `unity/results/Vm_Exec.cpp` に切り出す。
- 機械語: `python tools/check_vm_layout.py <player> out.asm <関数名の先頭>`（pdb の publics から番地を引いて llvm-objdump）。
- **call 先の名前は「近くの公開シンボル + オフセット」で表示される**（`il2cpp_value_box+0x20` の実体は `Il2CppCodeGenWriteBarrier`）。
  正しい名前は publics を番地でソートして引く（PERF_NOTES「呼び出しの経路の C++ の掃除」で使った方法）。
- 数えると早いもの: `runtime_class_init`（クラスの初期化の判定）、`Il2CppCodeGenWriteBarrier`、`IsInst`（共変チェック）、`memmove`、
  `NullCheck` / `IL2CPP_ARRAY_BOUNDS_CHECK`、`s_Il2CppMethodInitialized`。

## 3. 効いた手筋（効果の大きい順）

### 3.1 クラスの初期化の判定を消す

- **静的フィールドを持つクラスの static メソッドは、呼ぶ箇所ごとに `il2cpp_runtime_class_init` の判定が付く**（メソッドがフィールドを触らなくても）。
  - `SlimBindings.Payload`（box の中身の参照を返すだけ）が `Vm.Exec` に 19 か所の判定を入れていた。静的フィールドの無い `Boxes.Payload` に移し、
    `Vm.Exec` の判定 23 → 1。IL2CPP で Foreach −5〜19%、Qoi −8〜10%、Png −6〜9% と、ほぼ全 workload が速い側に動いた。
  - 文字列キャッシュ（静的配列）を `VmHelpers` に足したら、CallFunction / ReturnSlow にも判定が入った（別クラス `SmallStrings` に移した）。
  - ジェネリッククラスの静的フィールドも同じ（`SlotOf<T>.Hot()` → 非ジェネリックで静的フィールドの無い `Slot.IsRef<T>`）。
- **ホットパスから呼ぶ static メソッドは、静的フィールドの無いクラスに置く。** 置けないときは `[Il2CppEagerStaticClassConstruction]`
  （Unity の DLL に無いので、同じ名前空間・名前の属性を自前で定義。`src/SlimCs/Il2CppSetOption.cs`）。
- `CultureInfo.InvariantCulture` も使うたびに判定が付く。一度だけ static readonly に取る（`SmallStrings.Inv`）。
- 文字列リテラルを含むメソッドには毎回 `s_Il2CppMethodInitialized` の判定が入る。ホットな関数から文字列を追い出す（`VmHelpers.BoolToString` など）。

### 3.2 GC の書き込みバリアを減らす

- incremental GC（Unity の既定）では、参照のストア 1 回ごとに `Il2CppCodeGenWriteBarrier` の関数呼び出しが付く（null を書く場合も）。
  - incremental GC をオフにすると BinTrees −31%、Stb −27%（ただし Native も −13〜28% なので、SlimCs 固有の問題ではない）。
- **同じ値なら書かない / 次に必ず上書きされるなら消さない。** 再帰の呼び出し記録（`CallRec.Info` / `Sv`）を戻りで null にしない・値が変わるときだけ書く:
  IL2CPP BinTrees −10〜14%、Fib −5%。
- 退避した参照を null に戻さない案は BinTrees −3〜6% で基準に届かず不採用（プールが参照を掴み続ける副作用もある）。

### 3.3 VM のディスパッチ

- `switch (*ip)` はジャンプテーブルになる。命令を減らすのが一番効く（1 命令 ≒ 1 ns のディスパッチ）。
  融合命令（`IncJLtI32`、`AddJLeI64`、`SubElemF64`、`LdElem4 + Jcc` …）で Sieve −11%、NBody −9〜15% など。
- **ループを try で包むと MSVC のレイアウトが変わる**: 包まないと各 case が末尾のブロック経由（ジャンプ 2 回）、包むと先頭へ直接（1 回）。
  Loop −13%、Float −17%。case を足すと配置が戻ることがあるので、`check_vm_layout.py` が top / TAIL を毎回出す。
- 試して遅かった: byte の switch（2 段テーブルになり +19〜32%）、関数ポインタ表によるスレッデッド（Win で 2.4 倍遅い）、末尾呼び出し（IL2CPP では実呼び出し）。
- 新しい case は命令表の末尾に置く（似た命令の隣に置いたら QSort +15〜18%、配置の影響）。
- `[Il2CppSetOption(NullChecks / ArrayBoundsChecks, false)]` + ポインタアクセスで、VM の中の余計なチェックは消える。
  ただし呼び出しの補助関数（Enter / CopyKind / Frame / LambdaInfo）に付けても効果は無かった（−1%）。
  スクリプトの null アクセスを例外にするのに頼っている関数もあるので、クラス全体には付けない。

### 3.4 ホスト（C#）呼び出し

- **IL2CPP のメソッドポインタ直接呼び出し**: `MethodHandle.Value` が `MethodInfo*`、先頭が `methodPointer`。
  `delegate* unmanaged[Cdecl]<..., IntPtr methodInfo, R>` で呼ぶ（生成 C++ は `R f([this,] args..., const MethodInfo*)`）。
  reflection + CreateDelegate 16.4 ms → 1.83 ms（Vector3 100k）。
- **完全共有のジェネリック（`_fshared`）は遅いうえに calli で例外になる**（`Cannot call native function pointer with generic arguments`）。
  AotHint で事前にインスタンス化させる。型引数を C ABI の渡し方で正規化（整数・参照 → long、float 構造体 → F1..F4 …）すれば、
  少ないヒント（`BuiltinHints.g.cs`、約 2,800 個、+0.55 MB）で DLC の型も速い経路に乗る。不足は `SlimBindings.MissingAotHint` で報告。
- **ジェネリックメソッドを避ける**（呼ぶたびに rgctx の初期化の判定）。ジェネリッククラスの非ジェネリックメソッドに置く（Fn<..>.Invoke に呼び出し全体: Call −25%）。
- `GC.KeepAlive` は IL2CPP ではインライン化されない実呼び出し + クラスの初期化の判定（Call +35% だった）。ホットパスに置かない。
- `object[]` への代入は配列の共変チェック（`IsInst` / `ArrayElementTypeCheck`）が付く。`Unsafe.As<RefSlot[]>(refs)[i].V = x` で書く（gen_vm.py の STORE_REF）。

### 3.5 インライン展開とファイル分け

- IL2CPP はアセンブリの C++ を複数ファイルに分け、MSVC はファイルをまたいでインライン展開しない。
  `[MethodImpl(AggressiveInlining)]` を付けると使う側に `_inline` の写しができる。
- ただし **大きな関数は `_inline` でも MSVC が展開しない**（`Enter_inline` / `Save_inline` / `Restore_inline` は関数呼び出しのまま）。
  ホットな経路は小さく切り出す。プロパティも呼び出しのまま残ることがある（`Frame.Top` → その場で読み書き）。
- 長さが変数の `Unsafe.CopyBlockUnaligned` は `memmove` の呼び出しになる。短い固定長の倍数なら 8 バイトずつのループにする。

### 3.6 割り当て（Boehm は割り当ても回収も重い）

- フレームの再利用（P1-1）: 外側の変数を読む関数があっても、デリゲートが run の外に出ないなら毎回 Frame を作らない
  （AStar / MiniJson / Png / Qoi が 0 B / run）。foreach の列挙子 box、再入フレーム、小さい数値の文字列も使い回す。
- struct の box は上書きで使い回す（Recycle）。やめると Stb の割り当てが 5 倍。
- ループ内の `s += e` は StringBuilder に（IL2CPP Concat ×2000: 0.662 → 0.049 ms）。
- 名前解決で `AppDomain.GetAssemblies()` を毎回呼ばない（毎回全アセンブリの配列を作る。アセンブリの多い Editor でコンパイル −14%）。

## 4. 落とし穴

- Unity には `System.Runtime.CompilerServices.Unsafe` が無い（DLL を同梱）。
- il2cpp.exe は `delegate*<...>` の配列（フィールド・ローカル）で変換時に落ちる。`IntPtr[]` / `void*` で持つ。
- 静的コンストラクタはメソッドポインタの直接呼び出しでは走らない（事前に `RunClassConstructor`）。
- `Nop` で試し呼びするときは第 1 引数を返す（構造体の戻り値のアドレスを RAX で返す規約）。
- IL2CPP かどうかは、マネージドの関数ポインタが `MethodHandle.Value`（`MethodInfo*`）と同じかで判定できる（呼ばずに済む）。
- Android（clang）は libil2cpp.so の配置で、VM を変えていないのに ±10〜16% 動く。VM だけの変更は複数ビルドで比べる。

## 5. まだ残っている余地

- 再帰 1 往復で 300〜400 命令、20 回超の call（CallFunction → Enter → Save → CopyArgsSaved → PushSlow、戻りは ReturnSlow → Restore）。
  大きな関数が MSVC にインライン展開されないのが一因。よく通る経路だけを小さな関数に分けると減る可能性がある。
- VM から関数ポインタで呼ぶ関数（生成ラッパー・バインディング）のクラス初期化の判定は、まだ数えていない。
- clang（Android）で try によるレイアウトの効果が出るかは未確認。
