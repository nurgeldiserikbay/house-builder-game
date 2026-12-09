using System.Collections.Generic;
using System.Linq;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;
using HouseBuilder.Modules.Construction.Domain;
using HouseBuilder.Core.Projection;
using HouseBuilder.Infrastructure.Persistence;
using HouseBuilder.Modules.Construction.Projection;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>IMP-20: remodel (set_wall_properties, move_wall_node, split_wall), dependent elements and save/reload with preserved references.</summary>
    public class RemodelTests
    {
        private const string Root = "00000000-0000-4000-8000-000000000001";
        private const string Prop = "00000000-0000-4000-8000-000000000002";
        private const string Terr = "00000000-0000-4000-8000-000000000003";
        private const string Bld = "00000000-0000-4000-8000-000000000004";
        private const string Lvl = "00000000-0000-4000-8000-000000000005";
        private static readonly EntityId Actor = EntityId.Parse("00000000-0000-4000-8000-000000000072");

        private sealed class MemoryStore : IProjectCommitStore
        {
            public StoreOutcome Commit(ProjectState proposed, ulong expectedRevision) => StoreOutcome.Durable;
        }

        private static ProjectState Initial()
        {
            string json =
                "{\"worldId\":\"" + Root + "\",\"schemaVersion\":1,\"revision\":\"0\",\"modeId\":\"creative\",\"catalogLock\":[]," +
                "\"scene\":{\"worldId\":\"" + Root + "\",\"entities\":[" +
                "{\"entityId\":\"" + Prop + "\",\"kind\":\"property\",\"ownerId\":\"" + Root + "\",\"origin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"}," +
                "\"boundaryPolygon\":" + Points(0, 0, 30000, 0, 30000, 30000, 0, 30000) + ",\"terrainId\":\"" + Terr + "\",\"components\":[]}," +
                "{\"entityId\":\"" + Terr + "\",\"kind\":\"terrain\",\"ownerId\":\"" + Prop + "\",\"baseElevationMm\":\"0\",\"components\":[]}," +
                "{\"entityId\":\"" + Bld + "\",\"kind\":\"building\",\"ownerId\":\"" + Prop + "\",\"localOrigin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"},\"components\":[]}," +
                "{\"entityId\":\"" + Lvl + "\",\"kind\":\"level\",\"ownerId\":\"" + Bld + "\",\"elevationMm\":\"0\",\"heightMm\":\"2700\",\"components\":[]}" +
                TestWorlds.Foundation(Bld) +
                "],\"inventory\":[],\"wallets\":[],\"moduleStates\":[]}," +
                "\"orders\":[],\"questStates\":[],\"rewardClaims\":[],\"dedupFloorRevision\":\"0\",\"appliedCommands\":[],\"ledger\":[]," +
                "\"undoHistory\":[],\"redoHistory\":[],\"moduleManifest\":[],\"unlocks\":[]}";
            var state = ProjectStateCodec.Parse(json);
            Assert.True(state.IsOk);
            return state.Value;
        }

        private static CommandCoordinator Coordinator(IProjectCommitStore store = null, ProjectState state = null)
        {
            var comp = ModuleComposition.Build(new IGameModule[] { new ConstructionGameModule() }, new ModuleVersion(1, 0, 0), out var d);
            Assert.True(comp != null, string.Join(",", d));
            return comp.CreateCoordinator(state ?? Initial(), store ?? new MemoryStore());
        }

        private static int _next = 0x1100;

        private static DataValue Parse(string json)
        {
            Assert.True(CanonicalJson.TryParse(json, out var v, out var e), e);
            return v;
        }

        private static string Points(params long[] xz)
        {
            var parts = new List<string>();
            for (int i = 0; i < xz.Length; i += 2) parts.Add("{\"xMm\":\"" + xz[i] + "\",\"zMm\":\"" + xz[i + 1] + "\"}");
            return "[" + string.Join(",", parts) + "]";
        }

        private static CommandEnvelope Cmd(CommandCoordinator c, string type, string payload) =>
            CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-" + (_next++).ToString("x12")), Actor, type,
                c.Current.Revision, c.Current.Revision, Parse(payload));

        private static EntityId Ok(CommandCoordinator c, string type, string payload)
        {
            var cmd = Cmd(c, type, payload);
            var preview = c.Preview(cmd);
            Assert.True(preview.Errors.Count == 0, string.Join(",", preview.Errors.Select(e => e.Code + ":" + e.Detail)));
            Assert.Equal(CommitStatus.Committed, c.Commit(cmd, preview.Token).Status);
            Assert.Empty(WorldInvariants.Check(c.Current));
            return cmd.CommandId;
        }

        private static Diagnostic Rejected(CommandCoordinator c, string type, string payload)
        {
            string before = c.Current.ToCanonicalJson();
            var cmd = Cmd(c, type, payload);
            var preview = c.Preview(cmd);
            Assert.Equal(CommitStatus.Rejected, c.Commit(cmd, preview.Token).Status);
            Assert.Equal(before, c.Current.ToCanonicalJson());
            return preview.Errors.First();
        }

        private static string Wall(CommandCoordinator c, long x1, long z1, long x2, long z2) =>
            new PlanningContext(Ok(c, ConstructionModule.BuildWall,
                "{\"levelId\":\"" + Lvl + "\",\"start\":{\"xMm\":\"" + x1 + "\",\"zMm\":\"" + z1 + "\"},\"end\":{\"xMm\":\"" + x2 + "\",\"zMm\":\"" + z2 + "\"}," +
                "\"definitionRef\":{\"id\":\"game.base.wall.basic\",\"version\":1},\"thicknessMm\":\"200\",\"heightMm\":\"2700\"}")).NewId("segment").ToString();

        private static string Opening(CommandCoordinator c, string wall, long offset, long width, long sill, long height) =>
            new PlanningContext(Ok(c, ConstructionModule.AddOpening,
                "{\"wallId\":\"" + wall + "\",\"definitionRef\":{\"id\":\"game.base.window\",\"version\":1},\"offsetMm\":\"" + offset + "\"," +
                "\"widthMm\":\"" + width + "\",\"sillMm\":\"" + sill + "\",\"heightMm\":\"" + height + "\"}")).NewId("opening").ToString();

        private static WorldEntity Get(CommandCoordinator c, string id)
        {
            Assert.True(new WorldIndex(c.Current.Scene).TryGet(EntityId.Parse(id), out var e), id);
            return e;
        }

        private static string StartNode(CommandCoordinator c, string wall) => Get(c, wall).Reference(ReferenceRoles.StartNode).ToString();
        private static string EndNode(CommandCoordinator c, string wall) => Get(c, wall).Reference(ReferenceRoles.EndNode).ToString();

        private static string Move(string node, long x, long z) =>
            "{\"nodeId\":\"" + node + "\",\"position\":{\"xMm\":\"" + x + "\",\"zMm\":\"" + z + "\"}}";

        private static string Split(string wall, long x, long z) =>
            "{\"wallId\":\"" + wall + "\",\"position\":{\"xMm\":\"" + x + "\",\"zMm\":\"" + z + "\"}}";

        private static (long x, long z) At(CommandCoordinator c, string node)
        {
            var n = Get(c, node);
            return (n.XMm, n.ZMm);
        }

        private const string Flat = "{\"roofType\":\"flat\",\"overhangMm\":\"0\",\"thicknessMm\":\"200\"}";

        /// <summary>A 6 x 4 m box with a flat roof; returns the walls in order bottom, right, top, left.</summary>
        private static string[] RoofedBox(CommandCoordinator c)
        {
            var walls = new[] { Wall(c, 0, 0, 6000, 0), Wall(c, 6000, 0, 6000, 4000), Wall(c, 6000, 4000, 0, 4000), Wall(c, 0, 4000, 0, 0) };
            Ok(c, ConstructionModule.AddRoof, "{\"buildingId\":\"" + Bld + "\",\"footprint\":" + Points(0, 0, 6000, 0, 6000, 4000, 0, 4000) +
                ",\"definitionRef\":{\"id\":\"game.base.roof.tile\",\"version\":1},\"parameters\":" + Flat + "}");
            return walls;
        }

        [Fact]
        public void SetWallProperties_ChangesTheWallInPlaceAndRechecksDependents()
        {
            var c = Coordinator();
            string wall = Wall(c, 0, 0, 6000, 0);
            string window = Opening(c, wall, 1000, 1200, 900, 1200);
            Ok(c, ConstructionModule.SetWallProperties, "{\"wallId\":\"" + wall + "\",\"thicknessMm\":\"300\",\"definitionRef\":{\"id\":\"game.base.wall.brick\",\"version\":1}}");
            var w = Get(c, wall);
            Assert.Equal("300", w.Data.Get("thicknessMm").String);
            Assert.Equal("2700", w.Data.Get("heightMm").String);
            Assert.Equal("game.base.wall.brick", w.Data.Get("definitionRef").Get("id").String);
            Assert.Equal(wall, Get(c, window).OwnerId.ToString());
            // The window top is at 2100: a 2000 mm wall would cut it.
            var d = Rejected(c, ConstructionModule.SetWallProperties, "{\"wallId\":\"" + wall + "\",\"heightMm\":\"2000\"}");
            Assert.Equal(GeometryError.OpeningOutsideWall, d.Code);
            Ok(c, ConstructionModule.SetWallProperties, "{\"wallId\":\"" + wall + "\",\"heightMm\":\"2100\"}");

            foreach (var bad in new[]
            {
                "{\"wallId\":\"" + wall + "\"}",
                "{\"wallId\":\"" + wall + "\",\"heightMm\":\"0\"}",
                "{\"wallId\":\"" + wall + "\",\"thicknessMm\":\"-5\"}",
                "{\"wallId\":\"" + wall + "\",\"heightMm\":\"2700\",\"colour\":\"red\"}",
                "{\"wallId\":\"" + wall + "\",\"definitionRef\":\"game.base.wall.brick\"}",
                "{\"wallId\":\"" + window + "\",\"heightMm\":\"2700\"}",
            })
                Assert.Equal(CommandError.ValidationFailed, Rejected(c, ConstructionModule.SetWallProperties, bad).Code);
        }

        [Fact]
        public void SetWallProperties_LoweringAWallUnderTheRoofIsRejected()
        {
            var c = Coordinator();
            var walls = RoofedBox(c);
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.SetWallProperties, "{\"wallId\":\"" + walls[1] + "\",\"heightMm\":\"2500\"}").Code);
            // Thicker walls still carry it: support is on the wall axis.
            Ok(c, ConstructionModule.SetWallProperties, "{\"wallId\":\"" + walls[1] + "\",\"thicknessMm\":\"400\"}");
        }

        [Fact]
        public void MoveWallNode_WallsFollowAndKeepTheirIdsAndOpenings()
        {
            var c = Coordinator();
            string a = Wall(c, 0, 0, 6000, 0);
            string b = Wall(c, 6000, 0, 6000, 4000);
            string door = Opening(c, b, 500, 900, 0, 2100);
            string corner = EndNode(c, a);
            Assert.Equal(corner, StartNode(c, b));
            int entities = c.Current.Scene.Entities.Count;
            Ok(c, ConstructionModule.MoveWallNode, Move(corner, 7000, 1000));
            Assert.Equal((7000L, 1000L), At(c, corner));
            Assert.Equal(corner, EndNode(c, a));
            Assert.Equal(corner, StartNode(c, b));
            Assert.Equal(entities, c.Current.Scene.Entities.Count);
            // The door keeps its offset from the wall start, which moved with the node.
            Assert.Equal("500", Get(c, door).Data.Get("offsetMm").String);
            Assert.Equal(b, Get(c, door).OwnerId.ToString());

            // Same place: no change, no new revision.
            ulong revision = c.Current.Revision;
            var same = Cmd(c, ConstructionModule.MoveWallNode, Move(corner, 7000, 1000));
            Assert.Equal(CommitStatus.NoChanges, c.Commit(same, c.Preview(same).Token).Status);
            Assert.Equal(revision, c.Current.Revision);

            // Undo puts the corner back.
            string top = c.Current.Data.Get("undoHistory").Items.Last().Get("historyEntryId").String;
            Ok(c, CommandCoordinator.UndoType, "{\"historyEntryId\":\"" + top + "\"}");
            Assert.Equal((6000L, 0L), At(c, corner));
        }

        [Fact]
        public void MoveWallNode_RejectsCrossingsTouchesMergesAndLostDependents()
        {
            var c = Coordinator();
            string a = Wall(c, 0, 0, 6000, 0);
            string b = Wall(c, 6000, 0, 6000, 4000);
            string free = Wall(c, 2000, 2000, 2000, 6000);
            string corner = EndNode(c, a);
            string tip = StartNode(c, free);

            // b would cross the free wall.
            var d = Rejected(c, ConstructionModule.MoveWallNode, Move(EndNode(c, b), 0, 6000));
            Assert.Equal(StructureError.WallCrossing, d.Code);
            Assert.Contains(EntityId.Parse(b), d.EntityIds);
            Assert.Contains(EntityId.Parse(free), d.EntityIds);
            // The free wall's end would touch wall a in its middle (a T without a node).
            Assert.Equal(StructureError.WallCrossing, Rejected(c, ConstructionModule.MoveWallNode, Move(tip, 2000, 0)).Code);
            // Two nodes on one point.
            Assert.Equal(StructureError.WallCrossing, Rejected(c, ConstructionModule.MoveWallNode, Move(tip, 0, 0)).Code);
            // Collinear overlap and zero length come from the graph itself.
            Assert.Equal(GeometryError.CollinearOverlap, Rejected(c, ConstructionModule.MoveWallNode, Move(EndNode(c, b), 3000, 0)).Code);
            Assert.Equal(GeometryError.ZeroLengthSegment, Rejected(c, ConstructionModule.MoveWallNode, Move(corner, 0, 0)).Code);
            // Off the foundation (20 x 20 m).
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.MoveWallNode, Move(EndNode(c, b), 6000, 25000)).Code);
            // A window that no longer fits.
            Opening(c, b, 3000, 900, 900, 1200);
            Assert.Equal(GeometryError.OpeningOutsideWall, Rejected(c, ConstructionModule.MoveWallNode, Move(EndNode(c, b), 6000, 3000)).Code);

            foreach (var bad in new[]
            {
                "{\"nodeId\":\"" + corner + "\"}",
                "{\"nodeId\":\"" + corner + "\",\"position\":{\"xMm\":\"1\"}}",
                "{\"nodeId\":\"" + corner + "\",\"position\":{\"xMm\":\"1\",\"zMm\":\"2\",\"yMm\":\"3\"}}",
                "{\"nodeId\":\"" + corner + "\",\"position\":{\"xMm\":\"1\",\"zMm\":\"2\"},\"snap\":true}",
                "{\"nodeId\":\"" + a + "\",\"position\":{\"xMm\":\"1\",\"zMm\":\"2\"}}",
            })
                Assert.Equal(CommandError.ValidationFailed, Rejected(c, ConstructionModule.MoveWallNode, bad).Code);
        }

        [Fact]
        public void MoveWallNode_RoofNeedsTheWallsToStayUnderIt()
        {
            var c = Coordinator();
            var walls = RoofedBox(c);
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.MoveWallNode, Move(EndNode(c, walls[0]), 7000, 0)).Code);
        }

        [Fact]
        public void SplitWall_CutsAtANodeAndRebasesOpenings()
        {
            var c = Coordinator();
            string wall = Wall(c, 0, 0, 6000, 0);
            string early = Opening(c, wall, 500, 900, 0, 2100);
            string late = Opening(c, wall, 4000, 1200, 900, 1200);
            string end = EndNode(c, wall);
            var cmd = Ok(c, ConstructionModule.SplitWall, Split(wall, 3000, 0));
            var ctx = new PlanningContext(cmd);
            string node = ctx.NewId("node/split").ToString();
            string part = ctx.NewId("split/" + wall + "/1").ToString();
            Assert.Equal(node, EndNode(c, wall));
            Assert.Equal(node, StartNode(c, part));
            Assert.Equal(end, EndNode(c, part));
            Assert.Equal((3000L, 0L), At(c, node));
            Assert.Equal(wall, Get(c, early).OwnerId.ToString());
            Assert.Equal("500", Get(c, early).Data.Get("offsetMm").String);
            Assert.Equal(part, Get(c, late).OwnerId.ToString());
            Assert.Equal("1000", Get(c, late).Data.Get("offsetMm").String);
            Assert.Equal(Get(c, wall).Data.Get("thicknessMm"), Get(c, part).Data.Get("thicknessMm"));
            // The new node takes a T junction.
            Wall(c, 3000, 0, 3000, 4000);
            Assert.Equal(3, c.Current.Scene.Entities.Count(e => e.Kind == EntityKinds.WallSegment));
        }

        [Fact]
        public void SplitWall_RejectsBadPositions()
        {
            var c = Coordinator();
            string wall = Wall(c, 0, 0, 6000, 0);
            Opening(c, wall, 2000, 1200, 900, 1200);
            Assert.Equal(GeometryError.OpeningConflict, Rejected(c, ConstructionModule.SplitWall, Split(wall, 2500, 0)).Code);
            Assert.Equal(GeometryError.SegmentTooShort, Rejected(c, ConstructionModule.SplitWall, Split(wall, 100, 0)).Code);
            foreach (var p in new[] { Split(wall, 3000, 10), Split(wall, 0, 0), Split(wall, 6000, 0), Split(wall, 7000, 0), Split(wall, -1000, 0) })
                Assert.Equal(CommandError.ValidationFailed, Rejected(c, ConstructionModule.SplitWall, p).Code);
            // Diagonal wall: the cut must be exactly on the axis.
            string diag = Wall(c, 0, 10000, 3000, 14000);
            Assert.Equal(CommandError.ValidationFailed, Rejected(c, ConstructionModule.SplitWall, Split(diag, 1500, 12001)).Code);
            Ok(c, ConstructionModule.SplitWall, Split(diag, 1500, 12000));
            Assert.Equal(CommandError.ValidationFailed, Rejected(c, ConstructionModule.SplitWall, "{\"wallId\":\"" + wall + "\"}").Code);
        }

        private sealed class MemFiles : IDurableFiles
        {
            public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();
            public byte[] Read(string name) => Files.TryGetValue(name, out var b) ? (byte[])b.Clone() : null;
            public void Write(string name, byte[] bytes) => Files[name] = (byte[])bytes.Clone();
            public void Flush(string name) { }
        }

        private static List<string> MeshFingerprint(ProjectState state)
        {
            var index = new WorldIndex(state.Scene);
            var result = new List<string>();
            foreach (var e in state.Scene.Entities)
            {
                var mesh = ConstructionProjection.Build(index, e);
                if (mesh != null)
                    result.Add(e.Id + ":" + string.Join(",", mesh.Positions) + "|" + string.Join(",", mesh.Indices) + "|" + string.Join(",", mesh.Surfaces.Select(s => s.Key)));
            }
            return result;
        }

        [Fact]
        public void ROADMAP_R3_RemodelSaveAndReloadKeepsEveryReference()
        {
            var fs = new MemFiles();
            var repo = new ProjectRepository(fs, EntityId.Parse(Root), () => "2026-12-09T00:00:00Z", "0.1.0");
            Assert.Equal(ProjectOpenStatus.Empty, repo.Open().Status);
            Assert.Equal(StoreOutcome.Durable, repo.CreateNew(Initial()));
            var c = Coordinator(repo);
            var walls = RoofedBox(c);
            string door = Opening(c, walls[0], 1000, 900, 0, 2100);
            string window = Opening(c, walls[0], 4000, 1200, 900, 1200);
            Ok(c, ConstructionModule.SplitWall, Split(walls[0], 3000, 0));
            Ok(c, ConstructionModule.SetWallProperties, "{\"wallId\":\"" + walls[1] + "\",\"thicknessMm\":\"300\"}");
            Ok(c, ConstructionModule.MoveOpening, "{\"openingId\":\"" + door + "\",\"offsetMm\":\"1500\"}");
            string inner = Wall(c, 3000, 0, 3000, 4000);

            var reopened = new ProjectRepository(fs, EntityId.Parse(Root), () => "2026-12-09T00:00:00Z", "0.1.0").Open();
            Assert.Equal(ProjectOpenStatus.Ready, reopened.Status);
            Assert.Equal(c.Current.ToCanonicalJson(), reopened.State.ToCanonicalJson());
            Assert.Empty(WorldInvariants.Check(reopened.State));
            // Same IDs, same owners, same derived meshes after reload.
            var index = new WorldIndex(reopened.State.Scene);
            Assert.True(index.TryGet(EntityId.Parse(door), out var d) && d.OwnerId.ToString() == walls[0]);
            Assert.True(index.TryGet(EntityId.Parse(window), out var w) && w.OwnerId != EntityId.Parse(walls[0]));
            Assert.True(index.TryGet(EntityId.Parse(inner), out _));
            Assert.Equal(MeshFingerprint(c.Current), MeshFingerprint(reopened.State));
            Assert.Equal(9, MeshFingerprint(reopened.State).Count); // foundation, roof, 7 wall segments

            // Work continues on the reloaded project: undo the last step from the saved history.
            var repo2 = new ProjectRepository(fs, EntityId.Parse(Root), () => "2026-12-09T00:00:00Z", "0.1.0");
            var state2 = repo2.Open().State;
            var again = Coordinator(repo2, state2);
            string top = again.Current.Data.Get("undoHistory").Items.Last().Get("historyEntryId").String;
            Ok(again, CommandCoordinator.UndoType, "{\"historyEntryId\":\"" + top + "\"}");
            Assert.False(new WorldIndex(again.Current.Scene).TryGet(EntityId.Parse(inner), out _));
        }
    }
}
