using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;
using HouseBuilder.Infrastructure.Persistence;
using HouseBuilder.Modules.Economy.Domain;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace HouseBuilder.Presentation.Unity
{
    /// <summary>
    /// IMP-07 player smoke: runs the pure C# domain inside the built player (IL2CPP on device) and logs
    /// "[HB-SMOKE] name PASS|FAIL detail" lines plus "[HB-SMOKE] DONE pass=X fail=Y". Evidence of AOT/stripping
    /// health only; not a substitute for the full test suites.
    /// </summary>
    public sealed class BootSmoke : MonoBehaviour
    {
        /// <summary>Resources path of the mirrored docs fixture Fixtures/game/canonical-json.v1.json.</summary>
        public const string CanonicalVectorsResource = "HouseBuilderSmoke/canonical-json.v1";

        private readonly List<string> _lines = new List<string>();
        private int _pass;
        private int _fail;
        private bool _done;
        private GUIStyle _style;

        private void Start()
        {
            if (HbLaunchMode.Mode != HbLaunchMode.Smoke)
            {
                Debug.Log("[HB-SMOKE] skipped: launch mode=" + HbLaunchMode.Mode + " source=" + HbLaunchMode.Source);
                enabled = false;
                return;
            }
            Log("START unity=" + Application.unityVersion + " platform=" + Application.platform +
                " backend=" + ScriptingBackend() + " device=" + SystemInfo.deviceModel + " os=" + SystemInfo.operatingSystem);
            Run("geometry.room_4000x3000", Geometry);
            Run("canonical_json.sort_and_sha256", CanonicalBasic);
            Run("canonical_json.vectors", CanonicalVectors);
            Run("economy.purchase_reconciles", Economy);
            Run("modules.registry_build", Registry);
            Run("world.model_ids_invariants", WorldModel);
            Run("save.memory_roundtrip", SaveMemory);
            Run("save.file_roundtrip_and_timing", SaveFile);
            _done = true;
            Log("DONE pass=" + _pass + " fail=" + _fail);
        }

        private static string ScriptingBackend()
        {
#if ENABLE_IL2CPP
            return "IL2CPP";
#else
            return "Mono";
#endif
        }

        private void Run(string name, Func<string> check)
        {
            string detail;
            bool ok;
            try
            {
                detail = check();
                ok = detail == null || !detail.StartsWith("FAIL:", StringComparison.Ordinal);
                if (!ok) detail = detail.Substring(5);
            }
            catch (Exception e)
            {
                ok = false;
                detail = "exception " + e.GetType().Name + ": " + e.Message + " | " + Flatten(e.StackTrace);
            }
            if (ok) _pass++; else _fail++;
            Log(name + (ok ? " PASS " : " FAIL ") + (detail ?? ""));
        }

        private static string Flatten(string s) => s == null ? "" : s.Replace('\n', ' ').Replace('\r', ' ');

        private void Log(string text)
        {
            string line = "[HB-SMOKE] " + text;
            _lines.Add(line);
            Debug.Log(line);
        }

        private static string Fail(string why) => "FAIL:" + why;

        // ---------- checks ----------

        private static string Geometry()
        {
            var segments = new List<SegmentInput>
            {
                new SegmentInput(new Point2(0, 0), new Point2(4000, 0)),
                new SegmentInput(new Point2(4000, 0), new Point2(4000, 3000)),
                new SegmentInput(new Point2(4000, 3000), new Point2(0, 3000)),
                new SegmentInput(new Point2(0, 3000), new Point2(0, 0)),
            };
            var graph = WallGraph.Normalize(segments, GeometryProfile.Default);
            if (!graph.IsOk) return Fail("normalize " + graph.Error);
            var rooms = RoomDetector.Detect(graph.Value);
            if (rooms.Count != 1) return Fail("rooms=" + rooms.Count);
            if (rooms[0].NetAreaMm2 != 12_000_000L) return Fail("area=" + rooms[0].NetAreaMm2);
            return "rooms=1 areaMm2=" + rooms[0].NetAreaMm2;
        }

        /// <summary>IMP-08: deterministic ID (UUIDv5/SHA-1 under IL2CPP), world decode, invariants, rooms from stored walls.</summary>
        private static string WorldModel()
        {
            var id = DeterministicIds.Derive(EntityId.Parse("00000000-0000-4000-8000-000000000001"), "wall/0");
            if (id.ToString() != "41fe7c98-3d4c-5d9e-b547-9edfa7394c4f") return Fail("derivedId=" + id);

            string N(int n) => "00000000-0000-4000-8000-" + n.ToString("x12");
            string Node(int n, long x, long z) =>
                "{\"entityId\":\"" + N(n) + "\",\"kind\":\"wallNode\",\"ownerId\":\"" + N(5) + "\",\"xMm\":\"" + x + "\",\"zMm\":\"" + z + "\",\"components\":[]}";
            string Seg(int n, int a, int b) =>
                "{\"entityId\":\"" + N(n) + "\",\"kind\":\"wallSegment\",\"ownerId\":\"" + N(5) + "\",\"startNodeId\":\"" + N(a) + "\",\"endNodeId\":\"" + N(b) +
                "\",\"thicknessMm\":\"200\",\"heightMm\":\"2700\",\"definitionRef\":{\"id\":\"core.wall.basic\",\"version\":1},\"components\":[]}";
            string entities = string.Join(",", new[]
            {
                "{\"entityId\":\"" + N(2) + "\",\"kind\":\"property\",\"ownerId\":\"" + N(1) + "\",\"terrainId\":\"" + N(3) + "\",\"components\":[]}",
                "{\"entityId\":\"" + N(3) + "\",\"kind\":\"terrain\",\"ownerId\":\"" + N(2) + "\",\"components\":[]}",
                "{\"entityId\":\"" + N(4) + "\",\"kind\":\"building\",\"ownerId\":\"" + N(2) + "\",\"components\":[]}",
                "{\"entityId\":\"" + N(5) + "\",\"kind\":\"level\",\"ownerId\":\"" + N(4) + "\",\"components\":[]}",
                Node(10, 0, 0), Node(11, 4000, 0), Node(12, 4000, 3000), Node(13, 0, 3000),
                Seg(20, 10, 11), Seg(21, 11, 12), Seg(22, 12, 13), Seg(23, 13, 10),
            });
            string json = "{\"worldId\":\"" + N(1) + "\",\"schemaVersion\":1,\"revision\":\"3\",\"dedupFloorRevision\":\"0\",\"modeId\":\"creative\"," +
                          "\"scene\":{\"worldId\":\"" + N(1) + "\",\"entities\":[" + entities + "],\"inventory\":[]},\"orders\":[]}";
            var decoded = ProjectStateCodec.Parse(json);
            if (!decoded.IsOk) return Fail("decode " + decoded.Error);
            var violations = WorldInvariants.Check(decoded.Value);
            if (violations.Count != 0) return Fail("invariants " + violations[0]);
            var rooms = LevelTopology.Build(new WorldIndex(decoded.Value.Scene), EntityId.Parse(N(5)), GeometryProfile.Default);
            if (!rooms.IsOk || rooms.Value.Rooms.Count != 1 || rooms.Value.Rooms[0].NetAreaMm2 != 12_000_000L) return Fail("rooms");
            var again = ProjectStateCodec.Parse(decoded.Value.ToCanonicalJson());
            if (!again.IsOk || again.Value.ToCanonicalJson() != decoded.Value.ToCanonicalJson()) return Fail("roundtrip");
            return "id=" + id + " entities=" + decoded.Value.Scene.Entities.Count + " rooms=1";
        }

        private static string Sha256Of(string s)
        {
            using (var sha = SHA256.Create())
            {
                var sb = new StringBuilder(64);
                foreach (byte b in sha.ComputeHash(new UTF8Encoding(false).GetBytes(s))) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static string CanonicalBasic()
        {
            if (!CanonicalJson.TryParse("{\"b\":1,\"a\":2}", out var v, out var err)) return Fail("parse " + err);
            string c = CanonicalJson.Write(v);
            if (c != "{\"a\":2,\"b\":1}") return Fail("canonical=" + c);
            string h = CanonicalJson.Sha256Hex(v);
            if (h != Sha256Of(c)) return Fail("sha mismatch " + h);
            return "sha256=" + h;
        }

        private static string CanonicalVectors()
        {
            var asset = Resources.Load<TextAsset>(CanonicalVectorsResource);
            if (asset == null) return Fail("resource missing " + CanonicalVectorsResource);
            // The fixture file itself is read with the domain parser (it is plain JSON with integers only).
            if (!CanonicalJson.TryParse(asset.text.TrimStart('﻿'), out var doc, out var docErr)) return Fail("fixture parse " + docErr);
            var problems = new List<string>();
            int valid = 0, hostile = 0, hostileCodeMatch = 0;
            foreach (var c in doc.Get("valid").Items)
            {
                valid++;
                string id = c.Get("id").String;
                if (!CanonicalJson.TryParse(c.Get("input").String, out var v, out var e)) { problems.Add(id + ":parse " + e); continue; }
                if (CanonicalJson.Write(v) != c.Get("canonical").String) problems.Add(id + ":canonical");
                if (CanonicalJson.Sha256Hex(v) != c.Get("sha256").String) problems.Add(id + ":sha256");
            }
            foreach (var c in doc.Get("invalid").Items)
            {
                hostile++;
                string id = c.Get("id").String;
                if (CanonicalJson.TryParse(c.Get("input").String, out _, out var e)) problems.Add(id + ":accepted");
                else if (e == c.Get("error").String) hostileCodeMatch++;
            }
            string summary = "valid=" + valid + " hostile=" + hostile + " hostileErrorCodeMatch=" + hostileCodeMatch;
            return problems.Count == 0 ? summary : Fail(summary + " problems=" + string.Join(",", problems));
        }

        private static string Economy()
        {
            const string me = "acc:personal";
            var s = new EconomyState();
            if (!s.OpenAccount(me, 1_000_000_000).IsOk) return Fail("open account");
            var grant = new EconomyTransaction("cmd:grant", "grant", 0);
            grant.Postings.Add(new Posting(me, 1000, ReasonIds.StarterGrant));
            var g = s.Apply(grant);
            if (!g.IsOk) return Fail("grant " + g.Error);
            var bed = new PriceRule("game.price.bed", 1, PriceUnit.Item, 80, 0, PriceRounding.Up);
            var lines = ShopOperations.Line(bed, ReasonIds.ShopPurchase, 1, out var lineError);
            if (lineError != null) return Fail("line " + lineError);
            var quote = Quote.Create("h", s.Revision, lines).Value;
            var r = ShopOperations.Purchase(s, "cmd:buy", me, "bed", "inst:bed1", quote, quote);
            if (!r.IsOk) return Fail("purchase " + r.Error);
            if (s.Balance(me) != 920) return Fail("balance=" + s.Balance(me));
            if (!s.Reconciles()) return Fail("reconciles=false");
            return "balance=920 ledger=" + s.Ledger.Count + " reconciles=true";
        }

        private sealed class PassCodec : IComponentCodec
        {
            public PassCodec(string typeId) { TypeId = typeId; }
            public string TypeId { get; }
            public int CurrentVersion => 1;
            public DataValue MigrateStep(int fromVersion, DataValue payload) => payload;
            public string Validate(DataValue payload) => null;
        }

        private sealed class GrowthCodec : IComponentCodec
        {
            public string TypeId => "game.gardening.growth";
            public int CurrentVersion => 2;

            public DataValue MigrateStep(int fromVersion, DataValue payload)
            {
                if (fromVersion != 1) return null;
                var water = payload.Get("water");
                if (water == null || water.Kind != DataKind.Integer) return null;
                return payload.Without("water").With("moisturePermille", DataValue.Of(water.Integer * 10));
            }

            public string Validate(DataValue payload)
            {
                var m = payload.Get("moisturePermille");
                return m != null && m.Kind == DataKind.Integer && m.Integer >= 0 && m.Integer <= 1000 ? null : "INVALID_MOISTURE";
            }
        }

        private sealed class TestModule : IGameModule
        {
            public TestModule(ModuleManifest manifest, params IComponentCodec[] codecs)
            {
                Manifest = manifest;
                Codecs = codecs;
            }

            public ModuleManifest Manifest { get; }
            public IReadOnlyList<IComponentCodec> Codecs { get; }
        }

        private static string Registry()
        {
            var placement = new TestModule(
                new ModuleManifest("game.placement", "1.0.0", "^1.0.0",
                    componentTypes: new[] { "game.placement.placement" }, commandTypes: new[] { "game.placement.place" }),
                new PassCodec("game.placement.placement"));
            var gardening = new TestModule(
                new ModuleManifest("game.gardening", "1.0.0", "^1.0.0",
                    requiredModules: new Dictionary<string, string> { { "game.placement", "^1.0.0" } },
                    componentTypes: new[] { "game.gardening.growth" }, commandTypes: new[] { "game.gardening.water_plant" }),
                new GrowthCodec());

            var reg = ModuleRegistryBuilder.Build(new IGameModule[] { gardening, placement }, new ModuleVersion(1, 0, 0), out var diag);
            if (reg == null) return Fail("build failed " + string.Join(",", diag));
            var order = new List<string>();
            foreach (var m in reg.ActivationOrder) order.Add(m.Manifest.ModuleId);
            if (string.Join(">", order) != "game.placement>game.gardening") return Fail("order=" + string.Join(">", order));
            if (reg.CommandOwners["game.gardening.water_plant"] != "game.gardening") return Fail("command owner");

            var migrated = reg.Codecs["game.gardening.growth"].MigrateStep(1,
                DataValue.Object(new[] { new KeyValuePair<string, DataValue>("water", DataValue.Of(42)) }));
            if (migrated == null || CanonicalJson.Write(migrated) != "{\"moisturePermille\":420}") return Fail("migration");

            var cycleA = new TestModule(new ModuleManifest("game.a", "1.0.0", "^1.0.0", requiredModules: new Dictionary<string, string> { { "game.b", "^1.0.0" } }));
            var cycleB = new TestModule(new ModuleManifest("game.b", "1.0.0", "^1.0.0", requiredModules: new Dictionary<string, string> { { "game.a", "^1.0.0" } }));
            if (ModuleRegistryBuilder.Build(new IGameModule[] { cycleA, cycleB }, new ModuleVersion(1, 0, 0), out var cycleDiag) != null)
                return Fail("cycle accepted");
            bool cycleReported = false;
            foreach (var d in cycleDiag) if (d.Code == RegistryError.DependencyCycle) cycleReported = true;
            if (!cycleReported) return Fail("cycle not reported");
            return "order=" + string.Join(">", order) + " migration=ok cycleRejected=true";
        }

        private static DataValue WorldAt(string worldId, ulong rev)
        {
            return DataValue.Object(new[]
            {
                new KeyValuePair<string, DataValue>("worldId", DataValue.Of(worldId)),
                new KeyValuePair<string, DataValue>("modeId", DataValue.Of("progression")),
                new KeyValuePair<string, DataValue>("revision", DataValue.Of(rev.ToString())),
                new KeyValuePair<string, DataValue>("coins", DataValue.Of((1000 + rev).ToString())),
            });
        }

        private sealed class MemoryFiles : IDurableFiles
        {
            private readonly Dictionary<string, byte[]> _durable = new Dictionary<string, byte[]>();
            private readonly Dictionary<string, byte[]> _pending = new Dictionary<string, byte[]>();

            public byte[] Read(string name)
            {
                if (_pending.TryGetValue(name, out var p)) return (byte[])p.Clone();
                return _durable.TryGetValue(name, out var d) ? (byte[])d.Clone() : null;
            }

            public void Write(string name, byte[] bytes) => _pending[name] = (byte[])bytes.Clone();

            public void Flush(string name)
            {
                if (_pending.TryGetValue(name, out var p))
                {
                    _durable[name] = p;
                    _pending.Remove(name);
                }
            }
        }

        private const string WorldId = "00000000-0000-4000-8000-000000000001";

        private static string SaveMemory()
        {
            var fs = new MemoryFiles();
            var store = new SaveStore(fs, WorldId);
            var first = store.Open();
            if (first.Kind != RecoveryKind.RecoveryNone) return Fail("fresh open=" + first.Kind);
            store.Commit(new SaveIdentity(WorldId, "progression", 1), WorldAt(WorldId, 1), "2026-12-03T00:00:00Z", "0.1.0");
            var opened = new SaveStore(fs, WorldId).Open();
            if (opened.Kind != RecoveryKind.Committed) return Fail("reopen=" + opened.Kind);
            if (CanonicalJson.Write(opened.World) != CanonicalJson.Write(WorldAt(WorldId, 1))) return Fail("world mismatch");
            return "committed generation=" + opened.Generation;
        }

        private static string SaveFile()
        {
            string root = Path.Combine(Application.persistentDataPath, "hb-smoke-saves");
            if (Directory.Exists(root)) Directory.Delete(root, true);
            var files = new FileDurableFiles(root);
            var store = new SaveStore(files, WorldId);
            var first = store.Open();
            if (first.Kind != RecoveryKind.RecoveryNone) return Fail("fresh open=" + first.Kind);

            const int commits = 20;
            var ms = new double[commits];
            var sw = new Stopwatch();
            for (int i = 0; i < commits; i++)
            {
                ulong rev = (ulong)(i + 1);
                sw.Restart();
                store.Commit(new SaveIdentity(WorldId, "progression", rev), WorldAt(WorldId, rev), "2026-12-03T00:00:00Z", "0.1.0");
                sw.Stop();
                ms[i] = sw.Elapsed.TotalMilliseconds;
            }

            var opened = new SaveStore(new FileDurableFiles(root), WorldId).Open();
            if (opened.Kind != RecoveryKind.Committed) return Fail("reopen=" + opened.Kind);
            if (CanonicalJson.Write(opened.World) != CanonicalJson.Write(WorldAt(WorldId, commits))) return Fail("world mismatch after reopen");

            var sorted = (double[])ms.Clone();
            Array.Sort(sorted);
            double p50 = Percentile(sorted, 0.50), p95 = Percentile(sorted, 0.95);
            long slotBytes = new FileInfo(Path.Combine(root, SaveStore.SlotFile('A'))).Length;
            return "commits=" + commits + " generation=" + opened.Generation +
                   " p50Ms=" + p50.ToString("F2") + " p95Ms=" + p95.ToString("F2") +
                   " minMs=" + sorted[0].ToString("F2") + " maxMs=" + sorted[commits - 1].ToString("F2") +
                   " slotBytes=" + slotBytes + " path=" + root;
        }

        /// <summary>Nearest-rank percentile on a sorted array.</summary>
        private static double Percentile(double[] sorted, double p)
        {
            int rank = (int)Math.Ceiling(p * sorted.Length);
            return sorted[Math.Max(0, Math.Min(sorted.Length - 1, rank - 1))];
        }

        private void OnGUI()
        {
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(14, Screen.height / 60), wordWrap = true };
            }
            GUILayout.BeginArea(new Rect(20, 40, Screen.width - 40, Screen.height - 60));
            GUILayout.Label(_done ? (_fail == 0 ? "HB SMOKE: ALL PASS" : "HB SMOKE: FAILURES") : "HB SMOKE: running", _style);
            foreach (var l in _lines) GUILayout.Label(l, _style);
            GUILayout.EndArea();
            if (HbLaunchMode.FromMenu) StartMenu.DrawMenuButton();
        }
    }
}
