using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace HouseBuilder.Editor
{
    /// <summary>
    /// IMP-07 build entry points. Batch mode:
    ///   Unity.exe -batchmode -quit -buildTarget Android -projectPath &lt;repo&gt;
    ///     -executeMethod HouseBuilder.Editor.BuildScripts.BuildAndroidDevelopment [-hbOutput &lt;dir&gt;] -logFile &lt;log&gt;
    /// Output defaults to "&lt;repo&gt;/../builds" (outside the repository). Development builds are signed with
    /// Unity's debug key only; never configure a release keystore here.
    /// </summary>
    public static class BuildScripts
    {
        /// <summary>Application id chosen by the owner (2026-12-03).</summary>
        public const string AndroidPackageName = "com.thelightcome.housebuilder";
        public const string BootScenePath = "Assets/HouseBuilder/Scenes/Boot.unity";

        [MenuItem("HouseBuilder/Build/Apply Android Player Settings")]
        public static void ApplyAndroidPlayerSettings()
        {
            var android = NamedBuildTarget.Android;
            PlayerSettings.productName = "House Builder";
            PlayerSettings.SetApplicationIdentifier(android, AndroidPackageName);
            PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = (AndroidSdkVersions)26;
            PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)36;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLES3 });
            PlayerSettings.Android.useCustomKeystore = false;
            AssetDatabase.SaveAssets();
            Debug.Log("[HB-BUILD] Android player settings applied: " + AndroidPackageName +
                      ", IL2CPP, ARM64, minSdk 26, targetSdk 36, Vulkan+GLES3");
        }

        [MenuItem("HouseBuilder/Build/Android Development APK")]
        public static void BuildAndroidDevelopment()
        {
            int exitCode = 1;
            try
            {
                ApplyAndroidPlayerSettings();
                EnsureBootScene();
                EditorUserBuildSettings.buildAppBundle = false;
                EditorUserBuildSettings.development = true;

                string outDir = OutputDirectory();
                Directory.CreateDirectory(outDir);
                string apk = Path.Combine(outDir, "HouseBuilder-dev.apk");

                var options = new BuildPlayerOptions
                {
                    scenes = new[] { BootScenePath },
                    locationPathName = apk,
                    target = BuildTarget.Android,
                    targetGroup = BuildTargetGroup.Android,
                    options = BuildOptions.Development,
                };
                BuildReport report = BuildPipeline.BuildPlayer(options);
                BuildSummary s = report.summary;
                long apkBytes = File.Exists(apk) ? new FileInfo(apk).Length : -1;
                string line = "[HB-BUILD] result=" + s.result + " errors=" + s.totalErrors + " warnings=" + s.totalWarnings +
                              " seconds=" + s.totalTime.TotalSeconds.ToString("F1") + " reportedSize=" + s.totalSize +
                              " apkBytes=" + apkBytes + " path=" + apk;
                Debug.Log(line);
                File.WriteAllText(Path.Combine(outDir, "last-build.txt"), DateTime.UtcNow.ToString("o") + " " + line + Environment.NewLine);
                exitCode = s.result == BuildResult.Succeeded ? 0 : 1;
            }
            catch (Exception e)
            {
                Debug.LogError("[HB-BUILD] exception: " + e);
            }
            if (Application.isBatchMode) EditorApplication.Exit(exitCode);
        }

        private static void EnsureBootScene()
        {
            if (!File.Exists(BootScenePath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(BootScenePath));
                var created = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
                EditorSceneManager.SaveScene(created, BootScenePath);
                AssetDatabase.Refresh();
            }
            EnsureBootSmoke();
        }

        /// <summary>Boot.unity must contain exactly one BootSmoke (IMP-07 device smoke); adds it if missing.</summary>
        [MenuItem("HouseBuilder/Build/Ensure BootSmoke In Boot Scene")]
        public static void EnsureBootSmoke()
        {
            var scene = EditorSceneManager.OpenScene(BootScenePath, OpenSceneMode.Single);
            bool changed = false;
            if (UnityEngine.Object.FindAnyObjectByType<HouseBuilder.Presentation.Unity.BootSmoke>() == null)
            {
                new GameObject("BootSmoke").AddComponent<HouseBuilder.Presentation.Unity.BootSmoke>();
                changed = true;
                Debug.Log("[HB-BUILD] BootSmoke added to " + BootScenePath);
            }
            if (UnityEngine.Object.FindAnyObjectByType<HouseBuilder.Presentation.Unity.SaveCrashProbe>() == null)
            {
                new GameObject("SaveCrashProbe").AddComponent<HouseBuilder.Presentation.Unity.SaveCrashProbe>();
                changed = true;
                Debug.Log("[HB-BUILD] SaveCrashProbe added to " + BootScenePath);
            }
            if (!changed) return;
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
        }

        private static string OutputDirectory()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "-hbOutput") return Path.GetFullPath(args[i + 1]);
            }
            return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "builds"));
        }
    }
}
