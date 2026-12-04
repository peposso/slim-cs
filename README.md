# SlimCs

C# のサブセットを実行するスクリプトエンジンです。Unity の **IL2CPP で速く動くこと**を最優先に作っています。

- **AOT で動く:** Reflection.Emit や実行時のコード生成を使いません。IL2CPP / iOS / コンソール機でもそのまま動きます。
- **一部、IL2CPP の内部構造に依存する:** C# のメソッドを速く呼ぶため、IL2CPP の `MethodInfo` の先頭がメソッドポインタであることを前提にしています。IL2CPP かどうかは実行時に判定し、それ以外（Mono / .NET）ではリフレクションの経路を使います。Unity / IL2CPP の将来のバージョンでこの構造が変わると、この高速な経路は使えなくなる可能性があります。起動時に、メソッドを呼ばずに 2 通りの方法でメソッドポインタを取り出して一致を確かめ、一致しなければ遅い経路に切り替えます（誤った番地は呼びません）。
- **型は C# のものをそのまま使う:** `System.Type` で名前・メンバー・オーバーロードを解決する静的型付けの言語です。`Vector3`、`List<T>`、LINQ といった C# の API を、スクリプトから直接呼べます。
- **スクリプトで定義したクラスは本物の型ではない:** 実行時に型を作らないため、インスタンスはすべて `ScriptObject` です（`GetType()` は `ScriptObject`）。C# から使うときは `ScriptType`（`p.Type("Enemy")`）を通すか、C# のクラスを継承して中継クラスとして渡します。
- **実行時の割り当てを C# 以上に増やさない:** 値はフレーム上に型ごとに置くので、ほとんどボクシングしません。デリゲートの引数もフレームに直接書き込みます。
- **文字列を実行する、またはデリゲートにする:** `SlimScript.Run("1 + 2")`、`SlimScript.Compile<float, float>("x", "x * x + 1")` の 2 通りの使い方ができます。

## 使い方

```csharp
using SlimCs;

// 実行して結果を受け取る（最後の式文の値、または return の値）
object? r = SlimScript.Run("var a = 1; a + 2");
Console.WriteLine(r);   // --> 3

// デリゲートにする（引数は名前で受ける。Func / Action の 0〜4 引数）
Func<float, float> f = SlimScript.Compile<float, float>("x", "x * x + 1");
Console.WriteLine(f(2));   // --> 5
Action<Transform> move = SlimScript.CompileAction<Transform>("t", "t.position += Vector3.up;");
move(transform);   // transform.position が (0, 0, 0) なら
Console.WriteLine(transform.position);   // --> (0.00, 1.00, 0.00)

// ホストの値を渡す・上限を決める（インスタンスを使う）
var engine = new SlimScript { MaxSteps = 1_000_000, MaxDepth = 200 };   // 無限ループ・深い再帰を止める
engine.SetGlobal("player", player);
ScriptProgram p = engine.Parse("player.Hp -= 10; player.Hp");
int hp = p.Evaluate<int>();
Console.WriteLine(hp);   // --> 90（player.Hp が 100 なら）

// 複数のソースを 1 本のスクリプトに
ScriptProgram game = engine.Begin()
    .AddDirectory("Scripts/Game")          // *.cs を相対パスの順に。エラーの名前も相対パス
    .AddFile("Scripts/Main.cs")
    .Add("inline.cs", buf.AsSpan(0, n))     // ReadOnlySpan<char>: 追加した時点で字句解析するので、バッファはすぐ使い回せる
    .Build();
```

スクリプトのトップレベルの変数・関数を C# から使う（実行後の値を名前で読む。まだ実行していなければ先に実行する）:

```csharp
ScriptProgram p = engine.Parse(@"
int Score(int hits, int combo) => hits * 100 + combo * 10;
int best = Score(5, 1);
");
Console.WriteLine(p.Evaluate<int>("best"));   // --> 510

Func<int, int, int> score = p.Evaluate<Func<int, int, int>>("Score")!;   // 関数はデリゲートで
Console.WriteLine(score(3, 2));   // --> 320
```

スクリプトのクラスを C# から使う（先に実行してメソッドを登録する）:

