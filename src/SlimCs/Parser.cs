using System;
using System.Collections.Generic;

namespace SlimCs
{
    internal sealed class Parser
    {
        readonly List<Token> _t;
        int _p;

        Parser(List<Token> tokens) { _t = tokens; }

        public static List<Stmt> Parse(string src)
        {
            var p = new Parser(Lexer.Lex(src));
            var list = new List<Stmt>();
            while (p.Cur.Kind != Tk.Eof)
            {
                var s = p.Statement(topLevel: true);
                list.Add(s);
            }
            return list;
        }

        Token Cur => _t[_p];
        Token Peek(int k) => _t[Math.Min(_p + k, _t.Count - 1)];
        Token Next() => _t[_p++];
        bool Is(string text) => (Cur.Kind == Tk.Punct || Cur.Kind == Tk.Keyword) && Cur.Text == text;
        bool Accept(string text) { if (Is(text)) { _p++; return true; } return false; }
        Token Expect(string text)
        {
            if (!Is(text)) throw new SlimCsException($"expected '{text}' but got '{Cur.Text}'", Cur.Pos);
            return Next();
        }

        internal static Type? TypeKeyword(string kw) => kw switch
        {
            "int" => typeof(int),
            "long" => typeof(long),
            "float" => typeof(float),
            "double" => typeof(double),
            "bool" => typeof(bool),
            "char" => typeof(char),
            "string" => typeof(string),
            _ => null,
        };

        // ---- statements ----

        Stmt Statement(bool topLevel = false)
        {
            var tok = Cur;
            int pos = tok.Pos;
            if (tok.Kind == Tk.Punct)
            {
                if (tok.Text == "{")
                {
                    Next();
                    var b = new BlockStmt { Pos = pos };
                    while (!Is("}"))
                    {
                        if (Cur.Kind == Tk.Eof) throw new SlimCsException("expected '}'", Cur.Pos);
                        b.Body.Add(Statement());
                    }
                    Next();
                    return b;
                }
                if (tok.Text == ";") { Next(); return new EmptyStmt { Pos = pos }; }
            }
            if (tok.Kind == Tk.Keyword)
            {
                switch (tok.Text)
                {
                    case "if":
                    {
                        Next(); Expect("(");
                        var c = Expression(); Expect(")");
                        var then = Statement();
                        Stmt? els = Accept("else") ? Statement() : null;
                        return new IfStmt { Pos = pos, Cond = c, Then = then, Else = els };
                    }
                    case "while":
                    {
                        Next(); Expect("(");
                        var c = Expression(); Expect(")");
                        return new WhileStmt { Pos = pos, Cond = c, Body = Statement() };
                    }
                    case "do":
                    {
                        Next();
                        var body = Statement();
                        Expect("while"); Expect("(");
                        var c = Expression(); Expect(")"); Expect(";");
                        return new WhileStmt { Pos = pos, Cond = c, Body = body, DoWhile = true };
                    }
                    case "for":
                    {
                        Next(); Expect("(");
                        var f = new ForStmt { Pos = pos };
                        if (!Is(";"))
                        {
                            if (IsDeclStart()) f.Init.Add(Declaration());
                            else
                                do f.Init.Add(new ExprStmt { Pos = Cur.Pos, E = Expression() }); while (Accept(","));
                        }
                        Expect(";");
                        if (!Is(";")) f.Cond = Expression();
                        Expect(";");
                        if (!Is(")"))
                            do f.Iter.Add(Expression()); while (Accept(","));
                        Expect(")");
                        f.Body = Statement();
                        return f;
                    }
                    case "foreach":
                    {
                        Next(); Expect("(");
                        var fe = new ForeachStmt { Pos = pos };
                        if (Cur.Kind == Tk.Keyword && Cur.Text == "var") Next();
                        else if (Cur.Kind == Tk.Keyword && TypeKeyword(Cur.Text) is Type kt) { Next(); fe.DeclType = ArraySuffix(kt); }
                        else fe.DeclTypeName = GenericName() + ArraySuffixName();
                        var id = Next();
                        if (id.Kind != Tk.Ident) throw new SlimCsException("expected identifier", id.Pos);
                        fe.Name = id.Text;
                        Expect("in");
                        fe.Coll = Expression(); Expect(")");
                        fe.Body = Statement();
                        return fe;
                    }
                    case "try":
                    {
                        Next();
                        var ts = new TryStmt { Pos = pos, Try = Block() };
                        while (Is("catch"))
                        {
                            int cp = Next().Pos;
                            string? tn = null, v = null;
                            if (Accept("("))
                            {
                                tn = GenericName();
                                if (Cur.Kind == Tk.Ident) v = Next().Text;
                                Expect(")");
                            }
                            ts.Catches.Add((tn, v, Block(), cp));
                        }
                        if (Accept("finally")) ts.Finally = Block();
                        if (ts.Catches.Count == 0 && ts.Finally == null) throw new SlimCsException("try needs a catch or a finally", pos);
                        return ts;
                    }
                    case "throw":
                    {
                        Next();
                        Expr? v = Is(";") ? null : Expression();
                        EndStatement(topLevel);
                        return new ThrowStmt { Pos = pos, Value = v };
                    }
                    case "break": Next(); Expect(";"); return new BreakStmt { Pos = pos };
                    case "continue": Next(); Expect(";"); return new ContinueStmt { Pos = pos };
                    case "return":
                    {
                        Next();
                        Expr? v = null;
                        if (!Is(";") && !(topLevel && Cur.Kind == Tk.Eof)) v = Expression();
                        EndStatement(topLevel);
                        return new ReturnStmt { Pos = pos, Value = v };
                    }
                }
            }
            if (topLevel && tok.Kind == Tk.Keyword && tok.Text == "using")
            {
                Next();
                var ns = QualifiedName();
                EndStatement(topLevel);
                return new UsingStmt { Pos = pos, Namespace = ns };
            }
            if (IsDeclStart())
            {
                var d = Declaration();
                EndStatement(topLevel);
                return d;
            }
            var e = Expression();
            EndStatement(topLevel);
            return new ExprStmt { Pos = pos, E = e };
        }

