#if !SLIMCS // shared with the runtime: a script compiler uses the host's
using System;
using System.Collections.Generic;

namespace SlimCs
{
    internal abstract class Expr
    {
        public int Pos;
        public Type? Type; // set by the binder
        // (the script enum of an int: LitExpr / CastExpr.Enum, else Compiler.ExprEnums; a field on every node was 8 bytes of
        // each of a big script's few hundred thousand nodes for a name a few of them have)
    }

    internal sealed class LitExpr : Expr { public object? Value; public bool IsDefault; public string? Enum; /* an int of this script enum (`E.A`) */ /* `default` (a target type may make it default(T)) */ }
    internal sealed class NameExpr : Expr { public string Name = ""; public Local? Local; public Member? M; internal MemberExpr? Via; /* a host base's member through the relay (Compiler.RelayName) */ }
    internal sealed class UnaryExpr : Expr { public string Op = ""; public Expr Operand = null!; public bool Postfix; public System.Reflection.MethodInfo? OpMethod; public AssignExpr? Compound; public bool Checked; /* ++ / -- / - in a checked context */ }
    internal sealed class BinaryExpr : Expr { public Expr? Lowered; /* what it means instead: x == T of a pattern naming a type (x is T), o == 0 of an object (o is int && (int)o == 0) */ public CallExpr? ScriptOp; /* a script class's operator: Class.op_Addition(l, r) */ public string Op = ""; public Expr Left = null!, Right = null!; public Type OpType = null!; public System.Reflection.MethodInfo? OpMethod;
        public bool Checked; // + - * in a checked context (bound inside checked(...) / checked { }): Op.ChkAddI32 ...
        public Expr? Lifted; // an operand is a Nullable<T>: the expression that does the same on the values (null when one is null)
    }
    internal sealed class AssignExpr : Expr { public string Op = ""; public Expr Target = null!; public Expr Value = null!; public BinaryExpr? Compound; public CallExpr? ScriptSet; /* x[i] = v of a script indexer: set_Item(x, i, v) */ }
    internal sealed class MemberExpr : Expr { public Expr Target = null!; public string Name = ""; public Member? M; public List<string>? TypeArgs; public bool Decon; /* ItemK of a deconstruction (Parser.Deconstruction): Key / Value of a KeyValuePair */ }
    internal sealed class CallExpr : Expr
    {
        public bool EnumStr; // x.ToString() of a script enum value (Expr.Enum): its member's name (Compiler.EmitEnumName)
        // a virtual call: by the receiver's class (Op.JTypeEq) to each override (Branches), the declared method for the
        // classes known to use it (Known), else Fallback (the method table of a class this compile does not know)
        public List<(ScriptType Class, CallExpr Call)>? Branches; public List<ScriptType>? Known; public CallExpr? Fallback; public HoleExpr? Recv;
        public bool HasThis; /* Args[0] is a method's receiver (not copied) */ public List<Expr>? Before, After; /* out / ref arguments of a script function: the cells (Compiler.ExpandRefArgs) */ public Expr Callee = null!; public List<Expr> Args = new List<Expr>(); public System.Reflection.MethodBase? Method; public Expr? Receiver; public LambdaInfo? Func;
        internal List<Expr>? OrigArgs; internal Expr? OrigCallee; internal bool OrigHasThis; // as parsed, before the binder rewrote Args / Callee (Compiler.Snap: pass 2 binds it again)
    }
    internal sealed class NewExpr : Expr { public string TypeName = ""; public List<Expr> Args = new List<Expr>(); public System.Reflection.ConstructorInfo? Ctor; public System.Reflection.MethodInfo? Factory; /* new string(...): StringCtors (IL2CPP cannot invoke string constructors) */
        // `{ A = 1 }` / `{ 1, 2 }` / `{ ["k"] = v }`: assignments and Add calls on Hole (the new object)
        public List<Expr>? Init; public HoleExpr? Hole;
        public CallExpr? ScriptCtor; // a script class: the call of its constructor function (first argument: the new object)
    }
    /// <summary>A span: Arr (an array or a string) from Off for Len elements (null: to the end). A span variable s is the
    /// locals s`a / s`o / s`n (Parser.SpanVar); where an array is needed the span is copied (Materialize).</summary>
    internal sealed class SpanExpr : Expr
    {
        public Expr Arr = null!, Off = null!; public Expr? Len; internal Expr? _copy; // Materialize's call (Compiler.ResetBinding drops it)
        public Expr Materialize()
        {
            if (_copy != null) return _copy;
            var c = new CallExpr { Pos = Pos, Callee = new MemberExpr { Pos = Pos, Target = new NameExpr { Pos = Pos, Name = "SlimCs.ScriptRanges" }, Name = "Slice" } };
            c.Args.Add(Arr); c.Args.Add(Off);
            c.Args.Add(Len == null ? new LitExpr { Pos = Pos, Value = int.MaxValue, Type = typeof(int) } : new BinaryExpr { Pos = Pos, Op = "+", Left = Off, Right = Len });
            return _copy = c;
        }
    }
    /// <summary>The array index of span element Index: Off + Index after checking Index against Len (Op.SpanIx).</summary>
    /// <summary>Start, after checking that Start (and Len, -1: the rest) lie in N elements (Op.SpanChk): ArgumentOutOfRangeException.</summary>
    /// <summary>A Span&lt;T&gt; / ReadOnlySpan&lt;T&gt; argument of a host method called through an IL2CPP method pointer: its 16 bytes
    /// (SpanArgs.Of) from Src (a span, an array, a string or a ReadOnlyMemory&lt;char&gt;; Compiler.SpanCall).</summary>
    internal sealed class SpanArgExpr : Expr { public Expr Src = null!; public Type SpanType = null!; internal Expr? _call; }
    internal sealed class SpanCheckExpr : Expr { public Expr Start = null!, Len = null!, N = null!; }
    internal sealed class SpanIndexExpr : Expr { public Expr Index = null!, Off = null!, Len = null!; }
    /// <summary>`x ?? throw e` / `c ? a : throw e`: throws (typed as null: it converts to any reference type).</summary>
    internal sealed class ThrowExpr : Expr { public Expr Value = null!; }
    /// <summary>`(a, b)`: a ValueTuple built as zeroed struct + Item stores (no ValueTuple.Create: IL2CPP strips it).</summary>
    internal sealed class TupleExpr : Expr { public List<Expr> Elems = new List<Expr>(); public NewExpr? New; public List<string?>? Names; /* (a: 1, b: 2) */ public Type? Target; /* the tuple type a parameter wants (its elements convert to it) */ public bool IsRest; /* the 8th element of a long tuple (Compiler.BindOfTupleExpr) */ }
    /// <summary>A copy of a script struct value (Op.CloneS); New: a zero value (Op.NewObj) instead.</summary>
    internal sealed class StructCopyExpr : Expr { public Expr? Operand; public ScriptClassType? New; }
    internal sealed class CondExpr : Expr { public Expr Cond = null!, Then = null!, Else = null!; }
    internal sealed class IndexExpr : Expr
    {
        public Expr Target = null!; public List<Expr> Args = new List<Expr>();
        public Type? Elem;                                  // array element type (null: indexer property)
        public System.Reflection.PropertyInfo? Indexer;
        public CallExpr? ScriptGet; // a script class's indexer: this[...] is get_Item(target, args)
        public int CachedArr = -1, CachedIdx = -1;          // set while compiling a compound assignment / ++
        public int Off;                                     // a[i + 3]: the constant part of the index (the element op adds it)
    }
    internal sealed class NewArrayExpr : Expr { public string ElemTypeName = ""; public Type? Elem; public Expr? Size; public List<Expr>? Init; }
    /// <summary>`ref x` / `out x` / `in x` / `out var x` / `out T x` argument.</summary>
    internal sealed class RefArgExpr : Expr
    {
        public string Mod = "";                 // "ref" | "out" | "in"
        public Expr? Operand;                   // the variable (set for declarations once bound)
        public string? DeclName;                // out var x / out T x
        public string? DeclTypeName; public Type? DeclType; public bool DeclVar;
        public bool Finalized;
    }
    /// <summary>`x => e`, `(a, b) => { ... }`, `(int x) => e`. Typed by the delegate parameter it is passed to.</summary>
    internal sealed class LambdaExpr : Expr
    {
        public bool IsAsync; // `async`: its body may await (Compiler.Async)
        public List<(string Name, string? TypeName, Type? Type, int Pos)> Params = new List<(string, string?, Type?, int)>();
        public Expr? Body; public Stmt? Block;
        public Type? DelegateType;
        public List<Token>? Tokens; public int TokenStart; // for re-parsing (return type inference)
        internal ScopedSet? DeclaredSet; // Parser.Again: ClassCtx.Declared as a set re-parses reuse
        public (HashSet<string> Members, HashSet<string> Declared, Dictionary<string, string>? Statics)? ClassCtx; // inside a script class method (re-parsing keeps the this.X rewrite)
        public Dictionary<string, Expr>? Defaults; // parameter default values by name
        public bool ParamsLast; // `params T[] xs` last: calls may pass the elements (Compiler.ExpandParams)
        public int BlockStart = -1, BlockEnd = -1; // `{ ... }` body: its tokens (a fresh copy for inlining: Parser.ReparseBlock)
        public int BodyStart = -1; // `=> expr` body: its first token (a fresh copy of the expression for inlining: Parser.ReparseBody)
    }
    internal sealed class CastExpr : Expr { public string? Enum; /* (E)x */ public Type To = null!; public string? ToName; public Expr Operand = null!; public bool Checked; /* a numeric conversion in a checked context: Op.ChkConv */ }
    /// <summary>`checked(e)` / `unchecked(e)`: e's + - *, -x, ++ / -- and numeric casts throw OverflowException (On) or wrap.</summary>
    internal sealed class CheckedExpr : Expr { public Expr Operand = null!; public bool On; }
    /// <summary>`e is T`, `e is T name`, `e is not T`, `e as T`.</summary>
    internal sealed class IsExpr : Expr
    {
        public Expr Operand = null!; public Type? T; public string? TName;
        public bool As, Not, Var; public string? DeclName; public Local? Decl; // Var: `var x` in a pattern (always true, x: the value)
    }
    /// <summary>`typeof(T)` / `default(T)`.</summary>
    internal sealed class TypeExpr : Expr { public Type? T; public string? TName; public bool Default; }
    /// <summary>`target?.access`: Access is the chain after `?.`, applied to Hole (which reads the evaluated target).</summary>
    internal sealed class NullCondExpr : Expr { public Expr Target = null!; public HoleExpr Hole = null!; public Expr Access = null!; }
    internal sealed class HoleExpr : Expr { public int Slot = -1; }
    /// <summary>
    /// `subject switch { pattern [when guard] => value, ... }`: Hole reads the subject (evaluated once). An arm's Test is an
    /// expression on Hole (null: `_` / `var x`); DeclName (`T x` / `var x`) is another name for Hole's slot while the guard and
    /// the value are evaluated (a reference type, or the subject's own type).
    /// </summary>
    internal sealed class SwitchExpr : Expr
    {
        public Expr Subject = null!; public HoleExpr Hole = null!;
        public List<(Expr? Test, Expr? Guard, Expr Value, string? DeclName, string? DeclTypeName, int Pos)> Arms = new List<(Expr?, Expr?, Expr, string?, string?, int)>();
        internal Local?[]? ArmLocals; // the DeclName aliases (their slot is Hole's, set when the code is emitted)
        internal CastExpr?[]? ArmCasts; // a value-type DeclName: its value unboxed from Hole (into a temp the alias names)
    }

