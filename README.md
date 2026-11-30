# SlimCs

C# のサブセットを実行するスクリプト VM です。Unity の **IL2CPP で速く動くこと**を最優先に作っています。

- **AOT で動く:** Reflection.Emit や実行時のコード生成を使いません。IL2CPP / iOS / コンソール機でもそのまま動きます。
- **型は C# のものをそのまま使う:** `System.Type` で名前・メンバー・オーバーロードを解決する静的型付けの言語です。`Vector3`、`List<T>`、LINQ といった C# の API を、スクリプトから直接呼べます。
- **実行時の割り当てを C# 以上に増やさない:** 値はフレーム上に型ごとに置くので、ボクシングしません。デリゲートの引数もフレームに直接書き込みます。
- **文字列を実行する、またはデリゲートにする:** `SlimScript.Run("1 + 2")`、`SlimScript.Compile<float, float>("x", "x * x + 1")` の 2 通りの使い方ができます。

設計は [YukataScript](https://github.com/Akeit0/YukataScript) を下敷きにしています。

## 使い方

```csharp
using SlimCs;

// 実行して結果を受け取る（最後の式文の値、または return の値）
object? r = SlimScript.Run("var a = 1; a + 2");                         // 3

// デリゲートにする（引数は名前で受ける。Func / Action の 0〜4 引数）
Func<float, float> f = SlimScript.Compile<float, float>("x", "x * x + 1");
Action<Transform> move = SlimScript.CompileAction<Transform>("t", "t.position += Vector3.up;");

// ホストの値を渡す・上限を決める（インスタンスを使う）
var engine = new SlimScript { MaxSteps = 1_000_000, MaxDepth = 200 };   // 無限ループ・深い再帰を止める
engine.SetGlobal("player", player);
ScriptProgram p = engine.Parse("player.Hp -= 10; player.Hp");
int hp = p.Evaluate<int>();

// 複数のソースを 1 本のスクリプトに
ScriptProgram game = engine.Begin()
    .AddDirectory("Scripts/Game")          // *.cs を相対パスの順に。エラーの名前も相対パス
    .AddFile("Scripts/Main.cs")
    .Add("inline.cs", buf.AsSpan(0, n))     // ReadOnlySpan<char>: 追加した時点で字句解析するので、バッファはすぐ使い回せる
    .Build();
```

- **エラー:** コンパイル時・実行時とも `SlimCsException` になります。`File`（ソース名）、`Line`、`Column` を持ち、メッセージは日本語です。
  static の `Run` / `Compile` だけは、実行時の例外（`IndexOutOfRangeException` など）をそのまま投げます（ホストが型で catch できるように）。
- **上限:** 事故でアプリを落とさないための上限です（docs/SAFETY.md）。
  - `MaxSteps`: ループの繰り返し回数。既定は 0（無制限）で、static の `Run` だけ 1000 万回です。
  - `MaxDepth`: 再帰の深さ。既定は 1000。
  - `MaxNesting`: 括弧・ブロックの入れ子。既定は 64。
  - `MaxExpressionDepth`: 式の木の深さ（`1 + 1 + ... + 1` や `a.B().C()...`）。既定は 128。
  - これを超える深さでも、コンパイルがスタックを 512 KB 使った時点で `SlimCsException` になり、プロセスは落ちません（IL2CPP を含む）。
    そのため、コンパイルはスタックが 1 MB 以上のスレッドで行います（メインスレッドや既定のスレッドは 1 MB 以上です）。
- **readonly:** ホストの型の readonly フィールドへの代入はコンパイルエラーです。
- **スレッド:**
  - static の `Run` / `Compile` は何も共有しないので、どのスレッドから呼んでもかまいません。
  - `SlimScript` のインスタンス（`Parse` / `Begin` / `SetGlobal`）はスレッドセーフではありません。
  - 同じデリゲートを複数のスレッドから同時に呼ぶことはできません（フレームをプログラムごとに 1 つ使い回すため）。
    SlimCs を Debug でビルドすると、同時に呼んだ時点で `InvalidOperationException` になります。

### ホストのクラスを継承する（中継クラス）

スクリプトのクラスは、ホストのクラス（abstract でも普通のクラスでも）やインターフェースを基底にできます。実行時に型は作らないので、
その型を継承した「中継クラス」を C# で書いて登録します。ホストから見えるのは中継クラスのオブジェクトで、そのオーバーライドがスクリプトのメソッドを呼びます。

```csharp
public sealed class EnemyRelay : Enemy, IScriptRelay
{
    public ScriptObject Script { get; }
    readonly Func<ScriptObject, int, int>? _damage;   // スクリプトの Damage（なければ null）
    public EnemyRelay(ScriptObject o, int hp) : base(hp) { Script = o; _damage = ScriptRelays.Find<Func<ScriptObject, int, int>>(o, "Damage"); }
    public override int Damage(int x) => _damage != null ? _damage(Script, x) : base.Damage(x);
    public int BaseDamage(int x) => base.Damage(x);   // スクリプトの base.Damage(x)
}

engine.AddRelay<Enemy, EnemyRelay>((o, args) => new EnemyRelay(o, (int)args[0]!));   // args: : base(...) の引数
```

スクリプト側:

```csharp
class Goblin : Enemy
{
    int _rage;                                   // スクリプト側のフィールド
    public Goblin() : base(10) { }               // base(...) の引数は factory の args へ
    public override int Damage(int x)
    {
        _rage++;
        return base.Damage(x) * 3 + _rage;       // base.Damage → 中継の BaseDamage
    }
}

var g = new Goblin();
g.Hit(2);                // ホストの Enemy.Hit → 中継の Damage → Goblin.Damage（2 * 3 + 1 = 7）
Enemy e = Host.Pass(g);  // ホストには中継オブジェクトが渡る（Host.Pass(Enemy e) => e）
var back = (Goblin)e;    // キャストでスクリプトのオブジェクトに戻る
back.Hp                  // Hp は中継（Enemy）のフィールド: 10 - 7 = 3
```

- `new Goblin()` はスクリプトのオブジェクトと中継オブジェクトを 1 つずつ作ります。`Enemy` が要る場所には中継オブジェクトが渡り、`(Goblin)e` で元に戻ります。
- スクリプトのクラスにないメンバー（`Hp`、`Hit()`）は中継オブジェクトのものを使います。`base.M()` は中継クラスの `BaseM()` を呼びます。
- **MonoBehaviour など、ホストが作るもの:** factory は使わず、ホストが作った中継オブジェクトに後からスクリプトのオブジェクトを付けます。
  `var so = program.Attach("Spin", behaviour, 3);`（プログラムを一度実行してから。引数はコンストラクタへ）。戻り値はホストが持ち、中継の `Script` に入れます。
- 中継クラスがない型は、`IComparer<T>` / `IReadOnlyList<T>` / `IEnumerable<T>` / `IDisposable` なら組み込みのアダプターで渡せます。
- **ジェネリックな基底（`IEqualityComparer<T>` など）:** 中継クラスをジェネリックで書いて
  `engine.AddRelay(typeof(IEqualityComparer<>), typeof(EqualityComparerRelay<>))` で登録します。スクリプトが
  `class ByName : IEqualityComparer<Person>` と書いた時点でその構成型の中継クラスを 1 回だけ作り（`MakeGenericType`、
  コードは作りません）、以降は使い回します。ジェネレーターも `[assembly: SlimCs.SlimCsRelay(typeof(IEqualityComparer<>))]`
  から同じ登録を書きます。AOT では値型引数の構成型が本当に生成されるよう、`typeof(IEqualityComparer<int>)` を属性に
  書いて（その構成型だけの平らな中継クラス）静的に登録する方が確実です。

### コマンドライン（REPL）

```sh
dotnet run --project src/SlimCs.Repl                 # REPL（:q で終了）
dotnet run --project src/SlimCs.Repl -- game.scs     # ファイルを実行して結果を表示
dotnet run --project src/SlimCs.Repl -- --dis game.scs  # バイトコードを表示
```

## Unity への組み込み

1. `src/SlimCs` を Release でビルドします（netstandard2.1）。`SlimCs.dll` と `System.Runtime.CompilerServices.Unsafe.dll` を `Assets/Plugins/` に置きます。
2. **よく呼ぶ型のラッパー（任意・推奨）:**
   - `src/SlimCs.Generator`（Source Generator、netstandard2.0）の DLL を Assets に置き、ラベル `RoslynAnalyzer` を付けて全プラットフォームで無効にします。
   - 呼び出しを速くしたい型を宣言し、起動時に 1 回登録します。

   ```csharp
   [assembly: SlimCs.SlimCsExport(typeof(UnityEngine.Vector3))]
   [assembly: SlimCs.SlimCsExport(typeof(UnityEngine.Mathf))]

   SlimCs.Generated.SlimCsBindings.Register();   // スクリプトのコンパイルより前に
   ```

   ラッパーなしでも、IL2CPP ではメソッドポインタを直接呼ぶ経路で動きます。ラッパーはそれより約 2 倍速くなります（Vector3 の演算で 0.84 ms 対 1.88 ms）。
3. **IL2CPP で遅い経路に落ちた呼び出しを知る:** `SlimBindings.MissingAotHint = h => Debug.LogWarning(h);` を設定すると、事前のインスタンス化（`SlimCs.AotHint`）が足りない呼び出しを報告します。報告された 1 行をプレイヤーに含まれるコードに書けば、速い経路に乗ります。

`unity/SlimCs.Unity` は計測用の Unity 6000.3 プロジェクトで、DLL の置き方の実例にもなっています。

## 言語

C# の文法のサブセットです。スクリプトの先頭からトップレベルの文として実行し、クラスや関数はどこに書いても使えます。

**主な対応範囲**
- 変数（`var` / 型指定）、すべての演算子、`if` / `while` / `do` / `for` / `foreach` / `switch` 文 / `break` / `continue` / `return`
- `switch` 式（定数・`< 0` などの関係演算子・`and` / `or` / `not`・`Circle c` などの型のパターン・`var x`・`when`）
- 数値リテラル（16 進・2 進・`_` 区切り・サフィックス）、文字列（エスケープ、`@"..."`、`$"..."` の補間と書式）
- クラス（フィールド、コンストラクタ、`: this(...)` / `: base(...)`、メソッド、プロパティ、static メンバー、継承、`virtual` / `override` / `abstract`、演算子のオーバーロード、ホストのインターフェースの実装）
- struct（C# と同じ値の意味）、enum、スクリプトのジェネリック型（使われる型引数ごとに展開）
- interface（実体のクラスで振り分け。明示的な実装も可）、`event`、ホストのインターフェース（`IComparer<T>` / `IReadOnlyList<T>` など）として渡す
- 配列の要素を指す `ref` ローカルと `Unsafe.Add`
- 関数（トップレベルとローカル、再帰、オーバーロード、既定値の引数、`ref` / `out` / `in`）、拡張メソッド（`this` 引数）
- ラムダとクロージャ（変数は参照でキャプチャ）、C# のデリゲートとの相互変換、LINQ
- `try` / `catch` / `finally` / `throw`、`using` 文、`is` / `as` / `is T x` / `is not`、`?.` / `??`
- タプルと分解（`var (a, b) = (1, 2)`）、範囲と span（`a[1..4]`、`Span<T>` / `ReadOnlySpan<T>`）
- `using` / `namespace`、`#if` / `#elif` / `#else` / `#endif` / `#region` など
- C# の型・メソッド・プロパティ・インデクサ・ジェネリックメソッド（明示・推論）

**対応していないもの:** 多次元配列、`catch ... when`、`async` / `await`、`yield`（イテレーター）、`goto`、`unsafe` / ポインタ、`record` など。
細かい仕様（スクリプトの struct のメモリ上の持ち方など）は [PLAN.md](PLAN.md)、動作の実例は [tests/SlimCs.Tests](tests/SlimCs.Tests) にあります。

## 性能

IL2CPP（Unity 6000.3、Windows x64 / MSVC、Release）で、同じ処理をネイティブの C# と比べた時間です（2026-11-29、`unity/run-perf.ps1`）。

| Workload | 内容 | Native | SlimCs | 倍率 |
|---|---|---|---|---|
| Vector3 | `Vector3` の演算 100k 回（生成ラッパー） | 0.32 ms | 0.84 ms | 2.7x |
| Dict | `Dictionary<string, int>` の集計 | 4.3 ms | 10.9 ms | 2.5x |
| Png | BigGustave（無改変の OSS）で PNG を作って読む | 1.5 ms | 5.4 ms | 3.7x |
| QSort | クイックソート | 11.4 ms | 47.1 ms | 4.1x |
| BinTrees | 木の生成と走査（再帰） | 29.9 ms | 141 ms | 4.7x |
| MiniRay | C のレイマーチャーの移植（呼び出し・`Vector3`・`MathF`） | 31.7 ms | 143 ms | 4.5x |
| MiniJson | MiniJSON（無改変の OSS）でパースと書き出し | 13.2 ms | 95.5 ms | 7.2x |
| Stb | SafeStbImageSharp（無改変の OSS）で JPEG / PNG をデコード | 1.7 ms | 15.1 ms | 9.1x |
| Loop | 整数の単純なループ | 0.16 ms | 2.3 ms | 14x |

同じ計測での他のスクリプトエンジンとの比較（短いほど速い）:

| Workload | Native | **SlimCs** | YukataScript | xLua (Lua 5.3) | PuerTS (QuickJS) | Jint |
|---|---|---|---|---|---|---|
| Loop | 0.16 ms | **2.3 ms** | 16.0 ms | 4.9 ms | 50.2 ms | 103 ms |
| Fib | 0.20 ms | **2.4 ms** | 16.2 ms | 5.3 ms | 65.1 ms | 279 ms |
| Call | 1.35 ms | **6.3 ms** | 14.5 ms | 90.5 ms | 70.6 ms | 641 ms |

- 計測の揺れは同じバイナリでも ±10〜25% あります。採否は 2 回の計測で同じ向きに 10% 以上かで判断しています。
- 全 workload と計測の方法は [docs/PERF_NOTES.md](docs/PERF_NOTES.md)、IL2CPP で効いた手法は [docs/IL2CPP_PERF.md](docs/IL2CPP_PERF.md) にあります。

## 開発

| パス | 内容 |
|---|---|
| `src/SlimCs` | 本体: Lexer → Parser → Compiler（型付けと命令の生成、2 パス）→ VM（巨大な `switch` 1 つ） |
| `src/SlimCs.Generator` | Source Generator（ホストの型の呼び出しラッパーと struct のレイアウト） |
| `src/SlimCs.Repl` | REPL / ファイルの実行 / バイトコードの表示 |
| `tests/SlimCs.Tests` | xUnit のテスト（OSS のライブラリを丸ごとスクリプトとして動かすものを含む） |
| `bench/SlimCs.Benchmarks` | CoreCLR でのベンチマークと割り当ての計測 |
| `unity/` | IL2CPP / Android の計測（`run-perf.ps1`、`run-android.ps1`） |
| `tools/` | VM の命令・呼び出し用コードの生成（`gen_vm.py` ほか）、機械語の配置の確認、Deep Profile |

```sh
dotnet test tests/SlimCs.Tests -c Release                              # テスト
SLIMCS_VERIFY_REUSE=1 dotnet test tests/SlimCs.Tests -c Release        # 型付けを変えたとき: 2 回目のコンパイルの検証
dotnet run -c Release --project bench/SlimCs.Benchmarks -- quick       # 数秒のベンチマーク
dotnet run -c Release --project bench/SlimCs.Benchmarks -- cstacks 30 2 Png  # 割り当ての出どころ（Png の実行）
./unity/run-perf.ps1 -Base HEAD -Rounds 7 -Workloads BinTrees,Fib     # IL2CPP で前のコミットと交互に計測
```

- VM の命令（`src/SlimCs/Vm.g.cs`、`Op.g.cs`）は `tools/gen_vm.py` の生成物です。直接編集しません。
- AST の巡回（`AstWalk.g.cs`）はテストが生成します（`UPDATE_AST_WALK=1 dotnet test --filter AstWalk`）。
- 改行は LF です（`.gitattributes`）。

## 同梱しているサードパーティのコード

テストと計測のために、次のライブラリを無改変（または記載のパッチ付き）で同梱しています。ライセンスは各ディレクトリの README / LICENSE を参照してください。
- テスト: MiniJSON、QoiSharp、BigGustave、SafeStbImageSharp、NVorbis（`tests/SlimCs.Tests/Projects/`）
- 計測: YukataScript（`unity/SlimCs.Unity/Assets/ThirdParty/YukataScript`、パッチは PATCHES.md）、WACS の変換結果の一部（`tools/wasm`）