        BlockStmt Block()
        {
            if (!Is("{")) throw new SlimCsException("expected '{'", Cur.Pos);
            return (BlockStmt)Statement();
        }

        // the final top-level statement may omit ';'
        void EndStatement(bool topLevel)
        {
            if (topLevel && Cur.Kind == Tk.Eof) return;
            Expect(";");
        }

        bool IsDeclStart()
        {
            if (Cur.Kind == Tk.Keyword)
                return (Cur.Text == "var" || TypeKeyword(Cur.Text) != null) && Peek(SkipBrackets(1)).Kind == Tk.Ident;
            if (Cur.Kind != Tk.Ident) return false;
            // TypeName(.Ident)*(<args>)?([])* Ident ( '=' | ';' | ',' )
            int k = SkipTypeName(0) - 1;
            if (k < 0 || Peek(k + 1).Kind != Tk.Ident) return false;
            var after = Peek(k + 2);
            return after.Kind == Tk.Eof || (after.Kind == Tk.Punct && (after.Text == "=" || after.Text == ";" || after.Text == ","));
        }

        int SkipBrackets(int k)
        {
            while (Peek(k).Kind == Tk.Punct && Peek(k).Text == "[" && Peek(k + 1).Kind == Tk.Punct && Peek(k + 1).Text == "]") k += 2;
            return k;
        }

        Type ArraySuffix(Type t)
        {
            while (Is("[") && Peek(1).Kind == Tk.Punct && Peek(1).Text == "]") { _p += 2; t = t.MakeArrayType(); }
            return t;
        }

        string ArraySuffixName()
        {
            var s = "";
            while (Is("[") && Peek(1).Kind == Tk.Punct && Peek(1).Text == "]") { _p += 2; s += "[]"; }
            return s;
        }

        /// <summary>Index after `&lt;type, ...&gt;` starting at Peek(k), or -1. Only type-like tokens may appear inside.</summary>
        int SkipTypeArgs(int k)
        {
            if (!IsPunct(k, "<")) return k;
            int depth = 0;
            for (; ; k++)
            {
                var t = Peek(k);
                if (t.Kind == Tk.Punct)
                {
                    if (t.Text == "<") depth++;
                    else if (t.Text == ">") depth--;
                    else if (t.Text == ">>") depth -= 2;
                    else if (t.Text != "," && t.Text != "." && t.Text != "[" && t.Text != "]") return -1;
                    if (depth == 0) return k + 1;
                    if (depth < 0) return -1;
                }
                else if (t.Kind != Tk.Ident && !(t.Kind == Tk.Keyword && TypeKeyword(t.Text) != null)) return -1;
            }
        }

