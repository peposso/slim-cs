#if !SLIMCS // shared with the runtime: a script compiler uses the host's
using System;

namespace SlimCs
{
    /// <summary>
    /// The relay of script classes derived from <see cref="Exception"/> (`class ParseError : Exception { public int Line; ... }`),
    /// registered on every engine: `throw` throws it, `catch (ParseError e)` matches it by its script object's class (a
    /// script base class too) and gives the script object, `catch (Exception e)` gives this exception (Message, StackTrace).
    /// `: base(message)` / `: base(message, inner)` are its own constructor's arguments.
    /// </summary>
    public sealed class ScriptExceptionRelay : Exception, IScriptRelay
    {
        public ScriptObject Script { get; }
        public ScriptExceptionRelay(ScriptObject script, string? message, Exception? inner) : base(message, inner) { Script = script; }

        internal static ScriptExceptionRelay Make(ScriptObject o, object?[] a) =>
            new ScriptExceptionRelay(o, a.Length > 0 ? a[0] as string : null, a.Length > 1 ? a[1] as Exception : null);

        /// <summary>The script class's `Message` when it has one (a property or a method), else the base's.</summary>
        public override string Message => ScriptRelays.Find<Func<ScriptObject, string>>(Script, "get_Message") is { } m ? m(Script) : base.Message;
        public string BaseMessage => base.Message;

        public override string ToString() => ScriptRelays.Find<Func<ScriptObject, string>>(Script, "ToString") is { } m ? m(Script) : base.ToString();

        internal static readonly int Id = ScriptRelays.Add(typeof(ScriptExceptionRelay), Make);
    }
}
#endif
