#if UNITY_ANDROID && !UNITY_EDITOR
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace SlimCs.PerfTests
{
    /// <summary>
    /// RuntimeUnitTestToolkit only starts by itself in batch mode, which Android players never are.
    /// Here: press its "Run All" button once the runner scene is up, and quit after the last test
    /// (OneTimeTearDown of a SetUpFixture runs after all tests). unity/run-android.ps1 waits for "[PERF-DONE]".
    /// </summary>
    [SetUpFixture]
    public class AndroidAutoRun
    {
        [OneTimeTearDown]
        public void Done()
        {
            Debug.Log("[PERF-DONE]");
            Application.Quit();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Start() => new GameObject("AndroidAutoRun").AddComponent<Starter>();

        sealed class Starter : MonoBehaviour
        {
            int _frames;

            void Update()
            {
                if (++_frames < 10) return; // let the runner build its buttons (Start)
                var all = GameObject.Find("$<>__AllTest");
                if (all != null) all.GetComponent<Button>().onClick.Invoke();
                else Debug.Log("[PERF-DONE] run-all button not found");
                Destroy(gameObject);
            }
        }
    }
}
#endif