        /// <summary>Index after a type name (Ident(.Ident)*&lt;args&gt;?([])*) starting at Peek(k), or -1.</summary>
        int SkipTypeName(int k)
        {
            if (Peek(k).Kind == Tk.Keyword) return TypeKeyword(Peek(k).Text) != null ? SkipBrackets(k + 1) : -1;
            if (Peek(k).Kind != Tk.Ident) return -1;
            while (IsPunct(k + 1, ".") && Peek(k + 2).Kind == Tk.Ident) k += 2;
            k = SkipTypeArgs(k + 1);
            return k < 0 ? -1 : SkipBrackets(k);
        }

        /// <summary>`Name.Name&lt;T, U&gt;` as a string the compiler resolves (no array suffix).</summary>
        string GenericName()
        {
            var name = QualifiedName();
            if (!Is("<")) return name;
            Next();
            var args = new List<string>();
            do args.Add(TypeArg()); while (Accept(","));
            CloseTypeArgs();
            return name + "<" + string.Join(",", args) + ">";
        }

        /// <summary>Consumes '&gt;'; a '&gt;&gt;' (List&lt;List&lt;int&gt;&gt;) is split into two tokens in place.</summary>
        void CloseTypeArgs()
        {
            if (Is(">>"))
            {
                int pos = Cur.Pos;
                _t[_p] = new Token(Tk.Punct, ">", null, pos + 1);
                _t.Insert(_p, new Token(Tk.Punct, ">", null, pos));
            }
            Expect(">");
        }

        /// <summary>A fresh copy of a lambda's AST (the binder annotates trees, so inference binds a copy).</summary>
        internal static LambdaExpr Reparse(LambdaExpr lam) => (LambdaExpr)new Parser(lam.Tokens!) { _p = lam.TokenStart }.Lambda();

        string TypeArg()
        {
            if (Cur.Kind == Tk.Keyword && TypeKeyword(Cur.Text) != null) return Next().Text + ArraySuffixName();
            return GenericName() + ArraySuffixName();
        }

        string QualifiedName()
        {
            var t = Next();
            if (t.Kind != Tk.Ident) throw new SlimCsException("expected a name", t.Pos);
            var name = t.Text;
            while (Is(".") && Peek(1).Kind == Tk.Ident) { Next(); name += "." + Next().Text; }
            return name;
        }

        DeclStmt Declaration()
        {
            int pos = Cur.Pos;
            DeclStmt d;
            if (Cur.Kind == Tk.Keyword)
            {
                var kw = Next();
                d = new DeclStmt { Pos = kw.Pos, DeclType = kw.Text == "var" ? null : ArraySuffix(TypeKeyword(kw.Text)!) };
            }
            else d = new DeclStmt { Pos = pos, DeclTypeName = GenericName() + ArraySuffixName() };
            do
            {
                var name = Next();
                if (name.Kind != Tk.Ident) throw new SlimCsException("expected identifier", name.Pos);
                Expr? init = Accept("=") ? Expression() : null;
                d.Vars.Add((name.Text, init, name.Pos));
            } while (Accept(","));
            return d;
        }

        // ---- expressions ----

        Expr Expression() => Assignment();

        static readonly HashSet<string> AssignOps = new HashSet<string> { "=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<=", ">>=" };

        Expr Assignment()
        {
            if (IsLambdaStart()) return Lambda();
            var left = Conditional();
            if (Cur.Kind == Tk.Punct && AssignOps.Contains(Cur.Text))
            {
                var op = Next();
                if (!(left is NameExpr || left is MemberExpr || left is IndexExpr)) throw new SlimCsException("left side of assignment must be a variable, field or property", op.Pos);
                var value = Assignment();
                return new AssignExpr { Pos = op.Pos, Op = op.Text, Target = left, Value = value };
            }
            return left;
        }

        bool IsPunct(int k, string t) => Peek(k).Kind == Tk.Punct && Peek(k).Text == t;

        /// <summary>`x =>` or `( ... ) =>` where the parentheses hold nothing, names, or typed names.</summary>
        bool IsLambdaStart()
        {
            if (Cur.Kind == Tk.Ident && IsPunct(1, "=>")) return true;
            if (!Is("(")) return false;
            int k = 1, depth = 1;
            while (depth > 0)
            {
                var t = Peek(k);
                if (t.Kind == Tk.Eof) return false;
                if (t.Kind == Tk.Punct)
                {
                    if (t.Text == "(") depth++;
                    else if (t.Text == ")") depth--;
                    else if (t.Text != "," && t.Text != "." && t.Text != "[" && t.Text != "]" && t.Text != "<" && t.Text != ">" && t.Text != ">>") return false;
                }
                else if (t.Kind != Tk.Ident && !(t.Kind == Tk.Keyword && TypeKeyword(t.Text) != null)) return false;
                k++;
            }
            return IsPunct(k, "=>");
        }

