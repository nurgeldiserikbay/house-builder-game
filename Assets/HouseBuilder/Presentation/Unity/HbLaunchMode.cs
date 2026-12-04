using System;
using System.IO;
using UnityEngine;

namespace HouseBuilder.Presentation.Unity
{
    /// <summary>
    /// Test launch options for development builds (IMP-03 / IMP-07 device runs). Read from the Android intent string
    /// extras ("hbmode", "hbsize") or, as a fallback, from persistentDataPath/hb-mode.txt ("mode[ size]").
    /// No extras and no file → "smoke" (BootSmoke). Production flows must not depend on this.
    /// </summary>
    public static class HbLaunchMode
    {
        public const string Smoke = "smoke";
        public const string Crash = "crash";
        public const string Timing = "timing";
        public const string Mesh = "mesh";

        private static bool _loaded;
        private static string _mode = Smoke;
        private static string _size;

        public static string Mode
        {
            get { Load(); return _mode; }
        }

        /// <summary>Optional payload size in bytes for crash mode (null when not given).</summary>
        public static string Size
        {
            get { Load(); return _size; }
        }

        /// <summary>Optional "hbkillms": crash mode SIGKILLs its own process this many ms after RECOVER (null when not given).</summary>
        public static string KillAfterMs
        {
            get { Load(); return _killMs; }
        }

        private static string _killMs;
        private static string _scene;

        /// <summary>Optional "hbscene" for mesh mode: "base" (default) or "stress".</summary>
        public static string Scene
        {
            get { Load(); return _scene; }
        }

        public static string Source { get; private set; } = "default";

        private static void Load()
        {
            if (_loaded) return;
            _loaded = true;
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
                {
                    string mode = intent.Call<string>("getStringExtra", "hbmode");
                    if (!string.IsNullOrEmpty(mode))
                    {
                        _mode = mode.Trim().ToLowerInvariant();
                        _size = intent.Call<string>("getStringExtra", "hbsize");
                        _killMs = intent.Call<string>("getStringExtra", "hbkillms");
                        _scene = intent.Call<string>("getStringExtra", "hbscene");
                        Source = "intent";
                        return;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.Log("[HB-MODE] intent read failed: " + e.Message);
            }
#endif
            try
            {
                string file = Path.Combine(Application.persistentDataPath, "hb-mode.txt");
                if (File.Exists(file))
                {
                    string[] parts = File.ReadAllText(file).Trim().Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0)
                    {
                        _mode = parts[0].ToLowerInvariant();
                        if (parts.Length > 1) _size = parts[1];
                        if (parts.Length > 1 && _mode == Mesh) _scene = parts[1];
                        Source = "file";
                    }
                }
            }
            catch (Exception e)
            {
                Debug.Log("[HB-MODE] file read failed: " + e.Message);
            }
        }
    }
}
