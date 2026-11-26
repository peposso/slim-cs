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
    internal sealed class NameExpr : Expr { public string Name = ""; public Local? Local; }
    internal sealed class UnaryExpr : Expr { public string Op = ""; public Expr Operand = null!; public bool Postfix; }
    internal sealed class BinaryExpr : Expr { public string Op = ""; public Expr Left = null!, Right = null!; public Type OpType = null!; }
    internal sealed class AssignExpr : Expr { public string Op = ""; public NameExpr Target = null!; public Expr Value = null!; public BinaryExpr? Compound; }
    internal sealed class CondExpr : Expr { public Expr Cond = null!, Then = null!, Else = null!; }
    internal sealed class CastExpr : Expr { public Type To = null!; public Expr Operand = null!; }

    internal abstract class Stmt { public int Pos; }
    internal sealed class BlockStmt : Stmt { public List<Stmt> Body = new List<Stmt>(); }
    internal sealed class ExprStmt : Stmt { public Expr E = null!; }
    internal sealed class DeclStmt : Stmt { public Type? DeclType; public List<(string Name, Expr? Init, int Pos)> Vars = new List<(string, Expr?, int)>(); }
    internal sealed class IfStmt : Stmt { public Expr Cond = null!; public Stmt Then = null!; public Stmt? Else; }
    internal sealed class WhileStmt : Stmt { public Expr Cond = null!; public Stmt Body = null!; public bool DoWhile; }
    internal sealed class ForStmt : Stmt { public List<Stmt> Init = new List<Stmt>(); public Expr? Cond; public List<Expr> Iter = new List<Expr>(); public Stmt Body = null!; }
    internal sealed class BreakStmt : Stmt { }
    internal sealed class ContinueStmt : Stmt { }
    internal sealed class ReturnStmt : Stmt { public Expr? Value; }
    internal sealed class EmptyStmt : Stmt { }

    internal sealed class Local
    {
        public string Name = "";
        public Type Type = null!;
        public int Slot;
    }
}