        Expr Lambda()
        {
            var lam = new LambdaExpr { Pos = Cur.Pos, Tokens = _t, TokenStart = _p };
            if (Cur.Kind == Tk.Ident) { var n = Next(); lam.Params.Add((n.Text, null, null, n.Pos)); }
            else
            {
                Expect("(");
                if (!Is(")"))
                    do
                    {
                        if (Cur.Kind == Tk.Ident && (IsPunct(1, ",") || IsPunct(1, ")"))) { var n = Next(); lam.Params.Add((n.Text, null, null, n.Pos)); continue; }
                        Type? kt = null; string? tn = null;
                        if (Cur.Kind == Tk.Keyword) kt = ArraySuffix(TypeKeyword(Next().Text)!);
                        else tn = GenericName() + ArraySuffixName();
                        var id = Next();
                        if (id.Kind != Tk.Ident) throw new SlimCsException("expected a parameter name", id.Pos);
                        lam.Params.Add((id.Text, tn, kt, id.Pos));
                    } while (Accept(","));
                Expect(")");
            }
            Expect("=>");
            if (Is("{")) lam.Block = Statement();
            else lam.Body = Expression();
            return lam;
        }

        Expr Conditional()
        {
            var c = Binary(0);
            if (Is("?"))
            {
                int pos = Next().Pos;
                var a = Assignment();
                Expect(":");
                var b = Assignment();
                return new CondExpr { Pos = pos, Cond = c, Then = a, Else = b };
            }
            return c;
        }

        static int Prec(string op) => op switch
        {
            "||" => 1,
            "&&" => 2,
            "|" => 3,
            "^" => 4,
            "&" => 5,
            "==" or "!=" => 6,
            "<" or ">" or "<=" or ">=" => 7,
            "<<" or ">>" => 8,
            "+" or "-" => 9,
            "*" or "/" or "%" => 10,
            _ => -1,
        };

        Expr Binary(int minPrec)
        {
            var left = Unary();
            while (Cur.Kind == Tk.Punct)
            {
                int p = Prec(Cur.Text);
                if (p < 0 || p <= minPrec) break;
                var op = Next();
                var right = Binary(p);
                left = new BinaryExpr { Pos = op.Pos, Op = op.Text, Left = left, Right = right };
            }
            return left;
        }

        Expr Unary()
        {
            var tok = Cur;
            if (tok.Kind == Tk.Punct)
            {
                switch (tok.Text)
                {
                    case "-":
                    {
                        Next();
                        var operand = Unary();
                        // fold negative literals (also makes -2147483648 an int)
                        if (operand is LitExpr lit)
                        {
                            switch (lit.Value)
                            {
                                case int i: lit.Value = -i; lit.Pos = tok.Pos; return lit;
                                case long l when l == 2147483648L: lit.Value = int.MinValue; lit.Type = typeof(int); lit.Pos = tok.Pos; return lit;
                                case long l: lit.Value = -l; lit.Pos = tok.Pos; return lit;
                                case float f: lit.Value = -f; lit.Pos = tok.Pos; return lit;
                                case double d: lit.Value = -d; lit.Pos = tok.Pos; return lit;
                            }
                        }
                        return new UnaryExpr { Pos = tok.Pos, Op = "-", Operand = operand };
                    }
                    case "+":
                    case "!":
                    case "~":
                    case "++":
                    case "--":
                        Next();
                        return new UnaryExpr { Pos = tok.Pos, Op = tok.Text, Operand = Unary() };
                    case "(":
                        // cast: '(' type-keyword ')'
                        if (Peek(1).Kind == Tk.Keyword && TypeKeyword(Peek(1).Text) is Type ct && Peek(2).Kind == Tk.Punct && Peek(2).Text == ")")
                        {
                            _p += 3;
                            return new CastExpr { Pos = tok.Pos, To = ct, Operand = Unary() };
                        }
                        break;
                }
            }
            return Postfix(Primary());
        }

