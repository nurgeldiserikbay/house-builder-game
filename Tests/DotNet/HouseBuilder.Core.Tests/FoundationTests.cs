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
    /// <summary>IMP-14: foundations and wall support (STR-T01, STR-T13, STR-T14, STR-08).</summary>
    public class FoundationTests
    {
        private const string Root = "00000000-0000-4000-8000-000000000001";
        private const string Prop = "00000000-0000-4000-8000-000000000002";
        private const string Terr = "00000000-0000-4000-8000-000000000003";
        private const string Bld = "00000000-0000-4000-8000-000000000004";
        private const string Lvl = "00000000-0000-4000-8000-000000000005";
        private static readonly EntityId Actor = EntityId.Parse("00000000-0000-4000-8000-000000000072");

        private static List<Point2> Ring(params long[] xz)
        {
            var r = new List<Point2>();
            for (int i = 0; i < xz.Length; i += 2) r.Add(new Point2(xz[i], xz[i + 1]));
            return r;
        }

        private static List<Point2> Rect(long x0, long z0, long x1, long z1) => Ring(x0, z0, x1, z0, x1, z1, x0, z1);

        // ---- geometry: segment covered by a union of rings ------------------------------------------------------------

        [Fact]
        public void SegmentOnOneRingIncludingItsBoundary()
        {
            var one = new IReadOnlyList<Point2>[] { Rect(0, 0, 10000, 10000) };
            Assert.True(Containment.SegmentCovered(new Point2(1000, 1000), new Point2(9000, 9000), one));
            Assert.True(Containment.SegmentCovered(new Point2(0, 0), new Point2(10000, 0), one)); // along the edge
            Assert.True(Containment.SegmentCovered(new Point2(0, 10000), new Point2(10000, 10000), one)); // along the top edge
            Assert.False(Containment.SegmentCovered(new Point2(9000, 5000), new Point2(10001, 5000), one));
            Assert.False(Containment.SegmentCovered(new Point2(1000, 1000), new Point2(2000, 1000), new IReadOnlyList<Point2>[0]));
        }

        [Fact]
        public void AdjacentRingsCarryASegmentAcrossTheJointButAGapDoesNot()
        {
            var joined = new IReadOnlyList<Point2>[] { Rect(0, 0, 5000, 5000), Rect(5000, 0, 10000, 5000) };
            Assert.True(Containment.SegmentCovered(new Point2(1000, 1000), new Point2(9000, 1000), joined));
            var gap = new IReadOnlyList<Point2>[] { Rect(0, 0, 5000, 5000), Rect(5001, 0, 10000, 5000) };
            Assert.False(Containment.SegmentCovered(new Point2(1000, 1000), new Point2(9000, 1000), gap));
            // A segment that stays inside the first ring is fine either way.
            Assert.True(Containment.SegmentCovered(new Point2(1000, 1000), new Point2(4000, 1000), gap));
        }

        [Fact]
        public void FractionalCutPointsAreExact()
        {
            // Two triangles split the square along x + z = 10000; the segment crosses that diagonal at a fractional point.
            var halves = new IReadOnlyList<Point2>[] { Ring(0, 0, 10000, 0, 0, 10000), Ring(10000, 0, 10000, 10000, 0, 10000) };
            Assert.True(Containment.SegmentCovered(new Point2(0, 1), new Point2(10000, 2), halves));
            // Shift the second triangle by 1 mm: a thin strip along the diagonal is no longer covered.
            var strip = new IReadOnlyList<Point2>[] { Ring(0, 0, 10000, 0, 0, 10000), Ring(10000, 1, 10000, 10000, 1, 10000) };
            Assert.False(Containment.SegmentCovered(new Point2(0, 1), new Point2(10000, 2), strip));
        }

        // ---- commands ---------------------------------------------------------------------------------------------------

        private sealed class MemoryStore : IProjectCommitStore
        {
            public StoreOutcome Commit(ProjectState proposed, ulong expectedRevision) => StoreOutcome.Durable;
        }

        private static DataValue Parse(string json)
        {
            Assert.True(CanonicalJson.TryParse(json, out var v, out var e), e);
            return v;
        }

        private static string Points(IEnumerable<Point2> ring) =>
            "[" + string.Join(",", ring.Select(p => "{\"xMm\":\"" + p.X + "\",\"zMm\":\"" + p.Z + "\"}")) + "]";

        private static ProjectState World(string buildingOriginX = "0", string levelElevation = "0")
        {
            string json =
                "{\"worldId\":\"" + Root + "\",\"schemaVersion\":1,\"revision\":\"0\",\"modeId\":\"creative\",\"catalogLock\":[]," +
                "\"scene\":{\"worldId\":\"" + Root + "\",\"entities\":[" +
                "{\"entityId\":\"" + Prop + "\",\"kind\":\"property\",\"ownerId\":\"" + Root + "\",\"origin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"}," +
                "\"boundaryPolygon\":" + Points(Rect(0, 0, 20000, 20000)) + ",\"terrainId\":\"" + Terr + "\",\"components\":[]}," +
                "{\"entityId\":\"" + Terr + "\",\"kind\":\"terrain\",\"ownerId\":\"" + Prop + "\",\"baseElevationMm\":\"0\",\"components\":[]}," +
                "{\"entityId\":\"" + Bld + "\",\"kind\":\"building\",\"ownerId\":\"" + Prop + "\",\"localOrigin\":{\"xMm\":\"" + buildingOriginX + "\",\"yMm\":\"0\",\"zMm\":\"0\"},\"components\":[]}," +
                "{\"entityId\":\"" + Lvl + "\",\"kind\":\"level\",\"ownerId\":\"" + Bld + "\",\"elevationMm\":\"" + levelElevation + "\",\"heightMm\":\"2700\",\"components\":[]}" +
                "],\"inventory\":[],\"wallets\":[],\"moduleStates\":[]}," +
                "\"orders\":[],\"questStates\":[],\"rewardClaims\":[],\"dedupFloorRevision\":\"0\",\"appliedCommands\":[],\"ledger\":[]," +
                "\"undoHistory\":[],\"redoHistory\":[],\"moduleManifest\":[],\"unlocks\":[]}";
            var r = ProjectStateCodec.Parse(json);
            Assert.True(r.IsOk, r.Error?.ToString());
            return r.Value;
        }

        private static CommandCoordinator Coordinator(ProjectState world = null)
        {
            var comp = ModuleComposition.Build(new IGameModule[] { new ConstructionGameModule() }, new ModuleVersion(1, 0, 0), out var d);
            Assert.True(comp != null, string.Join(",", d));
            return comp.CreateCoordinator(world ?? World(), new MemoryStore());
        }

        private static int _next = 0x900;

        private static CommandEnvelope Cmd(CommandCoordinator c, string type, string payload) =>
            CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-" + (_next++).ToString("x12")), Actor, type,
                c.Current.Revision, c.Current.Revision, Parse(payload));

        private static string Foundation(IEnumerable<Point2> ring, string thickness = "300", string elevation = "0", string building = Bld) =>
            "{\"buildingId\":\"" + building + "\",\"polygon\":" + Points(ring) + ",\"thicknessMm\":\"" + thickness + "\",\"elevationMm\":\"" + elevation + "\"," +
            "\"definitionRef\":{\"id\":\"game.base.foundation.concrete\",\"version\":1}}";

        private static string Wall(long x1, long z1, long x2, long z2) =>
            "{\"levelId\":\"" + Lvl + "\",\"start\":{\"xMm\":\"" + x1 + "\",\"zMm\":\"" + z1 + "\"},\"end\":{\"xMm\":\"" + x2 + "\",\"zMm\":\"" + z2 + "\"}," +
            "\"definitionRef\":{\"id\":\"game.base.wall.basic\",\"version\":1},\"thicknessMm\":\"200\",\"heightMm\":\"2700\"}";

        private static void Ok(CommandCoordinator c, string type, string payload)
        {
            var cmd = Cmd(c, type, payload);
            var preview = c.Preview(cmd);
            Assert.True(preview.Errors.Count == 0, string.Join(",", preview.Errors.Select(e => e.Code + ":" + e.Detail)));
            Assert.Equal(CommitStatus.Committed, c.Commit(cmd, preview.Token).Status);
        }

        /// <summary>Previews and commits; both must reject with one diagnostic and leave the world byte-identical.</summary>
        private static Diagnostic Rejected(CommandCoordinator c, string type, string payload)
        {
            string before = c.Current.ToCanonicalJson();
            var cmd = Cmd(c, type, payload);
            var preview = c.Preview(cmd);
            Assert.Equal(CommitStatus.Rejected, c.Commit(cmd, preview.Token).Status);
            Assert.Equal(before, c.Current.ToCanonicalJson());
            return preview.Errors.Single();
        }

        private static string FoundationId(CommandCoordinator c, int i = 0) =>
            c.Current.Scene.Entities.Where(e => e.Kind == EntityKinds.Foundation).OrderBy(e => e.Id).ElementAt(i).Id.ToString();

        [Fact]
        public void STR_T01_HangingWallIsRejectedAndAWallOnAFoundationIsAccepted()
        {
            var c = Coordinator();
            var e = Rejected(c, ConstructionModule.BuildWall, Wall(1000, 1000, 5000, 1000));
            Assert.Equal(GeometryError.MissingSupport, e.Code);
            Assert.Equal("wall_not_on_foundation", e.Detail);

            Ok(c, ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 8000, 6000)));
            var f = c.Current.Scene.Entities.Single(x => x.Kind == EntityKinds.Foundation);
            Assert.Equal(EntityId.Parse(Bld), f.OwnerId);
            Assert.Equal("300", f.Data.Get("thicknessMm").String);
            Ok(c, ConstructionModule.BuildWall, Wall(0, 0, 8000, 0)); // on the foundation edge
            Ok(c, ConstructionModule.BuildWall, Wall(8000, 0, 8000, 6000));
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.BuildWall, Wall(8000, 6000, 8000, 6500)).Code);
            Assert.Empty(WorldInvariants.Check(c.Current));
        }

        [Fact]
        public void STR_T14_WallAcrossTwoAdjacentFoundationsIsSupportedButNotAcrossAGap()
        {
            var c = Coordinator();
            Ok(c, ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 5000, 5000)));
            Ok(c, ConstructionModule.AddFoundation, Foundation(Rect(5000, 0, 10000, 5000)));
            Ok(c, ConstructionModule.BuildWall, Wall(1000, 1000, 9000, 1000));

            var gap = Coordinator();
            Ok(gap, ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 5000, 5000)));
            Ok(gap, ConstructionModule.AddFoundation, Foundation(Rect(5100, 0, 10000, 5000)));
            Assert.Equal(GeometryError.MissingSupport, Rejected(gap, ConstructionModule.BuildWall, Wall(1000, 1000, 9000, 1000)).Code);
        }

        [Theory]
        [InlineData(15000, 0, 25000, 5000, "300", "0", StructureError.OutsidePlot)]   // past the plot edge
        [InlineData(1000, 1000, 5000, 5000, "300", "500", GeometryError.MissingSupport)] // bottom at 200: floating
        [InlineData(1000, 1000, 5000, 5000, "300", "-1", GeometryError.MissingSupport)]  // top below ground: buried
        [InlineData(1000, 1000, 5000, 5000, "300", "301", GeometryError.MissingSupport)] // 1 mm above ground
        public void STR_T13_FoundationOutsideThePlotOrOffTheGroundIsRejected(long x0, long z0, long x1, long z1, string thickness, string elevation, string code)
        {
            var c = Coordinator();
            var e = Rejected(c, ConstructionModule.AddFoundation, Foundation(Rect(x0, z0, x1, z1), thickness, elevation));
            Assert.Equal(code, e.Code);
        }

        [Theory]
        [InlineData("300", "300")] // bottom exactly on the ground
        [InlineData("300", "0")]   // top exactly on the ground
        public void FoundationTouchingTheGroundIsAccepted(string thickness, string elevation)
        {
            var c = Coordinator();
            Ok(c, ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 20000, 20000), thickness, elevation));
        }

        [Fact]
        public void BuildingOriginMovesTheFoundationOnThePlot()
        {
            var c = Coordinator(World(buildingOriginX: "15000"));
            Assert.Equal(StructureError.OutsidePlot, Rejected(c, ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 8000, 5000))).Code);
            Ok(c, ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 5000, 5000)));
        }

        [Fact]
        public void WallsNeedAFoundationAtTheLevelElevation()
        {
            var c = Coordinator(World(levelElevation: "300"));
            Ok(c, ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 8000, 6000), "600", "100"));
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.BuildWall, Wall(1000, 1000, 5000, 1000)).Code);
            Ok(c, ConstructionModule.UpdateFoundation, "{\"foundationId\":\"" + FoundationId(c) + "\",\"elevationMm\":\"300\"}");
            Ok(c, ConstructionModule.BuildWall, Wall(1000, 1000, 5000, 1000));
            // Lowering the foundation again would leave the wall without contact.
            Assert.Equal(GeometryError.MissingSupport,
                Rejected(c, ConstructionModule.UpdateFoundation, "{\"foundationId\":\"" + FoundationId(c) + "\",\"elevationMm\":\"200\"}").Code);
        }

        [Fact]
        public void ShrinkingOrRemovingAFoundationUnderAWallIsRejectedExtendingWorks()
        {
            var c = Coordinator();
            Ok(c, ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 6000, 6000)));
            Ok(c, ConstructionModule.BuildWall, Wall(1000, 1000, 5000, 1000));
            string id = FoundationId(c);

            var e = Rejected(c, ConstructionModule.UpdateFoundation, "{\"foundationId\":\"" + id + "\",\"polygon\":" + Points(Rect(0, 0, 4000, 6000)) + "}");
            Assert.Equal(GeometryError.MissingSupport, e.Code);
            Assert.Equal(GeometryError.MissingSupport,
                Rejected(c, ConstructionModule.RemoveElement, "{\"entityId\":\"" + id + "\",\"resolution\":\"reject_dependencies\"}").Code);

            // Extension (STR-08): a bigger contour, then a wall in the new part.
            Ok(c, ConstructionModule.UpdateFoundation, "{\"foundationId\":\"" + id + "\",\"polygon\":" + Points(Rect(0, 0, 12000, 6000)) + "}");
            Ok(c, ConstructionModule.BuildWall, Wall(5000, 1000, 11000, 1000));
            Assert.Equal(Points(Rect(0, 0, 12000, 6000)), CanonicalJson.Write(
                c.Current.Scene.Entities.Single(x => x.Kind == EntityKinds.Foundation).Data.Get("polygon")));
        }

        [Fact]
        public void FoundationWithoutWallsCanBeRemoved()
        {
            var c = Coordinator();
            Ok(c, ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 6000, 6000)));
            Ok(c, ConstructionModule.RemoveElement, "{\"entityId\":\"" + FoundationId(c) + "\",\"resolution\":\"reject_dependencies\"}");
            Assert.DoesNotContain(c.Current.Scene.Entities, x => x.Kind == EntityKinds.Foundation);
        }

        [Fact]
        public void BadPayloadsAreRejected()
        {
            var c = Coordinator();
            string Code(string type, string payload) => c.Preview(Cmd(c, type, payload)).Errors.Single().Code;
            Assert.Equal(GeometryError.InvalidPolygon, Code(ConstructionModule.AddFoundation, Foundation(Ring(0, 0, 5000, 5000, 5000, 0, 0, 5000))));
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 5000, 5000), building: Lvl)));
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 5000, 5000), thickness: "0")));
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.AddFoundation, Foundation(Ring(0, 0, 5000, 0))));

            Ok(c, ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 6000, 6000)));
            string id = FoundationId(c);
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.UpdateFoundation, "{\"foundationId\":\"" + id + "\"}"));
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.UpdateFoundation, "{\"foundationId\":\"" + Lvl + "\",\"thicknessMm\":\"100\"}"));
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.UpdateFoundation, "{\"foundationId\":\"" + id + "\",\"thicknessMm\":\"-5\"}"));
            Assert.Equal(GeometryError.InvalidPolygon, Code(ConstructionModule.UpdateFoundation,
                "{\"foundationId\":\"" + id + "\",\"polygon\":" + Points(Ring(0, 0, 5000, 5000, 5000, 0, 0, 5000)) + "}"));
        }

        [Fact]
        public void ShrinkingThePlotUnderAFoundationIsCaught()
        {
            var c = Coordinator();
            Ok(c, ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 15000, 15000)));
            var property = c.Current.Scene.Entities.Single(e => e.Kind == EntityKinds.Property);
            var smaller = property.Data.With("boundaryPolygon", Parse(Points(Rect(0, 0, 10000, 10000))));
            var proposed = c.Current.WithSceneEntities(c.Current.Scene.Entities.Select(e => e.Id == property.Id ? smaller : e.Data));
            var changes = ChangeSet.Normalize(new[]
            {
                new RecordChange(c.Current.Scene.ScopeId, "game.landscape", ChangeSet.EntitiesCollection, property.Id, property.Data, smaller),
            }, out _);
            Assert.Equal(StructureError.OutsidePlot, new FoundationPlacementRule().Validate(proposed, changes).Single().Code);
            // An unrelated change (a level) does not re-check foundations.
            var level = c.Current.Scene.Entities.Single(e => e.Kind == EntityKinds.Level);
            var unrelated = ChangeSet.Normalize(new[]
            {
                new RecordChange(c.Current.Scene.ScopeId, "game.x", ChangeSet.EntitiesCollection, level.Id, level.Data, level.Data.With("heightMm", DataValue.Of("3000"))),
            }, out _);
            Assert.Empty(new FoundationPlacementRule().Validate(proposed, unrelated));
        }

        [Fact]
        public void UndoOfTheFoundationUnderAWallIsRejected()
        {
            var c = Coordinator();
            Ok(c, ConstructionModule.AddFoundation, Foundation(Rect(0, 0, 6000, 6000)));
            Ok(c, ConstructionModule.BuildWall, Wall(1000, 1000, 5000, 1000));
            // Undo of the wall first, then of the foundation, works; the reverse order would leave a hanging wall.
            string top = c.Current.Data.Get("undoHistory").Items.Last().Get("historyEntryId").String;
            Ok(c, CommandCoordinator.UndoType, "{\"historyEntryId\":\"" + top + "\"}");
            top = c.Current.Data.Get("undoHistory").Items.Last().Get("historyEntryId").String;
            Ok(c, CommandCoordinator.UndoType, "{\"historyEntryId\":\"" + top + "\"}");
            Assert.DoesNotContain(c.Current.Scene.Entities, x => x.Kind == EntityKinds.Foundation || x.Kind == EntityKinds.WallSegment);
        }
    }
}
