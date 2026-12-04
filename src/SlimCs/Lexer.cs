using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SlimCs
{
#if !SLIMCS // shared with the runtime: a script compiler uses the host's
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
    }

    /// <summary>
    /// Where the lines of the sources of a script start (positions in all of them, joined): turns a position into a source, line and column.
    /// The sources themselves are not kept.
    /// </summary>
    internal sealed class SourceMap
    {
        readonly List<string?> _names = new List<string?>();
        readonly List<int> _fileStarts = new List<int>(), _fileLine0 = new List<int>(), _lines = new List<int>();
        internal int End; // where the next source starts (one past the previous one's end)

        /// <summary>Adds a source at End: records its line starts.</summary>
        internal int Add(string? name, ReadOnlyMemory<char> code) => Add(name, code.Span); // (a script's char span)
        internal int Add(string? name, ReadOnlySpan<char> code)
        {
            int at = End;
            _names.Add(name); _fileStarts.Add(at); _fileLine0.Add(_lines.Count);
            _lines.Add(at);
            for (int i = 0; i < code.Length; i++) if (code[i] == '\n') _lines.Add(at + i + 1);
            End = at + code.Length + 1;
            return at;
        }

        static int Last(List<int> l, int pos)
        {
            int lo = 0, hi = l.Count - 1;
            while (lo < hi) { int m = (lo + hi + 1) >> 1; if (l[m] <= pos) lo = m; else hi = m - 1; }
            return lo;
        }

        /// <summary>The error at the position, with the source name (several sources), line and column.</summary>
        internal SlimCsException At(int position, string message, Exception? inner = null)
        {
            if (_lines.Count == 0) return new SlimCsException(message, 1, 1, position, inner);
            int f = Last(_fileStarts, position), li = Last(_lines, position);
            int line = li - _fileLine0[f] + 1, col = position - _lines[li] + 1;
            return _names[f] == null ? new SlimCsException(message, line, col, position, inner)
                : new SlimCsException(_names[f], message, line, col, position - _fileStarts[f], inner);
        }
    }

    internal enum Tk { Eof, Ident, Keyword, Punct, Literal, Interp }

    /// <summary>`{expr,align:format}` of an interpolated string (the token's Value is a list of strings and holes).</summary>
    internal sealed class InterpHole { public List<Token> Tokens = null!; public int Pos; public string? Align, Format; } // Tokens: positions from Pos

    /// <summary>
    /// The one string of each name (identifiers, keywords): a lexed name that was seen before costs no new string.
    /// Looked up by the characters, so no string is made to look a name up.
    /// </summary>
    internal sealed class NameTable
    {
        string?[] _s = new string?[256];
        int _n;

        /// <summary>
        /// k == e by chars. MemoryExtensions.SequenceEqual / StartsWith on char spans went through a slow generic path on IL2CPP
        /// (lexing a 90-character script took 81 us there, 2.4 us on CoreCLR).
        /// </summary>
        internal static bool Same(ReadOnlyMemory<char> k, string e) => Same(k.Span, e); // (a script's char span)
        internal static bool Same(ReadOnlySpan<char> k, string e)
        {
            if (k.Length != e.Length) return false;
            for (int i = 0; i < k.Length; i++) if (k[i] != e[i]) return false;
            return true;
        }

        static int Hash(ReadOnlySpan<char> k)
        {
            uint h = 2166136261;
            foreach (char c in k) h = (h ^ c) * 16777619;
            return (int)(h & 0x7fffffff);
        }

        /// <summary>The name already in the table, or null.</summary>
        public string? Find(ReadOnlyMemory<char> k) => Find(k.Span); // (a script's char span)
        public string? Find(ReadOnlySpan<char> k)
        {
            int m = _s.Length - 1;
            for (int i = Hash(k) & m; ; i = (i + 1) & m)
            {
                var e = _s[i];
                if (e == null) return null;
                if (Same(k, e)) return e;
            }
        }

        // (for SlimCs compiling its own lexer: a script's char span is a ReadOnlyMemory<char>)
        public string Get(string k) => Get(k.AsSpan());
        public string Get(ReadOnlyMemory<char> k) => Get(k.Span);

        /// <summary>The name in the table (added if new).</summary>
        public string Get(ReadOnlySpan<char> k)
        {
            int m = _s.Length - 1;
            for (int i = Hash(k) & m; ; i = (i + 1) & m)
            {
                var e = _s[i];
                if (e == null) { e = k.ToString(); _s[i] = e; if (++_n * 2 > _s.Length) Grow(); return e; }
                if (Same(k, e)) return e;
            }
        }

        void Grow()
        {
            var old = _s;
            _s = new string?[old.Length * 2];
            int m = _s.Length - 1;
            foreach (var e in old)
                if (e != null)
                {
                    int i = Hash(e.AsSpan()) & m;
                    while (_s[i] != null) i = (i + 1) & m;
                    _s[i] = e;
                }
        }
    }

    /// <summary>
    /// 16 bytes (was 24 with Text and Value apart: a big script's token list is a large share of what a compile allocates).
    /// Most tokens keep their text in _o; a literal / an interpolated string (the last kinds of Tk) keeps a Lit with its text
    /// and value. Text is one compare (it is read for nearly every token the parser looks at).
    /// </summary>
    internal readonly struct Token
    {
        public readonly Tk Kind;
        public readonly int Pos;
        readonly object _o;
        sealed class Lit { public string Text = null!; public object? Value; }
        public Token(Tk kind, string text, object? value, int pos)
        {
            Kind = kind; Pos = pos;
            _o = kind >= Tk.Literal ? new Lit { Text = text, Value = value } : text;
        }
        public string Text => Kind < Tk.Literal ? System.Runtime.CompilerServices.Unsafe.As<string>(_o) : System.Runtime.CompilerServices.Unsafe.As<Lit>(_o).Text;
        public object? Value => Kind < Tk.Literal ? null : System.Runtime.CompilerServices.Unsafe.As<Lit>(_o).Value; // literal value
        public override string ToString() => Text;
    }

