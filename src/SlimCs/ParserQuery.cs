using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// LINQ query expressions, rewritten on the tokens before parsing into the method calls they mean:
    /// `from x in E where C orderby K descending, K2 select S` is `(E).Where(x => C).OrderByDescending(x => K).ThenBy(x => K2).Select(x => S)`.
    /// The forms: one `from` (a typed `from T x` is a Cast&lt;T&gt;), where, orderby (ascending / descending, several keys), select.
    /// Others (let, join, group, a second from, into) are left as they are (a syntax error later).
    /// </summary>
    internal static class ParserQuery
    {
        static readonly HashSet<string> Clauses = new HashSet<string> { "where", "select", "orderby", "let", "join", "group", "from", "into" };

        public static void Expand(List<Token> t)
        {
            // from the back: a query inside another is rewritten first
            for (int i = t.Count - 1; i >= 0; i--)
                if (IsQueryStart(t, i, out _, out _)) Rewrite(t, i);
        }

        static bool Id(List<Token> t, int i, string? text = null) => i < t.Count && t[i].Kind == Tk.Ident && (text == null || t[i].Text == text);
        static bool P(List<Token> t, int i, string text) => i < t.Count && t[i].Kind == Tk.Punct && t[i].Text == text;

        /// <summary>`from x in` / `from T x in` at i: the variable's index and the index of `in`.</summary>
        static bool IsQueryStart(List<Token> t, int i, out int var, out int inAt)
        {
            var = inAt = -1;
            if (!Id(t, i, "from")) return false;
            if (Id(t, i + 1) && i + 2 < t.Count && t[i + 2].Text == "in") { var = i + 1; inAt = i + 2; return true; }
            if ((Id(t, i + 1) || t.Count > i + 1 && t[i + 1].Kind == Tk.Keyword) && Id(t, i + 2) && i + 3 < t.Count && t[i + 3].Text == "in") { var = i + 2; inAt = i + 3; return true; }
            return false;
        }

        /// <summary>The end (exclusive) of the expression starting at k: the next clause keyword, or a closing token / `;` / `,`, at depth 0.</summary>
        static int ExprEnd(List<Token> t, int k)
        {
            int depth = 0;
            for (; k < t.Count; k++)
            {
                var x = t[k];
                if (x.Kind == Tk.Punct)
                {
                    if (x.Text == "(" || x.Text == "[" || x.Text == "{") depth++;
                    else if (x.Text == ")" || x.Text == "]" || x.Text == "}") { if (depth == 0) return k; depth--; }
                    else if (depth == 0 && (x.Text == ";" || x.Text == ",")) return k;
                }
                else if (depth == 0 && x.Kind == Tk.Ident && Clauses.Contains(x.Text)) return k;
                else if (x.Kind == Tk.Eof) return k;
            }
            return k;
        }

        static void Rewrite(List<Token> t, int q)
        {
            IsQueryStart(t, q, out int vi, out int inAt);
            var v = t[vi];
            int pos = t[q].Pos;
            Token Tok(Tk k, string s) => new Token(k, s, null, pos);
            var o = new List<Token> { Tok(Tk.Punct, "(") };
            int srcEnd = ExprEnd(t, inAt + 1);
            if (srcEnd == inAt + 1) return;
            o.Add(Tok(Tk.Punct, "("));
            o.AddRange(t.GetRange(inAt + 1, srcEnd - inAt - 1));
            o.Add(Tok(Tk.Punct, ")"));
            if (vi == q + 2)
            {
                // from T x in e: e.Cast<T>()
                o.Add(Tok(Tk.Punct, ".")); o.Add(Tok(Tk.Ident, "Cast")); o.Add(Tok(Tk.Punct, "<")); o.Add(t[q + 1]); o.Add(Tok(Tk.Punct, ">"));
                o.Add(Tok(Tk.Punct, "(")); o.Add(Tok(Tk.Punct, ")"));
            }
            void Call(string m, int from, int to)
            {
                o.Add(Tok(Tk.Punct, ".")); o.Add(Tok(Tk.Ident, m)); o.Add(Tok(Tk.Punct, "("));
                o.Add(new Token(Tk.Ident, v.Text, null, v.Pos)); o.Add(Tok(Tk.Punct, "=>"));
                o.AddRange(t.GetRange(from, to - from));
                o.Add(Tok(Tk.Punct, ")"));
            }
            int k = srcEnd;
            while (true)
            {
                if (!Id(t, k)) return; // (no select: not a query this rewrite knows)
                var kw = t[k].Text;
                if (kw == "where") { int e = ExprEnd(t, k + 1); Call("Where", k + 1, e); k = e; continue; }
                if (kw == "orderby")
                {
                    bool first = true;
                    for (k++; ; )
                    {
                        int e = ExprEnd(t, k);
                        int keyEnd = e;
                        bool desc = false;
                        if (keyEnd > k && Id(t, keyEnd - 1, "descending")) { desc = true; keyEnd--; }
                        else if (keyEnd > k && Id(t, keyEnd - 1, "ascending")) keyEnd--;
                        Call((first ? "OrderBy" : "ThenBy") + (desc ? "Descending" : ""), k, keyEnd);
                        first = false;
                        k = e;
                        if (P(t, k, ",")) { k++; continue; }
                        break;
                    }
                    continue;
                }
                if (kw == "select")
                {
                    int e = ExprEnd(t, k + 1);
                    if (e < t.Count && Id(t, e)) return; // (select ... into / another clause: not handled)
                    // `select x` of the variable itself after another clause: nothing to call
                    if (!(e == k + 2 && t[k + 1].Kind == Tk.Ident && t[k + 1].Text == v.Text && k > srcEnd)) Call("Select", k + 1, e);
                    o.Add(Tok(Tk.Punct, ")"));
                    t.RemoveRange(q, e - q);
                    t.InsertRange(q, o);
                    return;
                }
                return; // let / join / group / from / into
            }
        }
    }
}
