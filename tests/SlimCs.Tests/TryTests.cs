using System;
using System.Collections.Generic;
using SlimCs;

namespace SlimCs.Tests
{
    public static class Boom
    {
        public static int Fail(int x) => x > 0 ? throw new InvalidOperationException("bad " + x) : x;
        public static void Each(int n, Action<int> a) { for (int i = 0; i < n; i++) a(i); }
        public static List<string> Log = new List<string>();
    }

    public class TryTests
    {
        const string U = "using System; using SlimCs.Tests; ";

        [Theory]
        [InlineData("int r = 0; try { r = Boom.Fail(1); } catch (InvalidOperationException e) { r = e.Message.Length; } r", 5)]
        [InlineData("int r = 0; try { r = 1; } catch { r = 2; } r", 1)]
        [InlineData("int r = 0; try { Boom.Fail(1); } catch (ArgumentException) { r = 1; } catch (Exception) { r = 2; } r", 2)]   // first match
        [InlineData("int r = 0; try { r = 1; } finally { r += 10; } r", 11)]
        [InlineData("int r = 0; try { try { Boom.Fail(1); } finally { r += 10; } } catch { r += 1; } r", 11)]                      // finally then outer catch
        [InlineData("int r = 0; try { try { Boom.Fail(1); } catch (Exception e) { r = 1; throw; } } catch (InvalidOperationException) { r += 100; } r", 101)] // rethrow
        [InlineData("int r = 0; for (int i = 0; i < 5; i++) { try { if (i == 3) break; r += 1; } finally { r += 10; } } r", 43)]  // break runs finally
        [InlineData("int r = 0; for (int i = 0; i < 3; i++) { try { if (i == 1) continue; r += 1; } finally { r += 10; } } r", 32)] // continue runs finally
        [InlineData("int r = 0; try { var a = new int[1]; a[2] = 1; } catch (IndexOutOfRangeException) { r = 7; } r", 7)]           // VM-raised
        [InlineData("int r = 0; try { throw new ArgumentException(\"x\"); } catch (ArgumentException e) { r = e.Message.Length; } r", 1)]
        [InlineData("int r = 0; try { try { throw new Exception(\"a\"); } finally { r += 1; } } catch { r += 2; } finally { r += 4; } r", 7)]
        [InlineData("int r = 0; Boom.Each(3, i => { try { Boom.Fail(i); r += 1; } catch { r += 10; } }); r", 21)]                   // try inside a lambda
        [InlineData("int r = 0; try { Boom.Each(3, i => Boom.Fail(i)); } catch (InvalidOperationException) { r = 5; } r", 5)]       // lambda throws to the script's catch
        [InlineData("int r = 0; try { Boom.Each(3, i => r += i); } catch { r = -1; } r", 3)]
        public void Int(string src, int expected) => Assert.Equal(expected, SlimScript.Run(U + src));

        [Fact]
        public void FinallyOnReturn()
        {
            var f = SlimScript.Compile<int, int>("x", U + "try { if (x > 0) return x * 2; } finally { Boom.Log.Add(\"f\" + x); } return -1;");
            Boom.Log.Clear();
            Assert.Equal(6, f(3));
            Assert.Equal(-1, f(0));
            Assert.Equal(new[] { "f3", "f0" }, Boom.Log);
        }

        [Fact]
        public void UncaughtPropagatesAndFrameIsReusable()
        {
            var f = SlimScript.Compile<int, int>("x", U + "int r = 0; try { r = Boom.Fail(x); } finally { r += 1; } return r;");
            Assert.Throws<InvalidOperationException>(() => f(1));
            Assert.Equal(1, f(0));
            Assert.Throws<NullReferenceException>(() => SlimScript.Run(U + "Exception e = null; throw e;"));
            Assert.Throws<ArgumentException>(() => SlimScript.Run(U + "throw new ArgumentException(\"y\");"));
        }

        [Fact]
        public void PlainScriptsDoNotUseTheEhLoop()
        {
            var eh = typeof(ScriptProgram).GetField("Eh", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            Assert.Null(eh.GetValue(new SlimScript().Parse("1 + 2")));
            Assert.NotNull(eh.GetValue(new SlimScript().Parse("int r = 0; try { r = 1; } catch { } r")));
        }

        [Fact]
        public void Errors()
        {
            Assert.Throws<SlimCsException>(() => SlimScript.Run("try { } 0"));
            Assert.Throws<SlimCsException>(() => SlimScript.Run("throw; 0"));
            Assert.Throws<SlimCsException>(() => SlimScript.Run("throw 1; 0"));
            Assert.Throws<SlimCsException>(() => SlimScript.Run("try { } catch (string s) { } 0"));
            Assert.Throws<SlimCsException>(() => SlimScript.Run("for (int i = 0; i < 2; i++) { try { } finally { break; } } 0"));
        }
    }
}
