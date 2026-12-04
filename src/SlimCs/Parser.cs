using System;
using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// The names of a scope and the scopes around it: Mark / Restore take back the names added since the mark
    /// (leaving a block no longer copies the whole set at its start).
    /// </summary>
    internal sealed class ScopedSet : HashSet<string>
    {
        readonly List<string> _log = new List<string>();
        public ScopedSet() { }
        public ScopedSet(IEnumerable<string> names) : base(names) { }
        public new bool Add(string name) { if (!base.Add(name)) return false; _log.Add(name); return true; }
        public int Mark => _log.Count;
        public void Restore(int mark)
        {
            for (int i = _log.Count - 1; i >= mark; i--) Remove(_log[i]);
            _log.RemoveRange(mark, _log.Count - mark);
        }
    }

    internal sealed class Parser
    {
        readonly List<Token> _t;
        int _p;
        // _t's own array and count, read directly: the parser reads a token several times per token, and List's indexer is a
        // call on Mono (the Editor) and IL2CPP (the Editor's Deep Profile: 10M calls of List.get_Item in 4 compiles of Stb).
        // Changed only by CloseTypeArgs (Tokens: refreshed there); no other parser works on the same list meanwhile.
        Token[] _a = null!; int _n;

        Parser(List<Token> tokens) { _t = tokens; Tokens(); }

#if !SLIMCS
        static readonly int ItemsAt = Compiler.ListLayout(typeof(List<Token>)).Items;
        void Tokens()
        {
            _n = _t.Count;
            _a = ItemsAt >= 0 ? System.Runtime.CompilerServices.Unsafe.As<byte, Token[]>(ref System.Runtime.CompilerServices.Unsafe.Add(ref Boxes.Payload(_t), ItemsAt)) : _t.ToArray();
        }
#else
        void Tokens() { _n = _t.Count; _a = _t.ToArray(); }
#endif

        public static List<Stmt> Parse(string src, int maxNesting = 64) => Parse(src, null, null, maxNesting);

        /// <summary>globals / used: the names of `globals` that appear in the source are added to `used`.</summary>
        public static List<Stmt> Parse(string src, Dictionary<string, Global>? globals, List<string>? used, int maxNesting = 64)
            => Parse(Prepare(src, globals, used), maxNesting);

        /// <summary>Tokens of a source after the passes that do not depend on the parse (generic `>` split, class scan).</summary>
        internal sealed class Prepared { public List<Token> Tokens = null!; public ScanInfo Scan = null!; }

        /// <summary>Lex + Expand + Scan once; <see cref="Parse(Prepared, int)"/> can then run any number of times (the compiler parses twice).</summary>
        public static Prepared Prepare(string src, Dictionary<string, Global>? globals = null, List<string>? used = null)
            => Prepare(Lexer.Lex(src), globals, used);

        /// <summary>The same from the tokens of the sources (ScriptBuilder; the list is changed in place).</summary>
        public static Prepared Prepare(List<Token> tokens, Dictionary<string, Global>? globals, List<string>? used)
        {
            if (globals != null && globals.Count > 0)
                foreach (var t in tokens)
                    if (t.Kind == Tk.Ident && globals.ContainsKey(t.Text) && !used!.Contains(t.Text)) used.Add(t.Text);
            ParserPartial.Merge(tokens);
            ParserQuery.Expand(tokens);
            ParserGenerics.Expand(tokens);
            return new Prepared { Tokens = tokens, Scan = Scan(tokens) };
        }

        /// <summary>
        /// Parses pre's token list in place: the only change the parser makes to it is splitting a `>>` that closes type
        /// arguments into `>` `>` (CloseTypeArgs), and a later parse of the same list (a compile starting over after a
        /// LambdaHint, SLIMCS_VERIFY_REUSE) reaches the same place in the same context and reads the two `>` the same way.
        /// (A copy per parse was 800 KB of the Stb compile.)
        /// </summary>
        public static List<Stmt> Parse(Prepared pre, int maxNesting = 64)
        {
            var tokens = pre.Tokens;
            Scans.AddOrUpdate(tokens, pre.Scan); // lambdas re-parsed later (Reparse) look the scan up by their token list
            var p = new Parser(tokens) { _maxNesting = maxNesting, _scan = pre.Scan };
            var list = new List<Stmt>();
            while (p.Cur.Kind != Tk.Eof)
            {
                var s = p.Statement(topLevel: true);
                p.AddTop(list, s);
            }
            if (p._staticDecls.Count > 0)
            {
                int at = 0;
                while (at < list.Count && list[at] is UsingStmt) at++;
                list.InsertRange(at, p._staticDecls); // (the names, for code above the class)
                at += p._staticDecls.Count;
                list.InsertRange(at, OrderStaticInits(p._staticInits)); // (the values: before the script's statements, which may use them)
            }
            else if (p._staticInits.Count > 0)
            {
                int at = 0;
                while (at < list.Count && list[at] is UsingStmt) at++;
                list.InsertRange(at, OrderStaticInits(p._staticInits));
            }
            FoldUsings(list);
            return list;
        }

        /// <summary>Script class names and enums of a source (found before parsing: a class may be used above its declaration).</summary>
        internal sealed class ScanInfo
        {
            public HashSet<string> Classes = new HashSet<string>();
            public HashSet<string> Structs = new HashSet<string>(); // mutable structs (`struct S`, rewritten to class)
            public Dictionary<string, string> Base = new Dictionary<string, string>(); // class -> its first base type name
            // per class: its member names (instance / static), read off the tokens (a derived class sees its base's)
            public Dictionary<string, (HashSet<string> Inst, HashSet<string> Static)> Members = new Dictionary<string, (HashSet<string>, HashSet<string>)>();
            public HashSet<string> StaticGetters = new HashSet<string>(); // "Class.Name" of static properties with a getter body (uses call Class.get_Name)
            public HashSet<string> Interfaces = new HashSet<string>(); // interfaces (rewritten to classes of abstract members)
            public HashSet<string> Namespaces = new HashSet<string>(); // every part of a declared namespace (N.Json is Json)
            public Dictionary<string, Dictionary<string, int>> Enums = new Dictionary<string, Dictionary<string, int>>();
        }
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<Token>, ScanInfo> Scans = new System.Runtime.CompilerServices.ConditionalWeakTable<List<Token>, ScanInfo>();
        ScanInfo? _scan;
        ScanInfo ScanOf => _scan ??= Scans.TryGetValue(_t, out var s) ? s : new ScanInfo();

        /// <summary>The member names of the class declared at t[i] ("class"): names before ( = ; , { =&gt; at its top level.</summary>
        static void ScanMembers(List<Token> t, int i, ScanInfo s)
        {
            int open = i + 2;
            while (open < t.Count && t[open].Text != "{") open++;
            var inst = new HashSet<string>(); var stat = new HashSet<string>();
            s.Members[t[i + 1].Text] = (inst, stat);
            int depth = 0, paren = 0;
            bool isStatic = false;
            for (int k = open; k < t.Count; k++)
            {
                var x = t[k];
                if (x.Kind == Tk.Punct)
                {
                    if (x.Text == "{") { depth++; if (depth > 1 && paren == 0) isStatic = isStatic; continue; }
                    if (x.Text == "}") { if (--depth == 0) return; if (depth == 1) isStatic = false; continue; }
                    if (x.Text == "(" || x.Text == "[") { paren++; continue; }
                    if (x.Text == ")" || x.Text == "]") { paren--; continue; }
                    if (x.Text == ";" && depth == 1 && paren == 0) isStatic = false;
                    continue;
                }
                if (depth != 1 || paren != 0) continue;
                if (x.Kind == Tk.Ident && (x.Text == "static" || x.Text == "const")) { isStatic = true; continue; }
                if (x.Kind != Tk.Ident || k + 1 >= t.Count) continue;
                var nx = t[k + 1];
                if (!(nx.Kind == Tk.Punct && (nx.Text == "(" || nx.Text == "=" || nx.Text == ";" || nx.Text == "," || nx.Text == "{" || nx.Text == "=>"))) continue;
                var pv = t[k - 1];
                bool typeBefore = pv.Kind == Tk.Keyword || pv.Kind == Tk.Ident && pv.Text != "class" && pv.Text != "struct" && pv.Text != "enum" && pv.Text != "new" && pv.Text != "return"
                    || pv.Kind == Tk.Punct && (pv.Text == ">" || pv.Text == "]" || pv.Text == "?" || pv.Text == ",");
                if (!typeBefore || x.Text == t[i + 1].Text) continue; // (a constructor)
                (isStatic ? stat : inst).Add(x.Text);
                if (isStatic && (nx.Text == "=>" || nx.Text == "{" && GetterBody(t, k + 1))) s.StaticGetters.Add(t[i + 1].Text + "." + x.Text);
            }
        }

        /// <summary>Whether the accessor list opening at t[open] ("{") has `get {` or `get =>`.</summary>
        static bool GetterBody(List<Token> t, int open)
        {
            int depth = 0;
            for (int k = open; k + 1 < t.Count; k++)
            {
                if (t[k].Text == "{" && t[k].Kind == Tk.Punct) depth++;
                else if (t[k].Text == "}" && t[k].Kind == Tk.Punct) { if (--depth == 0) return false; }
                else if (depth == 1 && t[k].Text == "get" && (t[k + 1].Text == "{" || t[k + 1].Text == "=>")) return true;
            }
            return false;
        }

        internal static string? OperatorName(string op, int args) => (op, args) switch
        {
            ("+", 2) => "op_Addition", ("-", 2) => "op_Subtraction", ("*", 2) => "op_Multiply", ("/", 2) => "op_Division", ("%", 2) => "op_Modulus",
            ("&", 2) => "op_BitwiseAnd", ("|", 2) => "op_BitwiseOr", ("^", 2) => "op_ExclusiveOr", ("<<", 2) => "op_LeftShift", (">>", 2) => "op_RightShift",
            ("==", 2) => "op_Equality", ("!=", 2) => "op_Inequality", ("<", 2) => "op_LessThan", (">", 2) => "op_GreaterThan", ("<=", 2) => "op_LessThanOrEqual", (">=", 2) => "op_GreaterThanOrEqual",
            ("-", 1) => "op_UnaryNegation", ("+", 1) => "op_UnaryPlus", ("!", 1) => "op_LogicalNot", ("~", 1) => "op_OnesComplement", ("++", 1) => "op_Increment", ("--", 1) => "op_Decrement",
            _ => null,
        };

        /// <summary>
        /// `R I.M(...)` / `R I&lt;T&gt;.M(...)` in a class body: the method M (no qualifier). When the class has another M
        /// (`IEnumerator IEnumerable.GetEnumerator()` beside the generic one) the explicit one is dropped: scripts call the other.
        /// </summary>
        static void ExplicitImpls(List<Token> t)
        {
            for (int i = 0; i + 1 < t.Count; i++)
            {
                if (!(t[i].Kind == Tk.Ident && t[i].Text == "class" && t[i + 1].Kind == Tk.Ident)) continue;
                int open = i + 2;
                while (open < t.Count && !(t[open].Kind == Tk.Punct && (t[open].Text == "{" || t[open].Text == ";"))) open++;
                if (open >= t.Count || t[open].Text != "{") continue;
                var names = new Dictionary<string, int>();
                var found = new List<(int Start, int Dot, int Name)>(); // qualifier start, the dot, the method name
                int depth = 0, end = open;
                for (int k = open; k < t.Count; k++)
                {
                    var x = t[k];
                    if (x.Kind == Tk.Punct && (x.Text == "{" || x.Text == "(" || x.Text == "[")) { depth++; continue; }
                    if (x.Kind == Tk.Punct && (x.Text == "}" || x.Text == ")" || x.Text == "]")) { if (--depth == 0) { end = k; break; } continue; }
                    if (depth != 1 || x.Kind != Tk.Ident) continue;
                    if (k + 1 < t.Count && t[k + 1].Kind == Tk.Punct && t[k + 1].Text == "(" && k > 0 && t[k - 1].Text != ".")
                        names[x.Text] = names.TryGetValue(x.Text, out var c) ? c + 1 : 1;
                    // the qualifier: I [<...>] . Name (   after a type (an identifier, `>`, `]`, `?`)
                    if (x.Text.Length < 2 || x.Text[0] != 'I' || !char.IsUpper(x.Text[1])) continue;
                    int qs = k; // Contracts.IFoo.M: the qualifier starts at Contracts
                    while (qs >= 2 && t[qs - 1].Text == "." && t[qs - 2].Kind == Tk.Ident) qs -= 2;
                    var prev = t[qs - 1];
                    if (!(prev.Kind == Tk.Ident || prev.Kind == Tk.Keyword || prev.Text == ">" || prev.Text == "]" || prev.Text == "?")) continue;
                    int q = k + 1;
                    if (q < t.Count && t[q].Text == "<") { int d = 0; for (; q < t.Count; q++) { if (t[q].Text == "<") d++; else if (t[q].Text == ">" && --d == 0) break; else if (t[q].Text == ">>") { d -= 2; if (d <= 0) break; } } q++; }
                    if (q + 2 < t.Count && t[q].Text == "." && t[q + 1].Kind == Tk.Ident && t[q + 2].Text == "(") found.Add((qs, q, q + 1));
                }
                for (int f = found.Count - 1; f >= 0; f--)
                {
                    var (start, dot, name) = found[f];
                    if (names.TryGetValue(t[name].Text, out var n) && n > 0)
                    {
                        // drop the whole member: from its return type (after the previous member) to its body's end
                        int from = start - 1;
                        while (from > open && !(t[from - 1].Kind == Tk.Punct && (t[from - 1].Text == "}" || t[from - 1].Text == ";" || t[from - 1].Text == "{" || t[from - 1].Text == "]"))) from--;
                        int to = name + 1, d = 0;
                        for (; to < t.Count; to++) { if (t[to].Text == "(") d++; else if (t[to].Text == ")" && --d == 0) break; }
                        to++;
                        if (to < t.Count && t[to].Text == "{") { d = 0; for (; to < t.Count; to++) { if (t[to].Text == "{") d++; else if (t[to].Text == "}" && --d == 0) break; } }
                        else while (to < t.Count && t[to].Text != ";") to++;
                        t.RemoveRange(from, to - from + 1);
                    }
                    else t.RemoveRange(start, dot - start + 1);
                }
            }
        }

        /// <summary>
        /// Nested classes are top-level ones. When two share a name (Floor0.Data, Floor1.Data), each nested one is renamed Outer+Name:
        /// inside its outer class Name is it, outside Outer.Name is.
        /// </summary>
        static void NestedNames(List<Token> t)
        {
            var decls = new List<(int At, int Open, int Close, int Parent)>(); // the name token, the body's braces, the enclosing class (-1)
            var stack = new List<int>(); // (class decl index, depth of its body)
            var bodyDepth = new List<int>();
            int depth = 0;
            for (int i = 0; i < t.Count; i++)
            {
                var x = t[i];
                if (x.Kind == Tk.Ident && (x.Text == "class" || x.Text == "enum") && i + 1 < t.Count && t[i + 1].Kind == Tk.Ident && !(i > 0 && t[i - 1].Text == "."))
                {
                    int open = i + 2;
                    while (open < t.Count && !(t[open].Kind == Tk.Punct && (t[open].Text == "{" || t[open].Text == ";"))) open++;
                    if (open < t.Count && t[open].Text == "{") decls.Add((i + 1, open, -1, stack.Count > 0 ? stack[stack.Count - 1] : -1));
                    continue;
                }
                if (x.Kind != Tk.Punct) continue;
                if (x.Text == "{")
                {
                    depth++;
                    if (decls.Count > 0 && decls[decls.Count - 1].Open == i) { stack.Add(decls.Count - 1); bodyDepth.Add(depth); }
                }
                else if (x.Text == "}")
                {
                    if (bodyDepth.Count > 0 && bodyDepth[bodyDepth.Count - 1] == depth)
                    {
                        int d = stack[stack.Count - 1];
                        decls[d] = (decls[d].At, decls[d].Open, i, decls[d].Parent);
                        stack.RemoveAt(stack.Count - 1); bodyDepth.RemoveAt(bodyDepth.Count - 1);
                    }
                    depth--;
                }
            }
            var count = new Dictionary<string, int>();
            foreach (var d in decls) count[t[d.At].Text] = count.TryGetValue(t[d.At].Text, out var c) ? c + 1 : 1;
            var renames = new List<(int From, int To, string Name, string Outer, string New)>();
            foreach (var d in decls)
            {
                if (d.Parent < 0) continue;
                var par = decls[d.Parent];
                string name = t[d.At].Text, outer = t[par.At].Text;
                renames.Add((par.Open, par.Close, name, outer, count[name] < 2 ? name : outer + "+" + name)); // (a unique name stays: only Outer.Name changes)
            }
            if (renames.Count == 0) return;
            // inside the outer class: Name (not after a dot); anywhere: Outer.Name
            var rn = new Dictionary<int, Token>(); // (sparse: an array of every token was 4% of the self-compile's allocations)
            foreach (var (from, to, name, _, nw) in renames)
                if (nw != name)
                for (int k = from; k <= to && k < t.Count; k++)
                    if (t[k].Kind == Tk.Ident && t[k].Text == name && !(k > 0 && t[k - 1].Text == ".")) rn[k] = new Token(Tk.Ident, nw, null, t[k].Pos);
            foreach (var kv in rn) t[kv.Key] = kv.Value;
            foreach (var (_, _, name, outer, nw) in renames)
                for (int k = 0; k + 2 < t.Count; k++)
                    if (t[k].Kind == Tk.Ident && t[k].Text == outer && t[k + 1].Text == "." && t[k + 2].Kind == Tk.Ident && t[k + 2].Text == name)
                    { t[k] = new Token(Tk.Ident, nw, null, t[k].Pos); t.RemoveRange(k + 1, 2); }
        }

        /// <summary>`interface I { ... }` → a class whose members are abstract (the interfaces' names).</summary>
        static HashSet<string> Interfaces(List<Token> t)
        {
            // `readonly struct S` is a struct like any other (unmanaged fields: held as its bytes, Compiler.DeclareValueStructs)
            // `interface I { R M(...); T P { get; } T this[..] { get; } }`: a class whose members are all abstract (their bodies
            // throw; calls go by the object's class: Compiler.VirtualCall). A class lists it among its bases (ScriptType.Interfaces).
            // Events in an interface are dropped (scripts do not raise or subscribe to them through it).
            var interfaces = new HashSet<string>();
            for (int i = 0; i + 2 < t.Count; i++)
            {
                if (!(t[i].Kind == Tk.Ident && t[i].Text == "interface" && t[i + 1].Kind == Tk.Ident)) continue;
                t[i] = new Token(Tk.Ident, "class", null, t[i].Pos);
                interfaces.Add(t[i + 1].Text);
                int k = i + 2;
                bool disposable = false;
                while (k < t.Count && t[k].Text != "{") { if (t[k].Text == "IDisposable") disposable = true; k++; }
                if (disposable && k < t.Count)
                {
                    // `interface I : IDisposable`: I.Dispose() is called on its objects (each class implements it)
                    var d = Lexer.Lex("void Dispose();");
                    d.RemoveAt(d.Count - 1);
                    for (int b = 0; b < d.Count; b++) d[b] = new Token(d[b].Kind, d[b].Text, d[b].Value, t[k].Pos);
                    t.InsertRange(k + 1, d);
                }
                bool start = true;
                for (int depth = 0; k < t.Count; k++)
                {
                    var x = t[k];
                    if (x.Kind == Tk.Punct && x.Text == "{") { depth++; if (depth == 1) start = true; continue; }
                    if (x.Kind == Tk.Punct && x.Text == "}") { if (--depth == 0) break; if (depth == 1) start = true; continue; }
                    if (depth != 1) continue;
                    if (x.Kind == Tk.Punct && x.Text == ";") { start = true; continue; }
                    if (!start) continue;
                    if (x.Kind == Tk.Punct && x.Text == "[") { int d = 0; for (; k < t.Count; k++) { if (t[k].Text == "[") d++; else if (t[k].Text == "]" && --d == 0) break; } continue; } // an attribute
                    start = false;
                    if (x.Kind == Tk.Ident && x.Text == "event")
                    {
                        int e = k; while (e < t.Count && t[e].Text != ";") e++;
                        t.RemoveRange(k, e - k + 1); k--; start = true;
                        continue;
                    }
                    t.Insert(k, new Token(Tk.Ident, "abstract", null, x.Pos)); k++;
                }
            }
            return interfaces;
        }

        static void OperatorNames(List<Token> t)
        {
            // `static R operator +(A a, B b)`: a static method op_Addition (unary - / + with one parameter: op_UnaryNegation / op_UnaryPlus)
            for (int i = 0; i + 2 < t.Count; i++)
            {
                if (!(t[i].Kind == Tk.Ident && t[i].Text == "operator" && t[i + 1].Kind == Tk.Punct && t[i + 2].Kind == Tk.Punct && t[i + 2].Text == "(")) continue;
                int args = 1, depth = 0;
                for (int k = i + 2; k < t.Count; k++)
                {
                    if (t[k].Text == "(" || t[k].Text == "[" || t[k].Text == "<") depth++;
                    else if (t[k].Text == ")" || t[k].Text == "]" || t[k].Text == ">") { if (--depth == 0) break; }
                    else if (t[k].Text == "," && depth == 1) args++;
                }
                if (OperatorName(t[i + 1].Text, args) is string on)
                {
                    t[i] = new Token(Tk.Ident, on, null, t[i].Pos);
                    t.RemoveAt(i + 1);
                }
            }
        }

        /// <summary>The members of `enum E { A, B = 5 }` at t[i] (`enum`): name → value.</summary>
        static Dictionary<string, int> EnumValues(List<Token> t, int i)
        {
            var m = new Dictionary<string, int>();
            int v = 0;
            for (int k = i + (t[i + 2].Text == "{" ? 3 : 5); k < t.Count && t[k].Text != "}"; k++)
            {
                if (t[k].Kind != Tk.Ident) continue;
                string name = t[k].Text;
                if (t[k + 1].Text == "=")
                {
                    bool neg = t[k + 2].Text == "-";
                    var lit = t[k + (neg ? 3 : 2)];
                    if (lit.Kind != Tk.Literal) throw new SlimCsException("enum の値は整数リテラルにしてください", lit.Pos);
                    v = Convert.ToInt32(lit.Value) * (neg ? -1 : 1);
                    k += neg ? 3 : 2;
                }
                m[name] = v++;
            }
            return m;
        }

        static ScanInfo Scan(List<Token> t)
        {
            var interfaces = Interfaces(t);
            OperatorNames(t);
            ExplicitImpls(t);
            NestedNames(t);
            var s = new ScanInfo { Interfaces = interfaces };
            // `ref struct S`: a struct (stack-only is not checked)
            for (int i = 1; i + 1 < t.Count; i++)
                if (t[i].Kind == Tk.Ident && t[i].Text == "struct" && t[i - 1].Text == "ref" && t[i + 1].Kind == Tk.Ident) { t.RemoveAt(i - 1); i--; }
            // `struct S` (not readonly / ref): a class with value semantics
            for (int i = 0; i + 1 < t.Count; i++)
                if (t[i].Kind == Tk.Ident && t[i].Text == "struct" && t[i + 1].Kind == Tk.Ident && !(i > 0 && t[i - 1].Text == "ref"))
                {
                    s.Structs.Add(t[i + 1].Text);
                    t[i] = new Token(Tk.Ident, "class", null, t[i].Pos);
                }
            for (int i = 0; i + 1 < t.Count; i++)
            {
                if (t[i].Kind != Tk.Ident || t[i + 1].Kind != Tk.Ident) continue;
                if (t[i].Text == "class")
                {
                    s.Classes.Add(t[i + 1].Text);
                    if (i + 3 < t.Count && t[i + 2].Text == ":" && t[i + 3].Kind == Tk.Ident) s.Base[t[i + 1].Text] = t[i + 3].Text;
                    ScanMembers(t, i, s);
                }
                else if (t[i].Text == "namespace")
                    for (int k = i + 1; k < t.Count && t[k].Kind == Tk.Ident; k += 2)
                    {
                        s.Namespaces.Add(t[k].Text);
                        if (t[k + 1].Text != ".") break;
                    }
                else if (t[i].Text == "enum" && i + 2 < t.Count && (t[i + 2].Text == "{" || t[i + 2].Text == ":" && i + 4 < t.Count && t[i + 4].Text == "{"))
                    s.Enums[t[i + 1].Text] = EnumValues(t, i);
            }
            Scans.AddOrUpdate(t, s);
            return s;
        }

        // static members / nested classes found inside a class: they go to the top level, before the statement being parsed
        readonly List<Stmt> _hoisted = new List<Stmt>();
        int _lockCount; // (lock statements: their hidden locals)
        // static fields: declared at the top of the script (a class above, or a function, may use them), assigned where the class is
        readonly List<Stmt> _staticDecls = new List<Stmt>();

        // static initializers (field values, static constructors) per class, in source order: they run at the start of the
        // script, a class before the classes whose initializers use it (C# runs each class's on its first use)
        readonly List<(string Class, List<Stmt> Body)> _staticInits = new List<(string, List<Stmt>)>();
        string? _staticClass; // the class whose static member is being parsed

        /// <summary>The static initializers ordered so that one runs after those of the classes it names (source order otherwise; a cycle keeps it).</summary>
        static List<Stmt> OrderStaticInits(List<(string Class, List<Stmt> Body)> inits)
        {
            var classes = new HashSet<string>();
            foreach (var (c, _) in inits) classes.Add(c);
            var deps = new Dictionary<string, HashSet<string>>();
            foreach (var (c, body) in inits)
            {
                if (!deps.TryGetValue(c, out var d)) deps[c] = d = new HashSet<string>();
                void Note(string? name)
                {
                    if (name == null) return;
                    int lt = name.IndexOf('<'); if (lt >= 0) name = name.Substring(0, lt);
                    foreach (var part in name.Split('.')) if (part != c && classes.Contains(part)) d.Add(part);
                }
                foreach (var st in body)
                    Compiler.Walk(st, x =>
                    {
                        if (x is NameExpr n) Note(n.Name);
                        else if (x is NewExpr ne) Note(ne.TypeName);
                        else if (x is NewArrayExpr na) Note(na.ElemTypeName);
                        else if (x is DeclStmt ds) Note(ds.DeclTypeName);
                    });
            }
            var order = new List<string>();
            var state = new Dictionary<string, int>(); // 1 visiting, 2 done
            void Visit(string c)
            {
                if (state.TryGetValue(c, out int st)) return; // (done, or a cycle: source order)
                state[c] = 1;
                if (deps.TryGetValue(c, out var d)) foreach (var x in inits) if (d.Contains(x.Class)) Visit(x.Class);
                state[c] = 2;
                order.Add(c);
            }
            foreach (var (c, _) in inits) Visit(c);
            var r = new List<Stmt>();
            foreach (var c in order) foreach (var (k, body) in inits) if (k == c) r.AddRange(body);
            return r;
        }

        void StaticField(DeclStmt decl)
        {
            var top = new DeclStmt { Pos = decl.Pos, DeclType = decl.DeclType, DeclTypeName = decl.DeclTypeName };
            var block = new SpliceStmt { Pos = decl.Pos };
            foreach (var (name, init, pos) in decl.Vars)
            {
                top.Vars.Add((name, null, pos));
                if (init != null) block.Body.Add(new ExprStmt { Pos = pos, E = new AssignExpr { Pos = pos, Op = "=", Target = new NameExpr { Pos = pos, Name = name }, Value = init } });
            }
            _staticDecls.Add(top);
            if (block.Body.Count > 0) _staticInits.Add((_staticClass!, block.Body));
        }

        void AddTop(List<Stmt> list, Stmt s)
        {
            list.AddRange(_hoisted); _hoisted.Clear();
            if (s is SpliceStmt sp) list.AddRange(sp.Body); else list.Add(s);
        }

        Token Cur => _a[_p];
        Token Peek(int k) => _a[Math.Min(_p + k, _n - 1)];
        Token Next() => _a[_p++];
        // one read of the token (Cur three times was three list reads and struct copies: the parser asks this for every token)
        bool Is(string text) { var t = _a[_p]; return (t.Kind == Tk.Punct || t.Kind == Tk.Keyword) && ((object)t.Text == text || t.Text == text); }
        bool Accept(string text) { if (Is(text)) { _p++; return true; } return false; }
        Token Expect(string text)
        {
            if (!Is(text)) throw new SlimCsException($"'{text}' が必要です ('{Cur.Text}' があります)", Cur.Pos);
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
            "object" => typeof(object),
            "byte" => typeof(byte),
            "sbyte" => typeof(sbyte),
            "short" => typeof(short),
            "ushort" => typeof(ushort),
            "uint" => typeof(uint),
            "ulong" => typeof(ulong),
            "decimal" => typeof(decimal),
            _ => null,
        };

        // ---- statements ----

        // nesting of statements and expressions: deep recursion here would overflow the stack (on IL2CPP that ends the app)
        int _maxNesting = 64;
        int _depth;
        void Enter() { if (++_depth > _maxNesting) throw new SlimCsException($"入れ子が深すぎます (上限 {_maxNesting})", Cur.Pos); }

        // inside a script class method: bare member names become this.X unless a parameter / local of that name is in scope
        HashSet<string>? _members;
        ScopedSet? _declared;
        void Declared(string name) => _declared?.Add(name);

        // ---- spans: a span variable s is the locals s`a (the array / string), s`o (start) and s`n (length) ----
        ScopedSet? _spans; // span variables in scope
        // ---- ref locals: `ref T x = ref a[i]` is the locals x`ra (the array) and x`ro (the index); x is x`ra[x`ro] ----
        ScopedSet? _refs;

        static IndexExpr RefElem(string name, int pos) => new IndexExpr { Pos = pos, Target = Nm(name + "`ra", pos), Args = { Nm(name + "`ro", pos) } };

        /// <summary>`Unsafe.Add(ref a[i], k)`: a[i + k] (an element of the same array; the index is checked as any).</summary>
        static Expr UnsafeAdd(CallExpr c)
        {
            if (!(c.Callee is MemberExpr { Name: "Add" or "Subtract" } m && (m.Target is NameExpr { Name: "Unsafe" or "System.Runtime.CompilerServices.Unsafe" }
                || m.Target is MemberExpr { Name: "Unsafe" }) && c.Args.Count == 2 && c.Args[0] is RefArgExpr { Mod: "ref", Operand: IndexExpr { Args: { Count: 1 } } ix } && ix.Elem == null))
                return c;
            var k = m.Name == "Add" ? c.Args[1] : new UnaryExpr { Pos = c.Pos, Op = "-", Operand = c.Args[1] };
            return new IndexExpr { Pos = c.Pos, Target = ix.Target, Args = { Plus(ix.Args[0], k) } };
        }

        /// <summary>`ref [readonly] T x = ref element;` (at `ref`).</summary>
        Stmt RefLocal()
        {
            Next();
            if (Cur.Kind == Tk.Ident && Cur.Text == "readonly") Next();
            TypeRef(out _, out _);
            var id = Next();
            if (id.Kind != Tk.Ident) throw new SlimCsException("変数の名前が必要です", id.Pos);
            Expect("=");
            if (!(Cur.Kind == Tk.Keyword && Cur.Text == "ref")) throw new SlimCsException("ref ローカルは = ref ... で初期化します", Cur.Pos);
            Next();
            var e = Uncast(Expression());
            Expect(";");
            if (!(e is IndexExpr { Args: { Count: 1 } } ix)) throw new SlimCsException("ref ローカルが指せるのは配列の要素だけです", e.Pos);
            var d = new DeclStmt { Pos = id.Pos };
            d.Vars.Add((id.Text + "`ra", ix.Target, id.Pos));
            d.Vars.Add((id.Text + "`ro", ix.Args[0], id.Pos));
            (_refs ??= new ScopedSet()).Add(id.Text);
            Declared(id.Text);
            return d;
        }
        HashSet<string>? _nullStructs; // parameters of type S? (S a script struct) (made when needed: a parser per re-parse)
        Dictionary<string, string>? _cells; // out / ref parameters in scope: name -> element type name (x is x`r.Value)

        /// <summary>`out T x` / `ref T x` (`in T x` is a plain parameter): the parameter x`r of type SlimCs.Ref&lt;T&gt;.</summary>
        bool CellParam(LambdaExpr lam)
        {
            if (!(Cur.Kind == Tk.Keyword && (Cur.Text == "out" || Cur.Text == "ref" || Cur.Text == "in"))) return false;
            var mod = Next().Text;
            TypeRef(out var pt, out var ptn);
            var id = Next();
            if (id.Kind != Tk.Ident) throw new SlimCsException("引数の名前が必要です", id.Pos);
            string tn = ptn ?? TypeKeywordName(pt!);
            if (mod == "in") { lam.Params.Add((id.Text, ptn, pt, id.Pos)); Declared(id.Text); return true; }
            if (mod == "ref" && MovesAlong(id.Text))
            {
                // `ref T x` the body moves along (Unsafe.Add(ref x, k)): an array and an index (Compiler.ExpandElemArgs)
                lam.Params.Add((id.Text + "`ra", tn + "[]", null, id.Pos));
                lam.Params.Add((id.Text + "`ro", "int", null, id.Pos));
                (_refs ??= new ScopedSet()).Add(id.Text);
                Declared(id.Text);
                return true;
            }
            lam.Params.Add((id.Text + "`r", "SlimCs.Ref<" + tn + ">", null, id.Pos));
            (_cells ??= new Dictionary<string, string>())[id.Text] = tn;
            Declared(id.Text);
            return true;
        }

        /// <summary>The function body after the parameter list has `Unsafe.Add(ref name, ...)`.</summary>
        bool MovesAlong(string name)
        {
            int k = _p, depth = 1;
            for (; depth > 0; k++) { var x = Peek(k - _p); if (x.Kind == Tk.Eof) return false; if (x.Text == "(") depth++; else if (x.Text == ")") depth--; }
            if (Peek(k - _p).Text != "{") return false;
            depth = 0;
            for (; ; k++)
            {
                var x = Peek(k - _p);
                if (x.Kind == Tk.Eof) return false;
                if (x.Kind == Tk.Punct && x.Text == "{") depth++;
                else if (x.Kind == Tk.Punct && x.Text == "}") { if (--depth == 0) return false; }
                else if (x.Kind == Tk.Ident && x.Text == "Unsafe" && Peek(k - _p + 1).Text == "." && Peek(k - _p + 2).Text == "Add" && Peek(k - _p + 3).Text == "(" && Peek(k - _p + 4).Text == "ref" && Peek(k - _p + 5).Text == name) return true;
            }
        }

        static string TypeKeywordName(Type t) => t.IsArray ? TypeKeywordName(t.GetElementType()!) + "[]" : Nullable.GetUnderlyingType(t) is Type u ? TypeKeywordName(u) + "?" : t.FullName!;

        /// <summary>x of an out / ref parameter: x`r.Value (cast back to a script class: the cell holds it erased).</summary>
        Expr CellUse(string name, int pos)
        {
            var v = new MemberExpr { Pos = pos, Target = Nm(name + "`r", pos), Name = "Value" };
            var tn = _cells![name];
            return ScanOf.Classes.Contains(tn) ? new CastExpr { Pos = pos, ToName = tn, Operand = v } : v;
        }
        static Expr Uncast(Expr e) => e is CastExpr { Operand: MemberExpr { Name: "Value", Target: NameExpr n } m } && n.Name.EndsWith("`r", System.StringComparison.Ordinal) ? m : e;
        int _spanTemps;

        /// <summary>Span&lt;T&gt; / ReadOnlySpan&lt;T&gt;: the type of its s`a (ReadOnlySpan&lt;char&gt; is a string); else null.</summary>
        static string? SpanArr(string? tn)
        {
            if (tn == null) return null;
            if (tn.StartsWith("System.", System.StringComparison.Ordinal)) tn = tn.Substring(7);
            if (!tn.EndsWith(">", System.StringComparison.Ordinal)) return null;
            string? inner = tn.StartsWith("ReadOnlySpan<", System.StringComparison.Ordinal) ? tn.Substring(13, tn.Length - 14) : tn.StartsWith("Span<", System.StringComparison.Ordinal) ? tn.Substring(5, tn.Length - 6) : null;
            if (inner == null) return null;
            return tn[0] == 'R' && inner == "char" ? null : inner + "[]"; // (ReadOnlySpan<char>: one value, a ReadOnlyMemory<char>: Compiler.ResolveType)
        }
        static NameExpr Nm(string n, int pos) => new NameExpr { Pos = pos, Name = n };

        /// <summary>At "(": a parenthesized list of names / `Type name` / `var name` / `_` followed by a single "=".</summary>
        bool IsDeconstruction()
        {
            int depth = 0, k = 0;
            for (; ; k++)
            {
                var t = Peek(k);
                if (t.Kind == Tk.Eof) return false;
                if (t.Kind == Tk.Punct && t.Text == "(") depth++;
                else if (t.Kind == Tk.Punct && t.Text == ")") { if (--depth == 0) break; }
                else if (t.Kind == Tk.Punct && t.Text is ";" or "{" or "}" or "=") return false;
            }
            // (only names, keywords, dots, commas, generic brackets and array suffixes inside: no calls or operators; a comma:
            // `(x) = 4` is an assignment)
            bool comma = false;
            for (int i = 1; i < k; i++)
            {
                var t = Peek(i);
                if (IsPunct(i, ",")) comma = true;
                if (t.Kind == Tk.Ident || t.Kind == Tk.Keyword) continue;
                if (t.Kind == Tk.Punct && t.Text is "," or "." or "<" or ">" or "[" or "]" or "?") continue;
                return false;
            }
            return comma && IsPunct(k + 1, "=");
        }

        /// <summary>The targets of a deconstruction at "(": a name (an existing variable when not allVar), `var name`,
        /// `Type name` (both declared), or `_`; Type is "var" for `var name` / allVar.</summary>
        List<(Token Name, string? TypeName, Type? Type, bool Decl)> DeconTargets(bool allVar)
        {
            Expect("(");
            var r = new List<(Token, string?, Type?, bool)>();
            do
            {
                if (Cur.Kind == Tk.Ident && (IsPunct(1, ",") || IsPunct(1, ")"))) { r.Add((Next(), null, null, allVar)); continue; }
                if (Cur.Kind == Tk.Keyword && Cur.Text == "var") { Next(); r.Add((Next(), null, null, true)); continue; }
                TypeRef(out var type, out var name);
                var id = Next();
                if (id.Kind != Tk.Ident) throw new SlimCsException("名前が必要です", id.Pos);
                r.Add((id, name, type, true));
            } while (Accept(","));
            Expect(")");
            return r;
        }

        /// <summary>`targets = e`: `dN = e, then each target from `dN.ItemK (a KeyValuePair: Key / Value, MemberExpr.Decon).</summary>
        Stmt Deconstruction(List<(Token Name, string? TypeName, Type? Type, bool Decl)> targets, Expr src, int pos)
        {
            string tmp = "`d" + _spanTemps++;
            var sp = new SpliceStmt { Pos = pos };
            var td = new DeclStmt { Pos = pos };
            td.Vars.Add((tmp, src, pos));
            sp.Body.Add(td);
            for (int i = 0; i < targets.Count; i++)
            {
                var (name, typeName, type, decl) = targets[i];
                if (name.Text == "_") continue;
                var elem = new MemberExpr { Pos = name.Pos, Target = Nm(tmp, pos), Name = "Item" + (i + 1), Decon = true };
                if (decl)
                {
                    var d = new DeclStmt { Pos = name.Pos, DeclTypeName = typeName, DeclType = type };
                    d.Vars.Add((name.Text, elem, name.Pos));
                    Declared(name.Text);
                    sp.Body.Add(d);
                }
                else
                {
                    // (a, b) = ..: a field of the class without `this.` too (a static by its full name)
                    Expr target = _members != null && _members.Contains(name.Text) && !_declared!.Contains(name.Text) && !_inStatic ? new MemberExpr { Pos = name.Pos, Target = Nm("this", name.Pos), Name = name.Text }
                        : _statics != null && _statics.TryGetValue(name.Text, out var sfull) && !(_declared != null && _declared.Contains(name.Text)) ? Nm(sfull, name.Pos) : Nm(name.Text, name.Pos);
                    sp.Body.Add(new ExprStmt { Pos = name.Pos, E = new AssignExpr { Pos = name.Pos, Op = "=", Target = target, Value = elem } });
                }
            }
            return sp;
        }
        static LitExpr IntLit(int v, int pos) => new LitExpr { Pos = pos, Value = v, Type = typeof(int) };
        static SpanExpr SpanVar(string name, int pos) => new SpanExpr { Pos = pos, Arr = Nm(name + "`a", pos), Off = Nm(name + "`o", pos), Len = Nm(name + "`n", pos) };
        static Expr SpanLen(SpanExpr s) => s.Len ?? new BinaryExpr { Pos = s.Pos, Op = "-", Left = new MemberExpr { Pos = s.Pos, Target = s.Arr, Name = "Length" }, Right = s.Off };
        static Expr Plus(Expr a, Expr b) => a is LitExpr { Value: 0 } ? b : b is LitExpr { Value: 0 } ? a : new BinaryExpr { Pos = a.Pos, Op = "+", Left = a, Right = b };
        static Expr Minus(Expr a, Expr b) => b is LitExpr { Value: 0 } ? a : new BinaryExpr { Pos = a.Pos, Op = "-", Left = a, Right = b };
        /// <summary>s.Slice(start[, length]): start and length are checked against s (Op.SpanChk; its value is start).</summary>
        static SpanExpr SubSpan(SpanExpr s, Expr start, Expr? len, int pos)
        {
            var chk = new SpanCheckExpr { Pos = pos, Start = start, Len = len ?? IntLit(-1, pos), N = SpanLen(s) };
            // the length: given, or the rest of s (s.Length - start)
            return new SpanExpr { Pos = pos, Arr = s.Arr, Off = Plus(s.Off, chk), Len = len ?? Minus(SpanLen(s), start) };
        }
        static SpanExpr AsSpanExpr(Expr e) => e as SpanExpr ?? new SpanExpr { Pos = e.Pos, Arr = e, Off = IntLit(0, e.Pos) };

        /// <summary>`var s`a = ..., s`o = ..., s`n = ...` for span variable name with value v.</summary>
        void SpanDeclVars(DeclStmt d, string name, Expr v, int pos)
        {
            var se = AsSpanExpr(v);
            d.Vars.Add((name + "`a", se.Arr, pos));
            d.Vars.Add((name + "`o", se.Off, pos));
            // (the rest of the array; a null one, `default`, is an empty span)
            d.Vars.Add((name + "`n", se.Len ?? new CondExpr { Pos = pos, Cond = new BinaryExpr { Pos = pos, Op = "==", Left = Nm(name + "`a", pos), Right = new LitExpr { Pos = pos, Value = null, Type = typeof(NullType) } },
                Then = IntLit(0, pos), Else = Minus(new MemberExpr { Pos = pos, Target = Nm(name + "`a", pos), Name = "Length" }, Nm(name + "`o", pos)) }, pos));
            (_spans ??= new ScopedSet()).Add(name);
            Declared(name);
        }

        /// <summary>A span parameter: three parameters, and (prologue) a length of -1 means "to the end".</summary>
        bool SpanParam(LambdaExpr lam, string? ptn, Token id, List<Stmt> prologue)
        {
            var arr = SpanArr(ptn);
            if (arr == null) return false;
            lam.Params.Add((id.Text + "`a", arr, null, id.Pos));
            lam.Params.Add((id.Text + "`o", "int", null, id.Pos));
            lam.Params.Add((id.Text + "`n", "int", null, id.Pos));
            (_spans ??= new ScopedSet()).Add(id.Text);
            Declared(id.Text);
            prologue.Add(new IfStmt { Pos = id.Pos, Cond = new BinaryExpr { Pos = id.Pos, Op = "<", Left = Nm(id.Text + "`n", id.Pos), Right = IntLit(0, id.Pos) },
                Then = new ExprStmt { Pos = id.Pos, E = new AssignExpr { Pos = id.Pos, Op = "=", Target = Nm(id.Text + "`n", id.Pos),
                    Value = Minus(new MemberExpr { Pos = id.Pos, Target = Nm(id.Text + "`a", id.Pos), Name = "Length" }, Nm(id.Text + "`o", id.Pos)) } } });
            return true;
        }

        /// <summary>Puts the span parameters' prologue in front of a function body (an `=> expr` body becomes a block).</summary>
        static void AddPrologue(LambdaExpr lam, List<Stmt> prologue, bool isVoid)
        {
            if (prologue.Count == 0) return;
            if (lam.Body != null)
            {
                var b = new BlockStmt { Pos = lam.Body.Pos };
                b.Body.Add(isVoid ? new ExprStmt { Pos = lam.Body.Pos, E = lam.Body } : new ReturnStmt { Pos = lam.Body.Pos, Value = lam.Body });
                lam.Block = b; lam.Body = null; lam.BodyStart = -1;
            }
            ((BlockStmt)lam.Block!).Body.InsertRange(0, prologue);
        }

        /// <summary>`s = value` of a span variable: through temps (the value may read s).</summary>
        Stmt SpanAssign(SpanExpr t, Expr value, int pos)
        {
            string tmp = "`t" + _spanTemps++;
            var d = new DeclStmt { Pos = pos };
            SpanDeclVars(d, tmp, value, pos);
            _spans!.Remove(tmp);
            var b = new BlockStmt { Pos = pos };
            b.Body.Add(d);
            foreach (var (part, src) in new[] { (t.Arr, "`a"), (t.Off, "`o"), (t.Len!, "`n") })
                b.Body.Add(new ExprStmt { Pos = pos, E = new AssignExpr { Pos = pos, Op = "=", Target = part, Value = Nm(tmp + src, pos) } });
            return b;
        }

        Stmt Statement(bool topLevel = false)
        {
            Enter();
            Compiler.EnoughStack(Cur.Pos);
            // a block (and for / foreach / try / using / switch) ends the scope of the names declared in it
            bool scope = Is("{") || (Cur.Kind == Tk.Keyword && (Cur.Text == "for" || Cur.Text == "foreach" || Cur.Text == "try" || Cur.Text == "using" || Cur.Text == "switch"));
            var sd = scope ? _declared : null; int md = sd?.Mark ?? 0;
            var ss = scope ? _spans : null; int ms = ss?.Mark ?? 0;
            var rs = scope ? _refs : null; int mr = rs?.Mark ?? 0;
            try { return Statement2(topLevel); }
            finally { _depth--; if (sd != null) { sd.Restore(md); _declared = sd; } if (ss != null) { ss.Restore(ms); _spans = ss; } if (rs != null) { rs.Restore(mr); _refs = rs; } }
        }

        /// <summary>Skips attributes `[Flags]`, `[A(1), B]` in front of a declaration (they do nothing in scripts).</summary>
        void SkipAttributes()
        {
            while (Is("[") && Peek(1).Kind == Tk.Ident && !IsPunct(2, "]") || Is("[") && Peek(1).Kind == Tk.Ident && IsPunct(2, "]") && Peek(3).Kind != Tk.Punct)
            {
                int depth = 0;
                do { if (Is("[")) depth++; else if (Is("]")) depth--; Next(); } while (depth > 0 && Cur.Kind != Tk.Eof);
            }
        }

        Stmt DelegateDecl()
        {
            int pos = Next().Pos; // delegate
            string? ret = null;
            if (Cur.Kind == Tk.Keyword && Cur.Text == "void") Next();
            else { TypeRef(out var rt, out var rtn); ret = rtn ?? TypeKeywordName(rt!); }
            var name = Next();
            Expect("(");
            var ps = new List<string>();
            List<Expr?>? defaults = null;
            if (!Is(")"))
                do
                {
                    bool cell = Cur.Text == "out" || Cur.Text == "ref"; // (a cell, as script functions take them: Compiler.ExpandRefArgs)
                    if (cell) Next();
                    TypeRef(out var pt, out var ptn); var ptName = ptn ?? TypeKeywordName(pt!); ps.Add(cell ? "SlimCs.Ref<" + ptName + ">" : ptName); Next();
                    if (Accept("=")) { defaults ??= new List<Expr?>(); while (defaults.Count < ps.Count - 1) defaults.Add(null); defaults.Add(Conditional()); } // (a call may leave them out: Compiler.DelegateDefaults)
                } while (Accept(","));
            Expect(")");
            Expect(";");
            if (ret != null) ps.Add(ret);
            string alias = ps.Count == 0 ? "System.Action" : (ret != null ? "System.Func<" : "System.Action<") + string.Join(",", ps) + ">";
            return new TypeAliasStmt { Pos = pos, Name = name.Text, AliasOf = alias, Delegate = true, Defaults = defaults };
        }

        /// <summary>`lock (x) body`: Monitor.Enter / Exit around a try / finally.</summary>
        Stmt ParseLock()
        {
            // lock (x) body: { var $lk = x; Monitor.Enter($lk); try { body } finally { Monitor.Exit($lk); } }
            int lpos = Next().Pos; Expect("(");
            var target = Expression();
            Expect(")");
            var body = Statement();
            string lk = "$lk" + _lockCount++;
            NameExpr L() => new NameExpr { Pos = lpos, Name = lk };
            CallExpr Mon(string m) => new CallExpr { Pos = lpos, Callee = new MemberExpr { Pos = lpos, Target = new NameExpr { Pos = lpos, Name = "System.Threading.Monitor" }, Name = m }, Args = { L() } };
            var decl = new DeclStmt { Pos = lpos, DeclType = typeof(object) };
            decl.Vars.Add((lk, target, lpos));
            var tryBody = body as BlockStmt ?? new BlockStmt { Pos = body.Pos, Body = { body } };
            var ts = new TryStmt { Pos = lpos, Try = tryBody, Finally = new BlockStmt { Pos = lpos, Body = { new ExprStmt { Pos = lpos, E = Mon("Exit") } } } };
            return new BlockStmt { Pos = lpos, Body = { decl, new ExprStmt { Pos = lpos, E = Mon("Enter") }, ts } };
        }

        /// <summary>`x = ref a[i];` of a ref local: its array and index.</summary>
        Stmt ParseRefReassign()
        {
            // x = ref element (of any array): x`ra = array; x`ro = index;
            var x = Next(); Next(); Next();
            if (!(Uncast(Expression()) is IndexExpr { Args: { Count: 1 } } r)) throw new SlimCsException("ref ローカルが指せるのは配列の要素だけです", x.Pos);
            Expect(";");
            return new BlockStmt { Pos = x.Pos, Body = {
                new ExprStmt { Pos = x.Pos, E = new AssignExpr { Pos = x.Pos, Op = "=", Target = Nm(x.Text + "`ra", x.Pos), Value = r.Target } },
                new ExprStmt { Pos = x.Pos, E = new AssignExpr { Pos = x.Pos, Op = "=", Target = Nm(x.Text + "`ro", x.Pos), Value = r.Args[0] } } } };
        }

        /// <summary>`for (init; cond; iter) body`.</summary>
        Stmt ParseFor(int pos)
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

        /// <summary>`foreach (T x in c) body`, `foreach (var (k, v) in c) body` (a temp, then the deconstruction).</summary>
        Stmt ParseForeach(int pos)
        {
            Next(); Expect("(");
            var fe = new ForeachStmt { Pos = pos };
            bool varTuple = Cur.Kind == Tk.Keyword && Cur.Text == "var" && IsPunct(1, "(");
            if (varTuple || IsPunct(0, "("))
            {
                // foreach (var (k, v) in c) body  =>  foreach (var `fN in c) { var (k, v) = `fN; body }
                if (varTuple) Next();
                var targets = DeconTargets(allVar: varTuple);
                fe.Name = "`f" + _spanTemps++;
                Expect("in");
                fe.Coll = Expression(); Expect(")");
                var fb = new BlockStmt { Pos = pos };
                fb.Body.AddRange(((SpliceStmt)Deconstruction(targets, Nm(fe.Name, pos), pos)).Body);
                fb.Body.Add(Statement());
                fe.Body = fb;
                return fe;
            }
            if (Cur.Kind == Tk.Keyword && Cur.Text == "var") Next();
            else if (Cur.Kind == Tk.Keyword && TypeKeyword(Cur.Text) is Type kt) { Next(); fe.DeclType = ArraySuffix(kt); }
            else fe.DeclTypeName = GenericName(nested: true) + ArraySuffixName();
            var id = Next();
            if (id.Kind != Tk.Ident) throw new SlimCsException("名前が必要です", id.Pos);
            fe.Name = id.Text;
            Declared(id.Text);
            Expect("in");
            fe.Coll = Expression(); Expect(")");
            fe.Body = Statement();
            return fe;
        }

        /// <summary>`switch (v) { case a: ... default: ... }`.</summary>
        Stmt ParseSwitch(int pos)
        {
            Next(); Expect("(");
            var sw = new SwitchStmt { Pos = pos, Value = Expression() };
            Expect(")"); Expect("{");
            while (!Is("}"))
            {
                var labels = new List<Expr?>();
                while (Is("case") || (Is("default") && IsPunct(1, ":")))
                {
                    if (Next().Text == "case") labels.Add(CaseLabel()); else labels.Add(null);
                    Expect(":");
                }
                if (labels.Count == 0) throw new SlimCsException("case か default が必要です", Cur.Pos);
                var body = new List<Stmt>();
                while (!Is("case") && !(Is("default") && IsPunct(1, ":")) && !Is("}"))
                {
                    if (Cur.Kind == Tk.Eof) throw new SlimCsException("'}' が必要です", Cur.Pos);
                    body.Add(Statement());
                }
                sw.Sections.Add((labels, body));
            }
            Next();
            return sw;
        }

        /// <summary>
        /// A case label: a constant (an expression compared with ==), or a pattern (PatternLabel): `T x`, a bare type of a keyword /
        /// a script class, `var x`, a value pattern (`> 3`, `not null`), each with `when c`.
        /// </summary>
        Expr CaseLabel()
        {
            int pos = Cur.Pos;
            var hole = new HoleExpr { Pos = pos };
            var pl = new PatternLabel { Pos = pos, Hole = hole };
            if (Cur.Kind == Tk.Keyword && Cur.Text == "var" && Peek(1).Kind == Tk.Ident && (IsPunct(2, ":") || IsWhen(2))) { Next(); pl.Decl = Next().Text; }
            else if (PropPattern(hole, ":", out var ppt, out var ppd, out var ppdt)) { pl.Test = ppt; pl.Decl = ppd; pl.DeclType = ppdt; }
            else if (TypePattern(out var tt, out var tn, out var name, ":"))
            {
                pl.Test = new IsExpr { Pos = pos, Operand = hole, T = tt, TName = tn };
                if (name != null) { pl.Decl = name; pl.DeclType = tn ?? tt!.FullName; }
            }
            else if (!Is("(") && !(Cur.Kind == Tk.Literal && !IsPatWord(1)) && (IsValuePattern() || Cur.Kind == Tk.Ident && Cur.Text == "not")) pl.Test = PatOr(hole); // ((1) * 8 + 2), "x": constants
            else
            {
                var e = Expression();
                bool more = Cur.Kind == Tk.Ident && (Cur.Text == "or" || Cur.Text == "and");
                if (!IsWhen(0) && !more) return e;
                Expr r = new BinaryExpr { Pos = pos, Op = "==", Left = hole, Right = e };
                // case A or B: the rest are patterns of the value too
                while (Cur.Kind == Tk.Ident && Cur.Text == "and") { var o = Next(); r = new BinaryExpr { Pos = o.Pos, Op = "&&", Left = r, Right = PatNot(hole) }; }
                while (Cur.Kind == Tk.Ident && Cur.Text == "or") { var o = Next(); r = new BinaryExpr { Pos = o.Pos, Op = "||", Left = r, Right = PatAnd(hole) }; }
                pl.Test = r;
            }
            if (IsWhen(0)) { Next(); pl.Guard = Expression(); }
            return pl;
        }

        /// <summary>`try { } catch (T e) { } finally { }`.</summary>
        Stmt ParseTry(int pos)
        {
            Next();
            var ts = new TryStmt { Pos = pos, Try = Block() };
            while (Is("catch"))
            {
                int cp = Next().Pos;
                string? tn = null, v = null;
                if (Accept("("))
                {
                    tn = GenericName(nested: true);
                    if (Cur.Kind == Tk.Ident) { v = Next().Text; Declared(v); }
                    Expect(")");
                }
                Expr? filter = null;
                if (Cur.Kind == Tk.Ident && Cur.Text == "when" && IsPunct(1, "(")) { Next(); Next(); filter = Expression(); Expect(")"); }
                var cb = Block();
                // catch (E e) when (c) { .. }: { if (!c) throw; .. } (a false filter rethrows: the try's later catches are not tried)
                if (filter != null) cb.Body.Insert(0, new IfStmt { Pos = filter.Pos, Cond = new UnaryExpr { Pos = filter.Pos, Op = "!", Operand = filter }, Then = new ThrowStmt { Pos = filter.Pos } });
                ts.Catches.Add((tn, v, cb, cp));
            }
            if (Accept("finally")) ts.Finally = Block();
            if (ts.Catches.Count == 0 && ts.Finally == null) throw new SlimCsException("catch か finally が必要です", Cur.Pos);
            return ts;
        }

        /// <summary>`using (var x = e) body`, `using var x = e;`, `using N;` (at `using`).</summary>
        Stmt ParseUsing(int pos, bool topLevel)
        {
            if (IsPunct(1, "("))
            {
                // using (var x = e) body  =>  { var x = e; try body finally { ((IDisposable)x)?.Dispose(); } }
                Next(); Next();
                DeclStmt decl;
                if (IsDeclStart())
                {
                    decl = Declaration();
                    if (decl.Vars.Count != 1) throw new SlimCsException("using で宣言できる変数は 1 つです", pos);
                }
                else
                {
                    decl = new DeclStmt { Pos = pos };
                    decl.Vars.Add(("$u" + pos, Expression(), pos));
                }
                Expect(")");
                return MakeUsing(decl, Statement(), pos);
            }
            Next();
            if (IsDeclStart())
            {
                // using var x = e;  (until the end of the enclosing block)
                var ud = Declaration();
                if (ud.Vars.Count != 1) throw new SlimCsException("using で宣言できる変数は 1 つです", pos);
                EndStatement(topLevel);
                return new UsingDeclStmt { Pos = pos, Decl = ud };
            }
            var ns = QualifiedName();
            EndStatement(topLevel);
            return new UsingStmt { Pos = pos, Namespace = ns };
        }

        /// <summary>`namespace N { ... }` / `namespace N;`: its statements (namespaces are flattened).</summary>
        Stmt ParseNamespace(int pos)
        {
            Next(); var nsName = QualifiedName();
            var sp = new SpliceStmt { Pos = pos };
            // the host types of the namespace (and its parents) by their short names, as in C#
            for (int dot = nsName.Length; dot > 0; dot = nsName.LastIndexOf('.', dot - 1)) sp.Body.Add(new UsingStmt { Pos = pos, Namespace = nsName.Substring(0, dot) });
            if (Accept(";")) { while (Cur.Kind != Tk.Eof) AddTop(sp.Body, Statement(topLevel: true)); return sp; } // file-scoped
            Expect("{");
            while (!Accept("}"))
            {
                if (Cur.Kind == Tk.Eof) throw new SlimCsException("'}' が必要です", Cur.Pos);
                AddTop(sp.Body, Statement(topLevel: true));
            }
            return sp;
        }

        Stmt DeconstructionStmt(bool allVar, int pos, bool topLevel)
        {
            var targets = DeconTargets(allVar);
            Expect("=");
            var ds = Deconstruction(targets, Expression(), pos);
            EndStatement(topLevel);
            return ds;
        }

        Stmt Statement2(bool topLevel)
        {
            if (Is("[") && Peek(1).Kind == Tk.Ident) SkipAttributes();
            if (Cur.Kind == Tk.Ident && Cur.Text == "lock" && IsPunct(1, "(")) return ParseLock();
            if (Cur.Kind == Tk.Ident && Cur.Text == "yield" && Peek(1).Kind == Tk.Keyword && (Peek(1).Text == "return" || Peek(1).Text == "break"))
            {
                // `yield return e;` / `yield break;`: calls of $yield / $yieldbreak (Compiler.Iterators): every walker of the tree
                // sees an expression statement
                int ypos = Cur.Pos; Next();
                bool brk = Cur.Text == "break"; Next();
                var call = new CallExpr { Pos = ypos, Callee = new NameExpr { Pos = ypos, Name = brk ? "$yieldbreak" : "$yield" } };
                if (!brk) call.Args.Add(Expression());
                EndStatement(topLevel);
                return new ExprStmt { Pos = ypos, E = call };
            }
            {
                // `delegate R Name(T a, ...);`: Name is Func<T, ..., R> / Action<T, ...>
                int dk = 0;
                while (Peek(dk).Kind == Tk.Ident && TypeModifiers.Contains(Peek(dk).Text)) dk++;
                if (Peek(dk).Text == "delegate" && !IsPunct(dk + 1, "*") && !IsPunct(dk + 1, "(") && !IsPunct(dk + 1, "{")) { _p += dk; return DelegateDecl(); }
            }
            if ((Cur.Text == "unchecked" || Cur.Text == "checked") && Cur.Kind != Tk.Literal && IsPunct(1, "{"))
            {
                var ck = Next();
                return new CheckedStmt { Pos = ck.Pos, On = ck.Text == "checked", Body = Statement() };
            }
            if (Cur.Kind == Tk.Keyword && Cur.Text == "ref" && !IsPunct(1, "(")) return RefLocal();
            if (Cur.Kind == Tk.Ident && Cur.Text == "_" && IsPunct(1, "=") && !(_declared != null && _declared.Contains("_")) && !(_members != null && _members.Contains("_")))
            {
                // `_ = e;`: e evaluated into a hidden variable
                int dp = Next().Pos; Next();
                var dd = new DeclStmt { Pos = dp };
                dd.Vars.Add(("$discard" + _spanTemps++, Expression(), dp));
                EndStatement(topLevel);
                return dd;
            }
            if (Cur.Kind == Tk.Ident && _refs != null && _refs.Contains(Cur.Text) && IsPunct(1, "=") && Peek(2).Kind == Tk.Keyword && Peek(2).Text == "ref") return ParseRefReassign();
            if (Cur.Kind == Tk.Ident && Cur.Text == "const" && (Peek(1).Kind == Tk.Keyword || Peek(1).Kind == Tk.Ident) && Peek(2).Kind == Tk.Ident) Next(); // a local const: a variable // arithmetic is unchecked anyway (checked: not checked)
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
                        if (Cur.Kind == Tk.Eof) throw new SlimCsException("'}' が必要です", Cur.Pos);
                        var st = Statement();
                        if (st is SpliceStmt sps) b.Body.AddRange(sps.Body); else b.Body.Add(st);
                    }
                    Next();
                    FoldUsings(b.Body);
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
                    case "for": return ParseFor(pos);
                    case "foreach": return ParseForeach(pos);
                    case "switch": return ParseSwitch(pos);
                    case "try": return ParseTry(pos);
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
            if (tok.Kind == Tk.Keyword && tok.Text == "using") return ParseUsing(pos, topLevel);
            if (TypeDeclAt() is int k0 && k0 >= 0)
            {
                _p += k0; // modifiers
                if (Cur.Text == "enum") return SkipEnum();
                return ClassDecl();
            }
            if (Cur.Kind == Tk.Ident && Cur.Text == "namespace" && Peek(1).Kind == Tk.Ident) return ParseNamespace(pos);
            if (IsFuncDecl()) return FuncDecl();
            // var (a, b) = e;  =>  var `dN = e; var a = `dN.Item1; var b = `dN.Item2;
            if (Cur.Kind == Tk.Keyword && Cur.Text == "var" && IsPunct(1, "(") && Peek(2).Kind == Tk.Ident && (IsPunct(3, ",") || IsPunct(3, ")"))) { Next(); return DeconstructionStmt(true, pos, topLevel); }
            // (int a, string b) = e; / (a, b) = (b, a);  (declared and existing variables may mix)
            if (IsPunct(0, "(") && IsDeconstruction()) return DeconstructionStmt(false, pos, topLevel);
            if (IsDeclStart())
            {
                var d = Declaration();
                EndStatement(topLevel);
                return d;
            }
            var e = Expression();
            EndStatement(topLevel);
            if (e is AssignExpr { Op: "=", Target: SpanExpr st2 } sa) return SpanAssign(st2, sa.Value, pos);
            return new ExprStmt { Pos = pos, E = e };
        }

        static readonly HashSet<string> TypeModifiers = new HashSet<string> { "public", "private", "protected", "internal", "sealed", "static", "abstract", "partial", "readonly", "unsafe" };

        /// <summary>Modifiers then `class Name` / `enum Name`: the number of modifier tokens, else -1.</summary>
        int TypeDeclAt()
        {
            int k = 0;
            while (Peek(k).Kind == Tk.Ident && TypeModifiers.Contains(Peek(k).Text)) k++;
            var t = Peek(k);
            if (t.Kind == Tk.Ident && (t.Text == "class" || t.Text == "enum") && Peek(k + 1).Kind == Tk.Ident && (IsPunct(k + 2, "{") || IsPunct(k + 2, ":"))) return k;
            return -1;
        }

        /// <summary>`enum E { A, B = 2 }`: its values were read by Scan (E.A is a constant, E is int).</summary>
        Stmt SkipEnum()
        {
            int pos = Next().Pos; var name = Next();
            if (Accept(":")) TypeRef(out _, out _);
            Expect("{");
            while (!Accept("}")) Next();
            Accept(";");
            return new EnumDeclStmt { Pos = pos, Name = name.Text, Values = ScanOf.Enums.TryGetValue(name.Text, out var vals) ? vals : null };
        }

        internal static Stmt UsingOf(UsingDeclStmt u) => MakeUsing(u.Decl, new BlockStmt { Pos = u.Pos }, u.Pos);

        /// <summary>{ decl; try body finally { ((IDisposable)x)?.Dispose(); } }</summary>
        static Stmt MakeUsing(DeclStmt decl, Stmt body, int pos)
        {
            var hole = new HoleExpr { Pos = pos };
            var dispose = new NullCondExpr
            {
                Pos = pos, Hole = hole,
                Target = new CastExpr { Pos = pos, To = typeof(IDisposable), Operand = new NameExpr { Pos = pos, Name = decl.Vars[0].Name } },
                Access = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = hole, Name = "Dispose" } },
            };
            var fin = new BlockStmt { Pos = pos };
            fin.Body.Add(new ExprStmt { Pos = pos, E = dispose });
            var tryBody = body as BlockStmt;
            if (tryBody == null) { tryBody = new BlockStmt { Pos = pos }; tryBody.Body.Add(body); }
            var outer = new BlockStmt { Pos = pos };
            outer.Body.Add(decl);
            outer.Body.Add(new TryStmt { Pos = pos, Try = tryBody, Finally = fin });
            return outer;
        }

        /// <summary>`using var x = e;` covers the statements after it in its list: they become the body of a using statement.</summary>
        static void FoldUsings(List<Stmt> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (!(list[i] is UsingDeclStmt u)) continue;
                var body = new BlockStmt { Pos = u.Pos };
                body.Body.AddRange(list.GetRange(i + 1, list.Count - i - 1));
                FoldUsings(body.Body);
                list.RemoveRange(i, list.Count - i);
                list.Add(MakeUsing(u.Decl, body, u.Pos));
                return;
            }
        }

        BlockStmt Block()
        {
            if (!Is("{")) throw new SlimCsException("'{' が必要です", Cur.Pos);
            return (BlockStmt)Statement();
        }

        // the final top-level statement may omit ';'
        void EndStatement(bool topLevel)
        {
            if (topLevel && Cur.Kind == Tk.Eof) return;
            Expect(";");
        }

        /// <summary>`[static] Type Name ( ... ) {` or `=>`: a local function.</summary>
        bool _declHead; // reading a method's return type: `T? Name(` is a nullable type, not a conditional

        bool IsFuncDecl()
        {
            int k = 0;
            while (Peek(k).Kind == Tk.Ident && (Peek(k).Text == "static" || Peek(k).Text == "async") && Peek(k + 1).Kind != Tk.Punct) k++;
            _declHead = true;
            try { k = Peek(k).Kind == Tk.Keyword && Peek(k).Text == "void" ? k + 1 : SkipTypeName(k); }
            finally { _declHead = false; }
            if (k < 0 || Peek(k).Kind != Tk.Ident || !IsPunct(k + 1, "(")) return false;
            int depth = 0;
            for (k++; ; k++)
            {
                var t = Peek(k);
                if (t.Kind == Tk.Eof) return false;
                if (t.Kind != Tk.Punct) continue;
                if (t.Text == "(") depth++;
                else if (t.Text == ")" && --depth == 0) break;
            }
            return IsPunct(k + 1, "{") || IsPunct(k + 1, "=>") || _abstractMember && IsPunct(k + 1, ";");
        }

        bool _abstractMember; // reading an abstract method: `R M(...);` (its body throws: an override runs instead)

        /// <summary>`T name = value`: calls that leave the parameter out pass value (see Compiler.FillDefaults).</summary>
        void ParamDefault(LambdaExpr lam, string name)
        {
            if (Accept("=")) (lam.Defaults ??= new Dictionary<string, Expr>())[name] = Conditional();
        }

        Stmt FuncDecl()
        {
            var sd = _declared; int md = sd?.Mark ?? 0;
            FuncDeclStmt fd;
            try { fd = FuncDecl2(); }
            finally { if (sd != null) { sd.Restore(md); _declared = sd; } }
            Declared(fd.Name);
            return fd;
        }

        bool _inAsync; // in the body of an async function: `await e` is an await (else a name)

        FuncDeclStmt FuncDecl2()
        {
            bool outerAsync = _inAsync;
            try { return FuncDecl2b(); }
            finally { _inAsync = outerAsync; }
        }

        FuncDeclStmt FuncDecl2b()
        {
            var outerSpans = _spans; var outerCells = _cells;
            var outerRefs = _refs;
            _spans = null; _cells = null; _refs = null; // a local function cannot use the span variables around it (C# cannot capture them either)
            try { return FuncDecl3(); }
            finally { _spans = outerSpans; _cells = outerCells; _refs = outerRefs; }
        }

        FuncDeclStmt FuncDecl3()
        {
            bool isAsync = false;
            while (Cur.Kind == Tk.Ident && (Cur.Text == "static" || Cur.Text == "async") && Peek(1).Kind != Tk.Punct) { if (Cur.Text == "async") isAsync = true; Next(); }
            _inAsync = isAsync;
            var fd = new FuncDeclStmt { Pos = Cur.Pos };
            if (Cur.Kind == Tk.Keyword && Cur.Text == "void") { Next(); fd.IsVoid = true; }
            else { _declHead = true; try { TypeRef(out fd.ReturnType, out fd.ReturnTypeName); } finally { _declHead = false; } }
            var name = Next();
            fd.Name = name.Text;
            fd.Pos = name.Pos;
            var lam = fd.Lambda = new LambdaExpr { Pos = name.Pos, Tokens = _t, TokenStart = _p, IsAsync = isAsync };
            Expect("(");
            var prologue = new List<Stmt>();
            if (Cur.Text == "this" && Cur.Kind != Tk.Literal && !IsPunct(1, ".") && !IsPunct(1, ",") && !IsPunct(1, ")")) { Next(); fd.IsExtension = true; }
            if (!Is(")"))
                do
                {
                    if (CellParam(lam)) continue;
                    if (Cur.Text == "params" && Cur.Kind != Tk.Literal) { Next(); lam.ParamsLast = true; }
                    TypeRef(out var pt, out var ptn);
                    var id = Next();
                    if (id.Kind != Tk.Ident) throw new SlimCsException("引数の名前が必要です", id.Pos);
                    if (SpanParam(lam, ptn, id, prologue)) continue;
                    if (ptn != null && ptn.EndsWith("?", System.StringComparison.Ordinal) && ScanOf.Structs.Contains(ptn.Substring(0, ptn.Length - 1))) { (_nullStructs ??= new HashSet<string>()).Add(id.Text); ptn = ptn.Substring(0, ptn.Length - 1); }
                    lam.Params.Add((id.Text, ptn, pt, id.Pos));
                    Declared(id.Text);
                    ParamDefault(lam, id.Text);
                } while (Accept(","));
            Expect(")");
            lam.ClassCtx = Ctx();
            if (Accept("=>")) { lam.BodyStart = _p; lam.Body = Expression(); Expect(";"); }
            else if (_abstractMember && Is(";"))
            {
                lam.Block = AbstractBody(fd.Name, Next().Pos);
            }
            else
            {
                int bs = _p; lam.Block = Block();
                if (!fd.IsVoid && prologue.Count == 0) SingleReturn(lam, bs);
                if (lam.Block != null && prologue.Count == 0) { lam.BlockStart = bs; lam.BlockEnd = _p; }
            }
            AddPrologue(lam, prologue, fd.IsVoid);
            return fd;
        }

        // ---- script classes ----

        /// <summary>`class E : HostException { E(params) : base(params) { } ... }`: E becomes that host exception type
        /// (scripts cannot derive from host classes; catch (E) then catches every exception of the base type).</summary>
        Stmt ExceptionAlias(ClassDeclStmt cd)
        {
            Expect("{");
            while (!Accept("}"))
            {
                while (Cur.Kind == Tk.Ident && Modifiers.Contains(Cur.Text)) Next();
                var at = Cur;
                if (!(Cur.Text == cd.Name && IsPunct(1, "("))) throw new SlimCsException("例外クラスには base に渡すだけのコンストラクタしか書けません", at.Pos);
                Next(); Next();
                var ps = new List<string>();
                while (!Accept(")")) { TypeRef(out _, out _); ps.Add(Next().Text); if (Accept("=")) Conditional(); Accept(","); }
                var args = new List<string>();
                if (Accept(":"))
                {
                    if (Next().Text != "base") throw new SlimCsException("例外クラスのコンストラクタは base(...) だけ呼べます", at.Pos);
                    Expect("(");
                    while (!Accept(")")) { args.Add(Next().Text); Accept(","); }
                }
                Expect("{");
                if (!Accept("}") || !System.Linq.Enumerable.SequenceEqual(ps, args)) throw new SlimCsException("例外クラスのコンストラクタは引数をそのまま base に渡すだけにしてください", at.Pos);
            }
            return new TypeAliasStmt { Pos = cd.Pos, Name = cd.Name, AliasOf = cd.Bases[0] };
        }

        static readonly HashSet<string> Modifiers = new HashSet<string> { "public", "private", "protected", "internal", "readonly", "sealed", "override", "virtual", "abstract", "new", "event", "unsafe", "extern", "volatile" }; // event: a field-like event is a delegate field; override: of object (ToString, Equals): a script method script calls see

        /// <summary>`class Name { fields; Name(params) { } methods }` (no static members, no inheritance).</summary>
        Stmt ClassDecl()
        {
            Next(); // class
            var nameTok = Next();
            var cd = new ClassDeclStmt { Pos = nameTok.Pos, Name = nameTok.Text, IsStruct = ScanOf.Structs.Contains(nameTok.Text), IsInterface = ScanOf.Interfaces.Contains(nameTok.Text) };
            if (Accept(":"))
                do
                {
                    TypeRef(out var bt, out var bn);
                    var b = bn ?? bt?.FullName ?? "";
                    int dot = b.LastIndexOf('.');
                    if (dot >= 0 && b.IndexOf('<') < 0 && ScanOf.Classes.Contains(b.Substring(dot + 1))) b = b.Substring(dot + 1); // Contracts.IFoo: the script's IFoo
                    cd.Bases.Add(b);
                } while (Accept(","));
            if (cd.Bases.Count > 0 && ScanOf.Classes.Contains(cd.Bases[0]) && !ScanOf.Interfaces.Contains(cd.Bases[0])) cd.BaseClass = cd.Bases[0];
            if (cd.Bases.Count == 1 && cd.Bases[0].EndsWith("Exception", System.StringComparison.Ordinal) && cd.Bases[0] != "Exception" && cd.Bases[0] != "System.Exception" && !ScanOf.Classes.Contains(cd.Bases[0])) return ExceptionAlias(cd); // (Exception itself: a script class over ScriptExceptionRelay)
            Expect("{");
            int start = _p;
            var outerStatics = _statics;
            // static members: top-level names "Class.Member"; a nested class also sees its outer classes' ones
            _statics = outerStatics != null ? new Dictionary<string, string>(outerStatics) : new Dictionary<string, string>();
            try
            {
                // pass 1: the member names (a method may use a field declared below it)
                var members = new HashSet<string>();
                // a base class's members: bare names in this class's methods reach them too
                var seen = new HashSet<string>();
                for (var b = cd.BaseClass; b != null && seen.Add(b); b = ScanOf.Base.TryGetValue(b, out var bb) && ScanOf.Classes.Contains(bb) ? bb : null)
                    if (ScanOf.Members.TryGetValue(b, out var bm))
                    {
                        members.UnionWith(bm.Inst);
                        foreach (var sn in bm.Static) if (!_statics.ContainsKey(sn)) _statics[sn] = b + "." + sn;
                    }
                ClassMembers(cd, members, collectOnly: true);
                // pass 2: parse again with the names known (bare names become this.X / Class.X)
                _p = start;
                cd.Fields.Clear(); cd.Methods.Clear();
                ClassMembers(cd, members, collectOnly: false);
            }
            finally { _statics = outerStatics; }
            return cd;
        }

        /// <summary>
        /// After `Type Name`: `{ get; set; }` (auto: false, the caller makes a field) or accessors with bodies / `=> expr`
        /// (true: methods get_Name / set_Name(value) are added).
        /// </summary>
        /// <summary>A body `{ return expr; }` parsed at token blockStart: the same as `=> expr` (calls may inline it).</summary>
        static void SingleReturn(LambdaExpr lam, int blockStart)
        {
            if (lam.Block is BlockStmt { Body: { Count: 1 } b } && b[0] is ReturnStmt { Value: { } v })
            {
                lam.Body = v; lam.Block = null; lam.BodyStart = blockStart + 2; // after `{ return`
            }
        }

        /// <summary>`T this[int i] { get ... set ... }` / `=> expr`: the methods get_Item(i) / set_Item(i, value).</summary>
        void Indexer(ClassDeclStmt cd, Type? ft, string? ftn, bool isAbstract = false)
        {
            var at = Next(); // this
            Expect("[");
            var ps = new List<(string, string?, Type?, int)>();
            do { TypeRef(out var pt, out var ptn); var id = Next(); ps.Add((id.Text, ptn, pt, id.Pos)); } while (Accept(","));
            Expect("]");
            FuncDeclStmt Acc(bool isGet, int pos)
            {
                var sd = _declared; int md = sd?.Mark ?? 0;
                var fd = new FuncDeclStmt { Pos = pos, Name = isGet ? "get_Item" : "set_Item", IsVoid = !isGet, ReturnType = isGet ? ft : null, ReturnTypeName = isGet ? ftn : null };
                var lam = fd.Lambda = new LambdaExpr { Pos = pos, Tokens = _t, TokenStart = _p };
                foreach (var p in ps) { lam.Params.Add(p); Declared(p.Item1); }
                if (!isGet) { lam.Params.Add(("value", ftn, ft, pos)); Declared("value"); }
                lam.ClassCtx = Ctx();
                if (isAbstract && Accept(";")) lam.Block = AbstractBody("this[]", pos);
                else if (Accept("=>"))
                {
                    if (isGet) { lam.BodyStart = _p; lam.Body = Expression(); }
                    else { var b = new BlockStmt { Pos = Cur.Pos }; var e = Expression(); b.Body.Add(new ExprStmt { Pos = e.Pos, E = e }); lam.Block = b; }
                    Expect(";");
                }
                else { int bs = _p; lam.Block = Block(); if (isGet) SingleReturn(lam, bs); if (lam.Block != null) { lam.BlockStart = bs; lam.BlockEnd = _p; } } // (the tokens: inlining re-parses them)
                if (sd != null) { sd.Restore(md); _declared = sd; }
                cd.Methods.Add((fd.Name, fd));
                return fd;
            }
            if (Is("=>")) { Acc(true, at.Pos); return; }
            Expect("{");
            while (!Accept("}"))
            {
                while (Cur.Kind == Tk.Ident && Modifiers.Contains(Cur.Text)) Next();
                var acc = Next();
                if (acc.Text != "get" && acc.Text != "set") throw new SlimCsException("get か set が必要です", acc.Pos);
                Acc(acc.Text == "get", acc.Pos);
            }
        }

        /// <summary>`{ throw new NotSupportedException("abstract member X"); }`: the body of an abstract member (an override runs instead).</summary>
        static BlockStmt AbstractBody(string name, int at)
        {
            var nse = new NewExpr { Pos = at, TypeName = "System.NotSupportedException" };
            nse.Args.Add(new LitExpr { Pos = at, Value = "abstract member " + name, Type = typeof(string) });
            return new BlockStmt { Pos = at, Body = { new ThrowStmt { Pos = at, Value = nse } } };
        }

        bool Property(ClassDeclStmt cd, Token pn, Type? ft, string? ftn, List<Stmt> inits, bool isAbstract = false)
        {
            FuncDeclStmt Accessor(string name, bool isGet, int pos)
            {
                var fd = new FuncDeclStmt { Pos = pos, Name = name, IsVoid = !isGet, ReturnType = isGet ? ft : null, ReturnTypeName = isGet ? ftn : null };
                var lam = fd.Lambda = new LambdaExpr { Pos = pos, Tokens = _t, TokenStart = _p };
                if (!isGet) { lam.Params.Add(("value", ftn, ft, pos)); Declared("value"); }
                lam.ClassCtx = Ctx();
                return fd;
            }
            if (Accept("=>"))
            {
                var g = Accessor("get_" + pn.Text, true, pn.Pos);
                g.Lambda.BodyStart = _p;
                g.Lambda.Body = Expression();
                Expect(";");
                cd.Methods.Add((g.Name, g));
                cd.Props.Add((ftn, ft, pn.Text, true, false, pn.Pos));
                return true;
            }
            Expect("{");
            int save = _p;
            bool auto = true;
            while (!Is("}"))
            {
                while (Cur.Kind == Tk.Ident && Modifiers.Contains(Cur.Text)) Next();
                var acc = Next();
                if (acc.Kind != Tk.Ident || (acc.Text != "get" && acc.Text != "set")) throw new SlimCsException("get か set が必要です", acc.Pos);
                if (!Accept(";")) { auto = false; break; }
            }
            _p = save;
            if (auto && isAbstract)
            {
                bool g = false, st = false;
                while (!Accept("}"))
                {
                    while (Cur.Kind == Tk.Ident && Modifiers.Contains(Cur.Text)) Next();
                    var acc = Next(); Expect(";");
                    var sd = _declared; int md = sd?.Mark ?? 0;
                    var f = Accessor((acc.Text == "get" ? "get_" : "set_") + pn.Text, acc.Text == "get", acc.Pos);
                    f.Lambda.Block = AbstractBody(pn.Text, acc.Pos);
                    if (sd != null) { sd.Restore(md); _declared = sd; }
                    if (acc.Text == "get") g = true; else st = true;
                    cd.Methods.Add((f.Name, f));
                }
                cd.Props.Add((ftn, ft, pn.Text, g, st, pn.Pos));
                return true;
            }
            if (auto) { while (!Accept("}")) Next(); return false; }
            bool hasGet = false, hasSet = false;
            while (!Accept("}"))
            {
                while (Cur.Kind == Tk.Ident && Modifiers.Contains(Cur.Text)) Next();
                var acc = Next();
                bool isGet = acc.Text == "get";
                if (Is(";")) throw new SlimCsException("自動実装の get / set と本体のある get / set は混ぜられません", acc.Pos);
                var sd = _declared; int md = sd?.Mark ?? 0;
                var f = Accessor((isGet ? "get_" : "set_") + pn.Text, isGet, acc.Pos);
                if (Accept("=>"))
                {
                    if (isGet) { f.Lambda.BodyStart = _p; f.Lambda.Body = Expression(); }
                    else { var b = new BlockStmt { Pos = Cur.Pos }; var e = Expression(); b.Body.Add(new ExprStmt { Pos = e.Pos, E = e }); f.Lambda.Block = b; }
                    Expect(";");
                }
                else { int bs = _p; f.Lambda.Block = Block(); if (isGet) SingleReturn(f.Lambda, bs); if (f.Lambda.Block != null) { f.Lambda.BlockStart = bs; f.Lambda.BlockEnd = _p; } }
                if (sd != null) { sd.Restore(md); _declared = sd; }
                if (isGet) hasGet = true; else hasSet = true;
                cd.Methods.Add((f.Name, f));
            }
            cd.Props.Add((ftn, ft, pn.Text, hasGet, hasSet, pn.Pos));
            return true;
        }

        Dictionary<string, string>? _statics;
        bool _inStatic; // parsing a static method of a class

        /// <summary>A script interface the class lists (or one it extends) declares member name.</summary>
        bool InterfaceMember(ClassDeclStmt cd, string name)
        {
            var seen = new HashSet<string>();
            var todo = new List<string>(cd.Bases);
            for (int i = 0; i < todo.Count; i++)
            {
                var b = todo[i];
                if (!seen.Add(b) || !ScanOf.Interfaces.Contains(b)) continue;
                if (ScanOf.Members.TryGetValue(b, out var m) && m.Inst.Contains(name)) return true;
                if (ScanOf.Base.TryGetValue(b, out var bb)) todo.Add(bb);
            }
            return false;
        }

        /// <summary>get_P() =&gt; this.field; set_P(value) { this.field = value; }</summary>
        void AutoAccessors(ClassDeclStmt cd, Token pn, Type? ft, string? ftn, string field)
        {
            int at = pn.Pos;
            MemberExpr F() => new MemberExpr { Pos = at, Target = new NameExpr { Pos = at, Name = "this" }, Name = field };
            var g = new FuncDeclStmt { Pos = at, Name = "get_" + pn.Text, ReturnType = ft, ReturnTypeName = ftn };
            g.Lambda = new LambdaExpr { Pos = at, Tokens = _t, TokenStart = _p, Body = F(), ClassCtx = Ctx() };
            var st = new FuncDeclStmt { Pos = at, Name = "set_" + pn.Text, IsVoid = true };
            st.Lambda = new LambdaExpr { Pos = at, Tokens = _t, TokenStart = _p, ClassCtx = Ctx() };
            st.Lambda.Params.Add(("value", ftn, ft, at));
            st.Lambda.Block = new BlockStmt { Pos = at, Body = { new ExprStmt { Pos = at, E = new AssignExpr { Pos = at, Op = "=", Target = F(), Value = new NameExpr { Pos = at, Name = "value" } } } } };
            cd.Methods.Add((g.Name, g)); cd.Methods.Add((st.Name, st));
            cd.Props.Add((ftn, ft, pn.Text, true, true, at));
        }

        void SkipBalanced()
        {
            int depth = 0;
            do
            {
                if (Cur.Kind == Tk.Eof) throw new SlimCsException("'}' が必要です", Cur.Pos);
                var t = Next();
                if (t.Kind == Tk.Punct && t.Text == "{") depth++;
                else if (t.Kind == Tk.Punct && t.Text == "}") depth--;
            } while (depth > 0);
        }

        /// <summary>A constructor: `Name(params) [: this(..) / base(..)] body` (a chained call first in its body).</summary>
        FuncDeclStmt Constructor(ClassDeclStmt cd, HashSet<FuncDeclStmt> chained, HashSet<FuncDeclStmt> baseChained)
        {
            var name = Next();
            var ctor = new FuncDeclStmt { Pos = name.Pos, Name = cd.Name + "..ctor", IsVoid = true };
            var lam = ctor.Lambda = new LambdaExpr { Pos = name.Pos, Tokens = _t, TokenStart = _p };
            Expect("(");
            var prologue = new List<Stmt>();
            var outerSpans = _spans; var outerCells = _cells;
            _spans = null; _cells = null; var outerRefs = _refs; _refs = null;
            if (!Is(")"))
                do
                {
                    if (CellParam(lam)) continue;
                    if (Cur.Text == "params" && Cur.Kind != Tk.Literal) { Next(); lam.ParamsLast = true; }
                    TypeRef(out var pt, out var ptn);
                    var id = Next();
                    if (id.Kind != Tk.Ident) throw new SlimCsException("引数の名前が必要です", id.Pos);
                    if (SpanParam(lam, ptn, id, prologue)) continue;
                    lam.Params.Add((id.Text, ptn, pt, id.Pos));
                    Declared(id.Text);
                    ParamDefault(lam, id.Text);
                } while (Accept(","));
            Expect(")");
            lam.ClassCtx = Ctx();
            CallExpr? chain = null;
            if (Accept(":"))
            {
                var kw = Next();
                bool hostBase = kw.Text == "base" && cd.BaseClass == null && cd.Bases.Count > 0; // a host base: its relay gets the arguments (Compiler.SetUpRelays)
                if (kw.Text != "this" && !(kw.Text == "base" && (cd.BaseClass != null || hostBase))) throw new SlimCsException("スクリプトのクラスのコンストラクタは : this(...) / : base(...) だけ呼べます", kw.Pos);
                chain = new CallExpr { Pos = kw.Pos, HasThis = !hostBase, Callee = Nm(hostBase ? "`hostbase" : (kw.Text == "base" ? cd.BaseClass : cd.Name) + "..ctor", kw.Pos) };
                if (kw.Text == "base") baseChained.Add(ctor);
                if (!hostBase) chain.Args.Add(Nm("this", kw.Pos));
                var ca = new List<Expr>();
                Arguments(ca);
                chain.Args.AddRange(ca);
                if (kw.Text == "this" && ca.Count == 0 && ScanOf.Structs.Contains(cd.Name)) chain = null; // a struct's `: this()`: the zero value it already is
            }
            if (Accept("=>"))
            {
                var body = new BlockStmt { Pos = Cur.Pos };
                var e = Expression();
                body.Body.Add(new ExprStmt { Pos = e.Pos, E = e });
                Expect(";");
                lam.Block = body;
            }
            else
            {
                int bs = _p;
                lam.Block = Block();
                if (chain == null && prologue.Count == 0) { lam.BlockStart = bs; lam.BlockEnd = _p; } // inlinable (unset below when statements go in)
            }
            if (chain != null) { ((BlockStmt)lam.Block).Body.Insert(0, new ExprStmt { Pos = chain.Pos, E = chain }); if (!baseChained.Contains(ctor)) chained.Add(ctor); }
            AddPrologue(lam, prologue, true);
            _spans = outerSpans; _cells = outerCells; _refs = outerRefs;
            return ctor;
        }

        /// <summary>After a class's members: its constructors get the field initializers and the base's `base()`, then every
        /// method takes `this` first and is named "Class.M".</summary>
        void FinishConstructors(ClassDeclStmt cd, List<FuncDeclStmt> ctors, HashSet<FuncDeclStmt> chained, HashSet<FuncDeclStmt> baseChained, List<Stmt> inits)
        {
            // the constructor: field initializers first; a class without one gets an empty one (new T() always calls it)
            if (ctors.Count == 0)
            {
                var c0 = new FuncDeclStmt { Pos = cd.Pos, Name = cd.Name + "..ctor", IsVoid = true };
                c0.Lambda = new LambdaExpr { Pos = cd.Pos, Block = new BlockStmt { Pos = cd.Pos } };
                ctors.Add(c0);
            }
            // a derived class: every constructor that names no other one calls the base's `base()` first (after the field initializers)
            if (cd.BaseClass != null)
                foreach (var c in ctors)
                    if (!chained.Contains(c) && !baseChained.Contains(c))
                    {
                        var bc = new CallExpr { Pos = c.Pos, HasThis = true, Callee = Nm(cd.BaseClass + "..ctor", c.Pos) };
                        bc.Args.Add(Nm("this", c.Pos));
                        ((BlockStmt)c.Lambda.Block!).Body.Insert(0, new ExprStmt { Pos = c.Pos, E = bc });
                    }
            foreach (var c in ctors) if (inits.Count > 0 || cd.BaseClass != null) c.Lambda.BlockStart = c.Lambda.BlockEnd = -1; // (a re-parse would lose them)
            if (ctors.Count == 1) ((BlockStmt)ctors[0].Lambda.Block!).Body.InsertRange(0, inits);
            else if (inits.Count > 0)
            {
                // several constructors: the field initializers once, in a method each (unchained) constructor calls first
                var ini = new FuncDeclStmt { Pos = cd.Pos, Name = "..init", IsVoid = true };
                var ib = new BlockStmt { Pos = cd.Pos };
                ib.Body.AddRange(inits);
                ini.Lambda = new LambdaExpr { Pos = cd.Pos, Block = ib };
                cd.Methods.Add(("..init", ini));
                foreach (var c in ctors)
                    if (!chained.Contains(c))
                    {
                        var call = new CallExpr { Pos = c.Pos, Callee = Nm(cd.Name + "...init", c.Pos) };
                        call.Args.Add(Nm("this", c.Pos));
                        ((BlockStmt)c.Lambda.Block!).Body.Insert(0, new ExprStmt { Pos = c.Pos, E = call });
                    }
            }
            for (int ci = ctors.Count - 1; ci >= 0; ci--) cd.Methods.Insert(0, (".ctor", ctors[ci]));
            // every method: `this` first
            foreach (var (mname, f) in cd.Methods)
            {
                f.Lambda.Params.Insert(0, ("this", cd.Name, null, f.Pos));
                if (mname != ".ctor") f.Name = cd.Name + "." + mname;
            }
        }

        /// <summary>`this.field = init;` (a field initializer, run by the constructor).</summary>
        static Stmt FieldInit(int pos, string field, Expr init) =>
            new ExprStmt { Pos = pos, E = new AssignExpr { Pos = pos, Op = "=", Target = new MemberExpr { Pos = pos, Target = new NameExpr { Pos = pos, Name = "this" }, Name = field }, Value = init } };

        void ClassMembers(ClassDeclStmt cd, HashSet<string> members, bool collectOnly)
        {
            var inits = new List<Stmt>();
            var ctors = new List<FuncDeclStmt>(); // overloads: Compiler.PickScriptOverload
            var chained = new HashSet<FuncDeclStmt>(); // `: this(...)`: the other constructor runs the field initializers
            var baseChained = new HashSet<FuncDeclStmt>(); // `: base(...)`
            var oldMembers = _members; var oldDeclared = _declared;
            try
            {
                while (!Accept("}"))
                {
                    if (Cur.Kind == Tk.Eof) throw new SlimCsException("'}' が必要です", Cur.Pos);
                    SkipAttributes();
                    if (TypeDeclAt() is int tk && tk >= 0)
                    {
                        // a nested class / enum: a top-level one (its name stays as it is)
                        if (collectOnly) { _p += tk; Next(); Next(); while (!Is("{")) Next(); SkipBalanced(); Accept(";"); continue; }
                        var om = _members; var od = _declared;
                        _members = null; _declared = null;
                        try { _hoisted.Add(Statement()); }
                        finally { _members = om; _declared = od; }
                        continue;
                    }
                    SkipAttributes();
                    bool isStatic = false, isConst = false, isVirtual = false;
                    while (Cur.Kind == Tk.Ident && (Modifiers.Contains(Cur.Text) || Cur.Text == "static" || Cur.Text == "const")
                        || Cur.Kind == Tk.Keyword && Cur.Text == "new" && (Peek(1).Kind == Tk.Ident || Peek(1).Kind == Tk.Keyword)) // new: hides a base member
                    {
                        var mt = Next();
                        if (mt.Text == "virtual" || mt.Text == "override" || mt.Text == "abstract") isVirtual = true;
                        if (mt.Text == "abstract") _abstractMember = true;
                        if (mt.Text == "static" || mt.Text == "const") isStatic = true;
                        if (mt.Text == "const") isConst = true;
                    }
                    _members = collectOnly ? null : members;
                    _declared = collectOnly ? null : new ScopedSet { "this" };
                    if (isStatic) { StaticMember(cd, collectOnly, isConst); continue; }
                    if (Cur.Text == "delegate" && !IsPunct(1, "*") && !IsPunct(1, "(") && !IsPunct(1, "{"))
                    {
                        // a delegate type declared in the class: Func / Action as at the top level (its name is global)
                        var dd = DelegateDecl();
                        if (!collectOnly) _hoisted.Add(dd);
                        continue;
                    }
                    if (Cur.Kind == Tk.Ident && Cur.Text == cd.Name && IsPunct(1, "(")) { ctors.Add(Constructor(cd, chained, baseChained)); continue; }
                    if (IsFuncDecl())
                    {
                        FuncDeclStmt fd;
                        try { fd = FuncDecl2(); } finally { _abstractMember = false; }
                        fd.IsVirtual = isVirtual;
                        members.Add(fd.Name);
                        cd.Methods.Add((fd.Name, fd));
                        continue;
                    }
                    // fields: Type a [= init], b [= init];   properties: Type P { get; set; } [= init]  /  Type P => expr;
                    TypeRef(out var ft, out var ftn);
                    bool isAbstract = _abstractMember; _abstractMember = false;
                    int firstAcc = cd.Methods.Count;
                    if (Cur.Text == "this" && IsPunct(1, "["))
                    {
                        Indexer(cd, ft, ftn, isAbstract);
                        if (isVirtual) for (int i = firstAcc; i < cd.Methods.Count; i++) cd.Methods[i].Func.IsVirtual = true;
                        continue;
                    }
                    if (Cur.Kind == Tk.Ident && (IsPunct(1, "{") || IsPunct(1, "=>")))
                    {
                        var pn = Next();
                        members.Add(pn.Text);
                        if (Property(cd, pn, ft, ftn, inits, isAbstract)) // with accessor bodies (abstract: accessors that throw)
                        {
                            if (isVirtual) for (int i = firstAcc; i < cd.Methods.Count; i++) cd.Methods[i].Func.IsVirtual = true;
                            continue;
                        }
                        // auto property: a field (and its initializer); one an interface declares: a field <P>k and accessors
                        // (calls through the interface go to get_P / set_P: Compiler.VirtualCall)
                        bool viaIface = InterfaceMember(cd, pn.Text);
                        string field = viaIface ? "<" + pn.Text + ">k" : pn.Text;
                        cd.Fields.Add((ftn, ft, field, pn.Pos));
                        if (viaIface) AutoAccessors(cd, pn, ft, ftn, field);
                        if (Accept("="))
                        {
                            inits.Add(FieldInit(pn.Pos, field, VarInit(ft, ftn)));
                            Expect(";");
                        }
                        continue;
                    }
                    do
                    {
                        var id = Next();
                        if (id.Kind != Tk.Ident) throw new SlimCsException("フィールドの名前が必要です", id.Pos);
                        members.Add(id.Text);
                        cd.Fields.Add((ftn, ft, id.Text, id.Pos));
                        if (Accept("="))
                        {
                            inits.Add(FieldInit(id.Pos, id.Text, VarInit(ft, ftn)));
                        }
                    } while (Accept(","));
                    Expect(";");
                }
            }
            finally { _members = oldMembers; _declared = oldDeclared; }
            if (collectOnly) { cd.Props.Clear(); return; }
            FinishConstructors(cd, ctors, chained, baseChained, inits);
        }

        bool IsDeclStart()
        {
            if (Cur.Kind == Tk.Keyword)
                return (Cur.Text == "var" || TypeKeyword(Cur.Text) != null) && Peek(SkipPointer(SkipNullable(SkipBrackets(SkipNullable(1))))).Kind == Tk.Ident
                    || Cur.Text == "void" && IsPunct(1, "*") && Peek(SkipPointer(1)).Kind == Tk.Ident;
            if (IsPunct(0, "("))
            {
                // a tuple type: (int, (string, int))[] name = / ; / ,
                int depth = 0, q = 0;
                bool comma = false; // ((int)a is a cast)
                for (; ; q++)
                {
                    var t = Peek(q);
                    if (t.Kind == Tk.Eof || t.Kind == Tk.Punct && t.Text is ";" or "{" or "}" or "=") return false;
                    if (t.Kind == Tk.Punct && t.Text == "(") depth++;
                    else if (t.Kind == Tk.Punct && t.Text == ")" && --depth == 0) break;
                    else if (depth == 1 && t.Kind == Tk.Punct && t.Text == ",") comma = true;
                }
                if (!comma) return false;
                q = SkipBrackets(SkipNullable(q + 1));
                if (Peek(q).Kind != Tk.Ident) return false;
                var after2 = Peek(q + 1);
                return after2.Kind == Tk.Eof || (after2.Kind == Tk.Punct && (after2.Text == "=" || after2.Text == ";" || after2.Text == ","));
            }
            if (Cur.Kind != Tk.Ident) return false;
            if (_inAsync && Cur.Text == "await") return false; // `await x;` in an async function: an await, not a declaration
            // TypeName(.Ident)*(<args>)?([])* Ident ( '=' | ';' | ',' )
            int k = SkipTypeName(0) - 1;
            if (k < 0 || Peek(k + 1).Kind != Tk.Ident) return false;
            var after = Peek(k + 2);
            return after.Kind == Tk.Eof || (after.Kind == Tk.Punct && (after.Text == "=" || after.Text == ";" || after.Text == ","));
        }

        /// <summary>
        /// Whether the `?` at Peek(k) is the one of a nullable type (int? x, (int?)e, List&lt;int?&gt;) and not a conditional's:
        /// what follows cannot start an expression, or is the name a declaration gives.
        /// </summary>
        bool NullableAt(int k)
        {
            if (!IsPunct(k, "?")) return false;
            var t = Peek(k + 1);
            if (t.Kind == Tk.Eof) return true;
            if (t.Kind == Tk.Punct) return t.Text == ")" || t.Text == ">" || t.Text == ">>" || t.Text == "," || t.Text == ";" || t.Text == "[" || t.Text == "??";
            if (t.Kind != Tk.Ident) return false;
            var u = Peek(k + 2);
            return u.Kind == Tk.Eof || (u.Kind == Tk.Punct && (u.Text == "=" || u.Text == ";" || u.Text == "," || u.Text == ")" || u.Text == "=>" || u.Text == "{" || _declHead && u.Text == "("))
                || (u.Kind == Tk.Keyword && u.Text == "in");
        }

        /// <summary>At `?` `[`: whether a ':' at depth 0 follows the brackets (c ? [1, 2] : x: a conditional).</summary>
        bool CondAhead()
        {
            int depth = 0;
            for (int k = 1; ; k++)
            {
                var t = Peek(k);
                if (t.Kind == Tk.Eof) return false;
                if (t.Kind != Tk.Punct) continue;
                if (t.Text is "(" or "[" or "{") depth++;
                else if (t.Text is ")" or "]" or "}") { if (--depth < 0) return false; }
                else if (depth == 0 && t.Text == ":") return true;
                else if (depth == 0 && t.Text is ";" or "," or "?") return false;
            }
        }

        /// <summary>The `*`s of a pointer type (T*, T**): SlimCs reads a pointer as an IntPtr.</summary>
        bool AcceptPointer() { bool any = false; while (Is("*") && Cur.Kind == Tk.Punct) { Next(); any = true; } return any; }

        int SkipPointer(int k) { while (IsPunct(k, "*")) k++; return k; }

        void SkipAngles() { int depth = 0; do { if (Is("<")) depth++; else if (Is(">")) depth--; else if (Is(">>")) depth -= 2; Next(); } while (depth > 0 && Cur.Kind != Tk.Eof); }

        int SkipNullable(int k) => NullableAt(k) ? k + 1 : k;

        /// <summary>Consumes the `?` of a nullable type.</summary>
        bool AcceptNullable() { if (!NullableAt(0)) return false; _p++; return true; }

        static Type NullableOf(Type t) => t.IsValueType && Nullable.GetUnderlyingType(t) == null ? typeof(Nullable<>).MakeGenericType(t) : t;

        int SkipBrackets(int k)
        {
            while (true)
            {
                if (IsPunct(k, "[") && IsPunct(k + 1, "]")) k += 2;
                else if (IsPunct(k, "[") && IsPunct(k + 1, ",") && IsPunct(k + 2, "]")) k += 3; // T[,]
                else return k;
            }
        }

        Type ArraySuffix(Type t)
        {
            while (true)
            {
                if (Is("[") && IsPunct(1, "]")) { _p += 2; t = t.MakeArrayType(); }
                else if (Is("[") && IsPunct(1, ",") && IsPunct(2, "]")) { _p += 3; t = typeof(Array2<>).MakeGenericType(t); } // T[,]
                else return t;
            }
        }

        string ArraySuffixName()
        {
            var s = "";
            while (true)
            {
                if (Is("[") && IsPunct(1, "]")) { _p += 2; s += "[]"; }
                else if (Is("[") && IsPunct(1, ",") && IsPunct(2, "]")) { _p += 3; s += "[,]"; } // (Compiler.ResolveType: Array2<T>)
                else return s;
            }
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
                    else if (t.Text != "," && t.Text != "." && t.Text != "[" && t.Text != "]" && t.Text != "?" && t.Text != "(" && t.Text != ")") return -1; // ( ): tuple types
                    if (depth == 0) return k + 1;
                    if (depth < 0) return -1;
                }
                else if (t.Kind != Tk.Ident && !(t.Kind == Tk.Keyword && TypeKeyword(t.Text) != null)) return -1;
            }
        }

        /// <summary>Index after a type name (Ident(.Ident)*&lt;args&gt;?([])*) starting at Peek(k), or -1.</summary>
        /// <summary>`(T a, U b)` at Peek(k): the index after it, or -1.</summary>
        int SkipTupleType(int k)
        {
            int commas = 0;
            for (k++; ; )
            {
                k = SkipTypeName(k);
                if (k < 0) return -1;
                if (Peek(k).Kind == Tk.Ident) k++;
                if (IsPunct(k, ",")) { commas++; k++; continue; }
                if (IsPunct(k, ")") && commas > 0) return SkipNullable(SkipBrackets(SkipNullable(k + 1)));
                return -1;
            }
        }

        /// <summary>`(T a, U b)`: "System.ValueTuple&lt;T#a,U#b&gt;" (an element's name after '#': the type keeps it, ScriptGenericType.Names).</summary>
        string TupleTypeName(bool arraySuffix = true)
        {
            Expect("(");
            var parts = new List<string>();
            do
            {
                parts.Add(Is("(") ? TupleTypeName() : TypeArg());
                if (Cur.Kind == Tk.Ident) parts[parts.Count - 1] += "#" + Next().Text;
            } while (Accept(","));
            Expect(")");
            return "System.ValueTuple<" + string.Join(",", parts) + ">" + (AcceptNullable() ? "?" : "") + (arraySuffix ? ArraySuffixName() : "");
        }

        int SkipTypeName(int k, bool nested = true)
        {
            if (IsPunct(k, "(")) return SkipTupleType(k);
            if (Peek(k).Kind == Tk.Keyword && Peek(k).Text == "void" && IsPunct(k + 1, "*")) return SkipPointer(k + 1);
            if (Peek(k).Kind == Tk.Keyword) return TypeKeyword(Peek(k).Text) != null ? SkipPointer(SkipNullable(SkipBrackets(SkipNullable(k + 1)))) : -1;
            if (Peek(k).Kind != Tk.Ident) return -1;
            while (IsPunct(k + 1, ".") && Peek(k + 2).Kind == Tk.Ident) k += 2;
            int a = k + 1;
            k = SkipTypeArgs(a);
            if (k < 0) return -1;
            if (nested && k > a) while (IsPunct(k, ".") && Peek(k + 1).Kind == Tk.Ident) k += 2; // Dictionary<K, V>.KeyCollection
            return SkipPointer(SkipNullable(SkipBrackets(SkipNullable(k))));
        }

        /// <summary>`Name.Name&lt;T, U&gt;` as a string the compiler resolves (no array suffix).</summary>
        string GenericName(bool nested = false)
        {
            var name = QualifiedName();
            // N.X of a script namespace: X (namespaces are flattened)
            for (int dot; (dot = name.IndexOf('.')) > 0 && ScanOf.Namespaces.Contains(name.Substring(0, dot));) name = name.Substring(dot + 1);
            if (!Is("<")) return name;
            Next();
            var args = new List<string>();
            do args.Add(TypeArg()); while (Accept(","));
            CloseTypeArgs();
            var full = name + "<" + string.Join(",", args) + ">";
            // a type position: Dictionary<K, V>.KeyCollection (in an expression `Memory<byte>.Empty` is a member)
            while (nested && Is(".") && Peek(1).Kind == Tk.Ident) { Next(); full += "." + Next().Text; }
            return full;
        }

        /// <summary>Consumes '&gt;'; a '&gt;&gt;' (List&lt;List&lt;int&gt;&gt;) is split into two tokens in place.</summary>
        void CloseTypeArgs()
        {
            if (Is(">>"))
            {
                int pos = Cur.Pos;
                _t[_p] = new Token(Tk.Punct, ">", null, pos + 1);
                _t.Insert(_p, new Token(Tk.Punct, ">", null, pos));
                Tokens();
            }
            Expect(">");
        }

        /// <summary>A fresh copy of a lambda's AST (the binder annotates trees, so inference binds a copy).</summary>
        internal static LambdaExpr Reparse(LambdaExpr lam) => (LambdaExpr)Again(lam, lam.TokenStart, p => p.Lambda(lam.IsAsync));

        /// <summary>A fresh copy of a function's `=> expr` body (the AST of one use is bound in place: it cannot be shared).</summary>
        internal static BlockStmt ReparseBlock(LambdaExpr lam) => (BlockStmt)Again(lam, lam.BlockStart, p => p.Statement());

        internal static Expr ReparseBody(LambdaExpr lam) => (Expr)Again(lam, lam.BodyStart, p => p.Expression());

        /// <summary>
        /// Parses lam's tokens again from at. The class's declared names: one set per function, reused (a copy per re-parse
        /// was 2.6% of the self-compile): the names a parse adds are taken out after it (ScopedSet.Restore).
        /// </summary>
        static object Again(LambdaExpr lam, int at, Func<Parser, object> parse)
        {
            var c = lam.ClassCtx;
            ScopedSet? decl = null;
#if !SLIMCS // (self-compiled: LambdaExpr is the host's, its ScopedSet is not the script's)
            if (c != null) { decl = lam.DeclaredSet ?? new ScopedSet(c.Value.Declared); lam.DeclaredSet = null; } // (taken: a nested re-parse of the same function makes its own)
#else
            if (c != null) decl = new ScopedSet(c.Value.Declared);
#endif
            var r = parse(new Parser(lam.Tokens!) { _p = at, _members = c?.Members, _declared = decl, _statics = c?.Statics });
#if !SLIMCS
            if (decl != null) { decl.Restore(0); lam.DeclaredSet = decl; } // (not given back when the parse throws)
#endif
            return r;
        }

        (HashSet<string> Members, HashSet<string> Declared, Dictionary<string, string>? Statics)? Ctx() =>
            _members != null ? (_members, new HashSet<string>(_declared!), _statics) : ((HashSet<string>, HashSet<string>, Dictionary<string, string>?)?)null;

        /// <summary>
        /// `static` / `const` member of class cd: a top-level function / variable named "Class.Name" (no `this`). Pass 1 only
        /// records the name; pass 2 parses it into the hoisted statements.
        /// </summary>
        /// <summary>Class consts with a literal value ("Class.Name"): their uses become the literal (calls can then inline).</summary>
        Dictionary<string, object>? _constVals;

        static object? ConstValue(Expr? e, Type? t)
        {
            object? v = e is LitExpr { Value: { } lv } ? lv
                : e is UnaryExpr { Op: "-", Operand: LitExpr { Value: { } nv } } && nv is int or long or double or float ? (nv switch { int i => -i, long l => -l, double d => -d, float f => (object)(-f), _ => null })
                : null;
            if (v == null || t == null) return null;
            if (v.GetType() == t) return v;
            if (!t.IsPrimitive || !(v is IConvertible) || v is string || v is bool) return null;
            try { return Convert.ChangeType(v, t, System.Globalization.CultureInfo.InvariantCulture); }
            catch (Exception) { return null; }
        }

        Expr? ConstUse(string full, int pos) => _constVals != null && _constVals.TryGetValue(full, out var v) ? new LitExpr { Pos = pos, Value = v, Type = v.GetType() } : null;

        void StaticMember(ClassDeclStmt cd, bool collectOnly, bool isConst = false)
        {
            _staticClass = cd.Name;
            if (IsFuncDecl())
            {
                int at = _p;
                bool os = _inStatic; _inStatic = true; // (a static method's E(..) is the static E, not an instance one)
                FuncDeclStmt fd;
                try { fd = FuncDecl2(); } finally { _inStatic = os; }
                _statics![fd.Name] = cd.Name + "." + fd.Name;
                if (!collectOnly) { fd.Name = cd.Name + "." + fd.Name; _hoisted.Add(fd); }
                return;
            }
            if (cd.Name == Cur.Text && IsPunct(1, "(") && IsPunct(2, ")"))
            {
                // static Name() { ... }: with the class's static initializers (StaticInits), after its static fields
                Next(); Next(); Next();
                bool arrow = Is("=>");
                if (collectOnly) { if (arrow) { while (!Is(";") && Cur.Kind != Tk.Eof) { if (Is("{")) SkipBalanced(); else Next(); } Next(); } else SkipBalanced(); return; }
                var om = _members; var od = _declared;
                _members = null; _declared = null;
                try
                {
                    if (arrow) { int ap = Next().Pos; var e = Expression(); Expect(";"); _staticInits.Add((cd.Name, new List<Stmt> { new ExprStmt { Pos = ap, E = e } })); } // static K() => X = 5;
                    else _staticInits.Add((cd.Name, new List<Stmt> { Block() }));
                }
                finally { _members = om; _declared = od; }
                return;
            }
            TypeRef(out var ft, out var ftn);
            if (Cur.Kind == Tk.Ident && (IsPunct(1, "{") || IsPunct(1, "=>"))) { StaticProperty(cd, ft, ftn, collectOnly); return; }
            var decl = new DeclStmt { Pos = Cur.Pos, DeclType = ft, DeclTypeName = ftn };
            do
            {
                var id = Next();
                if (id.Kind != Tk.Ident) throw new SlimCsException("フィールドの名前が必要です", id.Pos);
                _statics![id.Text] = cd.Name + "." + id.Text;
                Expr? init = null;
                if (Accept("=")) init = VarInit(ft, ftn);
                if (isConst && ConstValue(init, ft ?? (ftn == "string" ? typeof(string) : null)) is object cv) (_constVals ??= new Dictionary<string, object>())[cd.Name + "." + id.Text] = cv;
                decl.Vars.Add((cd.Name + "." + id.Text, init, id.Pos));
            } while (Accept(","));
            Expect(";");
            if (!collectOnly) StaticField(decl);
        }

        /// <summary>Static properties with a getter body ("Class.Name"): their uses are calls of the function "Class.get_Name".</summary>
        HashSet<string>? _staticGetters;

        /// <summary>A use of static member full: a static property's getter call, a const's literal, else the variable.</summary>
        Expr StaticUse(string full, int pos)
        {
            if (_staticGetters != null && _staticGetters.Contains(full) || ScanOf.StaticGetters.Contains(full))
            {
                int dot = full.LastIndexOf('.');
                return new CallExpr { Pos = pos, Callee = new NameExpr { Pos = pos, Name = full.Substring(0, dot) + ".get_" + full.Substring(dot + 1) } };
            }
            return ConstUse(full, pos) ?? new NameExpr { Pos = pos, Name = full };
        }

        /// <summary>
        /// `static T Name { get; set; } [= init;]`: a static field. `static T Name => e;` / `{ get { ... } }` / `{ get => e; }`:
        /// the function "Class.get_Name" (reads call it). A set with a body is not supported.
        /// </summary>
        void StaticProperty(ClassDeclStmt cd, Type? ft, string? ftn, bool collectOnly)
        {
            var id = Next();
            string full = cd.Name + "." + id.Text;
            _statics![id.Text] = full;
            FuncDeclStmt Getter(int pos)
            {
                var fd = new FuncDeclStmt { Pos = pos, Name = cd.Name + ".get_" + id.Text, ReturnType = ft, ReturnTypeName = ftn };
                fd.Lambda = new LambdaExpr { Pos = pos, Tokens = _t, TokenStart = _p };
                var om = _members; var od = _declared;
                _members = null; _declared = null; // (no `this`)
                try
                {
                    if (Accept("=>")) { fd.Lambda.BodyStart = _p; fd.Lambda.Body = Expression(); Expect(";"); }
                    else { int bs = _p; fd.Lambda.Block = Block(); SingleReturn(fd.Lambda, bs); if (fd.Lambda.Block != null) { fd.Lambda.BlockStart = bs; fd.Lambda.BlockEnd = _p; } }
                }
                finally { _members = om; _declared = od; }
                return fd;
            }
            if (Is("=>"))
            {
                (_staticGetters ??= new HashSet<string>()).Add(full);
                var g = Getter(id.Pos);
                if (!collectOnly) _hoisted.Add(g);
                return;
            }
            Expect("{");
            FuncDeclStmt? getter = null; bool auto = true;
            while (!Accept("}"))
            {
                while (Cur.Kind == Tk.Ident && Modifiers.Contains(Cur.Text)) Next();
                var acc = Next();
                if (acc.Text != "get" && acc.Text != "set" && acc.Text != "init") throw new SlimCsException("get か set が必要です", acc.Pos);
                if (Accept(";")) continue;
                auto = false;
                if (acc.Text != "get") throw new SlimCsException("static プロパティの set に本体はまだ書けません (自動実装の { get; set; } は使えます)", acc.Pos);
                (_staticGetters ??= new HashSet<string>()).Add(full);
                getter = Getter(acc.Pos);
            }
            if (!auto)
            {
                if (getter != null && !collectOnly) _hoisted.Add(getter);
                return;
            }
            // { get; set; } [= init;]: a static field
            Expr? init = null;
            if (Accept("=")) { init = VarInit(ft, ftn); Expect(";"); }
            var decl = new DeclStmt { Pos = id.Pos, DeclType = ft, DeclTypeName = ftn };
            decl.Vars.Add((full, init, id.Pos));
            if (!collectOnly) StaticField(decl);
        }

        string TypeArg()
        {
            if (Is("(")) return TupleTypeName();
            if (Cur.Kind == Tk.Keyword && TypeKeyword(Cur.Text) != null) return Next().Text + (AcceptNullable() ? "?" : "") + ArraySuffixName();
            return GenericName(nested: true) + (AcceptNullable() ? "?" : "") + ArraySuffixName();
        }

        string QualifiedName()
        {
            var t = Next();
            if (t.Kind != Tk.Ident) throw new SlimCsException("名前が必要です", t.Pos);
            var name = t.Text;
            while (Is(".") && Peek(1).Kind == Tk.Ident) { Next(); name += "." + Next().Text; }
            return name;
        }

        /// <summary>A variable's initial value: `T[] a = { ... }` is `new T[] { ... }`.</summary>
        Expr VarInit(Type? t, string? tn)
        {
            if (!Is("{") || !(t != null ? t.IsArray : tn != null && tn.EndsWith("[]", System.StringComparison.Ordinal))) return Expression();
            var na = new NewArrayExpr { Pos = Next().Pos, Init = new List<Expr>() };
            if (t != null) na.Elem = t.GetElementType(); else na.ElemTypeName = tn!.Substring(0, tn.Length - 2);
            while (!Is("}"))
            {
                na.Init.Add(VarInit(na.Elem, na.Elem == null ? na.ElemTypeName : null));
                if (!Accept(",")) break;
            }
            Expect("}");
            return na;
        }

        /// <summary>At `var name = ...`: is the value a span (parsed ahead, then rewound)?</summary>
        bool IsSpanVarInit()
        {
            if (!(Cur.Kind == Tk.Ident && IsPunct(1, "="))) return false;
            int at = _p, depth = _depth;
            int h = _hoisted.Count;
            var sp = _spans; int msp = sp?.Mark ?? 0;
            var dc = _declared; int mdc = dc?.Mark ?? 0;
            try { _p += 2; return Expression() is SpanExpr; }
            catch (SlimCsException) { return false; }
            finally { _p = at; _depth = depth; sp?.Restore(msp); _spans = sp; dc?.Restore(mdc); _declared = dc; if (_hoisted.Count > h) _hoisted.RemoveRange(h, _hoisted.Count - h); }
        }

        DeclStmt Declaration()
        {
            int pos = Cur.Pos;
            DeclStmt d;
            if (Cur.Kind == Tk.Keyword)
            {
                var kw = Next();
                d = kw.Text == "void" ? new DeclStmt { Pos = kw.Pos, DeclType = typeof(IntPtr) } : new DeclStmt { Pos = kw.Pos, DeclType = kw.Text == "var" ? null : ArraySuffix(AcceptNullable() ? NullableOf(TypeKeyword(kw.Text)!) : TypeKeyword(kw.Text)!) };
                if (d.DeclType != null && d.DeclType.IsArray) AcceptNullable(); // int[]? (an array: a reference already)
                if (AcceptPointer()) d.DeclType = typeof(IntPtr);
            }
            else
            {
                d = new DeclStmt { Pos = pos, DeclTypeName = (Is("(") ? TupleTypeName() : GenericName(nested: true)) + (AcceptNullable() ? "?" : "") + ArraySuffixName() };
                if (d.DeclTypeName.EndsWith("]", System.StringComparison.Ordinal)) AcceptNullable();
                if (AcceptPointer()) { d.DeclTypeName = null; d.DeclType = typeof(IntPtr); }
            }
            if (SpanArr(d.DeclTypeName) != null || (d.DeclType == null && d.DeclTypeName == null && IsSpanVarInit()))
            {
                // span variables: `var s`a = ..., s`o = ..., s`n = ...`
                var sd = new DeclStmt { Pos = d.Pos };
                do
                {
                    var name = Next();
                    if (name.Kind != Tk.Ident) throw new SlimCsException("名前が必要です", name.Pos);
                    if (!Accept("=")) throw new SlimCsException("Span の変数には初期値が必要です", name.Pos);
                    SpanDeclVars(sd, name.Text, Expression(), name.Pos);
                } while (Accept(","));
                return sd;
            }
            do
            {
                var name = Next();
                if (name.Kind != Tk.Ident) throw new SlimCsException("名前が必要です", name.Pos);
                Expr? init = Accept("=") ? VarInit(d.DeclType, d.DeclTypeName) : null;
                d.Vars.Add((name.Text, init, name.Pos));
                Declared(name.Text);
            } while (Accept(","));
            return d;
        }

        // ---- expressions ----

        Expr Expression() => Assignment();

        static readonly HashSet<string> AssignOps = new HashSet<string> { "=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<=", ">>=", "??=" };

        Expr Assignment()
        {
            Compiler.EnoughStack(Cur.Pos); // (`a ? b : c ? ...` and `x = y = ...` nest through here, past Enter's count)
            if (IsLambdaStart()) return Lambda();
            if (Cur.Kind == Tk.Ident && Cur.Text == "async" && IsLambdaStart(1)) { Next(); return Lambda(true); } // `async () => ...`
            var left = Conditional();
            if (Cur.Kind == Tk.Punct && AssignOps.Contains(Cur.Text))
            {
                var op = Next();
                int vpos = Cur.Pos;
                left = Uncast(left);
                if (!(left is NameExpr || left is MemberExpr || left is IndexExpr || left is SpanExpr { Len: NameExpr } && op.Text == "=")) throw new SlimCsException("代入できない式です", vpos);
                if (op.Text == "=" && Cur.Kind == Tk.Keyword && Cur.Text == "ref" && left is IndexExpr { Target: NameExpr ra, Args: { Count: 1 } la } && ra.Name.EndsWith("`ra", System.StringComparison.Ordinal))
                {
                    // x = ref element of the same array: x`ro = index
                    Next();
                    if (!(Uncast(Expression()) is IndexExpr { Args: { Count: 1 } } r)) throw new SlimCsException("ref ローカルが指せるのは配列の要素だけです", vpos);
                    var setOff = new AssignExpr { Pos = vpos, Op = "=", Target = la[0], Value = r.Args[0] };
                    if (r.Target is NameExpr { } rn && rn.Name == ra.Name) return setOff;
                    throw new SlimCsException("ref ローカルに別の配列の要素は入れられません (同じ配列の中だけ動かせます)", vpos);
                }
                var value = Assignment();
                return new AssignExpr { Pos = vpos, Op = op.Text, Target = Uncast(left), Value = value };
            }
            return left;
        }

        bool IsPunct(int k, string t) => Peek(k).Kind == Tk.Punct && Peek(k).Text == t;

        /// <summary>`x =>` or `( ... ) =>` where the parentheses hold nothing, names, or typed names.</summary>
        bool IsLambdaStart(int at = 0)
        {
            if (Peek(at).Kind == Tk.Ident && IsPunct(at + 1, "=>")) return true;
            if (!IsPunct(at, "(")) return false;
            int k = at + 1, depth = 1;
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

        Expr Lambda(bool isAsync = false)
        {
            var sd = _declared; int md = sd?.Mark ?? 0;
            bool outerAsync = _inAsync; _inAsync = isAsync; // its own body: await only in an async one
            try { var lam = (LambdaExpr)Lambda2(); lam.IsAsync = isAsync; return lam; }
            finally { _inAsync = outerAsync; if (sd != null) { sd.Restore(md); _declared = sd; } }
        }

        Expr Lambda2()
        {
            var lam = new LambdaExpr { Pos = Cur.Pos, Tokens = _t, TokenStart = _p, ClassCtx = Ctx() };
            if (Cur.Kind == Tk.Ident) { var n = Next(); lam.Params.Add((n.Text, null, null, n.Pos)); Declared(n.Text); }
            else
            {
                Expect("(");
                if (!Is(")"))
                    do
                    {
                        if (Cur.Kind == Tk.Ident && (IsPunct(1, ",") || IsPunct(1, ")"))) { var n = Next(); lam.Params.Add((n.Text, null, null, n.Pos)); Declared(n.Text); continue; }
                        Type? kt = null; string? tn = null;
                        if (Cur.Kind == Tk.Keyword) kt = ArraySuffix(TypeKeyword(Next().Text)!);
                        else tn = GenericName(nested: true) + ArraySuffixName();
                        var id = Next();
                        if (id.Kind != Tk.Ident) throw new SlimCsException("引数の名前が必要です", id.Pos);
                        lam.Params.Add((id.Text, tn, kt, id.Pos));
                        Declared(id.Text);
                    } while (Accept(","));
                Expect(")");
            }
            Expect("=>");
            if (Is("{")) lam.Block = Statement();
            else { lam.BodyStart = _p; lam.Body = Expression(); }
            return lam;
        }

        /// <summary>A type: keyword type or a (generic) name, with array suffixes.</summary>
        void TypeRef(out Type? type, out string? name)
        {
            type = null; name = null;
            if (Cur.Text == "void" && Cur.Kind == Tk.Keyword && IsPunct(1, "*")) { Next(); AcceptPointer(); type = typeof(IntPtr); return; } // void*: an IntPtr
            if (Cur.Text == "delegate" && Cur.Kind != Tk.Literal && IsPunct(1, "*")) { Next(); Next(); if (Is("<")) SkipAngles(); type = typeof(IntPtr); return; } // delegate*<..>: an IntPtr
            if (Is("(")) { name = TupleTypeName(); return; }
            if (Cur.Kind == Tk.Keyword && TypeKeyword(Cur.Text) is Type kt) { Next(); type = ArraySuffix(AcceptNullable() ? NullableOf(kt) : kt); if (type.IsArray) AcceptNullable(); if (AcceptPointer()) type = typeof(IntPtr); }
            else
            {
                name = GenericName(nested: true) + (AcceptNullable() ? "?" : "") + ArraySuffixName();
                if (name.EndsWith("]", System.StringComparison.Ordinal)) AcceptNullable(); // T[]? (an array: a reference already)
                if (AcceptPointer()) { type = typeof(IntPtr); name = null; return; } // T*: an IntPtr (SlimCs has no raw memory)
                if (name.IndexOf('[') < 0 && EnumType(name) is Type et) { type = et; name = ScanOf.Enums.ContainsKey(name) ? name : null; } // (a bare enum keeps its name: Expr.Enum; Kind[] is resolved by the compiler: ScriptEnumType)
            }
        }

        /// <summary>A script enum is int (E, E?, E[]...).</summary>
        Type? EnumType(string name)
        {
            int cut = name.IndexOfAny(new[] { '?', '[' });
            string bare = cut < 0 ? name : name.Substring(0, cut);
            if (!ScanOf.Enums.ContainsKey(bare)) return null;
            Type t = typeof(int);
            string rest = cut < 0 ? "" : name.Substring(cut);
            if (rest.StartsWith("?", System.StringComparison.Ordinal)) { t = typeof(int?); rest = rest.Substring(1); }
            while (rest.StartsWith("[", System.StringComparison.Ordinal)) { int close = rest.IndexOf(']'); int rank = close; t = rank == 1 ? t.MakeArrayType() : t.MakeArrayType(rank); rest = rest.Substring(close + 1); }
            return t;
        }

        // a ?? b (right-associative, binds looser than ||)
        Expr Coalesce()
        {
            var left = Binary(0);
            if (!Is("??")) return left;
            var op = Next();
            return new BinaryExpr { Pos = op.Pos, Op = "??", Left = left, Right = Coalesce() };
        }

        Expr Conditional()
        {
            var c = Coalesce();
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
            while (Cur.Kind == Tk.Keyword && Cur.Text == "switch" && IsPunct(1, "{")) left = SwitchExpression(left);
            while (true)
            {
                if (Cur.Kind == Tk.Keyword && (Cur.Text == "is" || Cur.Text == "as"))
                {
                    if (7 <= minPrec) break; // relational precedence
                    var kw = Next();
                    if (kw.Text == "is" && IsValuePattern())
                    {
                        if (!(left is NameExpr || left is LitExpr || (left is MemberExpr lm && lm.Target is NameExpr)))
                        {
                            // a.B.C is 1 or 2: evaluated once, as `a.B.C switch { 1 or 2 => true, _ => false }`
                            var vse = new SwitchExpr { Pos = kw.Pos, Subject = left, Hole = new HoleExpr { Pos = kw.Pos } };
                            int patAt = _p;
                            var pat = PatOr(vse.Hole);
                            bool declares = false;
                            Compiler.Walk(pat, o => { if (o is IsExpr { DeclName: { } }) declares = true; });
                            if (declares)
                            {
                                // a[i] is (string n, int k): variables the code after it sees, so `a[i] is var $p && $p is (..)`
                                _p = patAt;
                                var pn = "$pat" + _spanTemps++;
                                Declared(pn);
                                left = new BinaryExpr { Pos = kw.Pos, Op = "&&", Left = new IsExpr { Pos = kw.Pos, Operand = left, DeclName = pn, Var = true }, Right = PatOr(new NameExpr { Pos = kw.Pos, Name = pn }) };
                                continue;
                            }
                            vse.Arms.Add((pat, null, new LitExpr { Pos = kw.Pos, Value = true, Type = typeof(bool) }, null, null, kw.Pos));
                            vse.Arms.Add((null, null, new LitExpr { Pos = kw.Pos, Value = false, Type = typeof(bool) }, null, null, kw.Pos));
                            left = vse;
                            continue;
                        }
                        left = PatOr(left);
                        continue;
                    }
                    bool not = kw.Text == "is" && Cur.Kind == Tk.Ident && Cur.Text == "not";
                    if (not) Next();
                    if (kw.Text == "is" && Cur.Kind == Tk.Literal && Cur.Text == "null")
                    {
                        left = new BinaryExpr { Pos = kw.Pos, Op = not ? "!=" : "==", Left = left, Right = new LitExpr { Pos = Next().Pos, Value = null, Type = typeof(NullType) } };
                        continue;
                    }
                    if (kw.Text == "is" && !not && Cur.Kind == Tk.Keyword && Cur.Text == "var" && Peek(1).Kind == Tk.Ident)
                    {
                        // x is var v: always true, v = x
                        Next(); var vn = Next();
                        left = new IsExpr { Pos = kw.Pos, Operand = left, DeclName = vn.Text, Var = true };
                        continue;
                    }
                    if (kw.Text == "is" && Is("{"))
                    {
                        // x is { P: .. } [m]
                        ElemTypePattern(left, out var pt);
                        left = not ? new UnaryExpr { Pos = kw.Pos, Op = "!", Operand = pt } : pt;
                        continue;
                    }
                    var ie = new IsExpr { Pos = kw.Pos, Operand = left, As = kw.Text == "as", Not = not };
                    TypeRef(out ie.T, out ie.TName);
                    if (kw.Text == "is" && Is("{"))
                    {
                        ie.Not = false; // (x is not T { .. }: the whole test negated)
                        // x is T { P: .. } [m]: x is T m && m.P .. (no name: through a cast of x)
                        int bp = _p;
                        int depth = 0;
                        do { if (Is("{")) depth++; else if (Is("}")) depth--; _p++; } while (depth > 0 && Cur.Kind != Tk.Eof);
                        if (Cur.Kind == Tk.Ident && Cur.Text != "when" && Cur.Text != "and" && Cur.Text != "or") ie.DeclName = Cur.Text;
                        int after = ie.DeclName != null ? _p + 1 : _p;
                        _p = bp;
                        Expr subj = ie.DeclName != null ? new NameExpr { Pos = kw.Pos, Name = ie.DeclName } : new CastExpr { Pos = kw.Pos, Operand = left, To = ie.T!, ToName = ie.TName };
                        if (ie.DeclName != null) Declared(ie.DeclName);
                        var props = PropTest(subj);
                        _p = after;
                        left = new BinaryExpr { Pos = kw.Pos, Op = "&&", Left = ie, Right = props };
                        if (not) left = new UnaryExpr { Pos = kw.Pos, Op = "!", Operand = left };
                        continue;
                    }
                    if (!ie.As && Cur.Kind == Tk.Ident && (Cur.Text == "or" || Cur.Text == "and"))
                    {
                        // x is int or long, x is not A and not B: the rest are patterns of x too
                        Expr r = ie;
                        while (Cur.Kind == Tk.Ident && Cur.Text == "and") { var o = Next(); r = new BinaryExpr { Pos = o.Pos, Op = "&&", Left = r, Right = PatNot(left) }; }
                        while (Cur.Kind == Tk.Ident && Cur.Text == "or") { var o = Next(); r = new BinaryExpr { Pos = o.Pos, Op = "||", Left = r, Right = PatAnd(left) }; }
                        left = r;
                        continue;
                    }
                    if (!ie.As && Cur.Kind == Tk.Ident) ie.DeclName = Next().Text; // (x is not T c: c after a false test)
                    left = ie;
                    continue;
                }
                if (Cur.Kind != Tk.Punct) break;
                int p = Prec(Cur.Text);
                if (p < 0 || p <= minPrec) break;
                var op = Next();
                int rpos = Cur.Pos; // errors of a binary operator are reported at its right operand (as CsLite did)
                var right = Binary(p);
                left = new BinaryExpr { Pos = rpos, Op = op.Text, Left = left, Right = right };
            }
            return left;
        }

        // ---- value patterns: `x is 3`, `x is > -3 and < 2`, `x is not 3 and not 4` (x: re-read for each test) ----

        /// <summary>`subject switch { ... }` (at `switch`): the arms in order, a throwing arm last unless one takes everything.</summary>
        Expr SwitchExpression(Expr subject)
        {
            var kw = Next(); Expect("{");
            var se = new SwitchExpr { Pos = kw.Pos, Subject = subject };
            var hole = se.Hole = new HoleExpr { Pos = kw.Pos };
            bool all = false;
            while (!Accept("}"))
            {
                if (Cur.Kind == Tk.Eof) throw new SlimCsException("'}' が必要です", Cur.Pos);
                int pos = Cur.Pos;
                Expr? test = null; string? decl = null, declType = null;
                if (Cur.Kind == Tk.Ident && Cur.Text == "_" && (IsPunct(1, "=>") || IsWhen(1))) Next();
                else if (Cur.Kind == Tk.Keyword && Cur.Text == "var" && Peek(1).Kind == Tk.Ident && (IsPunct(2, "=>") || IsWhen(2))) { Next(); decl = Next().Text; }
                else if (PropPattern(hole, "=>", out var ppt, out var ppd, out var ppdt)) { test = ppt; decl = ppd; declType = ppdt; }
                else if (TypePattern(out var tt, out var tn, out var name))
                {
                    var ie = new IsExpr { Pos = pos, Operand = hole, T = tt, TName = tn };
                    test = ie;
                    if (name != null) { decl = name; declType = tn ?? tt!.FullName; }
                }
                else test = PatOr(hole);
                Expr? guard = null;
                if (IsWhen(0)) { Next(); guard = Expression(); }
                Expect("=>");
                var value = Expression();
                if (test == null && guard == null) all = true;
                se.Arms.Add((test, guard, value, decl, declType, pos));
                if (!Accept(",")) { Expect("}"); break; }
            }
            if (!all) // C# throws SwitchExpressionException: no arm matched
                se.Arms.Add((null, null, new ThrowExpr { Pos = kw.Pos, Value = new NewExpr { Pos = kw.Pos, TypeName = "System.InvalidOperationException",
                    Args = { new LitExpr { Pos = kw.Pos, Value = "switch 式に合う腕がありません", Type = typeof(string) } } } }, null, null, kw.Pos));
            return se;
        }

        bool IsWhen(int k) => Peek(k).Kind == Tk.Ident && Peek(k).Text == "when";

        /// <summary>
        /// A type pattern at the cursor: `T name` (then =>, when), or a bare `T` that is a keyword type or a script class
        /// (other names are values: Color.Red). Leaves the cursor where it was when it is not one.
        /// </summary>
        bool TypePattern(out Type? type, out string? typeName, out string? name, string end = "=>")
        {
            type = null; typeName = null; name = null;
            int at = _p, depth = _depth;
            bool keyword = Cur.Kind == Tk.Keyword;
            string first = Cur.Text;
            if (!(Cur.Kind == Tk.Ident || keyword) || Cur.Kind == Tk.Literal) return false;
            try { TypeRef(out type, out typeName); }
            catch (SlimCsException) { _p = at; _depth = depth; return false; }
            if (Cur.Kind == Tk.Ident && Cur.Text != "when" && Cur.Text != "and" && Cur.Text != "or" && (IsPunct(1, end) || IsWhen(1))) { name = Next().Text; if (name == "_") name = null; return true; } // (T _: a discard)
            if ((Is(end) || IsWhen(0)) && (keyword || ScanOf.Classes.Contains(first))) return true;
            _p = at; _depth = depth; type = null; typeName = null;
            return false;
        }

        bool IsValuePattern()
        {
            if (Is("(") && TupleAhead()) // x is (string n, int k): a positional pattern (`(int, int) m`: a tuple type and a name)
            {
                int k0 = 0, d0 = 0;
                do { if (IsPunct(k0, "(")) d0++; else if (IsPunct(k0, ")")) d0--; k0++; } while (d0 > 0 && Peek(k0).Kind != Tk.Eof);
                return !(Peek(k0).Kind == Tk.Ident && !IsPatWord(k0) && Peek(k0).Text != "when");
            }
            int k = 0;
            while (Peek(k).Kind == Tk.Ident && Peek(k).Text == "not" || Peek(k).Kind == Tk.Punct && Peek(k).Text == "(") k++;
            var t = Peek(k);
            if (t.Kind == Tk.Literal) return t.Text != "null" || k > 0 && IsPatWord(k + 1) || IsPatWord(k + 1);
            return t.Kind == Tk.Punct && (t.Text == "<" || t.Text == ">" || t.Text == "<=" || t.Text == ">=" || t.Text == "-");
        }
        bool IsPatWord(int k) => Peek(k).Kind == Tk.Ident && (Peek(k).Text == "and" || Peek(k).Text == "or");

        /// <summary>
        /// `{ P: pattern, Q: pattern }` (at `{`): s is not null and s.P matches, s.Q matches (s: re-read for each). `{ }`: not null.
        /// </summary>
        Expr PropTest(Expr s)
        {
            int pos = Expect("{").Pos;
            Expr all = new BinaryExpr { Pos = pos, Op = "!=", Left = s, Right = new LitExpr { Pos = pos, Value = null, Type = typeof(NullType) } };
            while (!Is("}"))
            {
                var name = Next();
                if (name.Kind != Tk.Ident) throw new SlimCsException("プロパティ名が必要です", name.Pos);
                Expect(":");
                var t = PatOr(new MemberExpr { Pos = name.Pos, Target = s, Name = name.Text });
                all = new BinaryExpr { Pos = name.Pos, Op = "&&", Left = all, Right = t };
                if (!Accept(",")) break;
            }
            Expect("}");
            return all;
        }

        /// <summary>`T { ... }` at the cursor (or `{ ... }`): s is a T and its properties match; the cursor stays when it is not one.</summary>
        bool TypedProps(Expr s, out Expr test, out Type? type, out string? typeName)
        {
            test = null!; type = null; typeName = null;
            if (Is("{")) { test = PropTest(s); return true; }
            if (!(Cur.Kind == Tk.Ident || Cur.Kind == Tk.Keyword)) return false;
            int at = _p, depth = _depth;
            try { TypeRef(out type, out typeName); }
            catch (SlimCsException) { _p = at; _depth = depth; type = null; typeName = null; return false; }
            if (!Is("{")) { _p = at; _depth = depth; type = null; typeName = null; return false; }
            int pos = Cur.Pos;
            var cast = new CastExpr { Pos = pos, Operand = s, To = type!, ToName = typeName };
            test = new BinaryExpr { Pos = pos, Op = "&&", Left = new IsExpr { Pos = pos, Operand = s, T = type, TName = typeName }, Right = PropTest(cast) };
            return true;
        }

        /// <summary>`typeof(List&lt;&gt;)`, `typeof(Dictionary&lt;,&gt;)`: the definition's name ("List`1"), past it; null (cursor kept) otherwise.</summary>
        string? UnboundGeneric()
        {
            int k = 0;
            var name = new System.Text.StringBuilder();
            while (Peek(k).Kind == Tk.Ident)
            {
                name.Append(Peek(k).Text);
                if (Peek(k + 1).Kind == Tk.Punct && Peek(k + 1).Text == ".") { name.Append('.'); k += 2; continue; }
                break;
            }
            if (name.Length == 0 || !(Peek(k + 1).Kind == Tk.Punct && Peek(k + 1).Text == "<")) return null;
            int n = 1, j = k + 2;
            while (Peek(j).Kind == Tk.Punct && Peek(j).Text == ",") { n++; j++; }
            if (!(Peek(j).Kind == Tk.Punct && Peek(j).Text == ">")) return null;
            _p += j + 1;
            return name + "`" + n;
        }

        bool PatEnd(int k)
        {
            var t = Peek(k);
            return t.Kind == Tk.Punct && (t.Text == "," || t.Text == "}" || t.Text == ")" || t.Text == "=>" || t.Text == ":" || t.Text == "&&" || t.Text == "||")
                || t.Kind == Tk.Ident && (t.Text == "and" || t.Text == "or" || t.Text == "when") || t.Kind == Tk.Eof;
        }

        /// <summary>
        /// A type in a pattern (inside `{ P: .. }`, after and / or): `{ .. }`, `T { .. } [m]`, `T m` (m declared: an IsExpr), a bare `T`
        /// of a keyword or a script class. The cursor stays when it is not one.
        /// </summary>
        bool ElemTypePattern(Expr s, out Expr test)
        {
            test = null!;
            if (Is("{"))
            {
                int ppos = Cur.Pos;
                test = PropTest(s);
                if (Cur.Kind == Tk.Ident && !PatEnd(0))
                {
                    // { .. } m: m is the value, of its own type
                    var name = Next().Text; Declared(name);
                    test = new BinaryExpr { Pos = ppos, Op = "&&", Left = test, Right = new IsExpr { Pos = ppos, Operand = s, DeclName = name } };
                }
                return true;
            }
            if (Cur.Kind == Tk.Ident && Cur.Text == "_" && PatEnd(1)) { test = new LitExpr { Pos = Next().Pos, Value = true, Type = typeof(bool) }; return true; }
            if (Cur.Kind == Tk.Keyword && Cur.Text == "var" && Peek(1).Kind == Tk.Ident && PatEnd(2))
            {
                int vp = Next().Pos; var vn = Next().Text; Declared(vn);
                test = new IsExpr { Pos = vp, Operand = s, DeclName = vn, Var = true };
                return true;
            }
            if (!(Cur.Kind == Tk.Ident || Cur.Kind == Tk.Keyword) || Cur.Kind == Tk.Ident && (Cur.Text == "not" || Cur.Text == "_")) return false;
            int at = _p, depth = _depth, pos = Cur.Pos;
            bool keyword = Cur.Kind == Tk.Keyword; string first = Cur.Text;
            if (keyword && TypeKeyword(first) is Type kt && IsPunct(1, "?") && !PatEnd(2))
            {
                // x is float ? a : b: float, then the conditional
                Next();
                test = new IsExpr { Pos = pos, Operand = s, T = kt };
                return true;
            }
            Type? t; string? tn;
            try { TypeRef(out t, out tn); }
            catch (SlimCsException) { _p = at; _depth = depth; return false; }
            if (Is("{"))
            {
                int bp = _p, d = 0;
                do { if (Is("{")) d++; else if (Is("}")) d--; _p++; } while (d > 0 && Cur.Kind != Tk.Eof);
                string? decl = Cur.Kind == Tk.Ident && !PatEnd(0) ? Cur.Text : null;
                int after = decl != null ? _p + 1 : _p;
                _p = bp;
                if (decl != null) Declared(decl);
                var ie = new IsExpr { Pos = pos, Operand = s, T = t, TName = tn, DeclName = decl };
                var props = PropTest(decl != null ? new NameExpr { Pos = pos, Name = decl } : new CastExpr { Pos = pos, Operand = s, To = t!, ToName = tn });
                _p = after;
                test = new BinaryExpr { Pos = pos, Op = "&&", Left = ie, Right = props };
                return true;
            }
            if (Cur.Kind == Tk.Ident && !PatEnd(0) && PatEnd(1))
            {
                var name = Next().Text; Declared(name);
                test = new IsExpr { Pos = pos, Operand = s, T = t, TName = tn, DeclName = name };
                return true;
            }
            if (PatEnd(0) && (keyword || ScanOf.Classes.Contains(first)))
            {
                test = new IsExpr { Pos = pos, Operand = s, T = t, TName = tn };
                return true;
            }
            _p = at; _depth = depth;
            return false;
        }

        /// <summary>A switch arm / case label `T { ... } [name]` / `{ ... } [name]` (then end or when): name is the subject's (a reference type).</summary>
        bool PropPattern(Expr hole, string end, out Expr test, out string? decl, out string? declType)
        {
            decl = declType = null;
            if (!TypedProps(hole, out test, out var t, out var tn)) return false;
            if (Cur.Kind == Tk.Ident && Cur.Text != "when" && (IsPunct(1, end) || IsWhen(1))) { decl = Next().Text; declType = t == null && tn == null ? null : tn ?? t!.FullName; }
            return true;
        }

        /// <summary>At `(`: a comma inside it at its own depth (a tuple, not a parenthesized pattern).</summary>
        bool TupleAhead()
        {
            int depth = 0;
            for (int k = 0; ; k++)
            {
                var t = Peek(k);
                if (t.Kind == Tk.Eof) return false;
                if (t.Kind != Tk.Punct) continue;
                if (t.Text == "(" || t.Text == "[" || t.Text == "{") depth++;
                else if (t.Text == ")" || t.Text == "]" || t.Text == "}") { if (--depth == 0) return false; }
                else if (t.Text == "," && depth == 1) return true;
            }
        }

        Expr PatOr(Expr x)
        {
            var a = PatAnd(x);
            while (Cur.Kind == Tk.Ident && Cur.Text == "or") { var o = Next(); a = new BinaryExpr { Pos = o.Pos, Op = "||", Left = a, Right = PatAnd(x) }; }
            return a;
        }

        Expr PatAnd(Expr x)
        {
            var a = PatNot(x);
            while (Cur.Kind == Tk.Ident && Cur.Text == "and") { var o = Next(); a = new BinaryExpr { Pos = o.Pos, Op = "&&", Left = a, Right = PatNot(x) }; }
            return a;
        }

        Expr PatNot(Expr x)
        {
            int pos = Cur.Pos;
            if (Cur.Kind == Tk.Ident && Cur.Text == "not") { Next(); return new UnaryExpr { Pos = pos, Op = "!", Operand = PatNot(x) }; }
            if (ElemTypePattern(x, out var pt)) return pt; // { P: .. } / T { P: .. } [m] / T m / T
            if (Is("(") && TupleAhead())
            {
                // (p1, p2, ...): a positional pattern of a tuple, x.Item1 matching p1 and so on (`_`: anything); x != null first (a T?)
                Next();
                Expr? all = new BinaryExpr { Pos = pos, Op = "!=", Left = x, Right = new LitExpr { Pos = pos, Value = null, Type = typeof(NullType) } };
                for (int i = 0; ; i++)
                {
                    if (Cur.Kind == Tk.Ident && Cur.Text == "_" && (IsPunct(1, ",") || IsPunct(1, ")"))) Next();
                    else
                    {
                        var t = PatOr(new MemberExpr { Pos = Cur.Pos, Target = x, Name = "Item" + (i + 1) });
                        all = all == null ? t : new BinaryExpr { Pos = t.Pos, Op = "&&", Left = all, Right = t };
                    }
                    if (!Accept(",")) break;
                }
                Expect(")");
                return all ?? new LitExpr { Pos = pos, Value = true, Type = typeof(bool) };
            }
            if (Accept("(")) { var e = PatOr(x); Expect(")"); return e; }
            string op = "==";
            if (Cur.Kind == Tk.Punct && (Cur.Text == "<" || Cur.Text == ">" || Cur.Text == "<=" || Cur.Text == ">=")) op = Next().Text;
            int rpos = Cur.Pos;
            return new BinaryExpr { Pos = rpos, Op = op, Left = x, Right = Binary(7) };
        }

        Expr Unary()
        {
            Enter();
            try { return Unary2(); }
            finally { _depth--; }
        }

        Expr Unary2()
        {
            var tok = Cur;
            if (_inAsync && tok.Kind == Tk.Ident && tok.Text == "await" && !(Peek(1).Kind == Tk.Punct && Peek(1).Text != "(" && Peek(1).Text != "!" && Peek(1).Text != "-"))
            {
                // `await e`: a call of $await (Compiler.Async)
                Next();
                var operand = Unary();
                var aw = new CallExpr { Pos = tok.Pos, Callee = new NameExpr { Pos = tok.Pos, Name = "$await" } };
                aw.Args.Add(operand);
                return aw;
            }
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
                                case uint u when u == 2147483648u: lit.Value = int.MinValue; lit.Type = typeof(int); lit.Pos = tok.Pos; return lit;
                                case uint u: lit.Value = -(long)u; lit.Type = typeof(long); lit.Pos = tok.Pos; return lit;
                                case long l: lit.Value = -l; lit.Pos = tok.Pos; return lit;
                                case ulong ul when ul == 9223372036854775808ul: lit.Value = long.MinValue; lit.Type = typeof(long); lit.Pos = tok.Pos; return lit;
                                case float f: lit.Value = -f; lit.Pos = tok.Pos; return lit;
                                case double d: lit.Value = -d; lit.Pos = tok.Pos; return lit;
                                case decimal m: lit.Value = -m; lit.Pos = tok.Pos; return lit;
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
                    {
                        // cast: '(' type ')' followed by something that can only start an operand (C#'s rule)
                        int k = SkipTypeName(1);
                        if (k > 0 && IsPunct(k, ")") && (Peek(1).Kind == Tk.Keyword || CastFollows(Peek(k + 1))))
                        {
                            Next();
                            var ce = new CastExpr { Pos = tok.Pos };
                            TypeRef(out var ct, out ce.ToName);
                            if (ct != null) ce.To = ct;
                            Expect(")");
                            ce.Operand = Unary();
                            return ce;
                        }
                        break;
                    }
                }
            }
            return Postfix(Primary());
        }

        static bool CastFollows(Token t) =>
            t.Kind == Tk.Ident || t.Kind == Tk.Literal
            || (t.Kind == Tk.Keyword && (t.Text == "new" || t.Text == "typeof" || t.Text == "default" || TypeKeyword(t.Text) != null))
            || (t.Kind == Tk.Punct && (t.Text == "(" || t.Text == "!" || t.Text == "~"));

        /// <summary>The member after a `.` / `?.` (with explicit generic method arguments).</summary>
        MemberExpr MemberAfter(Expr target, int pos)
        {
            var name = Next();
            if (name.Kind != Tk.Ident) throw new SlimCsException("メンバーの名前が必要です", name.Pos);
            var me = new MemberExpr { Pos = name.Pos, Target = target, Name = name.Text };
            // generic method call: Name<T, ...>(  (only when the type list closes and a call follows)
            if (Is("<") && SkipTypeArgs(0) is int k && k > 0 && IsPunct(k, "("))
            {
                Next();
                me.TypeArgs = new List<string>();
                do me.TypeArgs.Add(TypeArg()); while (Accept(","));
                CloseTypeArgs();
            }
            return me;
        }

        /// <summary>`{ A = 1, B = 2 }`, `{ 1, 2 }`, `{ { k, v } }`, `{ [k] = v }` after `new T(...)`; the '{' is consumed.</summary>
        void Initializer(NewExpr n)
        {
            var hole = n.Hole = new HoleExpr { Pos = n.Pos };
            n.Init = new List<Expr>();
            while (!Is("}"))
            {
                int pos = Cur.Pos;
                if (Cur.Kind == Tk.Ident && IsPunct(1, "="))
                {
                    var name = Next(); Next();
                    if (Accept("{"))
                    {
                        // Args = { a, b }: Add calls on the member's own collection
                        while (!Is("}"))
                        {
                            int ep = Cur.Pos;
                            var add = new CallExpr { Pos = ep, Callee = new MemberExpr { Pos = ep, Target = new MemberExpr { Pos = pos, Target = hole, Name = name.Text }, Name = "Add" } };
                            if (Accept("{")) { do add.Args.Add(Expression()); while (Accept(",")); Expect("}"); }
                            else add.Args.Add(Expression());
                            n.Init.Add(add);
                            if (!Accept(",")) break;
                        }
                        Expect("}");
                        if (!Accept(",")) break;
                        continue;
                    }
                    n.Init.Add(new AssignExpr { Pos = pos, Op = "=", Target = new MemberExpr { Pos = pos, Target = hole, Name = name.Text }, Value = Expression() });
                }
                else if (Is("["))
                {
                    var ix = new IndexExpr { Pos = Next().Pos, Target = hole };
                    do ix.Args.Add(Expression()); while (Accept(","));
                    Expect("]");
                    Expect("=");
                    n.Init.Add(new AssignExpr { Pos = pos, Op = "=", Target = ix, Value = Expression() });
                }
                else
                {
                    var add = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = hole, Name = "Add" } };
                    if (Accept("{"))
                    {
                        do add.Args.Add(Expression()); while (Accept(","));
                        Expect("}");
                    }
                    else add.Args.Add(Expression());
                    n.Init.Add(add);
                }
                if (!Accept(",")) break;
            }
            Expect("}");
        }

        /// <summary>$"a{x}b" becomes "a" + x + "b"; {x:F2} calls ToString("F2"), {x,5} pads.</summary>
        Expr Interpolated(Token tok)
        {
            Expr Lit(object v, int pos) => new LitExpr { Pos = pos, Value = v, Type = v.GetType() };
            Expr Call(Expr target, string name, object arg, int pos)
            {
                var c = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = target, Name = name } };
                c.Args.Add(Lit(arg, pos));
                return c;
            }
            Expr acc = Lit("", tok.Pos);
            bool first = true;
            foreach (var part in (List<object>)tok.Value!)
            {
                Expr pe;
                if (part is string s) pe = Lit(s, tok.Pos);
                else
                {
                    var h = (InterpHole)part;
                    var toks = new List<Token>(h.Tokens); // lexed with the string (positions in the source); a copy: the parser splits `>>` in its list
                    var sub = new Parser(toks) { _scan = ScanOf, _statics = _statics, _members = _members, _declared = _declared, _spans = _spans, _cells = _cells, _refs = _refs, _maxNesting = _maxNesting, _depth = _depth }; // the hole sees the same names
                    pe = sub.Expression();
                    if (sub.Cur.Kind != Tk.Eof) throw new SlimCsException($"補間文字列の中に '{sub.Cur.Text}' は書けません", sub.Cur.Pos);
                    if (h.Format != null) pe = Call(pe, "ToString", h.Format, h.Pos);
                    if (h.Align != null)
                    {
                        if (!int.TryParse(h.Align, out int w)) throw new SlimCsException("補間の幅は整数でなければなりません", h.Pos);
                        pe = Call(new BinaryExpr { Pos = h.Pos, Op = "+", Left = Lit("", h.Pos), Right = pe }, w < 0 ? "PadRight" : "PadLeft", Math.Abs(w), h.Pos);
                    }
                }
                // a leading string part replaces the empty seed
                acc = first && part is string ? pe : new BinaryExpr { Pos = tok.Pos, Op = "+", Left = acc, Right = pe };
                first = false;
            }
            return acc;
        }

        /// <summary>At `[`'s contents: is there a `..` before the matching `]` (at depth 0)?</summary>
        bool IsRangeAhead()
        {
            int depth = 0;
            for (int k = 0; _p + k < _t.Count; k++)
            {
                var t = _t[_p + k];
                if (t.Kind != Tk.Punct) continue;
                if (t.Text == "(" || t.Text == "[" || t.Text == "{") depth++;
                else if (t.Text == ")" || t.Text == "}") depth--;
                else if (t.Text == "]") { if (depth-- == 0) return false; }
                else if (t.Text == ".." && depth == 0) return true;
            }
            return false;
        }

        /// <summary>A member of a span (`.` read): Length, IsEmpty, Slice(..), ToArray(); others of a copy.</summary>
        Expr SpanMember(SpanExpr se)
        {
            var dot = Next();
            if (Cur.Kind == Tk.Ident && Cur.Text == "Length" && !IsPunct(1, "(")) { Next(); return SpanLen(se); }
            if (Cur.Kind == Tk.Ident && Cur.Text == "IsEmpty" && !IsPunct(1, "(")) { Next(); return new BinaryExpr { Pos = dot.Pos, Op = "==", Left = SpanLen(se), Right = IntLit(0, dot.Pos) }; }
            if (Cur.Kind == Tk.Ident && Cur.Text == "Slice" && IsPunct(1, "("))
            {
                Next();
                var a = new List<Expr>();
                Arguments(a);
                if (a.Count < 1 || a.Count > 2) throw new SlimCsException("Slice の引数は 1 つか 2 つです", dot.Pos);
                return SubSpan(se, a[0], a.Count == 2 ? a[1] : null, dot.Pos);
            }
            if (Cur.Kind == Tk.Ident && Cur.Text == "ToArray" && IsPunct(1, "(") && IsPunct(2, ")")) { _p += 3; return se.Materialize(); }
            return MemberAfter(se.Materialize(), dot.Pos); // other members: of a copy
        }

        /// <summary>`e[...]` (`[` next): an element, a span's element or slice, x[a..b] (ScriptRanges.Slice).</summary>
        Expr Indexing(Expr e)
        {
            var ix = new IndexExpr { Pos = Next().Pos, Target = e };
            if (e is SpanExpr sx)
            {
                if (IsRangeAhead())
                {
                    // span[a..b]: a slice (no copy)
                    Expr from = Is("..") ? IntLit(0, ix.Pos) : Expression();
                    Expect("..");
                    Expr? to = Is("]") ? null : Expression();
                    Expect("]");
                    return SubSpan(sx, from, to != null ? Minus(to, from) : null, ix.Pos);
                }
                var i = Expression();
                Expect("]");
                ix.Target = sx.Arr;
                ix.Args.Add(new SpanIndexExpr { Pos = i.Pos, Index = i, Off = sx.Off, Len = SpanLen(sx) });
                return ix;
            }
            if (IsRangeAhead())
            {
                // x[a..b]: ScriptRanges.Slice(x, a, b)
                Expr from = Is("..") ? new LitExpr { Pos = ix.Pos, Value = 0, Type = typeof(int) } : Expression();
                Expect("..");
                Expr to = Is("]") ? new LitExpr { Pos = ix.Pos, Value = int.MaxValue, Type = typeof(int) } : Expression();
                Expect("]");
                var sl = new CallExpr { Pos = ix.Pos, Callee = new MemberExpr { Pos = ix.Pos, Target = new NameExpr { Pos = ix.Pos, Name = "SlimCs.ScriptRanges" }, Name = "Slice" } };
                sl.Args.Add(e); sl.Args.Add(from); sl.Args.Add(to);
                return sl;
            }
            do ix.Args.Add(Expression()); while (Accept(","));
            Expect("]");
            return ix;
        }

        Expr Postfix(Expr e)
        {
            while (Cur.Kind == Tk.Punct)
            {
                if (Cur.Text == "!") { Next(); continue; } // x! (null-forgiving): nothing at run time
                if (Cur.Text == "++" || Cur.Text == "--")
                {
                    var op = Next();
                    e = new UnaryExpr { Pos = op.Pos, Op = op.Text, Operand = e, Postfix = true };
                }
                else if (Cur.Text == "." && e is NameExpr { Name: var nsn } && _nullStructs != null && _nullStructs.Contains(nsn) && Peek(1).Kind == Tk.Ident && (Peek(1).Text == "Value" || Peek(1).Text == "HasValue"))
                {
                    // S? of a script struct is the box or null: x.Value is x, x.HasValue is x != null
                    Next();
                    if (Next().Text == "HasValue") e = new BinaryExpr { Pos = e.Pos, Op = "!=", Left = e, Right = new LitExpr { Pos = e.Pos, Value = null, Type = typeof(NullType) } };
                }
                else if (Cur.Text == "." && e is SpanExpr se) e = SpanMember(se);
                else if (Cur.Text == ".")
                {
                    var dot = Next();
                    e = MemberAfter(e, dot.Pos);
                }
                else if (Cur.Text == "?.")
                {
                    // the rest of the chain runs only when e is not null
                    var q = Next();
                    var hole = new HoleExpr { Pos = q.Pos };
                    e = new NullCondExpr { Pos = q.Pos, Target = e, Hole = hole, Access = Postfix(MemberAfter(hole, q.Pos)) };
                }
                else if (Cur.Text == "[") e = Indexing(e);
                else if (Cur.Text == "?" && IsPunct(1, "[") && Cur.Kind == Tk.Punct && !CondAhead())
                {
                    // a?[i]: as a?.x
                    var q = Next();
                    var hole = new HoleExpr { Pos = q.Pos };
                    e = new NullCondExpr { Pos = q.Pos, Target = e, Hole = hole, Access = Postfix(Indexing(hole)) };
                }
                else if (Cur.Text == "(")
                {
                    if (e is MemberExpr sp && sp.Name == "AsSpan" && !(sp.Target is SpanExpr))
                    {
                        // x.AsSpan(), x.AsSpan(start), x.AsSpan(start, length): a span over x (no copy)
                        var a = new List<Expr>();
                        Arguments(a);
                        if (a.Count > 2) throw new SlimCsException("AsSpan の引数は 2 つまでです", sp.Pos);
                        var whole = new SpanExpr { Pos = sp.Pos, Arr = sp.Target, Off = IntLit(0, sp.Pos) };
                        e = a.Count == 0 ? whole : SubSpan(whole, a[0], a.Count > 1 ? a[1] : null, sp.Pos);
                        continue;
                    }
                    var call = new CallExpr { Pos = Cur.Pos, Callee = e };
                    Arguments(call.Args);
                    call.Pos = _t[_p - 1].Pos; // errors of a call are reported at its `)` (as CsLite did)
                    e = UnsafeAdd(call);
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
            if (Cur.Kind == Tk.Ident && IsPunct(1, ":")) { var nt = Next(); Next(); return new NamedArgExpr { Pos = nt.Pos, Name = nt.Text, Value = Argument() }; }
            if (!(Cur.Kind == Tk.Keyword && (Cur.Text == "ref" || Cur.Text == "out" || Cur.Text == "in"))) return Expression();
            var mod = Next();
            var ra = new RefArgExpr { Pos = mod.Pos, Mod = mod.Text };
            if (mod.Text == "out" && Cur.Kind == Tk.Ident && Cur.Text == "_" && (IsPunct(1, ",") || IsPunct(1, ")")) && !(_declared != null && _declared.Contains("_")))
            {
                Next(); // `out _`: a variable nobody reads
                ra.DeclVar = true; ra.DeclName = "$discard" + _spanTemps++;
                return ra;
            }
            if (mod.Text == "out" && IsOutDecl())
            {
                if (Cur.Kind == Tk.Keyword && Cur.Text == "var") { Next(); ra.DeclVar = true; }
                else if (Cur.Kind == Tk.Keyword) ra.DeclType = ArraySuffix(TypeKeyword(Next().Text)!);
                else ra.DeclTypeName = GenericName(nested: true) + ArraySuffixName();
                ra.DeclName = Next().Text;
                Declared(ra.DeclName);
                return ra;
            }
            ra.Operand = Uncast(Unary());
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

        /// <summary>After an identifier, at `&lt;`: type arguments then `.` (a generic type's static member, not a comparison).</summary>
        bool GenericTypeDot()
        {
            int k = SkipTypeName(-1, nested: false);
            return k > 0 && IsPunct(k, ".") && IsPunct(k - 1, ">");
        }

        /// <summary>`sizeof(int)`: a constant for the built-in value types.</summary>
        Expr SizeOf(Token tok)
        {
            // sizeof(int) ...: a constant for the built-in value types
            Next();
            TypeRef(out var st, out var stn);
            Expect(")");
            int size = st == null ? -1 : Type.GetTypeCode(st) switch
            {
                TypeCode.Boolean or TypeCode.Byte or TypeCode.SByte => 1, TypeCode.Char or TypeCode.Int16 or TypeCode.UInt16 => 2,
                TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Single => 4, TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Double => 8, TypeCode.Decimal => 16, _ => -1,
            };
            if (size < 0 && (st == typeof(IntPtr) || st == typeof(UIntPtr) || stn is "IntPtr" or "UIntPtr" or "System.IntPtr" or "System.UIntPtr" or "nint" or "nuint")) size = IntPtr.Size; // (the host's)
            if (size < 0) throw new SlimCsException($"sizeof は組み込みの値型だけに使えます ({stn ?? st?.Name})", tok.Pos);
            return new LitExpr { Pos = tok.Pos, Value = size, Type = typeof(int) };
        }

        /// <summary>At `Activator.CreateInstance&lt;T&gt;()` (its first token already read): new T(), else null (nothing read).</summary>
        NewExpr? ActivatorNew()
        {
            int k = _t[_p - 1].Text == "System" ? 2 : 0; // System.Activator...
            if (k == 2 && !(IsPunct(0, ".") && Peek(1).Text == "Activator")) return null;
            if (!(IsPunct(k, ".") && Peek(k + 1).Text == "CreateInstance" && IsPunct(k + 2, "<"))) return null;
            int save = _p;
            int pos = _t[_p - 1].Pos;
            _p += k + 3;
            var tn = GenericName(nested: true);
            if (!(Accept(">") && Accept("(") && Accept(")"))) { _p = save; return null; }
            return new NewExpr { Pos = pos, TypeName = tn };
        }

        /// <summary>`new T(args) { init }`, `new T[n]`, `new[] { ... }`, `new (int a, int b)[n]` (tok: `new`).</summary>
        Expr ParseNew(Token tok)
        {
            // `new[] { ... }`: the element type comes from the initializer
            int tnPos = Cur.Pos;
            string tn = Is("[") ? "" : Is("(") ? TupleTypeName(arraySuffix: false) : Cur.Kind == Tk.Keyword && TypeKeyword(Cur.Text) != null ? Next().Text : GenericName(nested: true);
            if (tn != "" && Is("?") && (IsPunct(1, "[") || IsPunct(1, "("))) { Next(); tn += "?"; } // new string?[n] / new int?[n] (string? is string)
            if (Is("["))
            {
                Next();
                var na = new NewArrayExpr { Pos = tok.Pos };
                if (!Is("]")) na.Size = Expression();
                if (na.Size != null && Accept(","))
                {
                    // new T[w, h]: a two-dimensional array (Array2<T>)
                    var n2 = new NewExpr { Pos = tnPos, TypeName = "SlimCs.Array2<" + tn + ">" };
                    n2.Args.Add(na.Size); n2.Args.Add(Expression());
                    Expect("]");
                    return n2;
                }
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
                else if (na.Size == null) throw new SlimCsException("配列には長さか初期化子が必要です", tok.Pos);
                return na;
            }
            var n = new NewExpr { Pos = tnPos, TypeName = tn };
            if (!Is("{")) Arguments(n.Args);
            if (SpanArr(tn) != null && (n.Args.Count == 1 || n.Args.Count == 3))
                return n.Args.Count == 1 ? AsSpanExpr(n.Args[0]) : new SpanExpr { Pos = tnPos, Arr = n.Args[0], Off = n.Args[1], Len = n.Args[2] };
            if (Accept("{")) Initializer(n);
            return n;
        }

        Expr Primary()
        {
            var tok = Next();
            switch (tok.Kind)
            {
                case Tk.Literal:
                    return new LitExpr { Pos = tok.Pos, Value = tok.Value, Type = tok.Value?.GetType() ?? typeof(NullType) };
                case Tk.Interp:
                    return Interpolated(tok);
                case Tk.Keyword or Tk.Ident when tok.Text == "stackalloc":
                    return ParseNew(tok); // stackalloc T[n]: an array (spans are arrays in scripts)
                case Tk.Ident when tok.Text == "nameof" && Is("("):
                {
                    Next();
                    var x = Expression();
                    Expect(")");
                    string nm = x is NameExpr nx ? nx.Name : x is MemberExpr mx ? mx.Name : throw new SlimCsException("nameof には名前が必要です", x.Pos);
                    return new LitExpr { Pos = tok.Pos, Value = nm, Type = typeof(string) };
                }
                case Tk.Keyword when tok.Text == "throw":
                    return new ThrowExpr { Pos = tok.Pos, Value = Conditional() };
                case Tk.Ident when tok.Text == "sizeof" && Is("("):
                    return SizeOf(tok);
                case Tk.Ident or Tk.Keyword when (tok.Text == "unchecked" || tok.Text == "checked") && Is("("):
                {
                    Next();
                    var e = Expression();
                    Expect(")");
                    return e is LitExpr ? e : new CheckedExpr { Pos = tok.Pos, Operand = e, On = tok.Text == "checked" };
                }
                case Tk.Ident when _cells != null && _cells.ContainsKey(tok.Text) && !(_spans != null && _spans.Contains(tok.Text)):
                    return CellUse(tok.Text, tok.Pos);
                case Tk.Ident when _spans != null && _spans.Contains(tok.Text):
                    return SpanVar(tok.Text, tok.Pos);
                case Tk.Ident when _refs != null && _refs.Contains(tok.Text):
                    return RefElem(tok.Text, tok.Pos);
                case Tk.Ident when ScanOf.Namespaces.Contains(tok.Text) && Is(".") && Peek(1).Kind == Tk.Ident && (_declared == null || !_declared.Contains(tok.Text)):
                    Next();
                    return Primary(); // a script namespace: N.Json is Json
                case Tk.Ident when ScanOf.Enums.TryGetValue(tok.Text, out var en) && Is(".") && Peek(1).Kind == Tk.Ident && (_declared == null || !_declared.Contains(tok.Text)):
                {
                    Next(); var m = Next();
                    if (!en.TryGetValue(m.Text, out int ev)) throw new SlimCsException($"{tok.Text} に {m.Text} はありません", m.Pos);
                    return new LitExpr { Pos = tok.Pos, Value = ev, Type = typeof(int), Enum = tok.Text };
                }
                case Tk.Ident when ScanOf.Classes.Contains(tok.Text) && Is(".") && Peek(1).Kind == Tk.Ident && (_declared == null || !_declared.Contains(tok.Text)) && !(_members != null && _members.Contains(tok.Text)):
                    Next();
                    { var mn = Next(); return StaticUse(tok.Text + "." + mn.Text, tok.Pos); } // a static member
                case Tk.Ident when _statics != null && _statics.TryGetValue(tok.Text, out var sname) && !(_declared != null && _declared.Contains(tok.Text)) && !(_members != null && _members.Contains(tok.Text) && !_inStatic): // (a member of the class hides an outer class's static)
                    return StaticUse(sname, tok.Pos);
                case Tk.Ident when (tok.Text == "Activator" || tok.Text == "System") && ActivatorNew() is NewExpr an:
                    return an; // Activator.CreateInstance<T>() is new T() (T may be a script class)
                case Tk.Ident when (tok.Text == "GetType" || tok.Text == "GetHashCode") && Is("(") && IsPunct(1, ")") && _members != null && !_members.Contains(tok.Text) && !_declared!.Contains(tok.Text):
                    return new MemberExpr { Pos = tok.Pos, Target = new NameExpr { Pos = tok.Pos, Name = "this" }, Name = tok.Text }; // object's, inside a class: this.GetType()
                case Tk.Ident when tok.Text == "ReferenceEquals" && Is("(") && !(_declared != null && _declared.Contains(tok.Text)) && !(_statics != null && _statics.ContainsKey(tok.Text)):
                    return new MemberExpr { Pos = tok.Pos, Target = new NameExpr { Pos = tok.Pos, Name = "System.Object" }, Name = tok.Text }; // object's, inside a class
                case Tk.Ident when (Is("<") || Is(".")) && GenericTypeDot(): // also System.Buffers.ArrayPool<int>.Shared
                    _p--;
                    return new NameExpr { Pos = tok.Pos, Name = GenericName() }; // Memory<byte>.Empty, EqualityComparer<int>.Default: the type
                case Tk.Ident:
                    if (_members != null && _members.Contains(tok.Text) && !_declared!.Contains(tok.Text))
                        return new MemberExpr { Pos = tok.Pos, Target = new NameExpr { Pos = tok.Pos, Name = "this" }, Name = tok.Text }; // a member of the script class
                    return new NameExpr { Pos = tok.Pos, Name = tok.Text };
                case Tk.Keyword when tok.Text == "default" && !Is("("):
                    return new LitExpr { Pos = tok.Pos, Value = null, Type = typeof(NullType), IsDefault = true }; // `default` of a reference type (classes, readonly structs; a value type's where the target is one: Compiler)
                case Tk.Keyword when (tok.Text == "typeof" || tok.Text == "default") && Is("("):
                {
                    Next();
                    var te = new TypeExpr { Pos = tok.Pos, Default = tok.Text == "default" };
                    if (!te.Default && UnboundGeneric() is string ug) { te.TName = ug; Expect(")"); return te; }
                    if (!te.Default && Cur.Kind == Tk.Keyword && Cur.Text == "void") { Next(); te.T = typeof(void); Expect(")"); return te; }
                    TypeRef(out te.T, out te.TName);
                    Expect(")");
                    return te;
                }
                case Tk.Keyword when tok.Text == "new":
                    return ParseNew(tok);
                case Tk.Keyword when TypeKeyword(tok.Text) != null && Is("."):
                    // int.MaxValue, float.Parse(...)
                    return new NameExpr { Pos = tok.Pos, Name = TypeKeyword(tok.Text)!.FullName! };
                case Tk.Punct when tok.Text == "(":
                {
                    string? firstName = null;
                    if (Cur.Kind == Tk.Ident && IsPunct(1, ":")) { firstName = Next().Text; Next(); } // (a: 1, b: 2)
                    var e = Expression();
                    if (Is(","))
                    {
                        // (a, b): a tuple (Compiler: TupleExpr)
                        var c = new TupleExpr { Pos = tok.Pos };
                        c.Elems.Add(e);
                        var tnames = new List<string?> { firstName };
                        while (Accept(","))
                        {
                            string? en = null;
                            if (Cur.Kind == Tk.Ident && IsPunct(1, ":")) { en = Next().Text; Next(); }
                            tnames.Add(en); c.Elems.Add(Expression());
                        }
                        if (tnames.Exists(x => x != null)) c.Names = tnames;
                        Expect(")");
                        return c;
                    }
                    Expect(")");
                    return e;
                }
            }
            throw new SlimCsException($"式が必要です ('{tok.Text}' があります)", tok.Pos);
        }
    }

    /// <summary>Type of the <c>null</c> literal.</summary>
    internal sealed class NullType { }
}
