using System;

namespace SlimCs.Tests
{
    /// <summary>Script classes derived from Exception (ScriptExceptionRelay): fields, methods, script bases, catch by class.</summary>
    public class ScriptExceptionTests
    {
        const string Classes = @"using System;
class MsErr : Exception {
    public int Line;
    public MsErr(string msg, int line) : base(msg) { Line = line; }
    public string Desc() => Message + "" @"" + Line;
}
class LexErr : MsErr { public LexErr(string m) : base(""Lex: "" + m, 7) { } }
class Plain : Exception { }
";
        static object? Run(string code) => SlimScript.Run(Classes + code);

        [Theory]
        [InlineData("try { throw new LexErr(\"bad\"); } catch (MsErr e) { return e.Desc() + \"|\" + (e is LexErr); }", "Lex: bad @7|True")]
        [InlineData("try { throw new MsErr(\"x\", 1); } catch (LexErr) { return \"wrong\"; } catch (MsErr e) { return e.Line.ToString(); }", "1")]
        [InlineData("try { throw new MsErr(\"x\", 1); } catch (Exception e) { return e.Message; }", "x")]
        [InlineData("try { throw new InvalidOperationException(\"io\"); } catch (MsErr) { return \"wrong\"; } catch (Exception e) { return e.Message; }", "io")]
        [InlineData("try { throw new Plain(); } catch (Plain) { return \"plain\"; }", "plain")]
        [InlineData("try { try { throw new LexErr(\"a\"); } finally { } } catch (MsErr e) { return e.Line.ToString(); }", "7")]
        [InlineData("try { try { throw new LexErr(\"a\"); } catch (MsErr) { throw; } } catch (LexErr e) { return e.Message; }", "Lex: a")]
        public void Catches(string code, string expected) => Assert.Equal(expected, Run(code)!.ToString());

        [Fact]
        public void ReachesTheHostAsAnException()
        {
            var e = Assert.ThrowsAny<Exception>(() => Run("throw new LexErr(\"out\");"));
            while (!(e is ScriptExceptionRelay) && e.InnerException != null) e = e.InnerException;
            var r = Assert.IsType<ScriptExceptionRelay>(e);
            Assert.Equal("Lex: out", r.Message);
        }

        [Fact]
        public void MessageProperty()
        {
            Assert.Equal("custom 3", SlimScript.Run("using System; class E : Exception { public int N = 3; public override string Message => \"custom \" + N; } try { throw new E(); } catch (Exception e) { return e.Message; }"));
        }
    }
}
