using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;

// Entry points for the command line (see unity/run-perf.ps1). No namespace so -executeMethod stays short.
public static class PerfBuild
{
    // SLIMCS_API_NETFX=1: .NET Framework API level (Microsoft.CSharp, for the `dynamic` probe: Assets/Tests/DynamicProbe.cs)
    static ApiCompatibilityLevel Api => System.Environment.GetEnvironmentVariable("SLIMCS_API_NETFX") == "1" ? ApiCompatibilityLevel.NET_Unity_4_8 : ApiCompatibilityLevel.NET_Standard;

    static readonly NamedBuildTarget Target = NamedBuildTarget.Standalone;

    /// <summary>Fastest IL2CPP settings for measuring. Persisted to ProjectSettings.</summary>
    [MenuItem("SlimCs/Configure IL2CPP (Release)")]
    public static void ConfigureIl2Cpp()
    {
        PlayerSettings.SetScriptingBackend(Target, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetIl2CppCompilerConfiguration(Target, Il2CppCompilerConfiguration.Release);
        PlayerSettings.SetIl2CppCodeGeneration(Target, Il2CppCodeGeneration.OptimizeSpeed);
        PlayerSettings.SetManagedStrippingLevel(Target, ManagedStrippingLevel.Minimal);
        PlayerSettings.SetApiCompatibilityLevel(Target, Api);
        PlayerSettings.SetScriptingDefineSymbols(Target, "");
        // Vm.Exec first in .text (a 4 KB-aligned start): its 64-byte line offset otherwise moves with the size of the code before it
        // and shifts some workloads by 10-20% between builds (docs/PERF_NOTES.md). The name is extern "C" (no C++ mangling).
        var order = System.IO.Path.GetFullPath("Assets/Editor/vm_order.txt");
        PlayerSettings.SetAdditionalIl2CppArgs($"--linker-flags=\"/ORDER:@{order}\"");
        // SLIMCS_GC_INCREMENTAL=0: measure without the incremental GC (no write barriers); reset after the build
        PlayerSettings.gcIncremental = System.Environment.GetEnvironmentVariable("SLIMCS_GC_INCREMENTAL") != "0";
        PlayerSettings.runInBackground = true;
        PlayerSettings.fullScreenMode = UnityEngine.FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 640;
        PlayerSettings.defaultScreenHeight = 360;
        PlayerSettings.usePlayerLog = true;
        EditorUserBuildSettings.development = false;
        AssetDatabase.SaveAssets();
    }

    /// <summary>Builds a headless RuntimeUnitTestToolkit player (IL2CPP, StandaloneWindows64).</summary>
    [MenuItem("SlimCs/Build Perf Player (IL2CPP)")]
    public static void BuildRutt()
    {
        ConfigureIl2Cpp();
        var output = Arg("-buildOutput") ?? "bin/PerfIl2Cpp/test.exe";

        // Scene comes from RuntimeUnitTestToolkit (lives in a test assembly, so call it via reflection).
        // We build ourselves: RUTT leaves BuildPlayerOptions.subtarget at 0, which Unity 6 treats as Dedicated Server.
        // PuerTS IL2CPP backend: generate its C++ glue (Assets/Gen, "Generate il2cpp/Reflection Mode") before building
        Type.GetType("Puerts.Editor.Generator.UnityMenu, com.tencent.puerts.core.Editor", throwOnError: true)
            .GetMethod("GenV2WithoutWrapper").Invoke(null, null);

        const string scenePath = "Assets/TempPerfRunner.unity";
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        Type.GetType("UnitTestBuilder, RuntimeUnitTestToolkit", throwOnError: true)
            .GetMethod("BuildUnitTestRunnerScene").Invoke(null, null);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, scenePath, false);
        try
        {
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { scenePath },
                locationPathName = output,
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                subtarget = (int)StandaloneBuildSubtarget.Player,
                // -scriptsOnly: rebuild only managed code + IL2CPP into an existing player (much faster)
                options = BuildOptions.IncludeTestAssemblies | (HasArg("-scriptsOnly") ? BuildOptions.BuildScriptsOnly : 0),
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new Exception("player build failed: " + report.summary.result);
        }
        finally
        {
            AssetDatabase.DeleteAsset(scenePath);
            PlayerSettings.SetAdditionalIl2CppArgs(""); // the /ORDER path is machine-specific: not left in ProjectSettings
            PlayerSettings.gcIncremental = true;
            AssetDatabase.SaveAssets();
        }
    }

    /// <summary>
    /// Android (ARM64, IL2CPP Release) RuntimeUnitTestToolkit player as an .apk: -buildOutput path.apk.
    /// The runner starts itself there (Assets/Tests/AndroidAutoRun.cs). Run with unity/run-android.ps1.
    /// </summary>
    [MenuItem("SlimCs/Build Perf Player (Android)")]
    public static void BuildAndroid()
    {
        var t = NamedBuildTarget.Android;
        PlayerSettings.SetScriptingBackend(t, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetIl2CppCompilerConfiguration(t, Il2CppCompilerConfiguration.Release);
        PlayerSettings.SetIl2CppCodeGeneration(t, Il2CppCodeGeneration.OptimizeSpeed);
        PlayerSettings.SetManagedStrippingLevel(t, ManagedStrippingLevel.Minimal);
        PlayerSettings.SetApiCompatibilityLevel(t, Api);
        PlayerSettings.SetApplicationIdentifier(t, "com.slimcs.perf");
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel26;
        EditorUserBuildSettings.buildAppBundle = false;
        EditorUserBuildSettings.development = false;
        AssetDatabase.SaveAssets();
        var output = Arg("-buildOutput") ?? "bin/Android/perf.apk";

        const string scenePath = "Assets/TempPerfRunner.unity";
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        Type.GetType("UnitTestBuilder, RuntimeUnitTestToolkit", throwOnError: true)
            .GetMethod("BuildUnitTestRunnerScene").Invoke(null, null);
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, scenePath, false);
        try
        {
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { scenePath },
                locationPathName = output,
                target = BuildTarget.Android,
                targetGroup = BuildTargetGroup.Android,
                options = BuildOptions.IncludeTestAssemblies,
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new Exception("android build failed: " + report.summary.result);
        }
        finally
        {
            AssetDatabase.DeleteAsset(scenePath);
            PlayerSettings.SetAdditionalIl2CppArgs(""); // the /ORDER path is machine-specific: not left in ProjectSettings
            PlayerSettings.gcIncremental = true;
            AssetDatabase.SaveAssets();
        }
    }

    static bool HasArg(string name) => Array.Exists(Environment.GetCommandLineArgs(), a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

    static string Arg(string name)
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }
}
