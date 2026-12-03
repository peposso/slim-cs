using System;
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
                if (Id(t, after) && t[after].Text == "where") { where = after; while (after < t.Count && !P(t, after, "{") && !P(t, after, "=>")) after++; }
                if (!P(t, after, "{") && !P(t, after, "=>")) continue;
                int end;
                if (P(t, after, "{")) end = CloseBrace(t, after);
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
            var types = new Dictionary<string, Decl>();
            var methods = new List<(Decl D, string Mark)>();
            var typeAt = CutGenericTypes(t, types);
            var methodNames = new HashSet<string>();
            CutGenericMethods(t, methods, methodNames);
            if (types.Count == 0 && methods.Count == 0) return;
            // 3. type instances, to a fixed point (a copy may use more instances)
            var made = new Dictionary<string, List<List<Token>>>(); // instance name -> its type arguments
            var order = new List<(string Name, Decl D)>();
            var copies = new Dictionary<Decl, List<Token>>();
            Instances(t, types, made, order);
            var argsSeen = new List<List<Token>>(); // every single type argument (generic methods are made for each)
            for (int w = 0; w < order.Count; w++)
            {
                var (iname, d) = order[w];
                var args = made[iname];
                foreach (var a in args) if (!argsSeen.Exists(x => SameText(x, a))) argsSeen.Add(a);
                var c = Substitute(d, args, iname);
                Instances(c, types, made, order);
                if (!copies.TryGetValue(d, out var list)) copies[d] = list = new List<Token>();
                list.AddRange(c);
            }
            // 4. generic methods: one overload per type argument seen (T must be in the parameters, else just the first)
            var puts = new Dictionary<string, List<Token>>(); // a cut declaration's mark -> its copies
            foreach (var (d, at) in methods)
            {
                var all = new List<Token>();
                if (d.Params.Count != 1) throw new SlimCsException($"型引数が 2 つ以上のジェネリックメソッド '{d.Name}' はまだ使えません", d.Tokens[d.NameAt].Pos);
                bool inParams = false;
                for (int k = d.NameAt + 1; k < d.Tokens.Count && !P(d.Tokens, k, ")"); k++) if (d.Tokens[k].Kind == Tk.Ident && d.Tokens[k].Text == d.Params[0]) inParams = true;
                var targs = argsSeen.Count > 0 ? argsSeen : new List<List<Token>> { new List<Token> { new Token(Tk.Ident, "object", null, d.Tokens[d.NameAt].Pos) } };
                foreach (var a in inParams ? targs : targs.GetRange(0, 1))
                {
                    var c = Substitute(d, new List<List<Token>> { a }, null);
                    Instances(c, types, made, order);
                    all.AddRange(c);
                }
                puts[at] = all;
            }
            // type instances made by the method copies
            for (int w = 0; w < order.Count; w++)
            {
                var (iname, d) = order[w];
                if (copies.TryGetValue(d, out var have) && ContainsName(have, iname)) continue;
                var c = Substitute(d, made[iname], iname);
                Instances(c, types, made, order);
                if (!copies.TryGetValue(d, out var list)) copies[d] = list = new List<Token>();
                list.AddRange(c);
            }
            // 5. put the copies where the declarations were (from the back: indexes stay right)
            foreach (var (d, at) in typeAt) puts[at] = copies.TryGetValue(d, out var c) ? c : new List<Token>();
            for (int i = t.Count - 1; i >= 0; i--)
                if (IsMark(t[i])) { var toks = puts[t[i].Text]; t.RemoveAt(i); t.InsertRange(i, toks); }
            // 6. M<X>(...) calls of generic methods: the overload by argument types
            for (int i = 0; i + 1 < t.Count; i++)
                if (Id(t, i) && methodNames.Contains(t[i].Text) && P(t, i + 1, "<"))
                {
                    int close = CloseAngle(t, i + 1);
                    if (close > 0 && P(t, close + 1, "(")) t.RemoveRange(i + 1, close - i);
                }
        }

        static bool SameText(List<Token> a, List<Token> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (a[i].Text != b[i].Text) return false;
            return true;
        }

        static bool ContainsName(List<Token> t, string name)
        {
            for (int i = 0; i + 1 < t.Count; i++) if ((t[i].Text == "class" || t[i].Text == "struct" || t[i].Text == "interface") && t[i + 1].Text == name) return true;
            return false;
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
                if (!types.TryGetValue(t[i].Text + "`" + args.Count, out var d)) continue;
                var name = d.Name + "<" + Text(t, i + 2, close - 1) + ">";
                int pos = t[i].Pos;
                t.RemoveRange(i, close - i + 1);
                t.Insert(i, new Token(Tk.Ident, name, null, pos));
                if (!made.ContainsKey(name)) { made[name] = args; order.Add((name, d)); }
            }
        }

        /// <summary>A copy of d with its type parameters replaced by args; a type gets the name iname (its own bare name too: constructors).</summary>
        static List<Token> Substitute(Decl d, List<List<Token>> args, string? iname)
        {
            var r = new List<Token>();
            for (int k = 0; k < d.Tokens.Count; k++)
            {
                var x = d.Tokens[k];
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
