using System.Collections.Generic;
using System.Linq;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;
using HouseBuilder.Modules.Construction.Domain;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>IMP-15: T/X junctions are stored in the wall graph; rooms follow (GEO-T03/T04/T05/T09/T13).</summary>
    public class WallJunctionTests
    {
        private const string Root = "00000000-0000-4000-8000-000000000001";
        private const string Prop = "00000000-0000-4000-8000-000000000002";
        private const string Terr = "00000000-0000-4000-8000-000000000003";
        private const string Bld = "00000000-0000-4000-8000-000000000004";
        private const string Lvl = "00000000-0000-4000-8000-000000000005";
        private const string Host = "00000000-0000-4000-8000-000000000040";
        private const string HostStart = "00000000-0000-4000-8000-000000000041";
        private const string HostEnd = "00000000-0000-4000-8000-000000000042";
        private const string OpeningId = "00000000-0000-4000-8000-000000000050";
        private static readonly EntityId Actor = EntityId.Parse("00000000-0000-4000-8000-000000000072");

        private sealed class MemoryStore : IProjectCommitStore
        {
            public StoreOutcome Commit(ProjectState proposed, ulong expectedRevision) => StoreOutcome.Durable;
        }

        private static DataValue Parse(string json)
        {
            Assert.True(CanonicalJson.TryParse(json, out var v, out var e), e);
            return v;
        }

        private static ProjectState World(string extra = "")
        {
            string json =
                "{\"worldId\":\"" + Root + "\",\"schemaVersion\":1,\"revision\":\"0\",\"modeId\":\"creative\",\"catalogLock\":[]," +
                "\"scene\":{\"worldId\":\"" + Root + "\",\"entities\":[" +
                "{\"entityId\":\"" + Prop + "\",\"kind\":\"property\",\"ownerId\":\"" + Root + "\",\"origin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"}," +
                "\"boundaryPolygon\":[{\"xMm\":\"0\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"20000\"},{\"xMm\":\"0\",\"zMm\":\"20000\"}]," +
                "\"terrainId\":\"" + Terr + "\",\"components\":[]}," +
                "{\"entityId\":\"" + Terr + "\",\"kind\":\"terrain\",\"ownerId\":\"" + Prop + "\",\"baseElevationMm\":\"0\",\"components\":[]}," +
                "{\"entityId\":\"" + Bld + "\",\"kind\":\"building\",\"ownerId\":\"" + Prop + "\",\"localOrigin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"},\"components\":[]}," +
                "{\"entityId\":\"" + Lvl + "\",\"kind\":\"level\",\"ownerId\":\"" + Bld + "\",\"elevationMm\":\"0\",\"heightMm\":\"2700\",\"components\":[]}" +
                TestWorlds.Foundation(Bld) + extra +
                "],\"inventory\":[],\"wallets\":[],\"moduleStates\":[]}," +
                "\"orders\":[],\"questStates\":[],\"rewardClaims\":[],\"dedupFloorRevision\":\"0\",\"appliedCommands\":[],\"ledger\":[]," +
                "\"undoHistory\":[],\"redoHistory\":[],\"moduleManifest\":[],\"unlocks\":[]}";
            var r = ProjectStateCodec.Parse(json);
            Assert.True(r.IsOk, r.Error?.ToString());
            return r.Value;
        }

        /// <summary>A stored host wall from (x1,z1) to (x2,z2), optionally with one opening and one dependent extension.</summary>
        private static string HostWall(long x1, long z1, long x2, long z2, long? openingOffset = null, bool dependent = false, bool attached = false)
        {
            string s =
                ",{\"entityId\":\"" + HostStart + "\",\"kind\":\"wallNode\",\"ownerId\":\"" + Lvl + "\",\"xMm\":\"" + x1 + "\",\"zMm\":\"" + z1 + "\",\"components\":[]}" +
                ",{\"entityId\":\"" + HostEnd + "\",\"kind\":\"wallNode\",\"ownerId\":\"" + Lvl + "\",\"xMm\":\"" + x2 + "\",\"zMm\":\"" + z2 + "\",\"components\":[]}" +
                ",{\"entityId\":\"" + Host + "\",\"kind\":\"wallSegment\",\"ownerId\":\"" + Lvl + "\",\"startNodeId\":\"" + HostStart + "\",\"endNodeId\":\"" + HostEnd + "\"," +
                "\"thicknessMm\":\"250\",\"heightMm\":\"2800\",\"definitionRef\":{\"id\":\"game.base.wall.brick\",\"version\":2},\"components\":[]}";
            if (openingOffset != null)
                s += ",{\"entityId\":\"" + OpeningId + "\",\"kind\":\"opening\",\"ownerId\":\"" + Host + "\",\"offsetMm\":\"" + openingOffset + "\",\"widthMm\":\"900\"," +
                     "\"sillMm\":\"0\",\"heightMm\":\"2100\",\"definitionRef\":{\"id\":\"game.base.door\",\"version\":1},\"components\":[]}";
            if (dependent)
                s += ",{\"entityId\":\"00000000-0000-4000-8000-000000000051\",\"kind\":\"extension\",\"ownerId\":\"" + Host + "\",\"typeId\":\"game.decor.sticker\"," +
                     "\"schemaVersion\":1,\"payload\":{},\"components\":[]}";
            if (attached)
                s += ",{\"entityId\":\"00000000-0000-4000-8000-000000000052\",\"kind\":\"object\",\"ownerId\":\"" + Prop + "\"," +
                     "\"definitionRef\":{\"id\":\"game.base.shelf\",\"version\":1},\"attachment\":{\"providerEntityId\":\"" + Host + "\"},\"components\":[]}";
            return s;
        }

        private static CommandCoordinator Coordinator(ProjectState world = null)
        {
            var comp = ModuleComposition.Build(new IGameModule[] { new ConstructionGameModule() }, new ModuleVersion(1, 0, 0), out var d);
            Assert.True(comp != null, string.Join(",", d));
            return comp.CreateCoordinator(world ?? World(), new MemoryStore());
        }

        private static int _next = 0xa00;

        private static CommandEnvelope Wall(CommandCoordinator c, long x1, long z1, long x2, long z2) =>
            CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-" + (_next++).ToString("x12")), Actor, ConstructionModule.BuildWall,
                c.Current.Revision, c.Current.Revision, Parse(
                    "{\"levelId\":\"" + Lvl + "\",\"start\":{\"xMm\":\"" + x1 + "\",\"zMm\":\"" + z1 + "\"},\"end\":{\"xMm\":\"" + x2 + "\",\"zMm\":\"" + z2 + "\"}," +
                    "\"definitionRef\":{\"id\":\"game.base.wall.basic\",\"version\":1},\"thicknessMm\":\"200\",\"heightMm\":\"2700\"}"));

        private static void Ok(CommandCoordinator c, CommandEnvelope cmd)
        {
            var preview = c.Preview(cmd);
            Assert.True(preview.Errors.Count == 0, string.Join(",", preview.Errors.Select(e => e.Code + ":" + e.Detail)));
            Assert.Equal(CommitStatus.Committed, c.Commit(cmd, preview.Token).Status);
            Assert.Empty(WorldInvariants.Check(c.Current));
        }

        private static Diagnostic Rejected(CommandCoordinator c, CommandEnvelope cmd)
        {
            string before = c.Current.ToCanonicalJson();
            var preview = c.Preview(cmd);
            Assert.Equal(CommitStatus.Rejected, c.Commit(cmd, preview.Token).Status);
            Assert.Equal(before, c.Current.ToCanonicalJson());
            return preview.Errors.Single();
        }

        private static WorldIndex Index(CommandCoordinator c) => new WorldIndex(c.Current.Scene);

        private static Point2 At(WorldIndex index, EntityId node)
        {
            Assert.True(index.TryGet(node, out var n));
            return new Point2(n.XMm, n.ZMm);
        }

        /// <summary>Every stored segment as "x1,z1-x2,z2" in its stored direction, sorted.</summary>
        private static List<string> Segments(CommandCoordinator c)
        {
            var index = Index(c);
            return c.Current.Scene.Entities.Where(e => e.Kind == EntityKinds.WallSegment)
                .Select(e => At(index, e.Reference(ReferenceRoles.StartNode)) + "-" + At(index, e.Reference(ReferenceRoles.EndNode)))
                .OrderBy(s => s, System.StringComparer.Ordinal).ToList();
        }

        private static List<string> Undirected(CommandCoordinator c)
        {
            var index = Index(c);
            return c.Current.Scene.Entities.Where(e => e.Kind == EntityKinds.WallSegment)
                .Select(e =>
                {
                    var a = At(index, e.Reference(ReferenceRoles.StartNode));
                    var b = At(index, e.Reference(ReferenceRoles.EndNode));
                    return a.CompareTo(b) < 0 ? a + "-" + b : b + "-" + a;
                })
                .OrderBy(s => s, System.StringComparer.Ordinal).ToList();
        }

        private static string P(long x, long z) => new Point2(x, z).ToString();

        [Fact]
        public void GEO_T03_TJunctionSplitsTheHostKeepingItsIdOnTheStartPart()
        {
            var c = Coordinator(World(HostWall(0, 0, 6000, 0)));
            var cmd = Wall(c, 3000, 0, 3000, 4000);
            Ok(c, cmd);

            Assert.Equal(new[] { P(0, 0) + "-" + P(3000, 0), P(3000, 0) + "-" + P(3000, 4000), P(3000, 0) + "-" + P(6000, 0) }.OrderBy(s => s, System.StringComparer.Ordinal),
                Segments(c));
            var index = Index(c);
            Assert.True(index.TryGet(EntityId.Parse(Host), out var host));
            Assert.Equal(P(0, 0), At(index, host.Reference(ReferenceRoles.StartNode)).ToString());
            Assert.Equal(P(3000, 0), At(index, host.Reference(ReferenceRoles.EndNode)).ToString());

            // The other part has a command-derived ID and copies the host's parameters and direction.
            var ctx = new PlanningContext(cmd.CommandId);
            Assert.True(index.TryGet(ctx.NewId("split/" + Host + "/1"), out var rest));
            Assert.Equal("250", rest.Data.Get("thicknessMm").String);
            Assert.Equal("2800", rest.Data.Get("heightMm").String);
            Assert.Equal("2", CanonicalJson.Write(rest.Data.Get("definitionRef").Get("version")));
            Assert.Equal(P(6000, 0), At(index, rest.Reference(ReferenceRoles.EndNode)).ToString());
            // The junction node is the new wall's start node, shared by three segments.
            Assert.Equal(ctx.NewId("node/start"), rest.Reference(ReferenceRoles.StartNode));
        }

        [Fact]
        public void GEO_T04_CrossingMakesFourEdgesAndAJunctionNode()
        {
            var c = Coordinator(World(HostWall(0, 2000, 6000, 2000)));
            var cmd = Wall(c, 3000, 0, 3000, 4000);
            Ok(c, cmd);
            Assert.Equal(4, Segments(c).Count);
            var junction = new PlanningContext(cmd.CommandId).NewId("node/3000,2000");
            Assert.Equal(P(3000, 2000), At(Index(c), junction).ToString());
            Assert.Equal(4, c.Current.Scene.Entities.Count(e => e.Kind == EntityKinds.WallSegment &&
                (e.Reference(ReferenceRoles.StartNode) == junction || e.Reference(ReferenceRoles.EndNode) == junction)));
            // Both parts of the new wall run from its start.
            var index = Index(c);
            Assert.True(index.TryGet(new PlanningContext(cmd.CommandId).NewId("segment/1"), out var second));
            Assert.Equal(P(3000, 2000), At(index, second.Reference(ReferenceRoles.StartNode)).ToString());
        }

        [Fact]
        public void NewWallIsSplitAtAnExistingEndpointOnIt()
        {
            var c = Coordinator(World(HostWall(3000, 0, 3000, 4000)));
            Ok(c, Wall(c, 0, 0, 6000, 0));
            Assert.Equal(3, Segments(c).Count);
            var index = Index(c);
            Assert.True(index.TryGet(EntityId.Parse(Host), out var host));
            Assert.Equal(EntityId.Parse(HostStart), host.Reference(ReferenceRoles.StartNode)); // host untouched, node reused
            Assert.Equal(4, c.Current.Scene.Entities.Count(e => e.Kind == EntityKinds.WallNode));
        }

        [Fact]
        public void GEO_T05_DuplicatesAreNoOpsAndOverlapsAreRejected()
        {
            var c = Coordinator(World(HostWall(0, 0, 6000, 0)));
            string before = c.Current.ToCanonicalJson();
            foreach (var cmd in new[] { Wall(c, 0, 0, 6000, 0), Wall(c, 6000, 0, 0, 0) })
            {
                var preview = c.Preview(cmd);
                Assert.Empty(preview.Errors);
                c.Commit(cmd, preview.Token);
                Assert.Equal(Segments(c), new[] { P(0, 0) + "-" + P(6000, 0) });
            }
            Assert.Equal(GeometryError.CollinearOverlap, Rejected(c, Wall(c, 3000, 0, 9000, 0)).Code);
            Assert.Equal(GeometryError.FractionalIntersection, Rejected(c, Wall(c, 1, -1, 2, 2)).Code);
            Assert.Equal(GeometryError.SegmentTooShort, Rejected(c, Wall(c, 100, 0, 100, 3000)).Code);
        }

        [Fact]
        public void GEO_T09_OpeningAfterTheJunctionMovesToTheNewPart()
        {
            var c = Coordinator(World(HostWall(0, 0, 6000, 0, openingOffset: 4000)));
            var cmd = Wall(c, 3000, 0, 3000, 4000);
            Ok(c, cmd);
            Assert.True(Index(c).TryGet(EntityId.Parse(OpeningId), out var opening));
            Assert.Equal(new PlanningContext(cmd.CommandId).NewId("split/" + Host + "/1"), opening.OwnerId);
            Assert.Equal("1000", opening.Data.Get("offsetMm").String);
        }

        [Fact]
        public void OpeningBeforeTheJunctionStaysOnTheHost()
        {
            var c = Coordinator(World(HostWall(0, 0, 6000, 0, openingOffset: 2100)));
            Ok(c, Wall(c, 3000, 0, 3000, 4000)); // opening ends exactly at the junction
            Assert.True(Index(c).TryGet(EntityId.Parse(OpeningId), out var opening));
            Assert.Equal(EntityId.Parse(Host), opening.OwnerId);
            Assert.Equal("2100", opening.Data.Get("offsetMm").String);
        }

        [Fact]
        public void GEO_T09_JunctionInsideAnOpeningIsRejected()
        {
            var c = Coordinator(World(HostWall(0, 0, 6000, 0, openingOffset: 500)));
            var e = Rejected(c, Wall(c, 1000, 0, 1000, 4000));
            Assert.Equal(GeometryError.OpeningConflict, e.Code);
            Assert.Contains(EntityId.Parse(OpeningId), e.EntityIds);
        }

        [Fact]
        public void DiagonalHostWithAnOpeningNeedsAWholeMillimetreSplit()
        {
            // (0,0)-(4000,1000): the junction (2000,500) is sqrt(4250000) mm from the start, not a whole number.
            var c = Coordinator(World(HostWall(0, 0, 4000, 1000, openingOffset: 100)));
            Assert.Equal(GeometryError.NonIntegralDerivedLength, Rejected(c, Wall(c, 2000, 500, 2000, 3000)).Code);
            // Without an opening the same split is fine.
            var free = Coordinator(World(HostWall(0, 0, 4000, 1000)));
            Ok(free, Wall(free, 2000, 500, 2000, 3000));
            // 3-4-5 host: the junction (1500,2000) is exactly 2500 mm along.
            var exact = Coordinator(World(HostWall(0, 0, 3000, 4000, openingOffset: 2600)));
            Ok(exact, Wall(exact, 1500, 2000, 5000, 2000));
            Assert.True(Index(exact).TryGet(EntityId.Parse(OpeningId), out var o));
            Assert.Equal("100", o.Data.Get("offsetMm").String);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void DependentsOfAWallThatIsNotSplitDoNotBlock(bool attached)
        {
            var c = Coordinator(World(HostWall(0, 0, 6000, 0, dependent: !attached, attached: attached)));
            Ok(c, Wall(c, 0, 3000, 6000, 3000));
        }

        [Fact]
        public void AnAttachedObjectBlocksTheSplit()
        {
            var c = Coordinator(World(HostWall(0, 0, 6000, 0, attached: true)));
            var e = Rejected(c, Wall(c, 3000, 0, 3000, 4000));
            Assert.Equal(CommandError.DependencyUnresolved, e.Code);
            Assert.Equal(EntityId.Parse("00000000-0000-4000-8000-000000000052"), e.EntityIds.Single());
        }

        [Fact]
        public void AReversedHostKeepsItsDirectionAndItsStart()
        {
            var c = Coordinator(World(HostWall(6000, 0, 0, 0)));
            var cmd = Wall(c, 3000, 0, 3000, 4000);
            Ok(c, cmd);
            var index = Index(c);
            Assert.True(index.TryGet(EntityId.Parse(Host), out var host));
            Assert.Equal(P(6000, 0) + "-" + P(3000, 0), At(index, host.Reference(ReferenceRoles.StartNode)) + "-" + At(index, host.Reference(ReferenceRoles.EndNode)));
            Assert.True(index.TryGet(new PlanningContext(cmd.CommandId).NewId("split/" + Host + "/1"), out var rest));
            Assert.Equal(P(3000, 0) + "-" + P(0, 0), At(index, rest.Reference(ReferenceRoles.StartNode)) + "-" + At(index, rest.Reference(ReferenceRoles.EndNode)));
        }

        [Fact]
        public void OtherDependentsBlockTheSplit()
        {
            var c = Coordinator(World(HostWall(0, 0, 6000, 0, dependent: true)));
            var e = Rejected(c, Wall(c, 3000, 0, 3000, 4000));
            Assert.Equal(CommandError.DependencyUnresolved, e.Code);
            Assert.Equal("split_wall_has_dependents", e.Detail);
        }

        [Fact]
        public void DividingARectangleMakesTwoRoomsFromTheStoredGraph()
        {
            var c = Coordinator();
            Ok(c, Wall(c, 0, 0, 6000, 0));
            Ok(c, Wall(c, 6000, 0, 6000, 4000));
            Ok(c, Wall(c, 6000, 4000, 0, 4000));
            Ok(c, Wall(c, 0, 4000, 0, 0));
            Assert.Single(Rooms(c));
            Ok(c, Wall(c, 3000, 0, 3000, 4000));
            Assert.Equal(7, Segments(c).Count); // stored, not only derived: both long walls were split
            Assert.Equal(new[] { 2L * 12000000, 2L * 12000000 }, Rooms(c).Select(r => r.BoundaryArea2));
        }

        private static IReadOnlyList<DetectedRoom> Rooms(CommandCoordinator c)
        {
            var r = LevelTopology.Build(Index(c), EntityId.Parse(Lvl), GeometryProfile.Default);
            Assert.True(r.IsOk, r.Error);
            return r.Value.Rooms;
        }

        [Fact]
        public void GEO_T13_InputOrderDoesNotChangeTheStoredGeometry()
        {
            var walls = new[] { (0L, 0L, 6000L, 0L), (6000L, 0L, 6000L, 4000L), (6000L, 4000L, 0L, 4000L), (0L, 4000L, 0L, 0L), (3000L, -0L, 3000L, 4000L), (0L, 2000L, 6000L, 2000L) };
            List<string> Build(IEnumerable<(long, long, long, long)> order)
            {
                var c = Coordinator();
                foreach (var (x1, z1, x2, z2) in order) Ok(c, Wall(c, x1, z1, x2, z2));
                Assert.Equal(4, Rooms(c).Count);
                return Undirected(c);
            }
            var forward = Build(walls);
            Assert.Equal(12, forward.Count);
            Assert.Equal(forward, Build(walls.Reverse()));
            Assert.Equal(forward, Build(new[] { walls[4], walls[5], walls[0], walls[2], walls[1], walls[3] }));
        }

        [Fact]
        public void UndoOfASplitRestoresTheOriginalWallExactly()
        {
            var c = Coordinator(World(HostWall(0, 0, 6000, 0, openingOffset: 4000)));
            var before = Entities(c); // commits keep entities sorted by ID, so compare as a set
            Ok(c, Wall(c, 3000, 0, 3000, 4000));
            string top = c.Current.Data.Get("undoHistory").Items.Last().Get("historyEntryId").String;
            Ok(c, CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-000000000bbb"), Actor, CommandCoordinator.UndoType,
                c.Current.Revision, c.Current.Revision, Parse("{\"historyEntryId\":\"" + top + "\"}")));
            Assert.Equal(before, Entities(c));
        }

        private static List<string> Entities(CommandCoordinator c) =>
            c.Current.Scene.Entities.Select(e => CanonicalJson.Write(e.Data)).OrderBy(s => s, System.StringComparer.Ordinal).ToList();
    }
}
