using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// `partial class / struct / interface X`: the parts merged on the tokens before parsing. The first part keeps its place;
    /// the members of the others are moved to the end of its body, and their base lists are added to its own.
    /// </summary>
    internal static class ParserPartial
    {
        static bool P(List<Token> t, int i, string s) => i >= 0 && i < t.Count && t[i].Kind == Tk.Punct && t[i].Text == s;
        static bool IsKind(Token x) => x.Text == "class" || x.Text == "struct" || x.Text == "interface";

        public static void Merge(List<Token> t)
        {
            Dictionary<string, (int Open, int Close)>? first = null;
            for (int i = 0; i + 2 < t.Count; i++)
            {
                if (!(t[i].Kind == Tk.Ident && t[i].Text == "partial" && IsKind(t[i + 1]) && t[i + 2].Kind == Tk.Ident)) continue;
                int k = i + 3;
                string key = t[i + 2].Text;
                if (P(t, k, "<")) { int d = 0; do { if (P(t, k, "<")) d++; else if (P(t, k, ">")) d--; key += t[k].Text; k++; } while (d > 0 && k < t.Count); }
                int colon = P(t, k, ":") ? k : -1;
                int open = k;
                while (open < t.Count && !P(t, open, "{")) open++;
                if (open >= t.Count) return;
                int close = Close(t, open);
                if (close < 0) return;
                first ??= new Dictionary<string, (int, int)>();
                if (!first.TryGetValue(key, out var f)) { first[key] = (open, close); i = open; continue; }
                // a later part: cut it out (from its modifiers), its members to the end of the first part's body
                int start = i;
                while (true)
                {
                    if (start > 0 && t[start - 1].Kind == Tk.Ident && IsModifier(t[start - 1].Text)) { start--; continue; }
                    if (P(t, start - 1, "]")) { int q = start - 1, d = 0; for (; q >= 0; q--) { if (P(t, q, "]")) d++; else if (P(t, q, "[") && --d == 0) break; } if (q >= 0 && (q == 0 || P(t, q - 1, ";") || P(t, q - 1, "}") || P(t, q - 1, "{") || P(t, q - 1, "]"))) { start = q; continue; } }
                    break;
                }
                var body = t.GetRange(open + 1, close - open - 1);
                List<Token>? bases = colon >= 0 ? t.GetRange(colon + 1, open - colon - 1) : null;
                t.RemoveRange(start, close - start + 1);
                t.InsertRange(f.Close, body);
                int moved = body.Count;
                if (bases != null && bases.Count > 0)
                {
                    // `: A` of a later part: `X : A` / `X : B, A`
                    int at = f.Open;
                    bool has = false;
                    for (int q = f.Open - 1; q >= 0 && !(t[q].Kind == Tk.Ident && t[q].Text == "partial"); q--) if (P(t, q, ":")) { has = true; break; }
                    var ins = new List<Token> { new Token(Tk.Punct, has ? "," : ":", null, bases[0].Pos) };
                    ins.AddRange(bases);
                    t.InsertRange(at, ins);
                    f.Open += ins.Count; moved += ins.Count;
                }
                f.Close += moved;
                first[key] = f;
                // positions after the first part moved: the others recorded after it (none: parts are met in order) are left as they are
                foreach (var kv in new List<KeyValuePair<string, (int Open, int Close)>>(first))
                    if (kv.Key != key && kv.Value.Open > f.Open) first[kv.Key] = (kv.Value.Open + moved, kv.Value.Close + moved);
                i = start - 1;
            }
        }

        static bool IsModifier(string s) => s is "public" or "private" or "protected" or "internal" or "static" or "sealed" or "abstract" or "unsafe" or "readonly" or "ref";

        static int Close(List<Token> t, int open)
        {
            int d = 0;
            for (int k = open; k < t.Count; k++)
            {
                if (P(t, k, "{")) d++;
                else if (P(t, k, "}") && --d == 0) return k;
            }
            return -1;
        }
    }
}
