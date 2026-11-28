using System.Collections.Generic;
using System.IO;

namespace SlimCs.Tests
{
    /// <summary>Unmodified OSS sources compiled and run as scripts (tests/SlimCs.Tests/Projects).</summary>
    public class ProjectTests
    {
        static string Src(string rel) => File.ReadAllText(Path.Combine(System.AppContext.BaseDirectory, "Projects", rel));

        [Fact]
        public void MiniJson_RoundTrip()
        {
            // JSON text with the escapes quote, backslash, newline, u00e9, slash; MiniJSON writes non-ASCII as u-escapes and / as it is
            const string json = @"{""a"":[1,2.5,-3,true,false,null],""s"":""x\""y\\z\n\u00e9\/"",""o"":{""k"":""v""},""e"":[],""n"":{}}";
            const string expect = @"{""a"":[1,2.5,-3,true,false,null],""s"":""x\""y\\z\n\u00e9/"",""o"":{""k"":""v""},""e"":[],""n"":{}}";
            var f = SlimScript.Compile<string, string>("s", Src("MiniJSON/MiniJSON.cs") + "\nMiniJSON.Json.Serialize(MiniJSON.Json.Deserialize(s))");
            Assert.Equal(expect, f(json));
        }

        [Fact]
        public void MiniJson_Values()
        {
            var f = SlimScript.Compile<string, object>("s", Src("MiniJSON/MiniJSON.cs") + "\nJson.Deserialize(s)");
            var d = Assert.IsType<Dictionary<string, object>>(f("{\"n\": 42, \"x\": 1.5, \"l\": [\"p\", {\"q\": true}]}"));
            Assert.Equal(42L, d["n"]);
            Assert.Equal(1.5, d["x"]);
            var l = Assert.IsType<List<object>>(d["l"]);
            Assert.Equal("p", l[0]);
            Assert.Equal(true, ((Dictionary<string, object>)l[1])["q"]);
        }
    }
}
