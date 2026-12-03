using System;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace SlimCs.Tests;

/// <summary>
/// SlimCs compiles its own sources (src/SlimCs/*.cs as one script, docs/COMPAT_SELF.md): the runtime and the data it
/// shares with it (`#if !SLIMCS`) come from the host's assembly, the compiler's logic from the script.
/// </summary>
public class SelfCompileTests
{
    [Fact]
    public void CompilesItsOwnSources()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "AGENTS.md"))) dir = Path.GetDirectoryName(dir)!;
        var src = Path.Combine(dir, "src", "SlimCs");
        var sb = new StringBuilder();
        foreach (var f in Directory.GetFiles(src, "*.cs").OrderBy(x => x, StringComparer.Ordinal))
        {
            var t = File.ReadAllText(f).Replace("\r\n", "\n");
            sb.Append(t);
            if (!t.EndsWith("\n")) sb.Append('\n');
        }
        sb.Append("return 0;\n");
        SlimScript.ShowInternalTypes(typeof(SlimScript).Assembly);
        SlimScript.Compile<int>(sb.ToString()); // throws (with the line) when a form is not supported
    }
}
