using System;
using System.Collections.Generic;

namespace SlimCs
{
    internal abstract class Expr
    {
        public int Pos;
        public Type? Type; // set by the binder
    }

    internal sealed class LitExpr : Expr { public object? Value; }
    internal sealed class NameExpr : Expr { public string Name = ""; public Local? Local; public Member? M; }
    internal sealed class UnaryExpr : Expr { public string Op = ""; public Expr Operand = null!; public bool Postfix; public System.Reflection.MethodInfo? OpMethod; }
    internal sealed class BinaryExpr : Expr { public string Op = ""; public Expr Left = null!, Right = null!; public Type OpType = null!; public System.Reflection.MethodInfo? OpMethod; }
    internal sealed class AssignExpr : Expr { public string Op = ""; public Expr Target = null!; public Expr Value = null!; public BinaryExpr? Compound; }
    internal sealed class MemberExpr : Expr { public Expr Target = null!; public string Name = ""; public Member? M; public List<string>? TypeArgs; }
    internal sealed class CallExpr : Expr { public Expr Callee = null!; public List<Expr> Args = new List<Expr>(); public System.Reflection.MethodBase? Method; public Expr? Receiver; }
    internal sealed class NewExpr : Expr { public string TypeName = ""; public List<Expr> Args = new List<Expr>(); public System.Reflection.ConstructorInfo? Ctor; }
    internal sealed class CondExpr : Expr { public Expr Cond = null!, Then = null!, Else = null!; }
    internal sealed class IndexExpr : Expr
    {
        public Expr Target = null!; public List<Expr> Args = new List<Expr>();
        public Type? Elem;                                  // array element type (null: indexer property)
        public System.Reflection.PropertyInfo? Indexer;
        public int CachedArr = -1, CachedIdx = -1;          // set while compiling a compound assignment / ++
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
        public List<(string Name, string? TypeName, Type? Type, int Pos)> Params = new List<(string, string?, Type?, int)>();
        public Expr? Body; public Stmt? Block;
        public Type? DelegateType;
        public List<Token>? Tokens; public int TokenStart; // for re-parsing (return type inference)
    }
    internal sealed class CastExpr : Expr { public Type To = null!; public Expr Operand = null!; }

    internal abstract class Stmt { public int Pos; }
    internal sealed class BlockStmt : Stmt { public List<Stmt> Body = new List<Stmt>(); }
    internal sealed class ExprStmt : Stmt { public Expr E = null!; }
    internal sealed class UsingStmt : Stmt { public string Namespace = ""; }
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
    internal sealed class ThrowStmt : Stmt { public Expr? Value; }
    internal sealed class BreakStmt : Stmt { }
    internal sealed class ContinueStmt : Stmt { }
    internal sealed class ReturnStmt : Stmt { public Expr? Value; }
    internal sealed class EmptyStmt : Stmt { }

    internal sealed class Local
    {
        public string Name = "";
        public Type Type = null!;
        public int Slot;
        public int Size; // bytes reserved in the value area (0 for ref locals)
    }

    internal enum MemberKind { Type, Namespace, StructField, Const, Field, Property, MethodGroup, ArrayLength }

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
    }
}
