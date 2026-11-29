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
        int _end;
        bool _built;

        internal ScriptBuilder(SlimScript? engine) { _engine = engine; }

        /// <summary>Adds a source (the name is used in errors). The code is not kept.</summary>
        public ScriptBuilder Add(string name, ReadOnlySpan<char> code)
        {
            AddCore(name ?? throw new ArgumentNullException(nameof(name)), code);
            return this;
        }

        internal void AddCore(string? name, ReadOnlySpan<char> code)
        {
            if (_built) throw new InvalidOperationException("Build の後には追加できません");
            int at = _map.Add(name, code);
            List<Token> toks;
            try { toks = Lexer.Lex(code); }
            catch (SlimCsException e) when (e.Line == 0) { throw _map.At(at + Math.Max(0, e.Position), e.Text); }
            for (int k = 0; k < toks.Count - 1; k++) // the last one is Eof
            {
                var t = toks[k];
                if (t.Kind == Tk.Interp) foreach (var part in (List<object>)t.Value!) if (part is InterpHole h) h.Pos += at;
                _tokens.Add(new Token(t.Kind, t.Text, t.Value, t.Pos + at));
            }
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