#endif
    internal static class Lexer
    {
        static readonly NameTable Keywords = MakeKeywords(new[]
        {
            "var", "int", "long", "float", "double", "bool", "string", "char",
            "true", "false", "null", "if", "else", "while", "do", "for", "break", "continue", "return", "new", "using", "foreach", "in", "ref", "out", "try", "catch", "finally", "throw",
            "byte", "sbyte", "short", "ushort", "uint", "ulong", "decimal",
            "void", "object", "is", "as", "switch", "case", "default", "typeof",
        });

        static NameTable MakeKeywords(string[] ks) { var t = new NameTable(); foreach (var k in ks) t.Get(k.AsSpan()); return t; } // read only after this: shared by all threads

        // longest first
        static readonly string[] Puncts =
        {
            "<<=", ">>=",
            "??=", "??", "=>", "==", "!=", "<=", ">=", "&&", "||", "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<", ">>", "..",
            "+", "-", "*", "/", "%", "<", ">", "=", "!", "~", "&", "|", "^", "?", ":", ";", ",", "(", ")", "{", "}", "[", "]", ".",
        };

        // Puncts by their first char (longest first): a punctuation token tried all 49 before
        static readonly string[][] PunctsByFirst = MakePunctsByFirst();
        static string[][] MakePunctsByFirst()
        {
            var r = new string[128][];
            for (int c = 0; c < 128; c++) r[c] = System.Array.FindAll(Puncts, q => q[0] == c);
            return r;
        }

        // ASCII first: char.IsLetter / IsWhiteSpace / ... are table lookups through the Unicode categories (slow on IL2CPP)
        const byte CLetter = 1, CDigit = 2, CWs = 4;
        static readonly byte[] Ascii = MakeAscii();
        static byte[] MakeAscii()
        {
            var t = new byte[128];
            for (int c = 0; c < 128; c++)
                t[c] = (byte)((char.IsLetter((char)c) ? CLetter : 0) | (char.IsDigit((char)c) ? CDigit : 0) | (char.IsWhiteSpace((char)c) ? CWs : 0));
            return t;
        }
        static bool Letter(char c) => c < 128 ? (Ascii[c] & CLetter) != 0 : char.IsLetter(c);
        static bool Digit(char c) => c < 128 ? (Ascii[c] & CDigit) != 0 : char.IsDigit(c);
        static bool IdPart(char c) => c < 128 ? (Ascii[c] & (CLetter | CDigit)) != 0 : char.IsLetterOrDigit(c);
        static bool Ws(char c) => c < 128 ? (Ascii[c] & CWs) != 0 : char.IsWhiteSpace(c);

        // ---- preprocessor: #if / #elif / #else / #endif (only SLIMCS is defined), #region, #pragma, #nullable (ignored) ----

        static int IndexOf(ReadOnlySpan<char> src, char c, int from) { int k = src.Slice(from).IndexOf(c); return k < 0 ? -1 : from + k; }
        static int IndexOfEnd(ReadOnlySpan<char> src, int from) { int k = src.Slice(from).IndexOf("*/".AsSpan()); return k < 0 ? -1 : from + k; }

        static bool AtLineStart(ReadOnlySpan<char> src, int i)
        {
            for (int k = i - 1; k >= 0 && src[k] != '\n'; k--) if (!Ws(src[k])) return false;
            return true;
        }

        /// <summary>The line at src[i] without its `//` comment, trimmed; i goes to its end.</summary>
        static ReadOnlySpan<char> Line(ReadOnlySpan<char> src, ref int i)
        {
            int e = IndexOf(src, '\n', i);
            if (e < 0) e = src.Length;
            var line = src.Slice(i, e - i);
            int c = line.IndexOf("//".AsSpan());
            i = e;
            return (c >= 0 ? line.Slice(0, c) : line).Trim();
        }

        static readonly string[] Directives = { "if", "elif", "else", "endif", "region", "endregion", "pragma", "nullable", "warning", "line", "error", "define", "undef" };

        /// <summary>The directive's name as one of the constants above (no string made), or null.</summary>
        static string? DirectiveName(ReadOnlySpan<char> kw)
        {
            foreach (var d in Directives) if (NameTable.Same(kw, d)) return d;
            return null;
        }

        /// <summary>A directive at src[i] ('#'); returns where lexing goes on (past the lines an inactive branch skips).</summary>
        static int Directive(ReadOnlySpan<char> src, int i, List<(bool Active, bool Taken)> pp)
        {
            int at = i;
            while (true)
            {
                var line = Line(src, ref i).Slice(1).TrimStart();
                int sp = 0;
                while (sp < line.Length && Letter(line[sp])) sp++;
                var name = line.Slice(0, sp);
                var rest = line.Slice(sp).Trim();
                string kw = DirectiveName(name) ?? throw new SlimCsException($"プリプロセッサ指令 #{name.ToString()} は使えません", at);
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
                        if (outer) throw new SlimCsException("#error " + rest.ToString(), at);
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
                    while (k < src.Length && src[k] != '\n' && Ws(src[k])) k++;
                    if (k < src.Length && src[k] == '#') { i = at = k; break; }
                    int e = IndexOf(src, '\n', i);
                    i = e < 0 ? src.Length : e;
                }
            }
        }

        /// <summary>A #if condition: symbols (none defined), true / false, !, &amp;&amp;, ||, ==, !=, ( ).</summary>
        static bool PpExpr(ReadOnlySpan<char> s, int at)
        {
            var e = new PpParser(s, at);
            bool r = e.Or();
            e.Ws();
            if (e.P != s.Length) throw new SlimCsException("#if の式が読めません", at);
            return r;
        }

        /// <summary>The #if expression parser (its state in fields: no captured locals).</summary>
        ref struct PpParser
        {
            readonly ReadOnlySpan<char> _s;
            readonly int _at;
            public int P;

            public PpParser(ReadOnlySpan<char> s, int at) { _s = s; _at = at; P = 0; }

            bool At2(char a, char b) => P + 1 < _s.Length && _s[P] == a && _s[P + 1] == b;

            public void Ws() { while (P < _s.Length && Lexer.Ws(_s[P])) P++; }

            public bool Or()
            {
                bool v = And();
                while (true) { Ws(); if (At2('|', '|')) { P += 2; v = And() | v; } else return v; }
            }

            bool And()
            {
                bool v = Eq();
                while (true) { Ws(); if (At2('&', '&')) { P += 2; v = Eq() & v; } else return v; }
            }

            bool Eq()
            {
                bool v = Un();
                while (true)
                {
                    Ws();
                    bool ne = At2('!', '=');
                    if (!ne && !At2('=', '=')) return v;
                    P += 2;
                    bool r = Un();
                    v = ne ? v != r : v == r;
                }
            }

            bool Un()
            {
                Ws();
                if (P < _s.Length && _s[P] == '!') { P++; return !Un(); }
                if (P < _s.Length && _s[P] == '(')
                {
                    P++;
                    bool v = Or();
                    Ws();
                    if (P < _s.Length && _s[P] == ')') P++; else throw new SlimCsException("#if の式に ')' が必要です", _at);
                    return v;
                }
                int b = P;
                while (P < _s.Length && (IdPart(_s[P]) || _s[P] == '_')) P++;
                if (P == b) throw new SlimCsException("#if の式が読めません", _at);
                return NameTable.Same(_s.Slice(b, P - b), "true") || NameTable.Same(_s.Slice(b, P - b), "SLIMCS"); // SLIMCS: defined (`#if !SLIMCS` hides host-only code)
            }
        }

        public static List<Token> Lex(ReadOnlySpan<char> src) => Lex(src, new NameTable(), 0, new List<Token>());

        /// <summary>
        /// names: the strings of the names seen so far (ScriptBuilder shares one across its sources).
        /// at: where src starts in the script (token positions are in the script; errors thrown here are in src).
        /// </summary>
        /// list: the tokens are added to it (ending with Eof).
        public static List<Token> Lex(ReadOnlySpan<char> src, NameTable names, int at, List<Token> list)
        {
            int first = list.Count;
            if (list.Capacity < first + src.Length / 3) list.Capacity = first + src.Length / 3; // 3-5 characters a token (a growth copies the list)
            int i = 0, n = src.Length;
            List<(bool Active, bool Taken)>? pp = null; // #if nesting
            while (true)
            {
                while (i < n)
                {
                    char c = src[i];
                    if (c == '#' && AtLineStart(src, i)) i = Directive(src, i, pp ??= new List<(bool Active, bool Taken)>());
                    else if (Ws(c)) i++;
                    else if (c == '/' && i + 1 < n && src[i + 1] == '/') { while (i < n && src[i] != '\n') i++; }
                    else if (c == '/' && i + 1 < n && src[i + 1] == '*')
                    {
                        int e = IndexOfEnd(src, i + 2);
                        if (e < 0) throw new SlimCsException("コメントが閉じていません", i);
                        i = e + 2;
                    }
                    else break;
                }
                if (i >= n)
                {
                    list.Add(new Token(Tk.Eof, "<eof>", null, i));
                    // `var` is a keyword only before a name or a deconstruction (`var x`, `var (a, b)`): elsewhere a name (`T var = ...`)
                    for (int k = first; k + 1 < list.Count; k++)
                        if (list[k].Kind == Tk.Keyword && list[k].Text == "var" && list[k + 1].Kind != Tk.Ident && !(list[k + 1].Kind == Tk.Punct && list[k + 1].Text == "("))
                            list[k] = new Token(Tk.Ident, list[k].Text, null, list[k].Pos);
                    if (at != 0)
                        for (int k = first; k < list.Count; k++)
                        {
                            var t = list[k];
                            if (t.Kind == Tk.Interp) foreach (var part in (List<object>)t.Value!) if (part is InterpHole h) h.Pos += at;
                            list[k] = new Token(t.Kind, t.Text, t.Value, t.Pos + at);
                        }
                    return list;
                }
                int start = i;
                char ch = src[i];
                if (Letter(ch) || ch == '_')
                {
                    while (i < n && (IdPart(src[i]) || src[i] == '_')) i++;
                    var span = src.Slice(start, i - start);
                    if (Keywords.Find(span) is string id)
                    {
                        if (id == "true") list.Add(new Token(Tk.Literal, id, true, start));
                        else if (id == "false") list.Add(new Token(Tk.Literal, id, false, start));
                        else if (id == "null") list.Add(new Token(Tk.Literal, id, null, start));
                        else list.Add(new Token(Tk.Keyword, id, null, start));
                    }
                    else list.Add(new Token(Tk.Ident, names.Get(span), null, start));
                }
                else if (Digit(ch) || (ch == '.' && i + 1 < n && Digit(src[i + 1])))
                    list.Add(LexNumber(src, ref i));
                else if (ch == '"') list.Add(new Token(Tk.Literal, "string", LexString(src, ref i, '"'), start));
                else if (ch == '@' && i + 1 < n && src[i + 1] == '"') list.Add(new Token(Tk.Literal, "string", LexVerbatim(src, ref i), start));
                else if (ch == '$' && i + 1 < n && (src[i + 1] == '"' || (src[i + 1] == '@' && i + 2 < n && src[i + 2] == '"'))) list.Add(LexInterp(src, ref i, names, at));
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
                    if (ch == '?' && i + 2 < n && src[i + 1] == '.' && !Digit(src[i + 2])) p = "?.";
                    else
                    if (ch < 128)
                    foreach (var q in PunctsByFirst[ch])
                        if (At(src, i, q)) { p = q; break; }
                    if (p == null) throw new SlimCsException($"使えない文字 '{ch}' です", i);
                    i += p.Length;
                    list.Add(new Token(Tk.Punct, p, null, start));
                }
            }
        }

        /// <summary>src has q at i (by chars: see NameTable.Same).</summary>
        static bool At(ReadOnlySpan<char> src, int i, string q)
        {
            if (i + q.Length > src.Length) return false;
            for (int k = 0; k < q.Length; k++) if (src[i + k] != q[k]) return false;
            return true;
        }

        static Token LexNumber(ReadOnlySpan<char> src, ref int i)
        {
            var t = LexNumberCore(src, ref i, out int digitsEnd);
            // a letter or digit right after the number: a suffix that does not exist (1.5L, 5x)
            if (i < src.Length && (IdPart(src[i]) || src[i] == '_'))
            {
                int e = i;
                while (e < src.Length && (IdPart(src[e]) || src[e] == '_')) e++;
                throw new SlimCsException($"数値の接尾辞 '{src.Slice(digitsEnd, e - digitsEnd).ToString()}' は使えません", digitsEnd);
            }
            return t;
        }

        static Token LexNumberCore(ReadOnlySpan<char> src, ref int i, out int digitsEnd)
        {
            int start = i, n = src.Length;
            if (src[i] == '0' && i + 1 < n && (src[i + 1] == 'x' || src[i + 1] == 'X'))
            {
                i += 2;
                int hs = i;
                while (i < n && (Uri.IsHexDigit(src[i]) || src[i] == '_')) i++;
                digitsEnd = i;
                var hex = src.Slice(hs, i - hs);
                if (hex.Length == 0 || hex[0] == '_' || hex[hex.Length - 1] == '_') throw new SlimCsException("数値の書き方が正しくありません", start);
                ulong hv = 0;
                int hd = 0;
                foreach (char d in hex)
                {
                    if (d == '_' || (hd == 0 && d == '0')) continue;
                    if (++hd > 16) throw new SlimCsException("整数が大きすぎます", start);
                    hv = hv << 4 | (uint)(d <= '9' ? d - '0' : (d | 0x20) - 'a' + 10);
                }
                return IntToken(src, ref i, hv, start);
            }
            if (src[i] == '0' && i + 1 < n && (src[i + 1] == 'b' || src[i + 1] == 'B'))
            {
                i += 2;
                int bs = i;
                while (i < n && (src[i] == '0' || src[i] == '1' || src[i] == '_')) i++;
                digitsEnd = i;
                var bin = src.Slice(bs, i - bs);
                if (bin.Length == 0 || bin[0] == '_' || bin[bin.Length - 1] == '_') throw new SlimCsException("数値の書き方が正しくありません", start);
                ulong bv = 0;
                int bd = 0;
                foreach (char d in bin)
                {
                    if (d == '_' || (bd == 0 && d == '0')) continue;
                    if (++bd > 64) throw new SlimCsException("整数が大きすぎます", start);
                    bv = bv << 1 | (uint)(d - '0');
                }
                return IntToken(src, ref i, bv, start);
            }
            bool real = false;
            while (i < n && (Digit(src[i]) || src[i] == '_')) i++;
            if (i + 1 < n && src[i] == '.' && Digit(src[i + 1]))
            {
                real = true; i++;
                while (i < n && (Digit(src[i]) || src[i] == '_')) i++;
            }
            if (i < n && (src[i] == 'e' || src[i] == 'E'))
            {
                real = true; i++;
                if (i < n && (src[i] == '+' || src[i] == '-')) i++;
                if (i >= n || !Digit(src[i])) throw new SlimCsException("指数の数字がありません", start); // 1e, 1.5e+
                while (i < n && Digit(src[i])) i++;
            }
            digitsEnd = i;
            var raw = src.Slice(start, i - start);
            if (raw[raw.Length - 1] == '_' || raw.IndexOf("_.".AsSpan()) >= 0 || raw.IndexOf("._".AsSpan()) >= 0 || raw.IndexOf("_e".AsSpan()) >= 0 || raw.IndexOf("_E".AsSpan()) >= 0)
                throw new SlimCsException("数値の書き方が正しくありません", start);
            // without the '_' separators (a copy only when there are some)
            bool sep = raw.IndexOf('_') >= 0;
            Span<char> buf = !sep ? default : raw.Length <= 128 ? stackalloc char[raw.Length] : new char[raw.Length];
            ReadOnlySpan<char> text = buf;
            if (!sep) text = raw;
            else
            {
                int bn = 0;
                foreach (char d in raw) if (d != '_') buf[bn++] = d;
                text = buf.Slice(0, bn);
            }
            char suf = i < n ? char.ToLowerInvariant(src[i]) : '\0';
            if (suf == 'f') { i++; return new Token(Tk.Literal, "float", float.Parse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture), start); }
            if (suf == 'd') { i++; return new Token(Tk.Literal, "double", double.Parse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture), start); }
            if (suf == 'm')
            {
                i++;
                if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var m)) throw new SlimCsException("decimal の範囲を超えています", start);
                return new Token(Tk.Literal, "decimal", m, start);
            }
            if (real) return new Token(Tk.Literal, "double", double.Parse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture), start);
            if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var v))
                throw new SlimCsException("整数が大きすぎます", start);
            return IntToken(src, ref i, v, start);
        }

        static Token IntToken(ReadOnlySpan<char> src, ref int i, ulong v, int start)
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

        static string LexString(ReadOnlySpan<char> src, ref int i, char q)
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
        static char Escape(ReadOnlySpan<char> src, ref int i, int start)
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
                    if (!ushort.TryParse(src.Slice(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort uv)) throw new SlimCsException("使えないエスケープです", i);
                    char u = (char)uv;
                    i += 4;
                    return u;
                }
                default: throw new SlimCsException("使えないエスケープです", i - 1);
            }
        }

        // @"..." : no escapes, "" is a quote, may span lines
        static string LexVerbatim(ReadOnlySpan<char> src, ref int i)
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
        static Token LexInterp(ReadOnlySpan<char> src, ref int i, NameTable names, int at)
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
                    parts.Add(LexHole(src, ref i, start, names, at));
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

        static InterpHole LexHole(ReadOnlySpan<char> src, ref int i, int start, NameTable names, int at)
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
            List<Token> toks;
            try { toks = Lex(src.Slice(hs, exprEnd - hs), names, at + hs, new List<Token>()); } // positions in the script already
            catch (SlimCsException e) when (e.Line == 0 && e.Position >= 0) { throw new SlimCsException(e.Text, e.Position + hs); }
            var h = new InterpHole { Tokens = toks, Pos = hs };
            if (comma >= 0) h.Align = src.Slice(comma + 1, (colon >= 0 ? colon : i) - comma - 1).ToString().Trim();
            if (colon >= 0) h.Format = src.Slice(colon + 1, i - colon - 1).ToString();
            i++;
            return h;
        }
    }
}
