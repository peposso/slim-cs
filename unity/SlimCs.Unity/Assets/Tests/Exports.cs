// Fast wrappers for the types the perf scripts use (emitted by SlimCs.Generator, a RoslynAnalyzer DLL).
[assembly: SlimCs.SlimCsExport(typeof(UnityEngine.Vector3))]
// MiniRay (MiniRay.cs) uses System.Numerics.Vector3 and MathF
[assembly: SlimCs.SlimCsExport(typeof(System.Numerics.Vector3))]
[assembly: SlimCs.SlimCsExport(typeof(System.MathF))]
// Workloads.cs: NBody (Math.Sqrt), BinaryTrees (TreeNode created by the script)
[assembly: SlimCs.SlimCsExport(typeof(System.Math))]
[assembly: SlimCs.SlimCsExport(typeof(SlimCs.Workloads.TreeNode))]
