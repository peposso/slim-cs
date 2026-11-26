using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;

// Entry points for the command line (see unity/run-perf.ps1). No namespace so -executeMethod stays short.
public static class PerfBuild
{
    static readonly NamedBuildTarget Target = NamedBuildTarget.Standalone;

    /// <summary>Fastest IL2CPP settings for measuring. Persisted to ProjectSettings.</summary>
    [MenuItem("SlimCs/Configure IL2CPP (Release)")]
    public static void ConfigureIl2Cpp()
    {
        PlayerSettings.SetScriptingBackend(Target, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetIl2CppCompilerConfiguration(Target, Il2CppCompilerConfiguration.Release);
        PlayerSettings.SetIl2CppCodeGeneration(Target, Il2CppCodeGeneration.OptimizeSpeed);
        PlayerSettings.SetManagedStrippingLevel(Target, ManagedStrippingLevel.Minimal);
        PlayerSettings.SetApiCompatibilityLevel(Target, ApiCompatibilityLevel.NET_Standard);
        PlayerSettings.SetScriptingDefineSymbols(Target, "");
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