```csharp
ScriptProgram p = engine.Parse(@"
class Enemy
{
    public int Hp;
    public Enemy(int hp) { Hp = hp; }
    public int Damage(int x) { Hp -= x; return Hp; }
}
");
p.Run();

ScriptType enemy = p.Type("Enemy");
ScriptObject e = enemy.New(100);           // コンストラクタを呼ぶ
Console.WriteLine(e.Invoke<int, int>("Damage", 30));   // --> 70（名前で呼ぶ。呼ぶたびに検索）
Console.WriteLine(e.Get<int>("Hp"));                    // --> 70

// 繰り返し呼ぶならデリゲートで取り出す
Func<ScriptObject, int, int> damage = enemy.Func<int, int>("Damage");
Console.WriteLine(damage(e, 10));   // --> 60
```

- 例外はすべて `SlimCsException`（ソース名・行・列付き）です。static の `Run` / `Compile` だけは実行時の例外をそのまま投げます。
- 上限、スレッド、ホストのクラスの継承（中継クラス）、呼び出しラッパーなどは [docs/USAGE.md](docs/USAGE.md) にあります。

## Unity への組み込み

`Packages/manifest.json` に追加します。

```json
"com.peposso.slimcs": "https://github.com/peposso/slim-cs.git?path=/package"
```

ローカルに clone したものを使うなら、`file:` で `package/` を指します。

```json
"com.peposso.slimcs": "file:../../path/to/slim-cs/package"
```

`System.Runtime.CompilerServices.Unsafe.dll` はパッケージに含めていません。プロジェクトになければ `Assets/Plugins/` に置いてください。
`unity/SlimCs.Unity` は計測用の Unity 6000.3 プロジェクトで、組み込みの実例にもなっています。

## 言語

C# の文法のサブセットです（クラス、struct、ジェネリック、ラムダ、LINQ、`try` / `catch`、`switch` 式など）。
`goto`、`unsafe` などは対応していません（`yield`、`async` / `await` は対応しています）。詳細は [docs/LANGUAGE.md](docs/LANGUAGE.md)。

## 性能

IL2CPP（Unity 6000.3、Windows x64 / MSVC、Release）での計測です（`unity/run-perf.ps1`。日付は表ごと）。「C#」は同じ処理をスクリプトにせず普通にビルドしたものです。

他のスクリプトエンジンとの比較（短いほど速い。2026-12-05、5 ラウンドの中央値）:

| エンジン | 実装 | Loop | Fib | Float | Call |
|---|---|---|---|---|---|
| C# | | 0.17 ms | 0.21 ms | 0.81 ms | 1.2 ms |
| **SlimCs** | C# サブセット、C# 製 VM | **2.4 ms** | **2.7 ms** | **3.4 ms** | **7.0 ms** |
| xLua | Lua 5.3、C 製 VM | 5.3 ms | 5.7 ms | 9.1 ms | 88 ms |
| YukataScript | 独自言語、C# 製 VM | 16 ms | 18 ms | 26 ms | 15 ms |
| HybridCLR（コミュニティ版） | C#（IL）、il2cpp に組み込んだ C++ のインタプリタ | 19 ms | 16 ms | 31 ms | 34 ms |
| PuerTS | JavaScript、QuickJS（C 製） | 53 ms | 65 ms | 68 ms | 71 ms |
| Lua-CSharp | Lua 5.2、C# 製 VM | 61 ms | 54 ms | 80 ms | 656 ms |
| Jint | JavaScript、C# 製 | 107 ms | 304 ms | 328 ms | 717 ms |
| Expression.Compile | 式木（IL2CPP ではインタプリタ） | 225 ms | 210 ms | 367 ms | 353 ms |
| WACS | WebAssembly、C# 製インタプリタ | 231 ms | 370 ms | 265 ms | 8.3 s |
| MoonSharp | Lua 5.2、C# 製 VM | 370 ms | 458 ms | 627 ms | 919 ms |

- Loop: 整数の和を 100 万回。Fib: 加算と代入を 100 万回。Float: `s += 1.0 / (x * x)` を 100 万回（double）。Call: C# から `x * x + 1` のスクリプト関数を 100 万回呼ぶ。
- Expression.Compile のループは `Expression.Loop` / `Block` で組み立てています。
- HybridCLR は無料のコミュニティ版 9.1.0 です（命令の最適化を強めた商用版は未計測）。il2cpp 自体を差し替えるため、別のプロジェクト（`unity/HybridClr.Unity`）で計測しました（2026-11-30 の値のまま）。そちらの C# は 0.24 / 0.29 / 1.1 / 2.1 ms で、マシンの状態の差を含みます。
- WACS の Call は、C# からの呼び出し 1 回に約 8 µs かかります（`CreateInvokerFunc` の経路）。

