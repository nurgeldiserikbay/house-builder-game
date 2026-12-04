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
            if (UnityEngine.Object.FindAnyObjectByType<HouseBuilder.Presentation.Unity.Mesh.MeshProbe>() == null)
            {
                new GameObject("MeshProbe").AddComponent<HouseBuilder.Presentation.Unity.Mesh.MeshProbe>();
                changed = true;
                Debug.Log("[HB-BUILD] MeshProbe added to " + BootScenePath);
            }
            if (UnityEngine.Object.FindAnyObjectByType<HouseBuilder.Presentation.Unity.StartMenu>() == null)
            {
                new GameObject("StartMenu").AddComponent<HouseBuilder.Presentation.Unity.StartMenu>();
                changed = true;
                Debug.Log("[HB-BUILD] StartMenu added to " + BootScenePath);
            }
            EnsureMeshMaterials();
            if (!changed) return;
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
        }

        private const string MeshMaterialDir = "Assets/HouseBuilder/Presentation/Unity/Resources/HbMesh";

        /// <summary>IMP-04 prototype materials (Standard shader, loaded via Resources so the shader is included in the build).</summary>
        public static void EnsureMeshMaterials()
        {
            Directory.CreateDirectory(MeshMaterialDir);
            EnsureMaterial("Wall", new Color(0.86f, 0.86f, 0.84f));
            EnsureMaterial("Floor", new Color(0.93f, 0.89f, 0.80f));
            EnsureMaterial("Selected", new Color(1.00f, 0.55f, 0.10f));
            EnsureMaterial("Preview", new Color(0.20f, 0.80f, 0.30f));
            AssetDatabase.SaveAssets();
        }

        private static void EnsureMaterial(string name, Color color)
        {
            string path = MeshMaterialDir + "/" + name + ".mat";
            if (AssetDatabase.LoadAssetAtPath<Material>(path) != null) return;
            var mat = new Material(Shader.Find("Standard")) { color = color };
            AssetDatabase.CreateAsset(mat, path);
            Debug.Log("[HB-BUILD] material created " + path);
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
