#if !SLIMCS // shared with the runtime: a script compiler uses the host's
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

        /// <summary>
        /// Adds the file at path (named by name, or by the path). UTF-8 unless a byte order mark says UTF-16 / UTF-32;
        /// the bytes and the characters go through pooled buffers.
        /// </summary>
        public ScriptBuilder AddFile(string path, string? name = null)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            var bytes = System.Buffers.ArrayPool<byte>.Shared;
            var chars = System.Buffers.ArrayPool<char>.Shared;
            byte[] b;
            int n = 0;
            using (var fs = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read, 1)) // bufferSize 1: no buffer of its own
            {
                long len = fs.Length;
                if (len > int.MaxValue / 2) throw new System.IO.IOException($"{path}: too large");
                b = bytes.Rent((int)Math.Max(1, len));
                int r;
                while (n < b.Length && (r = fs.Read(b, n, b.Length - n)) > 0) n += r;
            }
            try
            {
                var enc = System.Text.Encoding.UTF8;
                int skip = 0;
                if (n >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) skip = 3;
                else if (n >= 4 && b[0] == 0xFF && b[1] == 0xFE && b[2] == 0 && b[3] == 0) { enc = System.Text.Encoding.UTF32; skip = 4; }
                else if (n >= 2 && b[0] == 0xFF && b[1] == 0xFE) { enc = System.Text.Encoding.Unicode; skip = 2; }
                else if (n >= 2 && b[0] == 0xFE && b[1] == 0xFF) { enc = System.Text.Encoding.BigEndianUnicode; skip = 2; }
                var src = new ReadOnlySpan<byte>(b, skip, n - skip);
                var c = chars.Rent(Math.Max(1, enc.GetMaxCharCount(src.Length)));
                try
                {
                    int cn = enc.GetChars(src, c);
                    return Add(name ?? path, c.AsSpan(0, cn));
                }
                finally { chars.Return(c); }
            }
            finally { bytes.Return(b); }
        }

        /// <summary>
        /// Adds every file under dir that matches pattern (subdirectories too unless recursive is false), in ordinal order of
        /// their paths relative to dir (the names the errors give).
        /// </summary>
        public ScriptBuilder AddDirectory(string dir, string pattern = "*.cs", bool recursive = true)
        {
            if (dir == null) throw new ArgumentNullException(nameof(dir));
            var files = System.IO.Directory.GetFiles(dir, pattern, recursive ? System.IO.SearchOption.AllDirectories : System.IO.SearchOption.TopDirectoryOnly);
            var names = new string[files.Length];
            for (int i = 0; i < files.Length; i++) names[i] = System.IO.Path.GetRelativePath(dir, files[i]).Replace('\\', '/');
            Array.Sort(names, files, StringComparer.Ordinal);
            for (int i = 0; i < files.Length; i++) AddFile(files[i], names[i]);
            return this;
        }

        internal void AddCore(string? name, ReadOnlySpan<char> code)
        {
            if (_built) throw new InvalidOperationException("Build の後には追加できません");
            int at = _map.Add(name, code);
            int need = _tokens.Count + code.Length / 3 + 16; // (src/SlimCs: about one token per 4 characters: no regrowing copies of a large script)
            if (_tokens.Capacity < need) _tokens.Capacity = Math.Max(need, _tokens.Capacity * 2); // (doubling: one exact grow per file copied every file's tokens again)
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
#endif
