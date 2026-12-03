using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Infrastructure.Persistence;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace HouseBuilder.Presentation.Unity
{
    /// <summary>
    /// IMP-03 device crash probe (SAVE-T20 approximation: process kill, not power loss).
    /// Mode "crash": open persistentDataPath/hb-crash-saves, verify the recovered world against the deterministic
    /// payload for its revision, log [HB-CRASH] RECOVER ..., then commit forever, logging [HB-CRASH] COMMITTED only after
    /// Commit returned. Mode "timing": 20 commits each for 100 KB, 1 MB and 5 MB payloads, log [HB-TIME] p50/p95.
    /// </summary>
    public sealed class SaveCrashProbe : MonoBehaviour
    {
        private const string WorldId = "00000000-0000-4000-8000-0000000000c1";
        private const int ChunkChars = 64 * 1024;
        private const int DefaultPayloadBytes = 1024 * 1024;
        private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

        private readonly List<string> _screen = new List<string>();
        private string _status = "";
        private bool _active;

        private void Start()
        {
            string mode = HbLaunchMode.Mode;
            if (mode == HbLaunchMode.Crash)
            {
                _active = true;
                StartCoroutine(CrashLoop());
            }
            else if (mode == HbLaunchMode.Timing)
            {
                _active = true;
                StartCoroutine(TimingRun());
            }
        }

        // ---------- deterministic payload ----------

        /// <summary>World for a revision: identity fields + "blob" = array of 64K-char strings from xorshift64*(revision).</summary>
        public static DataValue WorldFor(ulong revision, int payloadBytes)
        {
            ulong state = revision * 0x9E3779B97F4A7C15UL ^ 0xD1B54A32D192ED03UL;
            if (state == 0) state = 1;
            var chunks = new List<DataValue>();
            var sb = new StringBuilder(ChunkChars);
            for (int left = payloadBytes; left > 0; left -= ChunkChars)
            {
                int n = Math.Min(ChunkChars, left);
                sb.Length = 0;
                for (int i = 0; i < n; i++)
                {
                    state ^= state >> 12;
                    state ^= state << 25;
                    state ^= state >> 27;
                    sb.Append(Alphabet[(int)((state * 0x2545F4914F6CDD1DUL) >> 58)]);
                }
                chunks.Add(DataValue.Of(sb.ToString()));
            }
            return DataValue.Object(new[]
            {
                new KeyValuePair<string, DataValue>("worldId", DataValue.Of(WorldId)),
                new KeyValuePair<string, DataValue>("modeId", DataValue.Of("progression")),
                new KeyValuePair<string, DataValue>("revision", DataValue.Of(revision.ToString(CultureInfo.InvariantCulture))),
                new KeyValuePair<string, DataValue>("payloadBytes", DataValue.Of(payloadBytes)),
                new KeyValuePair<string, DataValue>("blob", DataValue.Array(chunks)),
            });
        }

        private static int PayloadBytesFor(DataValue world, int fallback)
        {
            var p = world?.Get("payloadBytes");
            return p != null && p.Kind == DataKind.Integer ? (int)p.Integer : fallback;
        }

        private void Log(string tag, string text)
        {
            string line = "[" + tag + "] " + text;
            Debug.Log(line);
            _screen.Add(line);
            if (_screen.Count > 30) _screen.RemoveAt(0);
        }

        // ---------- crash mode ----------

        private IEnumerator CrashLoop()
        {
            int payloadBytes = DefaultPayloadBytes;
            if (int.TryParse(HbLaunchMode.Size, NumberStyles.Integer, CultureInfo.InvariantCulture, out int requested) && requested > 0)
                payloadBytes = requested;
            string root = Path.Combine(Application.persistentDataPath, "hb-crash-saves");
            var store = new SaveStore(new FileDurableFiles(root), WorldId);

            var sw = Stopwatch.StartNew();
            OpenResult opened;
            try
            {
                opened = store.Open();
            }
            catch (Exception e)
            {
                Log("HB-CRASH", "RECOVER state=Exception generation=0 payloadSha=none valid=false error=" + e.GetType().Name + ":" + e.Message);
                yield break;
            }
            double openMs = sw.Elapsed.TotalMilliseconds;

            ulong revision = 0;
            bool fresh = IsEmptyDir(root);
            if (opened.Kind == RecoveryKind.RecoveryNone)
            {
                Log("HB-CRASH", "RECOVER state=RecoveryNone generation=0 payloadSha=none valid=" + (fresh ? "true" : "false") +
                                " fresh=" + (fresh ? "true" : "false") + " openMs=" + openMs.ToString("F1", CultureInfo.InvariantCulture) +
                                " root=" + root);
                if (!fresh) yield break; // files exist but nothing intact: a real failure, do not overwrite evidence
            }
            else
            {
                revision = opened.Identity.Revision;
                int bytes = PayloadBytesFor(opened.World, payloadBytes);
                string actual = CanonicalJson.Sha256Hex(opened.World);
                string expected = CanonicalJson.Sha256Hex(WorldFor(revision, bytes));
                bool valid = actual == expected;
                Log("HB-CRASH", "RECOVER state=" + opened.Kind + " generation=" + opened.Generation + " revision=" + revision +
                                " payloadSha=" + actual + " valid=" + (valid ? "true" : "false") + " payloadBytes=" + bytes +
                                " highestKnown=" + opened.HighestKnownGeneration + " readOnly=" + opened.ReadOnly +
                                " openMs=" + openMs.ToString("F1", CultureInfo.InvariantCulture));
                if (!valid) yield break;
                if (opened.Kind == RecoveryKind.RecoveryWithBackup)
                {
                    store.AcceptBackup(opened);
                    Log("HB-CRASH", "ACCEPT_BACKUP generation=" + opened.Generation);
                }
                else if (opened.Kind != RecoveryKind.Committed)
                {
                    yield break;
                }
            }

            if (int.TryParse(HbLaunchMode.KillAfterMs, NumberStyles.Integer, CultureInfo.InvariantCulture, out int killMs) && killMs > 0)
            {
                Log("HB-CRASH", "SELF_KILL armed ms=" + killMs);
                var killer = new System.Threading.Thread(() =>
                {
                    System.Threading.Thread.Sleep(killMs);
                    SigKillSelf();
                }) { IsBackground = true, Name = "hb-self-kill" };
                killer.Start();
            }

            while (true)
            {
                revision++;
                DataValue world = WorldFor(revision, payloadBytes);
                sw.Restart();
                ulong gen;
                try
                {
                    gen = store.Commit(new SaveIdentity(WorldId, "progression", revision), world, "2026-12-03T00:00:00Z", "0.1.0");
                }
                catch (Exception e)
                {
                    Log("HB-CRASH", "COMMIT_FAILED revision=" + revision + " error=" + e.GetType().Name + ":" + e.Message);
                    yield break;
                }
                double ms = sw.Elapsed.TotalMilliseconds;
                Log("HB-CRASH", "COMMITTED generation=" + gen + " revision=" + revision + " ms=" + ms.ToString("F1", CultureInfo.InvariantCulture));
                _status = "crash mode: generation " + gen + ", " + payloadBytes + " bytes";
                yield return null;
            }
        }

        /// <summary>
        /// SIGKILL from a background thread at an arbitrary point of the main thread's commit. Used because
        /// `adb shell run-as &lt;pkg&gt; kill -9` cannot see the app process on this device ("kill: unknown pid").
        /// </summary>
        private static void SigKillSelf()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            kill(getpid(), 9);
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("c")]
        private static extern int kill(int pid, int sig);

        [System.Runtime.InteropServices.DllImport("c")]
        private static extern int getpid();
#endif

        private static bool IsEmptyDir(string root) => !Directory.Exists(root) || Directory.GetFiles(root).Length == 0;

        // ---------- timing mode ----------

        private IEnumerator TimingRun()
        {
            var sizes = new[] { 100 * 1024, 1024 * 1024, 5 * 1024 * 1024 };
            const int commits = 20;
            foreach (int size in sizes)
            {
                string root = Path.Combine(Application.persistentDataPath, "hb-timing-saves-" + size);
                if (Directory.Exists(root)) Directory.Delete(root, true);
                var store = new SaveStore(new FileDurableFiles(root), WorldId);
                store.Open();
                var ms = new double[commits];
                var sw = new Stopwatch();
                string error = null;
                for (int i = 0; i < commits; i++)
                {
                    ulong rev = (ulong)(i + 1);
                    DataValue world = WorldFor(rev, size);
                    sw.Restart();
                    try
                    {
                        store.Commit(new SaveIdentity(WorldId, "progression", rev), world, "2026-12-03T00:00:00Z", "0.1.0");
                    }
                    catch (Exception e)
                    {
                        error = e.GetType().Name + ":" + e.Message;
                        break;
                    }
                    ms[i] = sw.Elapsed.TotalMilliseconds;
                    yield return null;
                }
                if (error != null)
                {
                    Log("HB-TIME", "size=" + size + " FAIL " + error);
                    continue;
                }
                var sorted = (double[])ms.Clone();
                Array.Sort(sorted);
                sw.Restart();
                var reopened = new SaveStore(new FileDurableFiles(root), WorldId).Open();
                double openMs = sw.Elapsed.TotalMilliseconds;
                long slotBytes = new FileInfo(Path.Combine(root, SaveStore.SlotFile('A'))).Length;
                Log("HB-TIME", "size=" + size + " commits=" + commits + " p50Ms=" + F(Pct(sorted, 0.50)) + " p95Ms=" + F(Pct(sorted, 0.95)) +
                               " minMs=" + F(sorted[0]) + " maxMs=" + F(sorted[commits - 1]) + " openMs=" + F(openMs) +
                               " reopen=" + reopened.Kind + " slotBytes=" + slotBytes);
                Directory.Delete(root, true);
            }
            Log("HB-TIME", "DONE");
            _status = "timing done";
        }

        private static string F(double v) => v.ToString("F1", CultureInfo.InvariantCulture);

        private static double Pct(double[] sorted, double p)
        {
            int rank = (int)Math.Ceiling(p * sorted.Length);
            return sorted[Math.Max(0, Math.Min(sorted.Length - 1, rank - 1))];
        }

        private GUIStyle _style;

        private void OnGUI()
        {
            if (!_active) return;
            if (_style == null) _style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(14, Screen.height / 70), wordWrap = true };
            GUILayout.BeginArea(new Rect(20, 40, Screen.width - 40, Screen.height - 60));
            GUILayout.Label("HB SAVE PROBE (" + HbLaunchMode.Mode + ", " + HbLaunchMode.Source + ") " + _status, _style);
            foreach (var l in _screen) GUILayout.Label(l, _style);
            GUILayout.EndArea();
        }
    }
}
