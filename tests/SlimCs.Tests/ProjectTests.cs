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
    
        // an RGBA test image with gradients, flat runs and alpha changes (every QOI op), encoded then decoded
        const string QoiDriver = @"
var px = new byte[n * n * 4];
for (int y = 0; y < n; y++)
    for (int x = 0; x < n; x++)
    {
        int i = (y * n + x) * 4;
        bool flat = ((x >> 4) + (y >> 4)) % 3 == 0;
        px[i] = flat ? (byte)10 : (byte)x;
        px[i + 1] = flat ? (byte)20 : (byte)(y + (x & 3));
        px[i + 2] = flat ? (byte)30 : (byte)(x ^ y);
        px[i + 3] = x < n / 2 ? (byte)255 : (byte)(200 + (y & 7));
    }
var enc = QoiSharp.QoiEncoder.Encode(new QoiSharp.QoiImage(px, n, n, QoiSharp.Codec.Channels.RgbWithAlpha));
var dec = QoiSharp.QoiDecoder.Decode(enc);
long bad = 0;
for (int i = 0; i < px.Length; i++) if (dec.Data[i] != px[i]) bad++;
return enc.Length * 1000L + bad + dec.Width + dec.Height;
";

        [Fact]
        public void QoiSharp_RoundTrip()
        {
            var f = SlimScript.Compile<int, long>("n", Src("QoiSharp/QoiSharp.cs") + QoiDriver);
            long r = f(64);
            Assert.Equal(128, r % 1000); // no bad pixels, 64 + 64
            Assert.True(r / 1000 > 100 && r / 1000 < 64 * 64 * 4);
        }

        [Fact]
        public void QoiSharp_BadMagic()
        {
            var f = SlimScript.Compile<byte[], string>("d", Src("QoiSharp/QoiSharp.cs") + "\nstring m = \"\";\ntry { QoiSharp.QoiDecoder.Decode(d); } catch (QoiSharp.Exceptions.QoiDecodingException e) { m = e.Message; }\nreturn m;");
            Assert.Equal("Invalid file magic", f(new byte[30]));
        }
    
        // the BigGustave decoder (every file but the encoder's two) plus tools/png_driver.cs.txt (copied as driver.txt)
        static string BigGustave()
        {
            var dir = Path.Combine(System.AppContext.BaseDirectory, "Projects", "BigGustave");
            var files = new List<string>(Directory.GetFiles(dir, "*.cs"));
            files.Sort(System.StringComparer.Ordinal);
            var sb = new System.Text.StringBuilder();
            foreach (var f in files)
                if (Path.GetFileName(f) != "PngBuilder.cs" && Path.GetFileName(f) != "PngStreamWriteHelper.cs") sb.Append(File.ReadAllText(f)).Append('\n');
            return sb.ToString();
        }

        [Fact]
        public void BigGustave_DecodesFilteredPng()
        {
            _ = typeof(System.IO.Compression.DeflateStream); // load the assembly (SlimCs finds types in loaded assemblies only)
            var f = SlimScript.Compile<int, long>("n", BigGustave() + File.ReadAllText(Path.Combine(System.AppContext.BaseDirectory, "Projects", "BigGustave", "driver.txt")));
            Assert.Equal(41463936L, f(128)); // the native result (bench Png)
        }
    
        [Fact]
        public void SafeStbImageSharp_DecodesJpegAndPng()
        {
            var dir = Path.Combine(System.AppContext.BaseDirectory, "Projects", "SafeStbImageSharp");
            var files = new List<string>(Directory.GetFiles(dir, "*.cs"));
            files.Sort(System.StringComparer.Ordinal);
            var sb = new System.Text.StringBuilder();
            foreach (var f in files) sb.Append(File.ReadAllText(f)).Append('\n');
            var fn = SlimScript.Compile<int, long>("n", sb + File.ReadAllText(Path.Combine(dir, "driver.txt")));
            Assert.Equal(3078749L, fn(1)); // the native result (bench Stb)
        }

        // NVorbis as it is (every file of its directory, in order), then a decode to the end: channels, rate, samples and a
        // weighted sum of them
        const string NVorbisDriver = @"
var r = new NVorbis.VorbisReader(path);
var buf = new float[4096];
long n = 0; double sum = 0; int c;
while ((c = r.ReadSamples(buf, 0, buf.Length)) > 0) { n += c; for (int i = 0; i < c; i++) sum += buf[i] * (i % 7 + 1); }
r.Dispose();
return $""{r.Channels} {r.SampleRate} {n} {sum:F6}"";
";

        [Theory]
        [InlineData("1test.ogg", "1 44100 17318 22.673534")] // the values NVorbis gives on .NET
        [InlineData("pop-2.ogg", "1 8000 826 26.529179")]
        public void NVorbis_Decodes(string file, string expect)
        {
            var dir = Path.Combine(System.AppContext.BaseDirectory, "Projects", "NVorbis");
            var src = new System.Text.StringBuilder();
            var files = new List<string>(Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories));
            files.Sort(System.StringComparer.Ordinal);
            foreach (var f in files) src.Append(File.ReadAllText(f)).Append('\n');
            var fn = SlimScript.Compile<string, string>("path", src + NVorbisDriver);
            Assert.Equal(expect, fn(Path.Combine(dir, file)));
        }
    }
}