    internal abstract class Stmt { public int Pos; internal object? InPlace; /* Compiler.Info of this statement (a field: a ConditionalWeakTable entry costs a GC handle) */ }
    internal sealed class BlockStmt : Stmt { public List<Stmt> Body = new List<Stmt>(); }
    /// <summary>Statements that belong to the enclosing list (a namespace's body): the parser splices them in.</summary>
    /// <summary>`enum E { ... }`: E is int (the parser turned E.A into constants).</summary>
    /// <summary>Tuple element names of the script ((int x, int y)): x is Item1 on every ValueTuple (Index -1: ambiguous).</summary>
    internal sealed class EnumDeclStmt : Stmt { public string Name = ""; public Dictionary<string, int>? Values; /* its members */ }
    /// <summary>A name for a type: a delegate type (`delegate int D(int x = 1)`: a Func / Action, its defaults), an exception class with no members.</summary>
    internal sealed class TypeAliasStmt : Stmt { public string Name = ""; public string AliasOf = ""; public bool Delegate; public List<Expr?>? Defaults; }
    internal sealed class SpliceStmt : Stmt { public List<Stmt> Body = new List<Stmt>(); }
    internal sealed class ExprStmt : Stmt { public Expr E = null!; public bool IsResult; /* may be the last one a run evaluates: its value is the script's result */ }
    internal sealed class UsingStmt : Stmt { public string Namespace = ""; }
    /// <summary>`using var x = e;`: the parser turns it and the statements after it into a try / finally (Parser.FoldUsings).</summary>
    internal sealed class UsingDeclStmt : Stmt { public DeclStmt Decl = null!; }
    internal sealed class DeclStmt : Stmt { public string? DeclTypeName; public Type? DeclType; public List<(string Name, Expr? Init, int Pos)> Vars = new List<(string, Expr?, int)>(); }
    internal sealed class IfStmt : Stmt { public Expr Cond = null!; public Stmt Then = null!; public Stmt? Else; }
    internal sealed class WhileStmt : Stmt { public Expr Cond = null!; public Stmt Body = null!; public bool DoWhile; }
    internal sealed class ForStmt : Stmt { public List<Stmt> Init = new List<Stmt>(); public Expr? Cond; public List<Expr> Iter = new List<Expr>(); public Stmt Body = null!; }
    internal sealed class ForeachStmt : Stmt { public string? DeclTypeName; public Type? DeclType; public string Name = ""; public Expr Coll = null!; public Stmt Body = null!; }
    internal sealed class TryStmt : Stmt
    {
        public BlockStmt Try = null!;
        public List<(string? TypeName, string? Var, BlockStmt Body, int Pos)> Catches = new List<(string?, string?, BlockStmt, int)>();
        public BlockStmt? Finally;
    }
    /// <summary>
    /// A switch statement's pattern label (`case T x when c:`, `case var x:`, `case > 3:`): Test is on Hole (the switch's value; null:
    /// `var x`), Decl names Hole's slot (a reference type, or the value's own type) for Guard and the section's statements.
    /// </summary>
    /// <summary>`name: value` in a call's arguments: the call puts it at that parameter (Compiler.PlaceNamed).</summary>
    internal sealed class NamedArgExpr : Expr { public string Name = ""; public Expr Value = null!; }
    internal sealed class PatternLabel : Expr
    {
        public HoleExpr Hole = null!; public Expr? Test, Guard; public string? Decl, DeclType;
    }
    internal sealed class SwitchStmt : Stmt
    {
        public Expr Value = null!;
        public List<(List<Expr?> Labels, List<Stmt> Body)> Sections = new List<(List<Expr?>, List<Stmt>)>(); // label null: default
    }
    /// <summary>
    /// `float D(Vector3 p) { ... }` / `void F() => ...;`: a local named D holding the lambda (a Func / Action).
    /// The local and its delegate are made at the start of the enclosing block, so D can be called before this statement.
    /// </summary>
    internal sealed class FuncDeclStmt : Stmt
    {
        internal bool? Inlinable; internal string? NotInlinableWhy; // Compiler.BlockInlinable of this declaration (the same in both passes)
        public bool IsExtension; // `static R M(this T x, ...)`: x.M(...) calls it (Compiler._scriptExt)
        public bool IsVirtual;   // virtual / override / abstract: calls go by the object's class (Compiler.VirtualCall)
        public string Name = ""; public bool IsVoid; public Type? ReturnType; public string? ReturnTypeName;
        public LambdaExpr Lambda = null!;
        public List<(ScriptField, int, object?)>? InlineCtor; // a constructor of only `this.F = parameter / literal;` (SimpleCtor)
        public LambdaInfo? Info; public int Patch; // set when hoisted: Patch is the code index of MkLambda's cache operand
    }
    /// <summary>
    /// `class Name { fields; Name(...) { } methods }`: a script class. Methods (and the constructor, ".ctor", with the field
    /// initializers first) are local functions named "Name.Method" with `this` as the first parameter.
    /// </summary>
    internal sealed class ClassDeclStmt : Stmt
    {
        public string Name = "";
        public bool IsStruct; // a mutable struct (value semantics: Compiler.StructValue)
        public bool IsInterface; // an interface: abstract members only (Parser.Scan), classes list it among their bases
        public bool RelaysDone; // Compiler.SetUpRelays changed it (its relay fields and constructor code are in)
        public string? BaseClass; // a script base class (fields and methods inherited; calls are not virtual)
        public List<(string? TypeName, Type? Type, string Name, int Pos)> Fields = new List<(string?, Type?, string, int)>();
        public List<(string Name, FuncDeclStmt Func)> Methods = new List<(string, FuncDeclStmt)>(); // ".ctor" included
        public List<(string? TypeName, Type? Type, string Name, bool Get, bool Set, int Pos)> Props = new List<(string?, Type?, string, bool, bool, int)>(); // with accessor methods
        public ScriptClassType? Type;
        public List<string> Bases = new List<string>(); // `class X : IDisposable`: host interfaces it implements by name (casts to them keep the class)
    }
    internal sealed class ThrowStmt : Stmt { public Expr? Value; }
    internal sealed class BreakStmt : Stmt { }
    /// <summary>`checked { ... }` / `unchecked { ... }` (CheckedExpr for the statements in Body).</summary>
    internal sealed class CheckedStmt : Stmt { public Stmt Body = null!; public bool On; }
    internal sealed class ContinueStmt : Stmt { }
    internal sealed class ReturnStmt : Stmt { public Expr? Value; }
    internal sealed class EmptyStmt : Stmt { }

