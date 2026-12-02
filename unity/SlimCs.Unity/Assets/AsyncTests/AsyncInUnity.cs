using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SlimCs.AsyncTests
{
    /// <summary>
    /// yield / async in Unity's frame loop: what stops for real here (Awaitable.NextFrameAsync, UniTask.DelayFrame, Task.Delay
    /// back on the main thread through UnitySynchronizationContext, a script IEnumerator run as a coroutine).
    /// </summary>
    public class AsyncInUnity
    {
        static object Run(string src)
        {
            var e = new SlimScript();
            e.Namespaces.Add("UnityEngine");
            e.Namespaces.Add("Cysharp.Threading.Tasks");
            e.Namespaces.Add("System.Collections");
            return e.Parse(src).Run();
        }

        // by time, not frames: a batchmode player runs frames far faster than 60 fps (300 frames ended before Task.Delay(20))
        static IEnumerator Wait(System.Func<bool> done, float seconds = 5)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (!done() && Time.realtimeSinceStartup < end) yield return null;
            Assert.IsTrue(done(), "not done in " + seconds + " s");
        }

        [UnityTest]
        public IEnumerator AwaitableNextFrame()
        {
            var a = (Awaitable<int>)Run("async Awaitable<int> F() { int f0 = Time.frameCount; await Awaitable.NextFrameAsync(); await Awaitable.NextFrameAsync(); return Time.frameCount - f0; } F()");
            var aw = a.GetAwaiter();
            Assert.IsFalse(aw.IsCompleted);
            yield return Wait(() => aw.IsCompleted);
            Assert.AreEqual(2, aw.GetResult());
        }

        [UnityTest]
        public IEnumerator UniTaskDelayFrame()
        {
            var t = (UniTask<int>)Run("async UniTask<int> F() { int f0 = Time.frameCount; await UniTask.DelayFrame(3); await UniTask.Yield(); return Time.frameCount - f0; } F()");
            Assert.AreEqual(UniTaskStatus.Pending, t.Status);
            yield return Wait(() => t.Status != UniTaskStatus.Pending);
            Assert.AreEqual(UniTaskStatus.Succeeded, t.Status);
            Assert.GreaterOrEqual(t.GetAwaiter().GetResult(), 3);
        }

        [UnityTest]
        public IEnumerator UniTaskVoidAndLambda()
        {
            var box = (int[])Run("var box = new int[1]; async UniTask Add(int n) { await UniTask.Yield(); box[0] += n; } Func<UniTask> f = async () => { await Add(1); await UniTask.NextFrame(); box[0] += 10; }; f().Forget(); box");
            Assert.AreEqual(0, box[0]);
            yield return Wait(() => box[0] == 11);
        }

        [UnityTest]
        public IEnumerator TaskDelayComesBackToTheMainThread()
        {
            int main = Thread.CurrentThread.ManagedThreadId;
            var t = (Task<int>)Run("async Task<int> F() { await Task.Delay(20); return System.Threading.Thread.CurrentThread.ManagedThreadId; } F()");
            yield return Wait(() => t.IsCompleted);
            Assert.AreEqual(main, t.Result);
        }

        [UnityTest]
        public IEnumerator ScriptCoroutine()
        {
            var r = (object[])Run("IEnumerator Co(int[] box) { for (int i = 0; i < 3; i++) { box[0]++; yield return null; } yield return new WaitForEndOfFrame(); box[0] += 10; } var b = new int[1]; new object[] { Co(b), b }");
            yield return (IEnumerator)r[0];
            Assert.AreEqual(13, ((int[])r[1])[0]);
        }
    }
}
