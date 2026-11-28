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
        internal Delegate?[] Methods = Array.Empty<Delegate?>();
        internal ScriptClassType StaticType = null!;
        // a constructor that only stores parameters / literals into fields: `new T(a, b)` is expanded in place
        // (Param >= 0: the constructor's argument index, else Lit)
        internal List<(ScriptField Field, int Param, object? Lit)>? InlineCtor;

        internal ScriptType(string name) { Name = name; }

        public override string ToString() => Name;

        internal ScriptObject Alloc() => new ScriptObject(this);

        public IEnumerable<string> FieldNames => Fields.Keys;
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

    internal sealed class ScriptField
    {
        public string Name = "";
        public Type Type = null!;      // the static type (may be a script class)
        public Type Runtime = null!;   // the runtime type (script classes erased to ScriptObject)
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
        internal object? R0, R1, R2, R3;
        public readonly ScriptType Type;
        internal readonly RefSlot[]? RX;
        internal readonly byte[]? VX;
        internal long V0, V1, V2, V3;

        public const int InlineRefs = 4, InlineBytes = 32;

        static ScriptObject()
        {
            var o = new ScriptObject();
            if (Unsafe.ByteOffset(ref o.R0, ref o.R3) != (IntPtr)(3 * IntPtr.Size) || Unsafe.ByteOffset(ref o.V0, ref o.V3) != (IntPtr)24)
                throw new PlatformNotSupportedException("ScriptObject: the inline fields are not laid out in order on this runtime");
        }

        ScriptObject() { Type = null!; }

        internal ScriptObject(ScriptType t)
        {
            Type = t;
            if (t.RefCount > 0) RX = new RefSlot[t.RefCount];
            if (t.ValBytes > 0) VX = new byte[t.ValBytes];
        }

        internal ref object? RefAt(ScriptField f) => ref f.Inline ? ref Unsafe.Add(ref R0, f.Offset) : ref RX![f.Offset].V;
        internal ref byte ValAt(ScriptField f) => ref f.Inline ? ref Unsafe.AddByteOffset(ref Unsafe.As<long, byte>(ref V0), (IntPtr)f.Offset) : ref VX![f.Offset];

        public override string ToString() => Type.Name;

        // ---- host API: fields ----

        public T Get<T>(string field)
        {
            var f = Check<T>(field);
            if (f.IsRef) return (T)RefAt(f)!;
            return Unsafe.As<byte, T>(ref ValAt(f));
        }

        public void Set<T>(string field, T value)
        {
            var f = Check<T>(field);
            if (f.IsRef) { RefAt(f) = value; return; }
            if (Unsafe.SizeOf<T>() < 4) Unsafe.As<byte, int>(ref ValAt(f)) = 0; // bool / char live in int slots
            Unsafe.As<byte, T>(ref ValAt(f)) = value;
        }

        ScriptField Check<T>(string field)
        {
            var f = Type.Field(field);
            if (f.Runtime != typeof(T) && !(f.IsRef && !typeof(T).IsValueType && (typeof(T).IsAssignableFrom(f.Runtime) || f.Runtime.IsAssignableFrom(typeof(T)))))
                throw new SlimCsException($"{Type.Name}.{field} は {f.Runtime.Name} です ({typeof(T).Name} で読み書きしました)", -1);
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
        public ScriptClassType(ScriptType c) : base(typeof(ScriptObject)) { Class = c; }
        public override string Name => Class.Name;
        public override string? FullName => Class.Name;
        public override string? Namespace => null;
        public override bool Equals(object? o) => ReferenceEquals(this, o);
        public override bool Equals(Type? o) => ReferenceEquals(this, o);
        public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
        public override bool IsAssignableFrom(Type? c) => ReferenceEquals(this, c);
        public override string ToString() => Class.Name;
        public override Type MakeArrayType() => _array ??= new ScriptArrayType(this);
    }

    /// <summary>`T[]` of a script class T: a ScriptObject[] at run time that remembers T.</summary>
    internal sealed class ScriptArrayType : TypeDelegator
    {
        readonly ScriptClassType _elem;
        public ScriptArrayType(ScriptClassType e) : base(typeof(ScriptObject[])) { _elem = e; }
        public override string Name => _elem.Name + "[]";
        public override string? FullName => Name;
        public override string? Namespace => null;
        public override Type GetElementType() => _elem;
        public override bool Equals(object? o) => ReferenceEquals(this, o);
        public override bool Equals(Type? o) => ReferenceEquals(this, o);
        public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
        public override bool IsAssignableFrom(Type? c) => ReferenceEquals(this, c);
        public override string ToString() => Name;
    }

    internal static class ScriptTypes
    {
        /// <summary>The runtime type of t (script classes and their arrays → ScriptObject / ScriptObject[]).</summary>
        public static Type Erase(Type t) => t is ScriptClassType ? typeof(ScriptObject) : t is ScriptArrayType ? typeof(ScriptObject[]) : t;
    }
}