コンパイル時間（1 回あたり、短いほど速い。2026-12-05、5 ラウンドの中央値）:

| エンジン | 測った処理 | Fib 1 つ | 関数 25 個 |
|---|---|---|---|
| xLua | `luaL_loadbuffer` | 3 µs | 0.05 ms |
| YukataScript | `Compiler.Compile` | 6 µs | 0.08 ms |
| Lua-CSharp | `LuaState.Load` | 11 µs | 0.29 ms |
| Expression.Compile | 式木の組み立てと `Compile` | 16 µs | 0.44 ms |
| MoonSharp | `Script.LoadString` | 26-32 µs | 0.66 ms |
| Jint | `Engine.PrepareScript`（構文解析） | 28 µs | 0.70 ms |
| **SlimCs** | `SlimScript.Compile`（型付けとバイトコード生成） | **41 µs** | **1.1 ms** |
| WACS | wasm の読み込みとインスタンス化 | 2.1 ms | 6.6 ms |

- Fib 1 つ: 上の Fib のループ 1 つ（100 回の合計を 100 で割った値）。関数 25 個: Fib と同じ形の関数を 25 個並べ、各関数が前の関数を呼ぶスクリプト（10 回の合計を 10 で割った値）。
- SlimCs は型付けまで行うので、構文解析だけのエンジンより遅くなります。大きなスクリプトの例として、SafeStbImageSharp（約 5,500 行）のコンパイルは 63-70 ms です。
- 2026-12-05 にコンパイルを 1 回のパスにまとめるなどして、SlimCs は Fib 1 つ 60 → 41 µs、関数 25 個 1.67 → 1.1 ms、SafeStbImageSharp 105 → 63-70 ms になりました（[docs/PERF_NOTES.md](docs/PERF_NOTES.md)）。
- MoonSharp の Fib 1 つは 2 回の計測で 26 / 32 µs と揺れたので、幅で書いています。
- PuerTS（`Eval`）はコンパイルと実行を分けられないので外しています。HybridCLR は C# のコンパイルを事前に行います。
- YukataScript は関数がないので、関数 25 個はループを 25 個並べた版です（字句解析が 1000 トークンで止まるため、この規模にしています）。

C# との比較:

| Workload | 内容 | C# | SlimCs | 速さ（C# = 100%） |
|---|---|---|---|---|
| Vector3 | `Vector3` の演算 100k 回（生成ラッパー） | 0.32 ms | 0.84 ms | 38% |
| Dict | `Dictionary<string, int>` の集計 | 4.3 ms | 10.9 ms | 39% |
| Png | BigGustave（無改変の OSS）で PNG を作って読む | 1.5 ms | 5.4 ms | 28% |
| QSort | クイックソート | 11.4 ms | 47.1 ms | 24% |
| BinTrees | 木の生成と走査（再帰） | 29.9 ms | 141 ms | 21% |
| MiniRay | C のレイマーチャーの移植（呼び出し・`Vector3`・`MathF`） | 31.7 ms | 143 ms | 22% |
| MiniJson | MiniJSON（無改変の OSS）でパースと書き出し | 13.2 ms | 95.5 ms | 14% |
| Stb | SafeStbImageSharp（無改変の OSS）で JPEG / PNG をデコード | 1.7 ms | 15.1 ms | 11% |
| Loop | 整数の単純なループ | 0.16 ms | 2.3 ms | 7% |

- 計測の揺れは同じバイナリでも ±10〜25% あります。採否は 2 回の計測で同じ向きに 10% 以上かで判断しています。
- 全 workload と計測の方法は [docs/PERF_NOTES.md](docs/PERF_NOTES.md)、IL2CPP で効いた手法は [docs/IL2CPP_PERF.md](docs/IL2CPP_PERF.md) にあります。

## ホストのクラスを継承する

スクリプトのクラスは C# のクラスやインターフェースを継承できます。継承させたい型を属性で宣言すると、ジェネレーターが中継クラスを生成し、起動時に自動で登録します。

