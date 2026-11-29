using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SlimCs
{
    public sealed class SlimCsException : Exception
    {
        /// <summary>Offset in the source (-1: unknown).</summary>
        public int Position { get; }
        /// <summary>1-based line and column in the source (0: unknown).</summary>
        public int Line { get; }
        public int Column { get; }
        /// <summary>The name of the source the error is in, when several sources were parsed together (null: one source).</summary>
        public string? File { get; }
        internal readonly string Text = "";
        public SlimCsException(string message, int position) : base($"{message} (at {position})") { Position = position; Text = message; }
        public SlimCsException(string message, int line, int column, int position, Exception? inner = null)
            : base(FormattableString.Invariant($"({line},{column}): {message}"), inner) { Line = line; Column = column; Position = position; Text = message; }
        internal SlimCsException(string? file, string message, int line, int column, int position, Exception? inner)
            : base(FormattableString.Invariant($"{file}({line},{column}): {message}"), inner) { File = file; Line = line; Column = column; Position = position; Text = message; }

        /// <summary>The same error with the line and column of its position in the source.</summary>
        internal static SlimCsException At(string source, int position, string message, Exception? inner = null, SourceFiles? files = null)
        {
            int start = 0;
            string? file = null;
            if (files != null)
            {
                int k = files.Starts.Length - 1;
                while (k > 0 && files.Starts[k] > position) k--;
                start = files.Starts[k]; file = files.Names[k];
            }
            int line = 1, col = 1;
            for (int i = start; i < position && i < source.Length; i++)
            {
                if (source[i] == '\n') { line++; col = 1; } else col++;
            }
            return files == null ? new SlimCsException(message, line, col, position, inner) : new SlimCsException(file, message, line, col, position - start, inner);
        }
    }

    /// <summary>Several sources parsed as one: each starts at Starts[i] of the joined text (they are joined with a newline).</summary>
    internal sealed class SourceFiles
    {
        public readonly string[] Names;
        public readonly int[] Starts;
        public readonly string Text;
        public SourceFiles(IReadOnlyList<(string Name, string Code)> sources)
        {
            Names = new string[sources.Count]; Starts = new int[sources.Count];
            var sb = new StringBuilder();
            for (int i = 0; i < sources.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                Names[i] = sources[i].Name ?? throw new ArgumentNullException("sources", "name");
                Starts[i] = sb.Length;
                sb.Append(sources[i].Code ?? throw new ArgumentNullException("sources", "code"));
            }
            Text = sb.ToString();
        }
    }

    internal enum Tk { Eof, Ident, Keyword, Punct, Literal, Interp }

    /// <summary>`{expr,align:format}` of an interpolated string (the token's Value is a list of strings and holes).</summary>
    internal sealed class InterpHole { public string Src = ""; public int Pos; public string? Align, Format; }

    internal readonly struct Token
    {
        public readonly Tk Kind;
        public readonly string Text;
        public readonly object? Value; // literal value
        public readonly int Pos;
        public Token(Tk kind, string text, object? value, int pos) { Kind = kind; Text = text; Value = value; Pos = pos; }
        public override string ToString() => Text;
    }

    internal static class Lexer
    {
        static readonly HashSet<string> Keywords = new HashSet<string>
        {
            "var", "int", "long", "float", "double", "bool", "string", "char",
            "true", "false", "null", "if", "else", "while", "do", "for", "break", "continue", "return", "new", "using", "foreach", "in", "ref", "out", "try", "catch", "finally", "throw",
            "byte", "sbyte", "short", "ushort", "uint", "ulong", "decimal",
            "void", "object", "is", "as", "switch", "case", "default", "typeof",
        };

        // longest first
        static readonly string[] Puncts =
        {
            "<<=", ">>=",
            "??=", "??", "=>", "==", "!=", "<=", ">=", "&&", "||", "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<", ">>", "..",
            "+", "-", "*", "/", "%", "<", ">", "=", "!", "~", "&", "|", "^", "?", ":", ";", ",", "(", ")", "{", "}", "[", "]", ".",
        };

        // ---- preprocessor: #if / #elif / #else / #endif (no symbols are defined), #region, #pragma, #nullable (ignored) ----

        static bool AtLineStart(string src, int i)
        {
            for (int k = i - 1; k >= 0 && src[k] != '\n'; k--) if (!char.IsWhiteSpace(src[k])) return false;
            return true;
        }

        static string Line(string src, ref int i)
        {
            int e = src.IndexOf('\n', i);
            if (e < 0) e = src.Length;
            var line = src.Substring(i, e - i);
            int c = line.IndexOf("//", StringComparison.Ordinal);
            i = e;
            return (c >= 0 ? line.Substring(0, c) : line).Trim();
        }

        /// <summary>A directive at src[i] ('#'); returns where lexing goes on (past the lines an inactive branch skips).</summary>
        static int Directive(string src, int i, List<(bool Active, bool Taken)> pp)
        {
            int at = i;
            while (true)
            {
                var line = Line(src, ref i).Substring(1).TrimStart();
                int sp = 0;
                while (sp < line.Length && char.IsLetter(line[sp])) sp++;
                string kw = line.Substring(0, sp), rest = line.Substring(sp).Trim();
                bool outer = pp.Count == 0 || pp[pp.Count - 1].Active;
                switch (kw)
                {
                    case "if":
                    {
                        bool parent = outer;
                        bool v = parent && PpExpr(rest, at);
                        pp.Add((v, v));
                        break;
                    }
                    case "elif":
                    case "else":
                    {
                        if (pp.Count == 0) throw new SlimCsException($"#{kw} に対応する #if がありません", at);
                        var (_, taken) = pp[pp.Count - 1];
                        bool parent = pp.Count < 2 || pp[pp.Count - 2].Active;
                        bool v = parent && !taken && (kw == "else" || PpExpr(rest, at));
                        pp[pp.Count - 1] = (v, taken || v);
                        break;
                    }
                    case "endif":
                        if (pp.Count == 0) throw new SlimCsException("#endif に対応する #if がありません", at);
                        pp.RemoveAt(pp.Count - 1);
                        break;
                    case "region": case "endregion": case "pragma": case "nullable": case "warning": case "line":
                        break;
                    case "error":
                        if (outer) throw new SlimCsException("#error " + rest, at);
                        break;
                    case "define": case "undef":
                        throw new SlimCsException("#define / #undef は使えません", at);
                    default:
                        throw new SlimCsException($"プリプロセッサ指令 #{kw} は使えません", at);
                }
                if (pp.Count == 0 || pp[pp.Count - 1].Active) return i;
                // an inactive branch: skip lines up to the next directive
                while (true)
                {
                    if (i >= src.Length) throw new SlimCsException("#endif がありません", at);
                    i++; // past '\n'
                    int k = i;
                    while (k < src.Length && src[k] != '\n' && char.IsWhiteSpace(src[k])) k++;
                    if (k < src.Length && src[k] == '#') { i = at = k; break; }
                    int e = src.IndexOf('\n', i);
                    i = e < 0 ? src.Length : e;
                }
            }
        }

        /// <summary>A #if condition: symbols (none defined), true / false, !, &amp;&amp;, ||, ==, !=, ( ).</summary>
        static bool PpExpr(string s, int at)
        {
            int p = 0;
            void Ws() { while (p < s.Length && char.IsWhiteSpace(s[p])) p++; }
            bool Or()
            {
                bool v = And();
                while (true) { Ws(); if (p + 1 < s.Length && s[p] == '|' && s[p + 1] == '|') { p += 2; v = And() | v; } else return v; }
            }
            bool And()
            {
                bool v = Eq();
                while (true) { Ws(); if (p + 1 < s.Length && s[p] == '&' && s[p + 1] == '&') { p += 2; v = Eq() & v; } else return v; }
            }
            bool Eq()
            {
                bool v = Un();
                while (true)
                {
                    Ws();
                    if (p + 1 < s.Length && (s[p] == '=' || s[p] == '!') && s[p + 1] == '=') { bool ne = s[p] == '!'; p += 2; bool r = Un(); v = ne ? v != r : v == r; }
                    else return v;
                }
            }
            bool Un()
            {
                Ws();
                if (p < s.Length && s[p] == '!') { p++; return !Un(); }
                if (p < s.Length && s[p] == '(') { p++; bool v = Or(); Ws(); if (p < s.Length && s[p] == ')') p++; else throw new SlimCsException("#if の式に ')' が必要です", at); return v; }
                int b = p;
                while (p < s.Length && (char.IsLetterOrDigit(s[p]) || s[p] == '_')) p++;
                if (p == b) throw new SlimCsException("#if の式が読めません", at);
                return s.Substring(b, p - b) == "true";
            }
            bool r = Or();
            Ws();
            if (p != s.Length) throw new SlimCsException("#if の式が読めません", at);
            return r;
        }

        public static List<Token> Lex(string src)
        {
            var list = new List<Token>();
            int i = 0, n = src.Length;
            List<(bool Active, bool Taken)>? pp = null; // #if nesting
            while (true)
            {
                while (i < n)
                {
                    char c = src[i];
                    if (c == '#' && AtLineStart(src, i)) i = Directive(src, i, pp ??= new List<(bool Active, bool Taken)>());
                    else if (char.IsWhiteSpace(c)) i++;
                    else if (c == '/' && i + 1 < n && src[i + 1] == '/') { while (i < n && src[i] != '\n') i++; }
                    else if (c == '/' && i + 1 < n && src[i + 1] == '*')
                    {
                        int e = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                        if (e < 0) throw new SlimCsException("コメントが閉じていません", i);
                        i = e + 2;
                    }
                    else break;
                }
                if (i >= n) { list.Add(new Token(Tk.Eof, "<eof>", null, i)); return list; }
                int start = i;
                char ch = src[i];
                if (char.IsLetter(ch) || ch == '_')
                {
                    while (i < n && (char.IsLetterOrDigit(src[i]) || src[i] == '_')) i++;
                    string id = src.Substring(start, i - start);
                    if (Keywords.Contains(id))
                    {
                        if (id == "true") list.Add(new Token(Tk.Literal, id, true, start));
                        else if (id == "false") list.Add(new Token(Tk.Literal, id, false, start));
                        else if (id == "null") list.Add(new Token(Tk.Literal, id, null, start));
                        else list.Add(new Token(Tk.Keyword, id, null, start));
                    }
                    else list.Add(new Token(Tk.Ident, id, null, start));
                }
                else if (char.IsDigit(ch) || (ch == '.' && i + 1 < n && char.IsDigit(src[i + 1])))
                    list.Add(LexNumber(src, ref i));
                else if (ch == '"') list.Add(new Token(Tk.Literal, "string", LexString(src, ref i, '"'), start));
                else if (ch == '@' && i + 1 < n && src[i + 1] == '"') list.Add(new Token(Tk.Literal, "string", LexVerbatim(src, ref i), start));
                else if (ch == '$' && i + 1 < n && (src[i + 1] == '"' || (src[i + 1] == '@' && i + 2 < n && src[i + 2] == '"'))) list.Add(LexInterp(src, ref i));
                else if (ch == '\'')
                {
                    string s = LexString(src, ref i, '\'');
                    if (s.Length != 1) throw new SlimCsException("文字リテラルは 1 文字です", start);
                    list.Add(new Token(Tk.Literal, "char", s[0], start));
                }
                else
                {
                    string? p = null;
                    // `a?.b` (but not `c ? .5 : 1`)
                    if (ch == '?' && i + 2 < n && src[i + 1] == '.' && !char.IsDigit(src[i + 2])) p = "?.";
                    else
                    foreach (var q in Puncts)
                        if (string.CompareOrdinal(src, i, q, 0, q.Length) == 0) { p = q; break; }
                    if (p == null) throw new SlimCsException($"使えない文字 '{ch}' です", i);
                    i += p.Length;
                    list.Add(new Token(Tk.Punct, p, null, start));
                }
            }
        }

        static Token LexNumber(string src, ref int i)
        {
            var t = LexNumberCore(src, ref i, out int digitsEnd);
            // a letter or digit right after the number: a suffix that does not exist (1.5L, 5x)
            if (i < src.Length && (char.IsLetterOrDigit(src[i]) || src[i] == '_'))
            {
                int e = i;
                while (e < src.Length && (char.IsLetterOrDigit(src[e]) || src[e] == '_')) e++;
                throw new SlimCsException($"数値の接尾辞 '{src.Substring(digitsEnd, e - digitsEnd)}' は使えません", digitsEnd);
            }
            return t;
        }

        static Token LexNumberCore(string src, ref int i, out int digitsEnd)
        {
            int start = i, n = src.Length;
            if (src[i] == '0' && i + 1 < n && (src[i + 1] == 'x' || src[i + 1] == 'X'))
            {
                i += 2;
                int hs = i;
                while (i < n && (Uri.IsHexDigit(src[i]) || src[i] == '_')) i++;
                digitsEnd = i;
                string hex = src.Substring(hs, i - hs);
                if (hex.Length == 0 || hex[0] == '_' || hex[hex.Length - 1] == '_') throw new SlimCsException("数値の書き方が正しくありません", start);
                if (!ulong.TryParse(hex.Replace("_", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hv))
                    throw new SlimCsException("整数が大きすぎます", start);
                return IntToken(src, ref i, hv, start);
            }
            if (src[i] == '0' && i + 1 < n && (src[i + 1] == 'b' || src[i + 1] == 'B'))
            {
                i += 2;
                int bs = i;
                while (i < n && (src[i] == '0' || src[i] == '1' || src[i] == '_')) i++;
                digitsEnd = i;
                string bin = src.Substring(bs, i - bs);
                if (bin.Length == 0 || bin[0] == '_' || bin[bin.Length - 1] == '_') throw new SlimCsException("数値の書き方が正しくありません", start);
                bin = bin.Replace("_", "").TrimStart('0');
                if (bin.Length > 64) throw new SlimCsException("整数が大きすぎます", start);
                ulong bv = 0;
                foreach (char d in bin) bv = bv << 1 | (uint)(d - '0');
                return IntToken(src, ref i, bv, start);
            }
            bool real = false;
            while (i < n && (char.IsDigit(src[i]) || src[i] == '_')) i++;
            if (i + 1 < n && src[i] == '.' && char.IsDigit(src[i + 1]))
            {
                real = true; i++;
                while (i < n && (char.IsDigit(src[i]) || src[i] == '_')) i++;
            }
            if (i < n && (src[i] == 'e' || src[i] == 'E'))
            {
                real = true; i++;
                if (i < n && (src[i] == '+' || src[i] == '-')) i++;
                while (i < n && char.IsDigit(src[i])) i++;
            }
            digitsEnd = i;
            string raw = src.Substring(start, i - start);
            if (raw[raw.Length - 1] == '_' || raw.Contains("_.") || raw.Contains("._") || raw.Contains("_e") || raw.Contains("_E"))
                throw new SlimCsException("数値の書き方が正しくありません", start);
            string text = raw.Replace("_", "");
            char suf = i < n ? char.ToLowerInvariant(src[i]) : '\0';
            if (suf == 'f') { i++; return new Token(Tk.Literal, "float", float.Parse(text, CultureInfo.InvariantCulture), start); }
            if (suf == 'd') { i++; return new Token(Tk.Literal, "double", double.Parse(text, CultureInfo.InvariantCulture), start); }
            if (suf == 'm') { i++; return new Token(Tk.Literal, "decimal", decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture), start); }
            if (real) return new Token(Tk.Literal, "double", double.Parse(text, CultureInfo.InvariantCulture), start);
            if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var v))
                throw new SlimCsException("整数が大きすぎます", start);
            return IntToken(src, ref i, v, start);
        }

        static Token IntToken(string src, ref int i, ulong v, int start)
        {
            // suffixes U / L / UL / LU; without one the type is the first of int, uint, long, ulong that fits (C#)
            bool isLong = false, isUnsigned = false;
            for (int k = 0; k < 2 && i < src.Length; k++)
            {
                char c = char.ToLowerInvariant(src[i]);
                if (c == 'l' && !isLong) { isLong = true; i++; }
                else if (c == 'u' && !isUnsigned) { isUnsigned = true; i++; }
                else break;
            }
            if (!isLong && !isUnsigned && v <= int.MaxValue) return new Token(Tk.Literal, "int", (int)v, start);
            if (!isLong && v <= uint.MaxValue) return new Token(Tk.Literal, "uint", (uint)v, start); // -2147483648 is folded by the parser
            if (!isUnsigned && v <= long.MaxValue) return new Token(Tk.Literal, "long", (long)v, start);
            return new Token(Tk.Literal, "ulong", v, start);
        }

        static string LexString(string src, ref int i, char q)
        {
            int start = i++;
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= src.Length || src[i] == '\n') throw new SlimCsException(q == '"' ? "文字列が閉じていません" : "文字リテラルが閉じていません", start);
                char c = src[i++];
                if (c == q) return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                sb.Append(Escape(src, ref i, start));
            }
        }

        /// <summary>The character of an escape sequence; i is just after the backslash.</summary>
        static char Escape(string src, ref int i, int start)
        {
            if (i >= src.Length) throw new SlimCsException("文字列が閉じていません", start);
            char e = src[i++];
            switch (e)
            {
                case 'n': return '\n';
                case 't': return '\t';
                case 'r': return '\r';
                case '0': return '\0';
                case 'b': return '\b';
                case 'f': return '\f';
                case 'a': return '\a';
                case 'v': return '\v';
                case '\\': return '\\';
                case '\'': return '\'';
                case '"': return '"';
                case 'u':
                {
                    if (i + 4 > src.Length) throw new SlimCsException("使えないエスケープです", i);
                    char u = (char)Convert.ToInt32(src.Substring(i, 4), 16);
                    i += 4;
                    return u;
                }
                default: throw new SlimCsException("使えないエスケープです", i - 1);
            }
        }

        // @"..." : no escapes, "" is a quote, may span lines
        static string LexVerbatim(string src, ref int i)
        {
            int start = i;
            i += 2;
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= src.Length) throw new SlimCsException("文字列が閉じていません", start);
                char c = src[i++];
                if (c != '"') { sb.Append(c); continue; }
                if (i < src.Length && src[i] == '"') { sb.Append('"'); i++; continue; }
                return sb.ToString();
            }
        }

        // $"text {expr,align:format} text" / $@"..."
        static Token LexInterp(string src, ref int i)
        {
            int start = i++;
            bool verbatim = src[i] == '@';
            if (verbatim) i++;
            i++;
            var parts = new List<object>();
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= src.Length || (!verbatim && src[i] == '\n')) throw new SlimCsException("文字列が閉じていません", start);
                char c = src[i];
                if (c == '"')
                {
                    if (verbatim && i + 1 < src.Length && src[i + 1] == '"') { sb.Append('"'); i += 2; continue; }
                    i++;
                    break;
                }
                if (c == '{')
                {
                    if (i + 1 < src.Length && src[i + 1] == '{') { sb.Append('{'); i += 2; continue; }
                    if (sb.Length > 0) { parts.Add(sb.ToString()); sb.Clear(); }
                    parts.Add(LexHole(src, ref i, start));
                    continue;
                }
                if (c == '}')
                {
                    if (i + 1 < src.Length && src[i + 1] == '}') { sb.Append('}'); i += 2; continue; }
                    throw new SlimCsException("補間文字列の中の '}' は '}}' と書きます", i);
                }
                i++;
                if (c == '\\' && !verbatim) sb.Append(Escape(src, ref i, start));
                else sb.Append(c);
            }
            if (sb.Length > 0) parts.Add(sb.ToString());
            return new Token(Tk.Interp, "$\"", parts, start);
        }

        static InterpHole LexHole(string src, ref int i, int start)
        {
            int hs = ++i, depth = 0, colon = -1, comma = -1;
            while (true)
            {
                if (i >= src.Length) throw new SlimCsException("文字列が閉じていません", start);
                char c = src[i];
                if (c == '"' || c == '\'') { LexString(src, ref i, c); continue; }
                if (c == '(' || c == '[' || c == '{') depth++;
                else if (c == ')' || c == ']') depth--;
                else if (c == '}') { if (depth == 0) break; depth--; }
                else if (depth == 0 && c == ':' && colon < 0) colon = i;
                else if (depth == 0 && c == ',' && comma < 0 && colon < 0) comma = i;
                i++;
            }
            int exprEnd = comma >= 0 ? comma : colon >= 0 ? colon : i;
            var h = new InterpHole { Src = src.Substring(hs, exprEnd - hs), Pos = hs };
            if (comma >= 0) h.Align = src.Substring(comma + 1, (colon >= 0 ? colon : i) - comma - 1).Trim();
            if (colon >= 0) h.Format = src.Substring(colon + 1, i - colon - 1);
            i++;
            return h;
        }
    }
}
