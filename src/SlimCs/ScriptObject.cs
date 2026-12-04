#if !SLIMCS // the runtime: not read by SlimCs itself (a script compiler uses the host's)
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SlimCs
{
    /// <summary>
    /// A class written in a script (`class Enemy { public int Hp; public void Damage(int d) { Hp -= d; } }`).
    /// Its objects are <see cref="ScriptObject"/>s: value fields in a byte array (the VM's slot layout), reference fields in an
    /// object array. Methods are the script's local functions with `this` first; they are registered when the script runs,
    /// so run the program before calling into its objects from the host.
    /// </summary>
    public sealed class ScriptType
    {
        public string Name { get; }
        internal int ValBytes, RefCount;   // the overflow parts (beyond the inline fields of ScriptObject)
        internal readonly Dictionary<string, ScriptField> Fields = new Dictionary<string, ScriptField>();
        internal readonly Dictionary<string, int> MethodIndex = new Dictionary<string, int>(); // ".ctor" included
        internal Dictionary<string, string>? Quals; // compile time: "Name.member" by member (Compiler.Qual)
        internal Delegate?[] Methods = Array.Empty<Delegate?>();
        internal ScriptClassType StaticType = null!;
        // a constructor that only stores parameters / literals into fields: `new T(a, b)` is expanded in place
        // (Param >= 0: the constructor's argument index, else Lit)
        internal List<(ScriptField Field, int Param, object? Lit)>? InlineCtor;

        internal ScriptType(string name) { Name = name; }

        public override string ToString() => Name;

        internal ScriptType? Base; // a script base class (its fields first, at the same places)
        internal List<ScriptType>? Interfaces; // the script interfaces it lists (an interface: the ones it extends)
        internal bool IsInterface;
        internal List<Type>? HostInterfaces; // host interfaces it lists (erased): its objects pass as them wrapped (ScriptAdapters)
        // host types it lists that have a relay (SlimScript.AddRelay): each relay object in a hidden field (a base's too)
        internal List<(Type Host, string Field)>? OwnRelays;
        internal Dictionary<(string, Type), Delegate?>? RelayMethods; // ScriptRelays.Find
        // the class's own Equals(object) / GetHashCode() (ScriptObject's overrides call them: a HashSet / Dictionary of script objects), found once
        internal Func<ScriptObject, object?, bool>? EqualsFn; internal Func<ScriptObject, int>? HashFn; internal bool ObjMethodsFound;
        internal void FindObjMethods()
        {
            if (ObjMethodsFound) return;
            for (var k = this; k != null; k = k.Base)
                for (int i = 0; i < k.DeclNames.Length; i++)
                {
                    if (EqualsFn == null && k.DeclNames[i] == "Equals" && k.Methods[i] is Func<ScriptObject, object?, bool> eq) EqualsFn = eq;
                    if (HashFn == null && k.DeclNames[i] == "GetHashCode" && k.Methods[i] is Func<ScriptObject, int> h) HashFn = h;
                }
            ObjMethodsFound = true;
        }
        internal List<int> CtorIndexes = new List<int>(); // the constructors in Methods (ScriptProgram.Attach)
        internal string[] DeclNames = Array.Empty<string>(); // per Methods index: the declared name (overloads share it)

        /// <summary>The hidden field of the relay that passes as host type t (this class's or a base's), or null.</summary>
        internal string? RelayFor(Type t)
        {
            for (var k = this; k != null; k = k.Base)
                if (k.OwnRelays != null) foreach (var (h, f) in k.OwnRelays) if (t == h || t.IsAssignableFrom(h)) return f;
            return null;
        }

        /// <summary>The relays of this class and its bases (host type, hidden field), the class's own first.</summary>
        internal IEnumerable<(Type Host, string Field)> AllRelays()
        {
            for (var k = this; k != null; k = k.Base)
                if (k.OwnRelays != null) foreach (var r in k.OwnRelays) yield return r;
        }

        internal bool ImplementsHost(Type erased)
        {
            for (var k = this; k != null; k = k.Base)
                if (k.HostInterfaces != null) foreach (var i in k.HostInterfaces) if (i == erased || erased.IsAssignableFrom(i)) return true;
            return false;
        }

        /// <summary>This class, a base or an interface of either is t: a value of this class passes as a t.</summary>
        internal bool Is(ScriptType t)
        {
            for (var k = this; k != null; k = k.Base)
            {
                if (ReferenceEquals(k, t)) return true;
                if (k.Interfaces != null) foreach (var i in k.Interfaces) if (i.Is(t)) return true;
            }
            return false;
        }
        internal int InlineValUsed, InlineRefsUsed; // inline bytes / references the fields took (a derived class goes on after them)

        internal readonly HashSet<string> Virtuals = new HashSet<string>(); // methods declared virtual / override / abstract here

        /// <summary>The method of o's class (or a base) of that name: a virtual call to a class another compile declared.</summary>
        public static Delegate VirtualOf(object? o, string name)
        {
            var so = (ScriptObject)o!;
            for (var t = so.Type; t != null; t = t.Base)
                if (t.MethodIndex.TryGetValue(name, out int i)) return t.Methods[i] ?? throw new SlimCsException($"{t.Name}.{name} はまだ登録されていません", -1);
            throw new SlimCsException($"{so.Type.Name} にメソッド '{name}' はありません", -1);
        }

        /// <summary>The class (this or a base) that declares method name, or null.</summary>
        internal ScriptType? MethodOwner(string name)
        {
            for (var t = this; t != null; t = t.Base) if (t.MethodIndex.ContainsKey(name)) return t;
            if (IsInterface && Interfaces != null) foreach (var i in Interfaces) if (i.MethodOwner(name) is ScriptType o) return o; // an extended interface's
            return null;
        }

        /// <summary>A script struct: a box per variable / field / element, copied (CloneStruct) where C# copies a value.</summary>
        internal bool IsStruct;
        /// <summary>
        /// A struct of unmanaged fields held as its bytes (a BitsN: value slots, BitsN[] arrays; no ScriptObject). Its fields'
        /// Offset is the byte offset in the value. Compiler.DeclareValueStructs.
        /// </summary>
        internal Type? Value;
        /// <summary>Fields whose type is a script struct: a new object gets zero boxes there, a copy copies them too.</summary>
        internal List<(ScriptField Field, ScriptType Type)>? StructFields;

        internal ScriptObject Alloc()
        {
            var o = new ScriptObject(this);
            if (StructFields != null) foreach (var (f, t) in StructFields) o.SetRef(f, t.Alloc());
            return o;
        }

        /// <summary>
        /// A zero value of this struct in old's box when old is one of this type (a box nobody else holds: Compiler.Recycle),
        /// else a new one.
        /// </summary>
        internal ScriptObject Renew(object? old)
        {
            if (!(old is ScriptObject o) || !ReferenceEquals(o.Type, this))
            {
#if SLIMCS_PROF
                Prof.RenewMiss++;
#endif
                return Alloc();
            }
            // the boxes of struct fields are kept (renewed in place): up to 4 in locals, more in a list (docs/PERF_NOTES.md (GC P2-1))
            var sf = StructFields;
            int n = sf?.Count ?? 0;
            ScriptObject? a0 = null, a1 = null, a2 = null, a3 = null;
            List<ScriptObject?>? more = null;
            for (int i = 0; i < n; i++)
            {
                var x = o.GetRef(sf![i].Field) as ScriptObject;
                if (i == 0) a0 = x; else if (i == 1) a1 = x; else if (i == 2) a2 = x; else if (i == 3) a3 = x; else (more ??= new List<ScriptObject?>()).Add(x);
            }
            o.R0 = o.R1 = o.R2 = o.R3 = null;
            o.V0 = o.V1 = o.V2 = o.V3 = 0;
            if (o.RX != null) Array.Clear(o.RX, 0, o.RX.Length);
            if (o.VX != null) Array.Clear(o.VX, 0, o.VX.Length);
            for (int i = 0; i < n; i++)
            {
                var x = i == 0 ? a0 : i == 1 ? a1 : i == 2 ? a2 : i == 3 ? a3 : more![i - 4];
                o.SetRef(sf![i].Field, sf[i].Type.Renew(x));
            }
            return o;
        }

        internal readonly Dictionary<string, ScriptProp> Props = new Dictionary<string, ScriptProp>();

        public IEnumerable<string> FieldNames => Fields.Keys;
        public IEnumerable<string> PropertyNames => Props.Keys;

        // ---- host API: handles (the name is looked up once; call them after the program ran) ----

        public Action<ScriptObject> Action(string method) => Cast<Action<ScriptObject>>(Method(method), method);
        public Action<ScriptObject, T1> Action<T1>(string method) => Cast<Action<ScriptObject, T1>>(Method(method), method);
        public Action<ScriptObject, T1, T2> Action<T1, T2>(string method) => Cast<Action<ScriptObject, T1, T2>>(Method(method), method);
        public Action<ScriptObject, T1, T2, T3> Action<T1, T2, T3>(string method) => Cast<Action<ScriptObject, T1, T2, T3>>(Method(method), method);
        public Func<ScriptObject, TR> Func<TR>(string method) => Cast<Func<ScriptObject, TR>>(Method(method), method);
        public Func<ScriptObject, T1, TR> Func<T1, TR>(string method) => Cast<Func<ScriptObject, T1, TR>>(Method(method), method);
        public Func<ScriptObject, T1, T2, TR> Func<T1, T2, TR>(string method) => Cast<Func<ScriptObject, T1, T2, TR>>(Method(method), method);
        public Func<ScriptObject, T1, T2, T3, TR> Func<T1, T2, T3, TR>(string method) => Cast<Func<ScriptObject, T1, T2, T3, TR>>(Method(method), method);

        /// <summary>A field of this class by its resolved place: `hp.Get(obj)` / `hp.Set(obj, 3)` without a name lookup.</summary>
        public ScriptFieldRef<T> Field<T>(string field) => new ScriptFieldRef<T>(this, ScriptObject.Check<T>(this, field));
        public IEnumerable<string> MethodNames { get { foreach (var k in MethodIndex.Keys) if (k != ".ctor") yield return k; } }

        // ---- host API: new ----

        public ScriptObject New() { var o = Alloc(); if (Ctor(false) is Delegate d) Cast<Action<ScriptObject>>(d, ".ctor")(o); return o; }
        public ScriptObject New<T1>(T1 a1) { var o = Alloc(); Cast<Action<ScriptObject, T1>>(Ctor(true)!, ".ctor")(o, a1); return o; }
        public ScriptObject New<T1, T2>(T1 a1, T2 a2) { var o = Alloc(); Cast<Action<ScriptObject, T1, T2>>(Ctor(true)!, ".ctor")(o, a1, a2); return o; }
        public ScriptObject New<T1, T2, T3>(T1 a1, T2 a2, T3 a3) { var o = Alloc(); Cast<Action<ScriptObject, T1, T2, T3>>(Ctor(true)!, ".ctor")(o, a1, a2, a3); return o; }

        Delegate? Ctor(bool required)
        {
            if (!MethodIndex.TryGetValue(".ctor", out int i)) return required ? throw new SlimCsException($"{Name} に引数のあるコンストラクタはありません", -1) : null;
            return Methods[i] ?? throw NotRun();
        }

        internal Delegate Method(string name)
        {
            if (!MethodIndex.TryGetValue(name, out int i)) throw new SlimCsException($"{Name} にメソッド '{name}' はありません", -1);
            return Methods[i] ?? throw NotRun();
        }

        Exception NotRun() => new SlimCsException($"{Name} のメソッドはまだ登録されていません (スクリプトを先に実行してください)", -1);

        internal T Cast<T>(Delegate d, string name) where T : Delegate =>
            d as T ?? throw new SlimCsException($"{Name}.{name} の引数 / 戻り値の型が違います ({d.GetType().Name} を {typeof(T).Name} として呼びました)", -1);

        internal ScriptField Field(string name) =>
            Fields.TryGetValue(name, out var f) ? f : throw new SlimCsException($"{Name} にフィールド '{name}' はありません", -1);
    }

    /// <summary>A resolved field of a script class (<see cref="ScriptType.Field{T}"/>).</summary>
    public readonly struct ScriptFieldRef<T>
    {
        readonly ScriptType _type;
        readonly ScriptField _f;
        internal ScriptFieldRef(ScriptType t, ScriptField f) { _type = t; _f = f; }

        public T Get(ScriptObject o)
        {
            if (!ReferenceEquals(o.Type, _type)) throw WrongType(o);
            if (_f.IsRef) return (T)o.RefAt(_f)!;
            return Unsafe.As<byte, T>(ref o.ValAt(_f));
        }

        public void Set(ScriptObject o, T value)
        {
            if (!ReferenceEquals(o.Type, _type)) throw WrongType(o);
            if (_f.IsRef) { o.RefAt(_f) = value; return; }
            if (Unsafe.SizeOf<T>() < 4) Unsafe.As<byte, int>(ref o.ValAt(_f)) = 0;
            Unsafe.As<byte, T>(ref o.ValAt(_f)) = value;
        }

        Exception WrongType(ScriptObject o) => new SlimCsException($"{o.Type.Name} のオブジェクトに {_type.Name}.{_f.Name} は使えません", -1);
    }

    internal sealed class ScriptProp
    {
        public string Name = "";
        public Type Type = null!;
        public bool Get, Set;
    }

    internal sealed class ScriptField
    {
        public string Name = "";
        public Type Type = null!;      // the static type (may be a script class)
        public Type Runtime = null!;   // the runtime type (script classes erased to ScriptObject)
        public string? Enum;           // declared as a script enum (Expr.Enum)
        public bool IsRef;
        public bool Inline;            // in the object itself (R0..R3 / V0..V3), else in RX / VX
        public int Offset;             // reference: slot index; value: byte offset (of its region)
    }

    /// <summary>An object of a script class (<see cref="ScriptType"/>).</summary>
    public sealed class ScriptObject
    {
        // The first 4 reference fields and 32 bytes of value fields live in the object itself (one allocation for a
        // small class); the rest in RX / VX. R0..R3 and V0..V3 are indexed as arrays: the static constructor checks
        // that the runtime laid them out next to each other.
#pragma warning disable CS0649 // written through R0 / V0 + index
        internal object? R0, R1, R2, R3;
        public readonly ScriptType Type;
        internal readonly RefSlot[]? RX;
        internal readonly byte[]? VX;
        internal long V0, V1, V2, V3;
#pragma warning restore CS0649

        public const int InlineRefs = 4, InlineBytes = 32;

        static ScriptObject()
        {
            var o = new ScriptObject();
            if (Unsafe.ByteOffset(ref o.R0, ref o.R3) != (IntPtr)(3 * IntPtr.Size) || Unsafe.ByteOffset(ref o.V0, ref o.V3) != (IntPtr)24)
                throw new PlatformNotSupportedException("ScriptObject: the inline fields are not laid out in order on this runtime");
        }

        ScriptObject() { Type = null!; }

        /// <summary>The relay this object passes as (a script exception's ScriptExceptionRelay: `throw;` in its catch), or null.</summary>
        internal IScriptRelay? OwnRelay()
        {
            for (int i = 0; i < InlineRefs; i++) if (Unsafe.Add(ref R0, i) is IScriptRelay r && ReferenceEquals(r.Script, this)) return r;
            if (RX != null) foreach (var x in RX) if (x.V is IScriptRelay r && ReferenceEquals(r.Script, this)) return r;
            return null;
        }

        internal object? GetRef(ScriptField f) => f.Inline ? Unsafe.Add(ref R0, f.Offset) : RX![f.Offset].V;
        internal void SetRef(ScriptField f, object? v) { if (f.Inline) Unsafe.Add(ref R0, f.Offset) = v; else RX![f.Offset].V = v; }

        /// <summary>A copy of a script struct's value (its struct fields copied too).</summary>
        internal ScriptObject CloneStruct()
        {
            var c = new ScriptObject(Type);
            c.R0 = R0; c.R1 = R1; c.R2 = R2; c.R3 = R3;
            c.V0 = V0; c.V1 = V1; c.V2 = V2; c.V3 = V3;
            if (RX != null) Array.Copy(RX, c.RX!, RX.Length);
            if (VX != null) Buffer.BlockCopy(VX, 0, c.VX!, 0, VX.Length);
            if (Type.StructFields != null)
                foreach (var (f, _) in Type.StructFields)
                    if (GetRef(f) is ScriptObject inner) c.SetRef(f, inner.CloneStruct());
            return c;
        }

        /// <summary>A new array of a script struct: every element a zero box.</summary>
        internal static void FillStructs(object? array, ScriptType t)
        {
            var a = (object?[])array!;
            for (int i = 0; i < a.Length; i++) a[i] = t.Alloc();
        }

        internal ScriptObject(ScriptType t)
        {
            Type = t;
            if (t.RefCount > 0) RX = new RefSlot[t.RefCount];
            if (t.ValBytes > 0) VX = new byte[t.ValBytes];
        }

        internal ref object? RefAt(ScriptField f) => ref f.Inline ? ref Unsafe.Add(ref R0, f.Offset) : ref RX![f.Offset].V;
        internal ref byte ValAt(ScriptField f) => ref f.Inline ? ref Unsafe.AddByteOffset(ref Unsafe.As<long, byte>(ref V0), (IntPtr)f.Offset) : ref VX![f.Offset];

        /// <summary>The class's own Equals(object) / GetHashCode() when it declares them (a HashSet / Dictionary of script objects), else the reference's.</summary>
        public override bool Equals(object? o)
        {
            var t = Type; t.FindObjMethods();
            return t.EqualsFn != null ? t.EqualsFn(this, o) : ReferenceEquals(this, o);
        }
        public override int GetHashCode()
        {
            var t = Type; t.FindObjMethods();
            return t.HashFn != null ? t.HashFn(this) : RuntimeHelpers.GetHashCode(this);
        }

        /// <summary>The class's own ToString() when it declares one (string.Format, a host's concatenation), else the class name.</summary>
        public override string ToString() => ScriptRelays.Find<Func<ScriptObject, string>>(this, "ToString") is { } f ? f(this) : Type.Name;

        // ---- host API: fields ----

        public T Get<T>(string field)
        {
            if (Type.Props.ContainsKey(field)) return Type.Cast<Func<ScriptObject, T>>(Type.Method("get_" + field), "get_" + field)(this);
            var f = Check<T>(Type, field);
            if (f.IsRef) return (T)RefAt(f)!;
            return Unsafe.As<byte, T>(ref ValAt(f));
        }

        public void Set<T>(string field, T value)
        {
            if (Type.Props.ContainsKey(field)) { Type.Cast<Action<ScriptObject, T>>(Type.Method("set_" + field), "set_" + field)(this, value); return; }
            var f = Check<T>(Type, field);
            if (f.IsRef) { RefAt(f) = value; return; }
            if (Unsafe.SizeOf<T>() < 4) Unsafe.As<byte, int>(ref ValAt(f)) = 0; // bool / char live in int slots
            Unsafe.As<byte, T>(ref ValAt(f)) = value;
        }

        internal static ScriptField Check<T>(ScriptType type, string field)
        {
            var f = type.Field(field);
            if (f.Runtime != typeof(T) && !(f.IsRef && !typeof(T).IsValueType && (typeof(T).IsAssignableFrom(f.Runtime) || f.Runtime.IsAssignableFrom(typeof(T)))))
                throw new SlimCsException($"{type.Name}.{field} は {f.Runtime.Name} です ({typeof(T).Name} で読み書きしました)", -1);
            return f;
        }

        // ---- host API: methods ----

        public void InvokeVoid(string method) => Type.Cast<Action<ScriptObject>>(Type.Method(method), method)(this);
        public void InvokeVoid<T1>(string method, T1 a1) => Type.Cast<Action<ScriptObject, T1>>(Type.Method(method), method)(this, a1);
        public void InvokeVoid<T1, T2>(string method, T1 a1, T2 a2) => Type.Cast<Action<ScriptObject, T1, T2>>(Type.Method(method), method)(this, a1, a2);
        public void InvokeVoid<T1, T2, T3>(string method, T1 a1, T2 a2, T3 a3) => Type.Cast<Action<ScriptObject, T1, T2, T3>>(Type.Method(method), method)(this, a1, a2, a3);
        public TR Invoke<TR>(string method) => Type.Cast<Func<ScriptObject, TR>>(Type.Method(method), method)(this);
        public TR Invoke<T1, TR>(string method, T1 a1) => Type.Cast<Func<ScriptObject, T1, TR>>(Type.Method(method), method)(this, a1);
        public TR Invoke<T1, T2, TR>(string method, T1 a1, T2 a2) => Type.Cast<Func<ScriptObject, T1, T2, TR>>(Type.Method(method), method)(this, a1, a2);
        public TR Invoke<T1, T2, T3, TR>(string method, T1 a1, T2 a2, T3 a3) => Type.Cast<Func<ScriptObject, T1, T2, T3, TR>>(Type.Method(method), method)(this, a1, a2, a3);
    }

    /// <summary>
    /// The compile-time type of a script class: a distinct Type (equality by reference) over ScriptObject, so values of
    /// different script classes do not mix while every slot and runtime API sees a ScriptObject.
    /// </summary>
    internal sealed class ScriptClassType : TypeDelegator
    {
        public readonly ScriptType Class;
        ScriptArrayType? _array;
        internal int Flags; // Compiler.Flags of this type (0: not yet)
        public ScriptClassType(ScriptType c) : base(typeof(ScriptObject)) { Class = c; }
        /// <summary>From now on a value of bits (a BitsN): sizes, value-type checks and reflection see that type.</summary>
        internal void HoldAs(Type bits) { Class.Value = bits; typeImpl = bits; Flags = 0; }
        public override string Name => Class.Name;
        public override string? FullName => Class.Name;
        public override string? Namespace => null;
        public override bool Equals(object? o) => ReferenceEquals(this, o);
        public override bool Equals(Type? o) => ReferenceEquals(this, o);
        public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
        public override bool IsAssignableFrom(Type? c)
        {
            if (c is ScriptClassType sc && sc.Class.Is(Class)) return true; // a derived class / an implementing one too
            if (Class.Value != null && c == Class.Value) return true; // a boxed value (object is Pixel: a BitsN of that size)
            return false;
        }
        /// <summary>`o is C` / `o as C` (Op.IsInst / AsRef): a script object of this class or one derived from it.</summary>
        public override bool IsInstanceOfType(object? o)
        {
            if (o is ScriptObject so) return so.Type.Is(Class);
            if (o is IScriptRelay r) return r.Script.Type.Is(Class); // (a script exception caught: its relay)
            return Class.Value != null && o != null && o.GetType() == Class.Value; // a boxed value struct
        }
        public override string ToString() => Class.Name;
        public override Type MakeArrayType() => _array ??= new ScriptArrayType(this, Class.Value?.MakeArrayType() ?? typeof(ScriptObject[]));
    }

    /// <summary>`T[]` of a script class T: a ScriptObject[] at run time that remembers T.</summary>
    internal sealed class ScriptArrayType : TypeDelegator
    {
        readonly Type _elem; // a ScriptClassType, or a ScriptArrayType (T[][]: ScriptObject[][] at run time)
        ScriptArrayType? _array;
        internal int Flags; // Compiler.Flags
        public ScriptArrayType(Type e, Type runtime) : base(runtime) { _elem = e; }
        public override Type MakeArrayType() => _array ??= new ScriptArrayType(this, UnderlyingSystemType.MakeArrayType());
        public override string Name => _elem.Name + "[]";
        public override string? FullName => Name;
        public override string? Namespace => null;
        public override Type GetElementType() => _elem;
        public override int GetArrayRank() => 1; // (Mono / IL2CPP's Type has no default)
        public override bool Equals(object? o) => ReferenceEquals(this, o);
        public override bool Equals(Type? o) => ReferenceEquals(this, o);
        public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
        public override bool IsAssignableFrom(Type? c) => ReferenceEquals(this, c) || ScriptTypes.IsEnumOnly(_elem) && c == UnderlyingSystemType; // (Kind[] from int[]: the same at run time)
        public override string ToString() => Name;
    }

    /// <summary>
    /// A script enum where a type argument or an array element remembers it (List&lt;Kind&gt;, Kind[], Dictionary&lt;string, Kind&gt;):
    /// an int at run time. A value of it (an element read, a lambda parameter) becomes an int tagged with the enum's name
    /// (Compiler.Bind / Declare: Expr.Enum, Local.Enum), so only types carry it.
    /// </summary>
    internal sealed class ScriptEnumType : TypeDelegator
    {
        readonly string _name;
        ScriptArrayType? _array;
        internal int Flags; // Compiler.Flags
        ScriptEnumType(string name) : base(typeof(int)) { _name = name; }
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ScriptEnumType> All = new System.Collections.Concurrent.ConcurrentDictionary<string, ScriptEnumType>();
        /// <summary>One per name for every compile (an int at run time; the names table is the compile's own): a tree reused
        /// by the next pass (its resolved DeclType) still compares equal.</summary>
        public static ScriptEnumType Of(string name) => All.GetOrAdd(name, n => new ScriptEnumType(n));
        public override string Name => _name;
        public override string? FullName => _name;
        public override string? Namespace => null;
        public override bool Equals(object? o) => ReferenceEquals(this, o);
        public override bool Equals(Type? o) => ReferenceEquals(this, o);
        public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
        public override bool IsAssignableFrom(Type? c) => ReferenceEquals(this, c) || c == typeof(int);
        public override string ToString() => _name;
        public override Type MakeArrayType() => _array ??= new ScriptArrayType(this, typeof(int[]));
    }

    internal static class ScriptTypes
    {
        /// <summary>A type of a script (a class, its array, a construction with one): static caches do not keep these (they keep the program).</summary>
        /// <summary>t only carries script enums (Kind, Kind[], Kind[][]): its runtime type is the same int type.</summary>
        public static bool IsEnumOnly(Type t) => t is ScriptEnumType || t is ScriptArrayType && IsEnumOnly(t.GetElementType()!);

        /// <summary>t is a ValueTuple (named or not, of script types or not).</summary>
        public static bool IsTuple(Type t) => Erase(t) is { IsGenericType: true } r && r.FullName!.StartsWith("System.ValueTuple`", StringComparison.Ordinal);

        public static bool IsScript(Type t) => t is ScriptClassType || t is ScriptArrayType || t is ScriptGenericType || t is ScriptEnumType;

        /// <summary>The runtime type of t (script classes and their arrays → ScriptObject / ScriptObject[]).</summary>
        public static Type Erase(Type t) => t is ScriptClassType sc ? sc.Class.Value ?? typeof(ScriptObject) : t is ScriptArrayType sa ? sa.UnderlyingSystemType : t is ScriptGenericType sg ? sg.UnderlyingSystemType : t is ScriptEnumType ? typeof(int) : t;
    }

    /// <summary>A field of a value-held script struct, for the struct field paths (MemberKind.StructField): its type and name.</summary>
    internal sealed class ScriptValueField : FieldInfo
    {
        readonly ScriptField _f; readonly Type _owner;
        public ScriptValueField(ScriptField f, Type owner) { _f = f; _owner = owner; }
        public override string Name => _f.Name;
        public override Type FieldType => _f.Type;
        public override FieldAttributes Attributes => FieldAttributes.Public;
        public override Type? DeclaringType => _owner;
        public override Type? ReflectedType => _owner;
        public override RuntimeFieldHandle FieldHandle => throw new NotSupportedException();
        public override object? GetValue(object? obj) => throw new NotSupportedException();
        public override void SetValue(object? obj, object? value, BindingFlags invokeAttr, Binder? binder, System.Globalization.CultureInfo? culture) => throw new NotSupportedException();
        public override object[] GetCustomAttributes(bool inherit) => Array.Empty<object>();
        public override object[] GetCustomAttributes(Type attributeType, bool inherit) => Array.Empty<object>();
        public override bool IsDefined(Type attributeType, bool inherit) => false;
    }

    /// <summary>
    /// A host generic type with script types among its arguments (List&lt;Enemy&gt;, List&lt;Pixel&gt;): at run time the type of the
    /// erased arguments (List&lt;ScriptObject&gt;, List&lt;long&gt;); the compiler maps a member declared with T back to the script type.
    /// </summary>
    internal sealed class ScriptGenericType : TypeDelegator
    {
        public readonly Type[] Args; // the script's arguments (host types as they are)
        public readonly string?[]? Names; // a tuple's element names ((int a, int b): t.a is t.Item1)
        public readonly string? Alias; // a delegate type's name (`delegate int D(int x = 1)`: its defaults, Compiler.DelegateDefaults)
        internal int Flags; // Compiler.Flags
        public bool Tagged => Names != null || Alias != null; // names only: the same type as without them
        // per script type among the arguments (the first): a program's types and their constructions go with the program
        static readonly ConditionalWeakTable<Type, Dictionary<Key, ScriptGenericType>> Cache = new ConditionalWeakTable<Type, Dictionary<Key, ScriptGenericType>>();
        ScriptGenericType(Type real, Type[] args, string?[]? names, string? alias) : base(real) { Args = args; Names = names; Alias = alias; }
        static readonly Dictionary<Key, ScriptGenericType> Named = new Dictionary<Key, ScriptGenericType>(); // named tuples of host types (any program)

        /// <summary>(runtime type, arguments, names, alias), compared by reference (types) and by value (names): no key string.</summary>
        readonly struct Key : IEquatable<Key>
        {
            readonly Type _real; readonly Type[] _args; readonly string?[]? _names; readonly string? _alias;
            public Key(Type real, Type[] args, string?[]? names, string? alias) { _real = real; _args = args; _names = names; _alias = alias; }
            public bool Equals(Key o)
            {
                if (!ReferenceEquals(_real, o._real) || _args.Length != o._args.Length || _alias != o._alias || (_names == null) != (o._names == null)) return false;
                for (int i = 0; i < _args.Length; i++) if (!ReferenceEquals(_args[i], o._args[i])) return false;
                if (_names != null) { if (_names.Length != o._names!.Length) return false; for (int i = 0; i < _names.Length; i++) if (_names[i] != o._names[i]) return false; }
                return true;
            }
            public override bool Equals(object? o) => o is Key k && Equals(k);
            public override int GetHashCode()
            {
                int h = RuntimeHelpers.GetHashCode(_real);
                foreach (var a in _args) h = h * 31 + RuntimeHelpers.GetHashCode(a);
                if (_names != null) foreach (var n in _names) h = h * 31 + (n?.GetHashCode() ?? 0);
                return _alias == null ? h : h * 31 + _alias.GetHashCode();
            }
        }

        /// <summary>One instance per (runtime type, arguments) (types compare by reference).</summary>
        public static Type Of(Type real, Type[] args, string?[]? names = null, string? alias = null)
        {
            Type? owner = null;
            foreach (var a in args) if (ScriptTypes.IsScript(a)) { owner = a; break; }
            if (owner == null && names == null && alias == null) return real;
            lock (Cache)
            {
                var key = new Key(real, args, names, alias);
                var map = owner == null ? Named : Cache.GetValue(owner, _ => new Dictionary<Key, ScriptGenericType>());
                if (!map.TryGetValue(key, out var t)) map[key] = t = new ScriptGenericType(real, args, names, alias);
                return t;
            }
        }
        public override string Name => Alias ?? (Names != null ? TupleName() : typeImpl.Name.Split('`')[0] + "<" + string.Join(", ", Array.ConvertAll(Args, a => a.Name)) + ">");
        string TupleName()
        {
            var parts = new string[Args.Length];
            for (int i = 0; i < Args.Length; i++) parts[i] = Args[i].Name + (Names![i] is string n ? " " + n : "");
            return "(" + string.Join(", ", parts) + ")";
        }

        /// <summary>t without its names (tuple elements, a delegate type's): (int a, int b) -> (int, int), D -> Func&lt;int, int&gt;.</summary>
        public static Type Untagged(Type t)
        {
            if (!(t is ScriptGenericType sg)) return t;
            var args = Array.ConvertAll(sg.Args, Untagged); // ((int b, int c) d): nested ones too
            for (int i = 0; i < args.Length; i++) if (!ReferenceEquals(args[i], sg.Args[i]) || sg.Tagged) return Of(sg.UnderlyingSystemType, args);
            return t;
        }
        public override string? FullName => Name;
        public override bool Equals(object? o) => ReferenceEquals(this, o);
        public override bool Equals(Type? o) => ReferenceEquals(this, o);
        public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
        public override bool IsAssignableFrom(Type? c) => ReferenceEquals(c, this) || c != null && typeImpl.IsAssignableFrom(ScriptTypes.Erase(c));
        public override Type[] GetGenericArguments() => typeImpl.GetGenericArguments();
        public override bool IsGenericType => typeImpl.IsGenericType;
        public override bool IsConstructedGenericType => typeImpl.IsConstructedGenericType;
        public override Type GetGenericTypeDefinition() => typeImpl.GetGenericTypeDefinition();
        public override string ToString() => Name;
        ScriptArrayType? _array;
        public override Type MakeArrayType() => _array ??= new ScriptArrayType(this, typeImpl.MakeArrayType());
    }
}
#endif
