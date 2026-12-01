# 使い方の詳細

README の「使い方」の続きです。

## エラー

コンパイル時・実行時とも `SlimCsException` になります。`File`（ソース名）、`Line`、`Column` を持ち、メッセージは日本語です。
static の `Run` / `Compile` だけは、実行時の例外（`IndexOutOfRangeException` など）をそのまま投げます（ホストが型で catch できるように）。

## 安全性の前提

- スクリプトは、ホスト自身が書いた信頼できるコードとして扱います。悪意のあるスクリプトを閉じ込める仕組み（サンドボックス）ではありません。MOD など、他人が書いたスクリプトを動かす用途には向きません。
- スクリプトから、ホストの型の private メンバーにもアクセスできます（仕様です）。
- 守るのは事故です: 深すぎる式・無限ループ・深い再帰は、下の上限で `SlimCsException` になります。ホストの型の readonly フィールドへの代入はコンパイルエラーです。

## 上限

事故でアプリを落とさないための上限です。

- `MaxSteps`: ループの繰り返し回数。既定は 0（無制限）で、static の `Run` だけ 1000 万回です。
- `MaxDepth`: 再帰の深さ。既定は 1000。
- `MaxNesting`: 括弧・ブロックの入れ子。既定は 64。
- `MaxExpressionDepth`: 式の木の深さ（`1 + 1 + ... + 1` や `a.B().C()...`）。既定は 128。
- これを超える深さでも、コンパイルがスタックを 512 KB 使った時点で `SlimCsException` になり、プロセスは落ちません（IL2CPP を含む）。
  そのため、コンパイルはスタックが 1 MB 以上のスレッドで行います（メインスレッドや既定のスレッドは 1 MB 以上です）。

## 既定の名前空間

`using` なしで使える名前空間は、.NET の暗黙の using（コンソールアプリ）と `System.Text` です: `System`、`System.Collections.Generic`、`System.IO`、`System.Linq`、`System.Net.Http`、`System.Threading`、`System.Threading.Tasks`、`System.Text`（`SlimScript.DefaultNamespaces`）。static の `Run` / `Compile` も同じです。インスタンスでは `engine.Namespaces` で増減できます。

## スレッド

- static の `Run` / `Compile` は何も共有しないので、どのスレッドから呼んでもかまいません。
- `SlimScript` のインスタンス（`Parse` / `Begin` / `SetGlobal`）はスレッドセーフではありません。
- 同じデリゲートを複数のスレッドから同時に呼ぶことはできません（フレームをプログラムごとに 1 つ使い回すため）。
  SlimCs を Debug でビルドすると、同時に呼んだ時点で `InvalidOperationException` になります。

## 解放（Dispose）

`ScriptProgram` のコードとフレームはネイティブメモリにあり、ふだんは GC が回収するときにファイナライザで解放されます。すぐに解放したいときは `Dispose()` を呼びます。

- Dispose した後の `Run` / `Evaluate` / `Attach` / `Type` / `Disassemble` と、そのプログラムが作ったデリゲート（ラムダ、クロージャ、`Evaluate<Func<..>>` で取った関数、スクリプトのメソッド）の呼び出しは `ObjectDisposedException` になります。
- 実行中（スクリプトから呼ばれたホストのコードの中）の Dispose は `InvalidOperationException` です。
- 静的な `SlimScript.Compile` が返すデリゲートには Dispose がありません（ファイナライザで解放されます）。

## async / await とスレッド

`await` の続きは、C# と同じく awaiter が呼んだところで動きます。Task は既定で、`await` した時点の SynchronizationContext に戻ってきます。

- Unity のメインスレッドには SynchronizationContext があるので、続きはメインスレッドの、後のフレームで動きます。特に気にすることはありません。
- SynchronizationContext のないところ（.NET のコンソールなど）では、続きがスレッドプールで動きます。スクリプトの実行中に別のスレッドから同じプログラムを動かすと、VM の状態が壊れます。メインスレッドで `.Result` や `.Wait()` で待つと、その間に続きが別のスレッドで走ります。続きをスクリプトを動かすスレッドに戻す SynchronizationContext を用意してください（tests の `OneThread` が例です）。

## ホストのクラスを継承する（中継クラス）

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

## よく呼ぶ型のラッパー（任意）

Source Generator（`SlimCs.Generator.dll`、`package/Analyzers` に `RoslynAnalyzer` ラベル付きで入っています）が、宣言した型の呼び出しラッパーを生成します。
呼び出しを速くしたい型を宣言するだけで、起動時に自動で登録されます（Unity は `RuntimeInitializeOnLoadMethod`、.NET は `ModuleInitializer`）。

```csharp
[assembly: SlimCs.SlimCsExport(typeof(UnityEngine.Vector3))]
[assembly: SlimCs.SlimCsExport(typeof(UnityEngine.Mathf))]
```

ラッパーなしでも、IL2CPP ではメソッドポインタを直接呼ぶ経路で動きます。ラッパーはそれより約 2 倍速くなります（Vector3 の演算で 0.84 ms 対 1.88 ms）。

## IL2CPP で遅い経路に落ちた呼び出しを知る

`SlimBindings.MissingAotHint = h => Debug.LogWarning(h);` を設定すると、事前のインスタンス化（`SlimCs.AotHint`）が足りない呼び出しを報告します。
報告された 1 行をプレイヤーに含まれるコードに書けば、速い経路に乗ります。

## .NET の NativeAOT

動きます（スクリプトのループは IL2CPP と同程度の速さ: 1M 回のループで約 2.4 ms）。ただし、NativeAOT は使われない型・メンバーを削り、実行時に組み立てるジェネリックのコードを持たないので、スクリプトから使う型をアプリ側で残します。

- スクリプトから使う型を `rd.xml`（`<RdXmlFile Include="rd.xml" />`）で残します（例: `System.Math`、`System.Text.StringBuilder`、`System.Collections.Generic.List`1`）。自分のアセンブリは `<TrimmerRootAssembly Include="MyGame" />` で丸ごと残せます。
- 値型を引数にとるジェネリックメソッド・デリゲート（LINQ の `Where<int>`、`Func<long, long>` など）は、そのインスタンス化を `rd.xml` に書くか、C# のコードで一度使っておきます。足りないと実行時に `NotSupportedException`（missing native code）になります。
- `System.Private.CoreLib` を丸ごと `TrimmerRootAssembly` にするとリンクに失敗します（.NET 10）。型ごとに指定します。
- 設定の実例は `src/SlimCs.Repl`（`SlimCs.Repl.csproj` と `rd.xml`）です。`dotnet publish src/SlimCs.Repl -c Release -r win-x64` で NativeAOT の実行ファイル（約 10 MB）になります。
- 発行時の `vswhere.exe` が見つからないエラーは、`C:\Program Files (x86)\Microsoft Visual Studio\Installer` を PATH に足すと直ります。

## コマンドライン（REPL）

```sh
dotnet run --project src/SlimCs.Repl                 # REPL（:q で終了）
dotnet run --project src/SlimCs.Repl -- game.cs     # ファイルを実行して結果を表示
dotnet run --project src/SlimCs.Repl -- --dis game.cs  # バイトコードを表示
```
