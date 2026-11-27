using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SlimCs
{
    public sealed class SlimCsException : Exception
    {
        public int Position { get; }
        public SlimCsException(string message, int position) : base($"{message} (at {position})") { Position = position; }
    }

    internal enum Tk { Eof, Ident, Keyword, Punct, Literal }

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
        };

        // longest first
        static readonly string[] Puncts =
        {
            "<<=", ">>=",
            "=>", "==", "!=", "<=", ">=", "&&", "||", "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<", ">>",
            "+", "-", "*", "/", "%", "<", ">", "=", "!", "~", "&", "|", "^", "?", ":", ";", ",", "(", ")", "{", "}", "[", "]", ".",
        };

        public static List<Token> Lex(string src)
        {
            var list = new List<Token>();
            int i = 0, n = src.Length;
            while (true)
            {
                while (i < n)
                {
                    char c = src[i];
                    if (char.IsWhiteSpace(c)) i++;
                    else if (c == '/' && i + 1 < n && src[i + 1] == '/') { while (i < n && src[i] != '\n') i++; }
                    else if (c == '/' && i + 1 < n && src[i + 1] == '*')
                    {
                        int e = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                        if (e < 0) throw new SlimCsException("unterminated comment", i);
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
                else if (ch == '\'')
                {
                    string s = LexString(src, ref i, '\'');
                    if (s.Length != 1) throw new SlimCsException("bad char literal", start);
                    list.Add(new Token(Tk.Literal, "char", s[0], start));
                }
                else
                {
                    string? p = null;
                    foreach (var q in Puncts)
                        if (string.CompareOrdinal(src, i, q, 0, q.Length) == 0) { p = q; break; }
                    if (p == null) throw new SlimCsException($"unexpected character '{ch}'", i);
                    i += p.Length;
                    list.Add(new Token(Tk.Punct, p, null, start));
                }
            }
        }

        static Token LexNumber(string src, ref int i)
        {
            int start = i, n = src.Length;
            if (src[i] == '0' && i + 1 < n && (src[i + 1] == 'x' || src[i + 1] == 'X'))
            {
                i += 2;
                int hs = i;
                while (i < n && (Uri.IsHexDigit(src[i]) || src[i] == '_')) i++;
                ulong hv = ulong.Parse(src.Substring(hs, i - hs).Replace("_", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return IntToken(src, ref i, hv, start);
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
            string text = src.Substring(start, i - start).Replace("_", "");
            char suf = i < n ? char.ToLowerInvariant(src[i]) : '\0';
            if (suf == 'f') { i++; return new Token(Tk.Literal, "float", float.Parse(text, CultureInfo.InvariantCulture), start); }
            if (suf == 'd') { i++; return new Token(Tk.Literal, "double", double.Parse(text, CultureInfo.InvariantCulture), start); }
            if (real) return new Token(Tk.Literal, "double", double.Parse(text, CultureInfo.InvariantCulture), start);
            if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var v))
                throw new SlimCsException("integer literal too large", start);
            return IntToken(src, ref i, v, start);
        }

        static Token IntToken(string src, ref int i, ulong v, int start)
        {
            bool isLong = i < src.Length && (src[i] == 'L' || src[i] == 'l');
            if (isLong) i++;
            if (!isLong && v <= int.MaxValue) return new Token(Tk.Literal, "int", (int)v, start);
            // 2147483648 is kept as long so that unary minus can fold it to int.MinValue
            if (v <= long.MaxValue) return new Token(Tk.Literal, "long", (long)v, start);
            throw new SlimCsException("integer literal too large", start);
        }

        static string LexString(string src, ref int i, char q)
        {
            int start = i++;
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= src.Length || src[i] == '\n') throw new SlimCsException("unterminated literal", start);
                char c = src[i++];
                if (c == q) return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= src.Length) throw new SlimCsException("unterminated literal", start);
                char e = src[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case '0': sb.Append('\0'); break;
                    case '\\': sb.Append('\\'); break;
                    case '\'': sb.Append('\''); break;
                    case '"': sb.Append('"'); break;
                    case 'u':
                        if (i + 4 > src.Length) throw new SlimCsException("bad escape", i);
                        sb.Append((char)Convert.ToInt32(src.Substring(i, 4), 16)); i += 4; break;
                    default: throw new SlimCsException($"bad escape '\\{e}'", i - 1);
                }
            }
        }
    }
}
