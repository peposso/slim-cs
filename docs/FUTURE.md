# Future work

## C# `dynamic` for script objects (host side)

Goal: `dynamic e = enemyType.New(100); e.Damage(30); int hp = e.Hp;` in host C#, on IL2CPP, with the default
API Compatibility Level (.NET Standard 2.1).

### What was measured (docs/PERF_NOTES.md, "C# dynamic on IL2CPP")

- .NET Standard level: no Microsoft.CSharp, `dynamic` does not compile.
- .NET Framework level: DynamicObject / ExpandoObject get / set / invoke member work (~1.2 µs per operation: the binder's
  expression trees run on the System.Linq.Expressions interpreter), but implicit conversion of a dynamic result
  (`int hp = d.Damage(1)`) throws inside Microsoft.CSharp's binder (generic code IL2CPP could not generate).
  Workaround: `object o = d.Damage(1); int hp = (int)o;`.

### Plan: our own minimal `Microsoft.CSharp.RuntimeBinder`

The C# compiler turns `d.Hp` into a `CallSite<Func<CallSite, object, object>>` created with
`Microsoft.CSharp.RuntimeBinder.Binder.GetMember(flags, "Hp", context, argInfos)`. It looks those types up **by name**, so an
assembly of ours that defines them satisfies the compiler:

- `Microsoft.CSharp.RuntimeBinder.Binder` with the factories the compiler calls: `GetMember`, `SetMember`, `InvokeMember`,
  `Convert` (then `GetIndex`, `SetIndex`, `BinaryOperation`, `UnaryOperation`, `Invoke`, `InvokeConstructor`, `IsEvent` as needed),
  plus `CSharpArgumentInfo`, `CSharpArgumentInfoFlags`, `CSharpBinderFlags`, `RuntimeBinderException`.
- Each factory returns a small `CallSiteBinder` of ours that keeps the member name and argument infos.
- **Override `CallSiteBinder.BindDelegate<T>(CallSite<T> site, object[] args)`** and return the call delegate directly: no
  expression trees, no Expression.Compile / interpreter (the part that fails on IL2CPP).
  - `T` is fixed by the static types at the call site (`d.Damage(i & 7)` → `Func<CallSite, object, int, object>`): keep one
    generic method per arity (`static object Invoke2<A0, A1>(CallSite s, object self, A0 a0, A1 a1)`) and close it with
    `MakeGenericMethod` + `CreateDelegate` (IL2CPP full generic sharing runs unseen instantiations).
  - Targets that implement `IScriptDynamic` (ScriptObject) get the fast path: `GetMember(name)`, `SetMember(name, value)`,
    `InvokeMember(name, args)`; others may fall back to reflection.
  - `Convert` binders: unbox / cast `object` to the target type.
- Cache per call site (the CallSite already caches the delegate in `Target`; the delegate can guard on the target's type).

Trade-offs:

- Only for the .NET Standard API level: with the .NET Framework level the real Microsoft.CSharp is present and the type
  names collide.
- Covers script objects (and reflection for plain CLR objects at best), not the full C# dynamic semantics (operators on
  dynamic, named arguments, ref/out, events).
- Expected cost: a delegate call + a name-resolved member access per operation, several times faster than the binder above.

Alternatives kept in mind: handles resolved once (`enemy.Method<int>("Damage")`) for hot paths, and a source-generated proxy
implementing a host interface (`[SlimCsScriptInterface] interface IEnemy`) for typed access.

## Script classes: next steps

Running OSS sources unchanged (tests/SlimCs.Tests/Projects, survey with `dotnet run --project tools/SlimCs.Survey -- <dir>`):
MiniJSON runs as is. Supported for that: namespaces (flattened; `N.Json` is `Json`), static methods / fields / const
(top-level names `Class.Member`), nested classes (moved to the top level), enums (int constants), `class X : IDisposable`
(a cast to a listed host interface keeps the class: `using` calls its own Dispose),     escapes.
Still missing for larger projects: inheritance / virtual / interfaces declared in scripts, static constructors / properties,
generic script classes, structs, iterators.

- Properties (`public int Hp { get; set; }` as a field, `=> expr` getters as methods), static members, object initializers.
- Generic host collections of script classes keep the class (`List<Enemy>`: today the element type is ScriptObject).
- Interfaces implemented by script classes for host code: source-generated proxies (`[SlimCsScriptInterface] interface IEnemy`).
- Inlining of small methods (`bool Alive() => Hp > 0`) like the constructor expansion.
