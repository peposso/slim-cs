using System.IO;
using HybridCLR;
using HybridCLR.Commands;
using HybridCLR.Installer;
using HybridCLR.Settings;
using UnityEditor;
using UnityEngine;

/// <summary>Batch mode: -executeMethod HybridBuild.Build (installs HybridCLR's il2cpp once, then builds bin/Player/hybrid.exe).</summary>
public static class HybridBuild
{
    public static void Build()
    {
        var s = HybridCLRSettings.instance;
        s.enable = true;
        s.hybridclrRepoURL = "https://github.com/focus-creative-games/hybridclr";
        s.il2cppPlusRepoURL = "https://github.com/focus-creative-games/il2cpp_plus";
        s.hotUpdateAssemblies = new[] { "HotPerf" };
        s.hotUpdateAssemblyDefinitions = new UnityEditorInternal.AssemblyDefinitionAsset[0];
        HybridCLRSettings.Save();

        var ic = new InstallerController();
        if (!ic.HasInstalledHybridCLR()) ic.InstallDefaultHybridCLR();

        const BuildTarget target = BuildTarget.StandaloneWindows64;
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetIl2CppCompilerConfiguration(UnityEditor.Build.NamedBuildTarget.Standalone, Il2CppCompilerConfiguration.Release);
        PlayerSettings.gcIncremental = false;

        const string scene = "Assets/Main/Main.unity";
        if (!File.Exists(scene)) UnityEditor.SceneManagement.EditorSceneManager.SaveScene(
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene), scene);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(scene, true) };

        PrebuildCommand.GenerateAll();
        CompileDllCommand.CompileDll(target);
        var dll = Path.Combine(SettingsUtil.GetHotUpdateDllsOutputDirByTarget(target), "HotPerf.dll");
        Directory.CreateDirectory("Assets/StreamingAssets");
        File.Copy(dll, "Assets/StreamingAssets/HotPerf.dll.bytes", true);
        AssetDatabase.Refresh();

        UnityEditor.WindowsStandalone.UserBuildSettings.createSolution = false; // GenerateAll leaves it on (a VS solution instead of an exe)
        var r = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { scene },
            locationPathName = "bin/Player/hybrid.exe",
            target = target,
            options = BuildOptions.None,
        });
        Debug.Log("HybridBuild: " + r.summary.result);
        EditorApplication.Exit(r.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded ? 0 : 1);
    }
}