```csharp
// C# 側
[assembly: SlimCs.SlimCsRelay(typeof(Enemy))]

public abstract class Enemy
{
    public int Hp = 10;
    public abstract int Damage(int x);
    public void Hit(int x) => Hp -= Damage(x);
}

// スクリプト側
class Goblin : Enemy
{
    public override int Damage(int x) => x * 3;
}
var g = new Goblin();
g.Hit(2);    // C# の Enemy.Hit から Goblin.Damage が呼ばれる
g.Hp         // --> 4
```

中継クラスを手で書く方法や MonoBehaviour への付け方は [docs/USAGE.md](docs/USAGE.md) にあります。

## 開発

| パス | 内容 |
|---|---|
| `src/SlimCs` | 本体: Lexer → Parser → Compiler（型付けと命令の生成、1 パス）→ VM（巨大な `switch` 1 つ） |
| `src/SlimCs.Generator` | Source Generator（ホストの型の呼び出しラッパーと struct のレイアウト） |
| `src/SlimCs.Repl` | REPL / ファイルの実行 / バイトコードの表示 |
| `tests/SlimCs.Tests` | xUnit のテスト（OSS のライブラリを丸ごとスクリプトとして動かすものを含む） |
| `bench/SlimCs.Benchmarks` | CoreCLR でのベンチマークと割り当ての計測 |
| `unity/` | IL2CPP / Android の計測（`run-perf.ps1`、`run-android.ps1`） |
| `tools/` | VM の命令・呼び出し用コードの生成（`gen_vm.py` ほか）、機械語の配置の確認、Unity Profiler（[docs/UNITY_PROFILER.md](docs/UNITY_PROFILER.md)） |

```sh
dotnet test tests/SlimCs.Tests -c Release                              # テスト
SLIMCS_TWOPASS=1 SLIMCS_VERIFY_REUSE=1 dotnet test tests/SlimCs.Tests -c Release  # 型付けを変えたとき: 2 パスの経路とその 2 回目の検証
dotnet run -c Release --project bench/SlimCs.Benchmarks -- quick       # 数秒のベンチマーク
dotnet run -c Release --project bench/SlimCs.Benchmarks -- cstacks 30 2 Png  # 割り当ての出どころ（Png の実行）
./unity/run-perf.ps1 -Base HEAD -Rounds 7 -Workloads BinTrees,Fib     # IL2CPP で前のコミットと交互に計測
```

- VM の命令（`src/SlimCs/Vm.g.cs`、`Op.g.cs`）は `tools/gen_vm.py` の生成物です。直接編集しません。
- AST の巡回（`AstWalk.g.cs`）はテストが生成します（`UPDATE_AST_WALK=1 dotnet test --filter AstWalk`）。
- 改行は LF です（`.gitattributes`）。

## ライセンス

MIT（[LICENSE](LICENSE)）。同梱しているサードパーティのコードは、それぞれのライセンスに従います。

## 同梱しているサードパーティのコード

テストと計測のために、次のライブラリを無改変（または記載のパッチ付き）で同梱しています。ライセンスは各ディレクトリの README / LICENSE を参照してください。
- テスト: MiniJSON、QoiSharp、BigGustave、SafeStbImageSharp、NVorbis（`tests/SlimCs.Tests/Projects/`）
- 計測（`unity/SlimCs.Unity`。ライセンスの本文は各ディレクトリにあります）:
  - YukataScript（`Assets/ThirdParty/YukataScript`、パッチは PATCHES.md）
  - xLua（`Assets/ThirdParty/XLua`、MIT ほか。LICENSE.TXT）
  - PuerTS（`Packages/com.tencent.puerts.*`、BSD 3-Clause ほか）
  - Jint（BSD 2-Clause）と Acornima（BSD 3-Clause）（`Assets/ThirdParty/Jint`、DLL）
  - Lua-CSharp（MIT、`Assets/ThirdParty/LuaCSharp`、DLL）
  - MoonSharp 2.0（BSD 3-Clause、`Assets/ThirdParty/MoonSharp`、DLL）
  - Microsoft.Bcl.TimeProvider / Microsoft.Bcl.AsyncInterfaces（MIT、Jint と Lua-CSharp の依存）
  - WACS の変換結果の一部（`tools/wasm`）

## 開発の経緯

SlimCs のコード、テスト、ドキュメントは、ほぼすべて AI コーディング（Claude Code）で書かれています。
