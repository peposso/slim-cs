using System;
using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// Builds one script from several sources (SlimScript.Begin): each Add lexes its source right away, so the buffer it came in
    /// can be reused; Build compiles them all as if they were one text in the order added. Classes, functions and `using` of any
    /// source are seen by all; top-level statements run in the order added. Errors name the source (SlimCsException.File).
    /// </summary>
    public sealed class ScriptBuilder
    {
        readonly SlimScript? _engine;
        readonly List<Token> _tokens = new List<Token>();
        readonly SourceMap _map = new SourceMap();
        readonly NameTable _names; // one string per name across the sources (and the scripts of one SlimScript)
        int _end;
        bool _built;

        internal ScriptBuilder(SlimScript? engine) { _engine = engine; _names = engine?.Names ?? new NameTable(); }

        /// <summary>Adds a source (the name is used in errors). The code is not kept.</summary>
        public ScriptBuilder Add(string name, ReadOnlySpan<char> code)
        {
            AddCore(name ?? throw new ArgumentNullException(nameof(name)), code);
            return this;
        }

        /// <summary>Adds a source read to its end from the reader (through a pooled buffer; the reader is not closed).</summary>
        public ScriptBuilder Add(string name, System.IO.TextReader reader)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            var pool = System.Buffers.ArrayPool<char>.Shared;
            var buf = pool.Rent(4096);
            try
            {
                int n = 0, r;
                while ((r = reader.Read(buf, n, buf.Length - n)) > 0)
                {
                    n += r;
                    if (n < buf.Length) continue;
                    var big = pool.Rent(buf.Length * 2);
                    Array.Copy(buf, big, n);
                    pool.Return(buf);
                    buf = big;
                }
                return Add(name, buf.AsSpan(0, n));
            }
            finally { pool.Return(buf); }
        }

        internal void AddCore(string? name, ReadOnlySpan<char> code)
        {
            if (_built) throw new InvalidOperationException("Build の後には追加できません");
            int at = _map.Add(name, code);
            try { Lexer.Lex(code, _names, at, _tokens); }
            catch (SlimCsException e) when (e.Line == 0) { throw _map.At(at + Math.Max(0, e.Position), e.Text); }
            _tokens.RemoveAt(_tokens.Count - 1); // Eof
            _end = at + code.Length;
        }

        /// <summary>Compiles the sources added into a script that can run any number of times. Errors in the code throw SlimCsException.</summary>
        public ScriptProgram Build() => Build(Array.Empty<string>(), Type.EmptyTypes, null, false);

        internal ScriptProgram Build(string[] paramNames, Type[] paramTypes, Type? result, bool isVoid)
        {
            if (_built) throw new InvalidOperationException("Build は 1 回だけです");
            _built = true;
            _tokens.Add(new Token(Tk.Eof, "<eof>", null, _end));
            return Compiler.Compile(_engine, _tokens, _map, paramNames, paramTypes, result, isVoid);
        }

        internal static ScriptProgram Compile(SlimScript? engine, string source, string[] paramNames, Type[] paramTypes, Type? result, bool isVoid)
        {
            var b = new ScriptBuilder(engine);
            b.AddCore(null, (source ?? throw new ArgumentNullException(nameof(source))).AsSpan());
            return b.Build(paramNames, paramTypes, result, isVoid);
        }
    }
}
