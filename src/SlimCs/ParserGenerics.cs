using System;
using System.Runtime.CompilerServices;
using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// Generic script types and methods, expanded on the tokens before parsing (monomorphized):
    /// - `class / struct Name&lt;T, ...&gt;`: a copy per type-argument list the source uses (`Name&lt;byte&gt;` becomes the single
    ///   name token "Name&lt;byte&gt;", the class of that copy);
    /// - a generic method `R M&lt;T&gt;(...)`: overloads for every type argument that the source's generic types use
    ///   (the call picks one by its argument types, Compiler.PickScriptOverload); `M&lt;X&gt;(...)` calls drop the `&lt;X&gt;`.
    /// `where` clauses are dropped.
    /// </summary>
    internal static class ParserGenerics
    {
        sealed class Decl
        {
            public string Name = "";
            public List<string> Params = new List<string>();
            public List<Token> Tokens = new List<Token>(); // from its first modifier to its closing brace
            public int NameAt;                              // index of the name token in Tokens
            public bool Method;
        }

        static readonly HashSet<string> Mods = new HashSet<string> { "public", "private", "protected", "internal", "static", "sealed", "readonly", "partial", "abstract", "unsafe", "new", "override", "virtual", "extern" };

        static bool P(List<Token> t, int i, string s) => i >= 0 && i < t.Count && t[i].Kind == Tk.Punct && t[i].Text == s;
        static bool Id(List<Token> t, int i) => i >= 0 && i < t.Count && t[i].Kind == Tk.Ident;

        /// <summary>At t[i] == "&lt;": the index of the matching "&gt;" when only type-like tokens are inside, else -1 (splits "&gt;&gt;").</summary>
        static int CloseAngle(List<Token> t, int i)
        {
            int depth = 0;
            for (int k = i; k < t.Count; k++)
            {
                var x = t[k];
                if (x.Kind == Tk.Punct)
                {
                    if (x.Text == "<") depth++;
                    else if (x.Text == ">") { if (--depth == 0) return k; }
                    else if (x.Text == ">>")
                    {
                        if (depth == 1) return -1;
                        t[k] = new Token(Tk.Punct, ">", null, x.Pos);
                        t.Insert(k + 1, new Token(Tk.Punct, ">", null, x.Pos + 1));
                        k--; continue;
                    }
                    else if (x.Text != "," && x.Text != "." && x.Text != "[" && x.Text != "]" && x.Text != "?" && x.Text != "(" && x.Text != ")") return -1;
                }
                else if (x.Kind != Tk.Ident && x.Kind != Tk.Keyword) return -1;
            }
            return -1;
        }

        static int CloseBrace(List<Token> t, int open)
        {
            int depth = 0;
            for (int k = open; k < t.Count; k++)
            {
                if (t[k].Kind != Tk.Punct) continue;
                if (t[k].Text == "{") depth++;
                else if (t[k].Text == "}" && --depth == 0) return k;
            }
            throw new SlimCsException(open < t.Count ? "'}' が必要です" : "'{' が必要です", t[Math.Min(open, t.Count - 1)].Pos);
        }

        static string Text(List<Token> t, int from, int to)
        {
            var sb = new System.Text.StringBuilder();
            for (int k = from; k <= to; k++) sb.Append(t[k].Text);
            return sb.ToString();
        }

        /// <summary>Back from the token at k to the first modifier / attribute of its declaration.</summary>
        // where a declaration was cut out: a token its copies replace (indexes would go stale: Instances makes `X<a>` one token)
        const string MarkPrefix = "generic";
        static int _marks;
        static string Mark(List<Token> t, int at)
        {
            var m = new Token(Tk.Ident, MarkPrefix + System.Threading.Interlocked.Increment(ref _marks), null, at < t.Count ? t[at].Pos : 0);
            t.Insert(at, m);
            return m.Text;
        }
        static bool IsMark(Token x) => x.Kind == Tk.Ident && x.Text.StartsWith(MarkPrefix, StringComparison.Ordinal);

        static int DeclStart(List<Token> t, int k)
        {
            while (k > 0 && t[k - 1].Kind == Tk.Ident && Mods.Contains(t[k - 1].Text)) k--;
            return k;
        }

        /// <summary>Cuts out the generic type declarations (by name into types): where each was.</summary>
        static List<(Decl D, string Mark)> CutGenericTypes(List<Token> t, Dictionary<string, Decl> types)
        {
            // 1. generic type declarations: cut out (their copies go where they were)
            var typeAt = new List<(Decl D, string Mark)>();
            for (int i = 0; i + 2 < t.Count; i++)
            {
                if (t[i].Text == "delegate" && t[i].Kind != Tk.Literal && DelegateName(t, i) is int dn)
                {
                    // delegate R D<T>(..);: a copy per use, as a type's (D<int> is the alias "D<int>")
                    int dclose = CloseAngle(t, dn + 1), semi = dclose;
                    while (semi < t.Count && !P(t, semi, ";")) semi++;
                    var dd = new Decl { Name = t[dn].Text };
                    for (int k = dn + 2; k < dclose; k++) if (t[k].Kind == Tk.Ident) dd.Params.Add(t[k].Text);
                    int dstart = DeclStart(t, i);
                    dd.Tokens = t.GetRange(dstart, semi - dstart + 1);
                    dd.NameAt = dn - dstart;
                    types[dd.Name + "`" + dd.Params.Count] = dd;
                    t.RemoveRange(dstart, semi - dstart + 1);
                    typeAt.Add((dd, Mark(t, dstart)));
                    i = dstart;
                    continue;
                }
                if (!(t[i].Kind == Tk.Ident && (t[i].Text == "class" || t[i].Text == "struct" || t[i].Text == "interface") && Id(t, i + 1) && P(t, i + 2, "<"))) continue;
                int close = CloseAngle(t, i + 2);
                if (close < 0) continue;
                var d = new Decl { Name = t[i + 1].Text };
                for (int k = i + 3; k < close; k++) if (t[k].Kind == Tk.Ident) d.Params.Add(t[k].Text);
                int open = close + 1;
                while (open < t.Count && !P(t, open, "{")) open++;
                int end = CloseBrace(t, open);
                int start = DeclStart(t, i);
                d.Tokens = t.GetRange(start, end - start + 1);
                d.NameAt = i + 1 - start;
                // drop `where ...` of the header
                int w = -1;
                for (int k = close - start + 1; k < open - start; k++) if (d.Tokens[k].Kind == Tk.Ident && d.Tokens[k].Text == "where") { w = k; break; }
                if (w >= 0) d.Tokens.RemoveRange(w, open - start - w);
                types[d.Name + "`" + d.Params.Count] = d; // (by arity too: `I<T>` and `I<T, U>` are two types)
                t.RemoveRange(start, end - start + 1);
                typeAt.Add((d, Mark(t, start)));
                i = start;
            }
            return typeAt;
        }

        /// <summary>At `delegate` (a declaration, not an anonymous method): the index of a generic name `D` of `D&lt;..&gt;(`, or null.</summary>
        static int? DelegateName(List<Token> t, int i)
        {
            if (P(t, i + 1, "(") || P(t, i + 1, "{") || P(t, i + 1, "*")) return null;
            for (int k = i + 1; k + 1 < t.Count && !P(t, k, ";") && !P(t, k, "{") && !P(t, k, "("); k++)
                if (Id(t, k) && P(t, k + 1, "<") && CloseAngle(t, k + 1) is int c && c > 0 && P(t, c + 1, "(")) return k;
            return null;
        }

        /// <summary>Cuts out the generic methods (`Type Name&lt;T&gt;(...) [where ...] { ... }` / `=> ...;`) with where each was.</summary>
        static void CutGenericMethods(List<Token> t, List<(Decl D, string Mark)> methods, HashSet<string> methodNames)
        {
            // 2. generic methods: `Type Name<T>(...) [where ...] { ... }` / `=> ...;`
            for (int i = 1; i + 2 < t.Count; i++)
            {
                if (!(Id(t, i) && P(t, i + 1, "<"))) continue;
                var prev = t[i - 1];
                bool typeBefore = prev.Kind == Tk.Ident && !Mods.Contains(prev.Text) && prev.Text != "return" && prev.Text != "new"
                    || prev.Kind == Tk.Keyword && prev.Text != "return" && prev.Text != "new" && prev.Text != "in" && prev.Text != "case"
                    || P(t, i - 1, ">") || P(t, i - 1, "]") || P(t, i - 1, "?");
                if (!typeBefore) continue;
                int close = CloseAngle(t, i + 1);
                if (close < 0 || !P(t, close + 1, "(")) continue;
                int depth = 0, rp = close + 1;
                for (; rp < t.Count; rp++)
                {
                    if (P(t, rp, "(")) depth++;
                    else if (P(t, rp, ")") && --depth == 0) break;
                }
                int after = rp + 1;
                int where = -1;
                if (Id(t, after) && t[after].Text == "where") { where = after; while (after < t.Count && !P(t, after, "{") && !P(t, after, "=>") && !P(t, after, ";")) after++; }
                if (!P(t, after, "{") && !P(t, after, "=>") && !P(t, after, ";")) continue;
                int end;
                if (P(t, after, ";")) end = after; // an abstract / interface method: no body
                else if (P(t, after, "{")) end = CloseBrace(t, after);
                else { end = after; int pd = 0; while (end < t.Count && !(pd == 0 && P(t, end, ";"))) { if (P(t, end, "(") || P(t, end, "{") || P(t, end, "[")) pd++; else if (P(t, end, ")") || P(t, end, "}") || P(t, end, "]")) pd--; end++; } }
                // the declaration starts after the previous `;` / `{` / `}` (modifiers, return type)
                int start = i - 1;
                while (start > 0 && !P(t, start - 1, ";") && !P(t, start - 1, "{") && !P(t, start - 1, "}") && !P(t, start - 1, "]") && !IsMark(t[start - 1])) start--;
                var d = new Decl { Name = t[i].Text, Method = true };
                for (int k = i + 2; k < close; k++) if (t[k].Kind == Tk.Ident) d.Params.Add(t[k].Text);
                var toks = t.GetRange(start, end - start + 1);
                int ni = i - start;
                if (where >= 0) toks.RemoveRange(where - start, after - where);
                toks.RemoveRange(ni + 1, close - i); // the <T>
                d.Tokens = toks; d.NameAt = ni;
                methodNames.Add(d.Name);
                t.RemoveRange(start, end - start + 1);
                methods.Add((d, Mark(t, start)));
                i = start;
            }
        }

        public static void Expand(List<Token> t)
        {
            _genericNames = null; // (indexes of an earlier Expand: its lists may have changed since)
            var types = new Dictionary<string, Decl>();
            var methods = new List<(Decl D, string Mark)>();
            var typeAt = CutGenericTypes(t, types);
            var methodNames = new HashSet<string>();
            CutGenericMethods(t, methods, methodNames);
            if (types.Count == 0 && methods.Count == 0) return;
            // 3. type and method copies, to a fixed point (a copy may use more instances, and has its generic methods cut out)
            var made = new Dictionary<string, List<List<Token>>>(); // instance name -> its type arguments
            var order = new List<(string Name, Decl D)>();
            var copies = new Dictionary<Decl, List<Token>>();
            var puts = new Dictionary<string, List<Token>>(); // a cut declaration's mark -> its copies
            var mangled = new HashSet<string>(); // "M<X>" copies of methods whose type parameters are not in their parameters
            var methodCopies = new List<List<Token>>(); // the generic methods' copies made so far
            var argsSeen = new List<List<Token>>(); // every single type argument (one-parameter generic methods are made for each)
            Instances(t, types, made, order);
            for (int w = 0, mi = 0; ; )
            {
                for (; w < order.Count; w++)
                {
                    var (iname, d) = order[w];
                    var args = made[iname];
                    foreach (var a in args) if (!argsSeen.Exists(x => SameText(x, a))) argsSeen.Add(a);
                    var c = Substitute(d, args, iname);
                    Instances(c, types, made, order);
                    CutGenericMethods(c, methods, methodNames); // (Map<Cell>.Clone<TMap>: a method of the copy)
                    if (!copies.TryGetValue(d, out var list)) copies[d] = list = new List<Token>();
                    list.AddRange(c);
                }
                if (mi == methods.Count) break;
                // 4. generic methods: a copy per type-argument list (MethodTuples)
                for (; mi < methods.Count; mi++)
                {
                    var (d, at) = methods[mi];
                    var lists = new List<List<Token>> { t };
                    lists.AddRange(copies.Values);
                    lists.AddRange(methodCopies); // (M<T> calling N<T>: N<int> of M<int>'s copy)
                    var all = new List<Token>();
                    foreach (var (targs, name) in MethodTuples(d, lists, types, made, order, argsSeen))
                    {
                        var c = Substitute(d, targs, null, name);
                        if (name != null) mangled.Add(name);
                        Instances(c, types, made, order);
                        all.AddRange(c);
                    }
                    puts[at] = all;
                    methodCopies.Add(all);
                }
            }
            // 5. put the copies where the declarations were (a copy may hold marks of its own methods)
            foreach (var (d, at) in typeAt) puts[at] = copies.TryGetValue(d, out var c) ? c : new List<Token>();
            for (bool any = true; any; )
            {
                any = false;
                for (int i = t.Count - 1; i >= 0; i--)
                    if (IsMark(t[i])) { var toks = puts[t[i].Text]; t.RemoveAt(i); t.InsertRange(i, toks); any = true; }
            }
            // 6. M<X>(...) calls of generic methods: the copy named "M<X>", else the overload by argument types
            for (int i = 0; i + 1 < t.Count; i++)
                if (Id(t, i) && methodNames.Contains(t[i].Text) && P(t, i + 1, "<"))
                {
                    int close = CloseAngle(t, i + 1);
                    if (close < 0 || !P(t, close + 1, "(")) continue;
                    var name = t[i].Text + "<" + Text(t, i + 2, close - 1) + ">";
                    if (mangled.Contains(name)) { var pos = t[i].Pos; t.RemoveRange(i, close - i + 1); t.Insert(i, new Token(Tk.Ident, name, null, pos)); }
                    else t.RemoveRange(i + 1, close - i);
                }
        }

        /// <summary>
        /// The type-argument lists to copy generic method d for, each with the copy's name (null: d's own name, an overload).
        /// - its type parameters all in its parameters: overloads (the call picks one by its argument types, Compiler.PickScriptOverload)
        ///   for the lists `M&lt;X, ...&gt;(` calls name, and one parameter: every type argument the source uses; more: those of the generic
        ///   type instances its parameters name (`Create&lt;TMap, TCell&gt;(IMapCreationStrategy&lt;TMap, TCell&gt; s)`: IMapCreationStrategy&lt;Map, Cell&gt;);
        /// - else (`T Get&lt;T&gt;()`): a copy named "M&lt;X&gt;" for each list a call names (the call goes to it), else one overload of the first type argument.
        /// </summary>
        // per token list: where each `Name<` is (the lists only grow while one Expand runs: each is scanned once, from where it stopped)
        [ThreadStatic] static ConditionalWeakTable<List<Token>, GenericNames>? _genericNames;
        sealed class GenericNames { public int Scanned; public readonly Dictionary<string, List<int>> At = new Dictionary<string, List<int>>(); }
        static readonly List<int> NoPositions = new List<int>();

        static List<int> GenericNameAt(List<Token> l, string name)
        {
            var g = (_genericNames ??= new ConditionalWeakTable<List<Token>, GenericNames>()).GetValue(l, _ => new GenericNames());
            for (int i = g.Scanned; i + 1 < l.Count; i++)
                if (Id(l, i) && P(l, i + 1, "<"))
                {
                    if (!g.At.TryGetValue(l[i].Text, out var at)) g.At[l[i].Text] = at = new List<int>();
                    at.Add(i);
                }
            g.Scanned = Math.Max(g.Scanned, l.Count - 1);
            return g.At.TryGetValue(name, out var r) ? r : NoPositions;
        }

        // (a loop, not Exists with a lambda: the lambda's closure was made for every token of the scan, 16% of a large compile's allocations)
        static bool ContainsArgs(List<List<List<Token>>> lists, List<List<Token>> args)
        {
            foreach (var x in lists) if (SameArgs(x, args)) return true;
            return false;
        }

        static List<(List<List<Token>> Args, string? Name)> MethodTuples(Decl d, List<List<Token>> lists, Dictionary<string, Decl> types,
            Dictionary<string, List<List<Token>>> made, List<(string Name, Decl D)> order, List<List<Token>> argsSeen)
        {
            int n = d.Params.Count;
            var explicitArgs = new List<List<List<Token>>>();
            foreach (var l in lists)
                foreach (int i in GenericNameAt(l, d.Name))
                {
                    int close = CloseAngle(l, i + 1);
                    if (close < 0 || !P(l, close + 1, "(")) continue;
                    var args = SplitArgs(l, i + 2, close);
                    if (args.Count == n && !ContainsArgs(explicitArgs, args)) explicitArgs.Add(args);
                }
            // where each type parameter appears in the parameter list
            int pend = d.NameAt + 1, depth = 0;
            for (; pend < d.Tokens.Count; pend++) { if (P(d.Tokens, pend, "(")) depth++; else if (P(d.Tokens, pend, ")") && --depth == 0) break; }
            bool inParams = true;
            foreach (var tp in d.Params)
            {
                bool found = false;
                for (int k = d.NameAt + 1; k < pend && !found; k++) found = d.Tokens[k].Kind == Tk.Ident && d.Tokens[k].Text == tp;
                inParams &= found;
            }
            var r = new List<(List<List<Token>>, string?)>();
            if (!inParams)
            {
                foreach (var a in explicitArgs) r.Add((a, d.Name + "<" + JoinArgs(a) + ">"));
                if (r.Count == 0 && n == 1)
                    r.Add((new List<List<Token>> { argsSeen.Count > 0 ? argsSeen[0] : new List<Token> { new Token(Tk.Ident, "object", null, d.Tokens[d.NameAt].Pos) } }, null));
                return r;
            }
            var lists2 = new List<List<List<Token>>>(explicitArgs);
            void Add(List<List<Token>> a) { if (!lists2.Exists(x => SameArgs(x, a))) lists2.Add(a); }
            if (n == 1) foreach (var a in argsSeen) Add(new List<List<Token>> { a });
            else
            {
                // `G<T1, U>` in the parameters: the type parameters from each instance of G
                for (int k = d.NameAt + 1; k < pend; k++)
                {
                    if (!(Id(d.Tokens, k) && P(d.Tokens, k + 1, "<"))) continue;
                    int close = CloseAngle(d.Tokens, k + 1);
                    if (close < 0) continue;
                    var pat = SplitArgs(d.Tokens, k + 2, close);
                    foreach (var (iname, gd) in order)
                    {
                        if (gd.Name != d.Tokens[k].Text || gd.Params.Count != pat.Count) continue;
                        var ia = made[iname];
                        var bound = new List<Token>?[n];
                        bool ok = true;
                        for (int j = 0; j < pat.Count && ok; j++)
                        {
                            int tp = pat[j].Count == 1 ? d.Params.IndexOf(pat[j][0].Text) : -1;
                            if (tp >= 0) { if (bound[tp] != null && !SameText(bound[tp]!, ia[j])) ok = false; else bound[tp] = ia[j]; }
                            else if (!SameText(pat[j], ia[j])) ok = false;
                        }
                        if (ok && Array.TrueForAll(bound, x => x != null)) Add(new List<List<Token>>(bound!));
                    }
                }
            }
            if (lists2.Count == 0) lists2.Add(new List<List<Token>>(Array.ConvertAll(new int[n], _ => new List<Token> { new Token(Tk.Ident, "object", null, d.Tokens[d.NameAt].Pos) })));
            foreach (var a in lists2) r.Add((a, null));
            return r;
        }

        /// <summary>The comma-separated type arguments in l[from, to) (nested &lt;&gt; kept together).</summary>
        static List<List<Token>> SplitArgs(List<Token> l, int from, int to)
        {
            var args = new List<List<Token>>();
            var cur = new List<Token>();
            int depth = 0;
            for (int k = from; k < to; k++)
            {
                if (P(l, k, "<")) depth++; else if (P(l, k, ">")) depth--;
                if (depth == 0 && P(l, k, ",")) { args.Add(cur); cur = new List<Token>(); continue; }
                cur.Add(l[k]);
            }
            args.Add(cur);
            return args;
        }

        static bool SameArgs(List<List<Token>> a, List<List<Token>> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (!SameText(a[i], b[i])) return false;
            return true;
        }

        static string JoinArgs(List<List<Token>> a)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < a.Count; i++) { if (i > 0) sb.Append(','); foreach (var x in a[i]) sb.Append(x.Text); }
            return sb.ToString();
        }

        static bool SameText(List<Token> a, List<Token> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (a[i].Text != b[i].Text) return false;
            return true;
        }

        /// <summary>`Name&lt;args&gt;` of the generic types in t: the single token "Name&lt;args&gt;" (new ones go to made / order).</summary>
        static void Instances(List<Token> t, Dictionary<string, Decl> types, Dictionary<string, List<List<Token>>> made, List<(string, Decl)> order)
        {
            var names = new HashSet<string>();
            foreach (var d0 in types.Values) names.Add(d0.Name);
            // from the back: an inner instance is one token by the time the outer one is read
            for (int i = t.Count - 2; i >= 0; i--)
            {
                if (!(Id(t, i) && names.Contains(t[i].Text) && P(t, i + 1, "<"))) continue;
                int close = CloseAngle(t, i + 1);
                if (close < 0) continue;
                var args = new List<List<Token>>();
                var cur = new List<Token>();
                int depth = 0;
                for (int k = i + 2; k < close; k++)
                {
                    if (P(t, k, "<")) depth++; else if (P(t, k, ">")) depth--;
                    if (depth == 0 && P(t, k, ",")) { args.Add(cur); cur = new List<Token>(); continue; }
                    cur.Add(t[k]);
                }
                args.Add(cur);
                if (args.Exists(a => a.Count == 0)) continue; // typeof(D<>): no copy (a script generic has no open type)
                if (!types.TryGetValue(t[i].Text + "`" + args.Count, out var d)) continue;
                var name = d.Name + "<" + Text(t, i + 2, close - 1) + ">";
                int pos = t[i].Pos;
                t.RemoveRange(i, close - i + 1);
                t.Insert(i, new Token(Tk.Ident, name, null, pos));
                if (!made.ContainsKey(name)) { made[name] = args; order.Add((name, d)); }
            }
        }

        /// <summary>A copy of d with its type parameters replaced by args; a type gets the name iname (its own bare name too: constructors).</summary>
        static List<Token> Substitute(Decl d, List<List<Token>> args, string? iname, string? rename = null)
        {
            var r = new List<Token>();
            for (int k = 0; k < d.Tokens.Count; k++)
            {
                var x = d.Tokens[k];
                if (rename != null && k == d.NameAt) { r.Add(new Token(Tk.Ident, rename, null, x.Pos)); continue; } // a method copy's own name ("M<X>")
                if (iname != null && k == d.NameAt)
                {
                    r.Add(new Token(Tk.Ident, iname, null, x.Pos));
                    // skip the <T, ...> after the name
                    int depth = 0;
                    for (k++; k < d.Tokens.Count; k++) { if (P(d.Tokens, k, "<")) depth++; else if (P(d.Tokens, k, ">") && --depth == 0) break; }
                    continue;
                }
                int pi = x.Kind == Tk.Ident ? d.Params.IndexOf(x.Text) : -1;
                if (pi >= 0) { foreach (var a in args[pi]) r.Add(new Token(a.Kind, a.Text, a.Value, x.Pos)); continue; }
                if (iname != null && x.Kind == Tk.Ident && x.Text == d.Name && !P(d.Tokens, k + 1, "<")) { r.Add(new Token(Tk.Ident, iname, null, x.Pos)); continue; }
                r.Add(x);
            }
            return r;
        }
    }
}