        Expr Postfix(Expr e)
        {
            while (Cur.Kind == Tk.Punct)
            {
                if (Cur.Text == "++" || Cur.Text == "--")
                {
                    var op = Next();
                    e = new UnaryExpr { Pos = op.Pos, Op = op.Text, Operand = e, Postfix = true };
                }
                else if (Cur.Text == ".")
                {
                    var dot = Next();
                    var name = Next();
                    if (name.Kind != Tk.Ident) throw new SlimCsException("expected a member name", name.Pos);
                    var me = new MemberExpr { Pos = dot.Pos, Target = e, Name = name.Text };
                    // generic method call: Name<T, ...>(  (only when the type list closes and a call follows)
                    if (Is("<") && SkipTypeArgs(0) is int k && k > 0 && IsPunct(k, "("))
                    {
                        Next();
                        me.TypeArgs = new List<string>();
                        do me.TypeArgs.Add(TypeArg()); while (Accept(","));
                        CloseTypeArgs();
                    }
                    e = me;
                }
                else if (Cur.Text == "[")
                {
                    var ix = new IndexExpr { Pos = Next().Pos, Target = e };
                    do ix.Args.Add(Expression()); while (Accept(","));
                    Expect("]");
                    e = ix;
                }
                else if (Cur.Text == "(")
                {
                    var call = new CallExpr { Pos = Cur.Pos, Callee = e };
                    Arguments(call.Args);
                    e = call;
                }
                else break;
            }
            return e;
        }

        void Arguments(List<Expr> args)
        {
            Expect("(");
            if (!Is(")"))
                do args.Add(Argument()); while (Accept(","));
            Expect(")");
        }

        Expr Argument()
        {
            if (!(Cur.Kind == Tk.Keyword && (Cur.Text == "ref" || Cur.Text == "out" || Cur.Text == "in"))) return Expression();
            var mod = Next();
            var ra = new RefArgExpr { Pos = mod.Pos, Mod = mod.Text };
            if (mod.Text == "out" && IsOutDecl())
            {
                if (Cur.Kind == Tk.Keyword && Cur.Text == "var") { Next(); ra.DeclVar = true; }
                else if (Cur.Kind == Tk.Keyword) ra.DeclType = ArraySuffix(TypeKeyword(Next().Text)!);
                else ra.DeclTypeName = GenericName() + ArraySuffixName();
                ra.DeclName = Next().Text;
                return ra;
            }
            ra.Operand = Unary();
            return ra;
        }

        /// <summary>`out` followed by a declaration: Type Ident (',' | ')').</summary>
        bool IsOutDecl()
        {
            int k;
            if (Cur.Kind == Tk.Keyword) { if (Cur.Text != "var" && TypeKeyword(Cur.Text) == null) return false; k = SkipBrackets(1); }
            else if (Cur.Kind == Tk.Ident)
            {
                k = SkipTypeName(0);
                if (k < 0) return false;
            }
            else return false;
            if (Peek(k).Kind != Tk.Ident) return false;
            var after = Peek(k + 1);
            return after.Kind == Tk.Punct && (after.Text == "," || after.Text == ")");
        }

        Expr Primary()
        {
            var tok = Next();
            switch (tok.Kind)
            {
                case Tk.Literal:
                    return new LitExpr { Pos = tok.Pos, Value = tok.Value, Type = tok.Value?.GetType() ?? typeof(NullType) };
                case Tk.Ident:
                    return new NameExpr { Pos = tok.Pos, Name = tok.Text };
                case Tk.Keyword when tok.Text == "new":
                {
                    string tn = Cur.Kind == Tk.Keyword && TypeKeyword(Cur.Text) != null ? Next().Text : GenericName();
                    if (Is("["))
                    {
                        Next();
                        var na = new NewArrayExpr { Pos = tok.Pos };
                        if (!Is("]")) na.Size = Expression();
                        Expect("]");
                        na.ElemTypeName = tn + ArraySuffixName();
                        if (Accept("{"))
                        {
                            na.Init = new List<Expr>();
                            while (!Is("}"))
                            {
                                na.Init.Add(Expression());
                                if (!Accept(",")) break;
                            }
                            Expect("}");
                        }
                        else if (na.Size == null) throw new SlimCsException("array creation needs a size or an initializer", tok.Pos);
                        return na;
                    }
                    var n = new NewExpr { Pos = tok.Pos, TypeName = tn };
                    Arguments(n.Args);
                    return n;
                }
                case Tk.Keyword when TypeKeyword(tok.Text) != null && Is("."):
                    // int.MaxValue, float.Parse(...)
                    return new NameExpr { Pos = tok.Pos, Name = TypeKeyword(tok.Text)!.FullName! };
                case Tk.Punct when tok.Text == "(":
                {
                    var e = Expression();
                    Expect(")");
                    return e;
                }
            }
            throw new SlimCsException($"unexpected '{tok.Text}'", tok.Pos);
        }
    }

    /// <summary>Type of the <c>null</c> literal.</summary>
    internal sealed class NullType { }
}