    internal sealed class Local
    {
        public bool InCap; // in the captured region (CompilerClosures): a scope's end does not give its slot back
        public string Name = "";
        public Type Type = null!;
        public string? Enum; // declared as a script enum (Expr.Enum)
        public int Slot;
        public int Size; // bytes reserved in the value area (0 for ref locals)
        public LambdaInfo? Func; // a declared function: the local always holds this lambda (it cannot be assigned)
        public bool LamOnly;     // declared with a lambda (`Func<int, int> g = x => ...`): reads other than g(...) let it escape (Compiler._anonLambda)
        public LambdaExpr? Pending; // `var f = x => ...`: the parameter types come from the first call (the compile restarts with them)
        public Global? Global;   // a value of the host (SetGlobal): copied into the slot when a run starts (it cannot be assigned)
        public bool ReadOnly => Func != null || Global != null || Alias;
        public int LamDepth;     // how deep in lambdas it was declared (0: the script itself)
        public bool Alias;       // another name for a slot it does not own (an inlined call's parameter): no space to give back
        public bool Fixed;       // a slot of its own for the whole function (Compiler.Recycle): no space to give back
        public int EnumAdapter = -1; // a foreach enumerator of EnumBegin: the pool index of its adapter (EnumEnd disposes it)
    }

    internal enum MemberKind { Type, Namespace, StructField, Const, Field, Property, MethodGroup, ArrayLength, NullableHasValue, NullableValue, ScriptField, ScriptProperty }

    /// <summary>What a NameExpr / MemberExpr resolved to (when it is not a local).</summary>
    internal sealed class Member
    {
        public MemberKind Kind;
        public Type? StaticType;                   // Type: the type itself
        public string? Namespace;                  // Namespace: dotted prefix
        public int Offset;                         // StructField: byte offset in the struct
        public object? ConstValue;                 // Const: enum member / const field value
        public System.Reflection.FieldInfo? Field;
        public System.Reflection.PropertyInfo? Property;
        public Type? DeclaringType;                // MethodGroup / static access
        public bool IsStatic;
        public List<System.Reflection.MethodInfo>? Extensions; // MethodGroup made of extension methods (receiver = first argument)
        public ScriptField? SField;                // ScriptField: a field of a script class
        public ScriptProp? SProp;                  // ScriptProperty: a property of a script class (get_X / set_X methods)
    }
}
#endif
