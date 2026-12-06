using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>IMP-08: world model, stable IDs, codec round-trip and invariants (WM-T01/T07/T10/T11/T12).</summary>
    public class WorldModelTests
    {
        private const string Root = "00000000-0000-4000-8000-000000000001";
        private const string Prop = "00000000-0000-4000-8000-000000000002";
        private const string Terr = "00000000-0000-4000-8000-000000000003";
        private const string Bld = "00000000-0000-4000-8000-000000000004";
        private const string Lvl = "00000000-0000-4000-8000-000000000005";
        private const string OrderScope = "00000000-0000-4000-8000-0000000000a1";
        private const string OrderId = "00000000-0000-4000-8000-0000000000a0";

        // ---- builders -------------------------------------------------------------------------------

        private static string Id(int n) => "00000000-0000-4000-8000-" + n.ToString("x12");

        private static string Property(string id, string owner, string terrain) =>
            "{\"entityId\":\"" + id + "\",\"kind\":\"property\",\"ownerId\":\"" + owner + "\",\"origin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"}," +
            "\"boundaryPolygon\":[{\"xMm\":\"0\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"20000\"}]," +
            "\"terrainId\":\"" + terrain + "\",\"components\":[]}";

        private static string Terrain(string id, string owner) =>
            "{\"entityId\":\"" + id + "\",\"kind\":\"terrain\",\"ownerId\":\"" + owner + "\",\"baseElevationMm\":\"0\",\"components\":[]}";

        private static string Building(string id, string owner) =>
            "{\"entityId\":\"" + id + "\",\"kind\":\"building\",\"ownerId\":\"" + owner + "\",\"localOrigin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"},\"components\":[]}";

        private static string Level(string id, string owner) =>
            "{\"entityId\":\"" + id + "\",\"kind\":\"level\",\"ownerId\":\"" + owner + "\",\"elevationMm\":\"0\",\"heightMm\":\"2700\",\"components\":[]}";

        private static string Node(string id, string owner, long x, long z) =>
            "{\"entityId\":\"" + id + "\",\"kind\":\"wallNode\",\"ownerId\":\"" + owner + "\",\"xMm\":\"" + x + "\",\"zMm\":\"" + z + "\",\"components\":[]}";

        private static string Segment(string id, string owner, string a, string b) =>
            "{\"entityId\":\"" + id + "\",\"kind\":\"wallSegment\",\"ownerId\":\"" + owner + "\",\"startNodeId\":\"" + a + "\",\"endNodeId\":\"" + b + "\"," +
            "\"thicknessMm\":\"200\",\"heightMm\":\"2700\",\"definitionRef\":{\"id\":\"core.wall.basic\",\"version\":1},\"components\":[]}";

        private static string Obj(string id, string owner, string level = null, string host = null) =>
            "{\"entityId\":\"" + id + "\",\"kind\":\"object\",\"ownerId\":\"" + owner + "\",\"definitionRef\":{\"id\":\"core.decor.vase\",\"version\":1}," +
            (level == null ? "" : "\"levelId\":\"" + level + "\",") +
            "\"position\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"},\"rotation\":[0,0,0,1],\"scale\":1," +
            (host == null ? "" : "\"attachment\":{\"providerEntityId\":\"" + host + "\",\"semanticSurfaceKey\":\"top\",\"localAnchor\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"}},") +
            "\"components\":[]}";

        private static string SceneJson(string scope, IEnumerable<string> entities, string inventory = "[]") =>
            "{\"worldId\":\"" + scope + "\",\"entities\":[" + string.Join(",", entities) + "],\"inventory\":" + inventory + ",\"wallets\":[],\"moduleStates\":[]}";

        private static string World(IEnumerable<string> entities, string orders = "[]", string inventory = "[]", string revision = "0",
            string floor = "0", string extraRoot = "") =>
            "{\"worldId\":\"" + Root + "\",\"schemaVersion\":1,\"revision\":\"" + revision + "\",\"modeId\":\"creative\",\"catalogLock\":[]," +
            "\"scene\":" + SceneJson(Root, entities, inventory) + ",\"orders\":" + orders + ",\"questStates\":[],\"rewardClaims\":[]," +
            "\"dedupFloorRevision\":\"" + floor + "\",\"appliedCommands\":[],\"ledger\":[],\"undoHistory\":[],\"redoHistory\":[]," +
            "\"moduleManifest\":[],\"unlocks\":[]" + extraRoot + "}";

        private static List<string> Base() => new List<string>
        {
            Property(Prop, Root, Terr), Terrain(Terr, Prop), Building(Bld, Prop), Level(Lvl, Bld),
        };

        /// <summary>Rectangle 4000 x 3000 on the base level: nodes 10..13, segments 20..23.</summary>
        private static List<string> House()
        {
            var e = Base();
            e.Add(Node(Id(10), Lvl, 0, 0));
            e.Add(Node(Id(11), Lvl, 4000, 0));
            e.Add(Node(Id(12), Lvl, 4000, 3000));
            e.Add(Node(Id(13), Lvl, 0, 3000));
            e.Add(Segment(Id(20), Lvl, Id(10), Id(11)));
            e.Add(Segment(Id(21), Lvl, Id(11), Id(12)));
            e.Add(Segment(Id(22), Lvl, Id(12), Id(13)));
            e.Add(Segment(Id(23), Lvl, Id(13), Id(10)));
            return e;
        }

        private static ProjectState Load(string json)
        {
            // Rotation/scale in object entities are JSON numbers; the canonical profile rejects fractions, so tests use integers.
            var r = ProjectStateCodec.Parse(json);
            Assert.True(r.IsOk, r.Error?.ToString());
            return r.Value;
        }

        private static List<string> Codes(ProjectState s) => WorldInvariants.Check(s).Select(v => v.Code).ToList();

        // ---- WM-T01 round-trip -----------------------------------------------------------------------

        [Fact]
        public void WM_T01_DocsEmptyWorldFixtureDecodesCleanAndRoundTripsByteIdentical()
        {
            string text = Fixtures.Text("Fixtures", "docs", "schema", "world-empty.valid.json");
            var state = Load(text);
            Assert.Empty(WorldInvariants.Check(state));
            Assert.True(CanonicalJson.TryParse(text, out var original, out _));
            Assert.Equal(CanonicalJson.Write(original), state.ToCanonicalJson());
            Assert.Equal(2, state.Scene.Entities.Count);
            Assert.Equal(0UL, state.Revision);
        }

        [Fact]
        public void WM_T01_NestedDecorAndUnknownMembersSurviveRoundTrip()
        {
            var e = House();
            e.Add(Obj(Id(30), Prop, Lvl));                          // table on the level
            e.Add(Obj(Id(31), Prop, Lvl, host: Id(30)));            // vase on the table
            e.Add(Obj(Id(32), Prop, Lvl, host: Id(31)));            // flower in the vase
            e[0] = e[0].Insert(1, "\"futureField\":{\"x\":[1,2,3]},"); // unknown entity member
            string json = World(e, extraRoot: ",\"zz_future\":\"kept\"");
            var state = Load(json);

            Assert.Empty(WorldInvariants.Check(state));
            var again = Load(state.ToCanonicalJson());
            Assert.Equal(state.ToCanonicalJson(), again.ToCanonicalJson());
            Assert.Equal("kept", again.Data.Get("zz_future").String);
            Assert.NotNull(again.Scene.Entities[0].Data.Get("futureField"));
            Assert.Equal(Id(31), again.Scene.Entities.Single(x => x.Id.ToString() == Id(32)).Reference(ReferenceRoles.AttachmentHost).ToString());
        }

        [Fact]
        public void WithSceneEntitiesWritesTheSameBytesWhateverTheInputOrder()
        {
            var state = Load(World(House()));
            var entities = state.Scene.Entities.Select(x => x.Data).ToList();
            var forward = state.WithSceneEntities(entities);
            entities.Reverse();
            var backward = state.WithSceneEntities(entities);
            Assert.Equal(forward.ToCanonicalJson(), backward.ToCanonicalJson());
            Assert.Equal(forward.Scene.Entities.Select(x => x.Id).OrderBy(x => x).ToList(), forward.Scene.Entities.Select(x => x.Id).ToList());
        }

        // ---- decode fails closed ---------------------------------------------------------------------

        [Theory]
        [InlineData("\"revision\":\"0\"", "\"revision\":\"007\"", "WORLD_INVALID_NUMBER", "revision")]
        [InlineData("\"revision\":\"0\"", "\"revision\":\"18446744073709551616\"", "WORLD_INVALID_NUMBER", "revision")]
        [InlineData("\"dedupFloorRevision\":\"0\"", "\"dedupFloorRevision\":\"-1\"", "WORLD_INVALID_NUMBER", "dedupFloorRevision")]
        [InlineData("\"xMm\":\"4000\"", "\"xMm\":\"-0\"", "WORLD_INVALID_NUMBER", "scene.entities[5].xMm")]
        [InlineData("\"schemaVersion\":1", "\"schemaVersion\":2", "UNSUPPORTED_FUTURE_VERSION", "schemaVersion")]
        [InlineData("\"worldId\":\"" + Root + "\",\"schemaVersion\"", "\"worldId\":\"00000000-0000-4000-8000-00000000000A\",\"schemaVersion\"", "WORLD_INVALID_ID", "worldId")]
        public void DecodeRejectsNonCanonicalOrUnsupportedInput(string from, string to, string code, string path)
        {
            string json = World(House());
            Assert.Contains(from, json);
            int at = json.IndexOf(from, StringComparison.Ordinal);
            json = json.Substring(0, at) + to + json.Substring(at + from.Length);
            var r = ProjectStateCodec.Parse(json);
            Assert.False(r.IsOk);
            Assert.Equal(code, r.Error.Code);
            Assert.Equal(path, r.Error.Path);
        }

        [Fact]
        public void DecodeReportsMissingOwnerWithPath()
        {
            var e = Base();
            e[3] = e[3].Replace("\"ownerId\":\"" + Bld + "\",", "");
            var r = ProjectStateCodec.Parse(World(e));
            Assert.False(r.IsOk);
            Assert.Equal(WorldDecodeError.Malformed, r.Error.Code);
            Assert.Equal("scene.entities[3].ownerId", r.Error.Path);
        }

        [Fact]
        public void FractionalRotationIsRejectedByTheCanonicalProfile()
        {
            // Open contract conflict: world-entity.v1 allows fractional rotation/scale, hb-canonical-1 is integers only.
            var e = Base();
            e.Add(Obj(Id(30), Prop, Lvl).Replace("\"rotation\":[0,0,0,1]", "\"rotation\":[0,0,0.7071,0.7071]"));
            var r = ProjectStateCodec.Parse(World(e));
            Assert.False(r.IsOk);
            Assert.Equal("NON_INTEGER_NUMBER", r.Error.Code);
        }

        // ---- WM-T07 broken references and cycles -----------------------------------------------------

        [Fact]
        public void WM_T07_DocsDanglingOwnerFixtureIsReported()
        {
            var state = Load(Fixtures.Text("Fixtures", "docs", "schema", "world-dangling-owner.domain-invalid.json"));
            var v = Assert.Single(WorldInvariants.Check(state));
            Assert.Equal(WorldViolationCode.DanglingOwner, v.Code);
            Assert.Equal(Terr, v.EntityId.ToString());
        }

        [Fact]
        public void WM_T07_DanglingWallNodeReference()
        {
            var e = House();
            e.Add(Segment(Id(24), Lvl, Id(13), Id(99)));
            var v = Assert.Single(WorldInvariants.Check(Load(World(e))));
            Assert.Equal((WorldViolationCode.DanglingReference, Id(24), ReferenceRoles.EndNode), (v.Code, v.EntityId.ToString(), v.Detail));
        }

        [Fact]
        public void WM_T07_OwnershipCycleReportsEveryMember()
        {
            var e = Base();
            e.Add(Level(Id(40), Id(41)));
            e.Add(Building(Id(41), Id(40))); // building owned by a level that it owns
            var v = WorldInvariants.Check(Load(World(e)));
            Assert.Equal(new[] { Id(40), Id(41) }, v.Where(x => x.Code == WorldViolationCode.OwnershipCycle).Select(x => x.EntityId.ToString()));
            Assert.Contains(v, x => x.Code == WorldViolationCode.OwnerKindMismatch && x.EntityId.ToString() == Id(41));
        }

        [Fact]
        public void WM_T07_AttachmentCycle()
        {
            var e = Base();
            e.Add(Obj(Id(30), Prop, Lvl, host: Id(31)));
            e.Add(Obj(Id(31), Prop, Lvl, host: Id(30)));
            Assert.Equal(new[] { WorldViolationCode.AttachmentCycle, WorldViolationCode.AttachmentCycle }, Codes(Load(World(e))));
        }

        [Fact]
        public void WM_T07_KindMismatches()
        {
            var e = House();
            e.Add(Segment(Id(24), Lvl, Id(10), Id(20)));   // end "node" is a segment
            e.Add(Node(Id(14), Bld, 100, 100));             // node owned by a building
            e.Add(Segment(Id(25), Lvl, Id(10), Id(10)));    // degenerate
            var codes = Codes(Load(World(e)));
            Assert.Contains(WorldViolationCode.ReferenceKindMismatch, codes);
            Assert.Contains(WorldViolationCode.OwnerKindMismatch, codes);
            Assert.Contains(WorldViolationCode.DegenerateWallSegment, codes);
        }

        [Fact]
        public void SegmentUsingNodesOfAnotherLevelIsRejected()
        {
            var e = House();
            e.Add(Level(Id(50), Bld));
            e.Add(Segment(Id(51), Id(50), Id(10), Id(11)));
            var v = WorldInvariants.Check(Load(World(e)));
            Assert.Equal(2, v.Count(x => x.Code == WorldViolationCode.WallNodeLevelMismatch && x.EntityId.ToString() == Id(51)));
        }

        [Fact]
        public void DedupFloorAboveRevisionIsInvalid()
        {
            Assert.Equal(new[] { WorldViolationCode.DedupFloorAboveRevision }, Codes(Load(World(Base(), revision: "5", floor: "6"))));
        }

        // ---- WM-T12 scenes and duplicate IDs ---------------------------------------------------------

        private static string Order(string orderId, string scope, IEnumerable<string> entities) =>
            "[{\"orderId\":\"" + orderId + "\",\"templateRef\":{\"id\":\"core.order.kitchen\",\"version\":1},\"status\":\"active\"," +
            "\"scene\":" + SceneJson(scope, entities) + ",\"orderRevision\":\"0\"}]";

        [Fact]
        public void WM_T12_CrossSceneAttachmentIsRejected()
        {
            var home = Base();
            home.Add(Obj(Id(30), Prop, Lvl));
            var order = new List<string>
            {
                Property(Id(60), OrderScope, Id(61)), Terrain(Id(61), Id(60)),
                Obj(Id(62), Id(60), host: Id(30)), // attached to an object in the personal scene
            };
            var v = Assert.Single(WorldInvariants.Check(Load(World(home, Order(OrderId, OrderScope, order)))));
            Assert.Equal((WorldViolationCode.CrossSceneReference, OrderScope, Id(62)), (v.Code, v.ScopeId.ToString(), v.EntityId.ToString()));
        }

        [Fact]
        public void WM_T12_DuplicateIdsAcrossScenesInventoryAndScopes()
        {
            var order = new List<string> { Property(Id(60), OrderScope, Id(61)), Terrain(Id(61), Id(60)), Building(Bld, Id(60)) };
            string inventory = "[{\"kind\":\"stack\",\"entryId\":\"" + Lvl + "\",\"definitionRef\":{\"id\":\"core.decor.vase\",\"version\":1}," +
                               "\"quantity\":\"2\",\"state\":{},\"unitAcquisitionCost\":\"10\"}]";
            var dupes = WorldInvariants.Check(Load(World(Base(), Order(OrderId, OrderScope, order), inventory)))
                .Where(x => x.Code == WorldViolationCode.DuplicateId).Select(x => x.EntityId.ToString()).ToList();
            // Sorted by scope first: the inventory clash is in the personal scene, the entity clash in the order scene.
            Assert.Equal(new[] { Lvl, Bld }, dupes);

            // An order scene may not reuse the root scope ID.
            var sameScope = WorldInvariants.Check(Load(World(Base(), Order(OrderId, Root, new string[0]))));
            Assert.Contains(sameScope, x => x.Code == WorldViolationCode.DuplicateId && x.EntityId.ToString() == Root);
        }

        [Fact]
        public void SceneScopeMustEqualRootWorldId()
        {
            string json = World(Base()).Replace("\"scene\":{\"worldId\":\"" + Root, "\"scene\":{\"worldId\":\"" + Id(77));
            var codes = Codes(Load(json));
            Assert.Contains(WorldViolationCode.SceneScopeMismatch, codes);
        }

        [Fact]
        public void DiagnosticsDoNotDependOnStoredOrder()
        {
            var e = House();
            e.Add(Segment(Id(24), Lvl, Id(13), Id(99)));
            e.Add(Obj(Id(30), Prop, Lvl, host: Id(31)));
            e.Add(Obj(Id(31), Prop, Lvl, host: Id(30)));
            var a = WorldInvariants.Check(Load(World(e))).Select(x => x.ToString());
            e.Reverse();
            var b = WorldInvariants.Check(Load(World(e))).Select(x => x.ToString());
            Assert.Equal(a, b);
        }

        // ---- WM-T10 derived index --------------------------------------------------------------------

        [Fact]
        public void WM_T10_IndexIsDerivedAndDoesNotChangeTheSnapshot()
        {
            var state = Load(World(House()));
            string before = state.ToCanonicalJson();
            var index1 = new WorldIndex(state.Scene);
            var index2 = new WorldIndex(state.Scene);
            Assert.Equal(before, state.ToCanonicalJson());
            Assert.Equal(8, index1.ChildrenOf(EntityId.Parse(Lvl)).Count);
            Assert.Equal(index1.ChildrenOf(EntityId.Parse(Lvl)).Select(x => x.Id), index2.ChildrenOf(EntityId.Parse(Lvl)).Select(x => x.Id));
            Assert.Equal(Enumerable.Range(20, 4).Select(Id), index1.ChildrenOf(EntityId.Parse(Lvl), EntityKinds.WallSegment).Select(x => x.Id.ToString()));
        }

        // ---- rooms from the stored wall graph (WM-05 derived) ----------------------------------------

        [Fact]
        public void RoomsAreDerivedFromStoredWallsIndependentOfEntityOrder()
        {
            var e = House();
            var a = LevelTopology.Build(new WorldIndex(Load(World(e)).Scene), EntityId.Parse(Lvl), GeometryProfile.Default);
            e.Reverse();
            var b = LevelTopology.Build(new WorldIndex(Load(World(e)).Scene), EntityId.Parse(Lvl), GeometryProfile.Default);
            Assert.True(a.IsOk && b.IsOk);
            var room = Assert.Single(a.Value.Rooms);
            Assert.Equal(12_000_000L, room.NetAreaMm2);
            Assert.Equal(a.Value.Rooms.Select(r => string.Join(";", r.Boundary)), b.Value.Rooms.Select(r => string.Join(";", r.Boundary)));
        }

        [Fact]
        public void FractionalCrossingInStoredWallsIsReportedNotGuessed()
        {
            var e = House();
            e.Add(Node(Id(14), Lvl, 1, 1));
            e.Add(Node(Id(15), Lvl, 4000, 2999));
            e.Add(Node(Id(16), Lvl, 0, 2999));
            e.Add(Node(Id(17), Lvl, 3999, 1));
            e.Add(Segment(Id(24), Lvl, Id(14), Id(15)));
            e.Add(Segment(Id(25), Lvl, Id(16), Id(17)));
            var r = LevelTopology.Build(new WorldIndex(Load(World(e)).Scene), EntityId.Parse(Lvl), GeometryProfile.Default);
            Assert.False(r.IsOk);
            Assert.Equal(GeometryError.FractionalIntersection, r.Error);
        }

        // ---- WM-T11 deterministic IDs ----------------------------------------------------------------

        [Fact]
        public void WM_T11_DeterministicIdsMatchPythonReferenceVectors()
        {
            using var doc = JsonDocument.Parse(Fixtures.Text("Fixtures", "game", "entity-ids.v1.json"));
            Assert.Equal(DeterministicIds.Namespace.ToString(), doc.RootElement.GetProperty("namespace").GetString());
            int n = 0;
            foreach (var v in doc.RootElement.GetProperty("vectors").EnumerateArray())
            {
                var id = DeterministicIds.Derive(EntityId.Parse(v.GetProperty("commandId").GetString()), v.GetProperty("allocationKey").GetString());
                Assert.Equal(v.GetProperty("entityId").GetString(), id.ToString());
                n++;
            }
            Assert.Equal(9, n);
        }

        [Fact]
        public void WM_T11_SameCommandAndKeyGiveSameIdDifferentKeysDiffer()
        {
            var cmd = EntityId.Parse(Id(1));
            var ids = Enumerable.Range(0, 1000).Select(i => DeterministicIds.Derive(cmd, "wall/" + i)).ToList();
            Assert.Equal(ids, Enumerable.Range(0, 1000).Select(i => DeterministicIds.Derive(cmd, "wall/" + i)));
            Assert.Equal(1000, ids.Distinct().Count());
            Assert.All(ids, id => Assert.True(EntityId.TryParse(id.ToString(), out _)));
            Assert.All(ids, id => Assert.Equal('5', id.ToString()[14]));
            Assert.NotEqual(DeterministicIds.Derive(cmd, "wall/0"), DeterministicIds.Derive(EntityId.Parse(Id(2)), "wall/0"));
        }

        [Fact]
        public void WM_T11_InvalidAllocationKeysAreRejected()
        {
            Assert.Throws<ArgumentException>(() => DeterministicIds.Derive(EntityId.Parse(Id(1)), ""));
            Assert.Throws<ArgumentException>(() => DeterministicIds.Derive(EntityId.Parse(Id(1)), "a" + (char)0xD800));
            Assert.Throws<ArgumentException>(() => DeterministicIds.Derive(EntityId.Parse(Id(1)), new string('k', 257)));
        }

        // ---- primitives ------------------------------------------------------------------------------

        [Theory]
        [InlineData("00000000-0000-4000-8000-000000000001", true)]
        [InlineData("00000000-0000-4000-8000-00000000000A", false)]
        [InlineData("00000000000040008000000000000001", false)]
        [InlineData("{00000000-0000-4000-8000-000000000001}", false)]
        [InlineData("00000000-0000-4000-8000-00000000000g", false)]
        public void EntityIdAcceptsOnlyCanonicalLowercaseUuid(string text, bool ok)
        {
            Assert.Equal(ok, EntityId.TryParse(text, out var id));
            if (ok) Assert.Equal(text, EntityId.FromBytes(id.ToBytes()).ToString());
        }

        [Theory]
        [InlineData("0", true, 0L)]
        [InlineData("-9223372036854775808", true, long.MinValue)]
        [InlineData("9223372036854775807", true, long.MaxValue)]
        [InlineData("9223372036854775808", false, 0L)]
        [InlineData("-9223372036854775809", false, 0L)]
        [InlineData("-0", false, 0L)]
        [InlineData("+1", false, 0L)]
        [InlineData("01", false, 0L)]
        [InlineData(" 1", false, 0L)]
        [InlineData("", false, 0L)]
        public void Int64DecimalTextIsStrict(string text, bool ok, long expected)
        {
            Assert.Equal(ok, DecimalText.TryParseInt64(text, out var v));
            if (ok) Assert.Equal(expected, v);
        }

        [Fact]
        public void UInt64DecimalTextCoversFullRange()
        {
            Assert.True(DecimalText.TryParseUInt64("18446744073709551615", out var max));
            Assert.Equal(ulong.MaxValue, max);
            Assert.False(DecimalText.TryParseUInt64("18446744073709551616", out _));
            Assert.False(DecimalText.TryParseUInt64("-1", out _));
        }

        [Fact]
        public void LargeWorldChecksLinearlyAndCleanly()
        {
            // 2000 nodes + 2000 segments + 4000 attached decor objects in chains of 4: no recursion, no false positives.
            var e = Base();
            for (int i = 0; i < 2000; i++) e.Add(Node(Id(1000 + i), Lvl, i * 1000L, 0));
            for (int i = 0; i < 1999; i++) e.Add(Segment(Id(5000 + i), Lvl, Id(1000 + i), Id(1001 + i)));
            for (int i = 0; i < 4000; i++) e.Add(Obj(Id(10000 + i), Prop, Lvl, host: i % 4 == 0 ? null : Id(10000 + i - 1)));
            var state = Load(World(e));
            Assert.Empty(WorldInvariants.Check(state));
        }
    }
}
