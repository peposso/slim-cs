using UnityEngine;

// Syntax probe for YukataScript (editor, no player build): Unity -batchmode -executeMethod YsProbe.Run
public static class YsProbe
{
    public static void Run()
    {
        YS.Generated.Wrapper.Init();
        Try("using UnityEngine\np = Vector3.zero");
        Try("p = v * 0.5f");
        Try("p = v + v");
        Try("d = v\nd.y -= 0.01f\np = d");
        Try("using UnityEngine\np = Vector3.zero\nd = v\nfor i in ..n {\n t = d * 0.5f\n p = p + t\n d.y -= 0.01f\n}");
        Try("using UnityEngine\np = Vector3.zero\nd = v\nfor i in ..n {\n p += d * 0.5f\n d.y -= 0.01f\n}");
    }

    static void Try(string src)
    {
        try
        {
            var vm = new YS.VM.VirtualMachine(64, 64, 64);
            var p = new YS.Variable<Vector3>(default);
            vm.AddVariable("n", new YS.Variable<int>(10));
            vm.AddVariable("v", new YS.Variable<Vector3>(Vector3.one));
            vm.AddVariable("p", p);
            vm.AddVariable("d", new YS.Variable<Vector3>(default));
            vm.AddVariable("t", new YS.Variable<Vector3>(default));
            new YS.VM.Compiler { SourceCode = src }.Compile(vm);
            vm.Process();
            Debug.Log($"[PROBE] ok p={p.value} :: {src.Replace('\n', ' ')}");
        }
        catch (System.Exception e) { Debug.Log($"[PROBE] FAIL {e} :: {src.Replace('\n', ' ')}"); }
    }
}
