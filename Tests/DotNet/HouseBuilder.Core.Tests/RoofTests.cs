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
    /// <summary>IMP-17: roofs and support on walls (GEO-07, GEO-T12, STR-T01, STR-T02, STR-T03, STR-07).</summary>
    public class RoofTests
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

        private static CommandCoordinator Coordinator(long levelElevation = 0)
        {
            string json =
                "{\"worldId\":\"" + Root + "\",\"schemaVersion\":1,\"revision\":\"0\",\"modeId\":\"creative\",\"catalogLock\":[]," +
                "\"scene\":{\"worldId\":\"" + Root + "\",\"entities\":[" +
                "{\"entityId\":\"" + Prop + "\",\"kind\":\"property\",\"ownerId\":\"" + Root + "\",\"origin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"}," +
                "\"boundaryPolygon\":" + Points(0, 0, 20000, 0, 20000, 20000, 0, 20000) + ",\"terrainId\":\"" + Terr + "\",\"components\":[]}," +
                "{\"entityId\":\"" + Terr + "\",\"kind\":\"terrain\",\"ownerId\":\"" + Prop + "\",\"baseElevationMm\":\"0\",\"components\":[]}," +
                "{\"entityId\":\"" + Bld + "\",\"kind\":\"building\",\"ownerId\":\"" + Prop + "\",\"localOrigin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"},\"components\":[]}," +
                "{\"entityId\":\"" + Lvl + "\",\"kind\":\"level\",\"ownerId\":\"" + Bld + "\",\"elevationMm\":\"" + levelElevation + "\",\"heightMm\":\"2700\",\"components\":[]}" +
                TestWorlds.Foundation(Bld, levelElevation) +
                "],\"inventory\":[],\"wallets\":[],\"moduleStates\":[]}," +
                "\"orders\":[],\"questStates\":[],\"rewardClaims\":[],\"dedupFloorRevision\":\"0\",\"appliedCommands\":[],\"ledger\":[]," +
                "\"undoHistory\":[],\"redoHistory\":[],\"moduleManifest\":[],\"unlocks\":[]}";
            var state = ProjectStateCodec.Parse(json);
            Assert.True(state.IsOk);
            var comp = ModuleComposition.Build(new IGameModule[] { new ConstructionGameModule() }, new ModuleVersion(1, 0, 0), out var d);
            Assert.True(comp != null, string.Join(",", d));
            return comp.CreateCoordinator(state.Value, new MemoryStore());
        }

        private static int _next = 0xe00;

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

        private static string WallPayload(long x1, long z1, long x2, long z2, long height = 2700) =>
            "{\"levelId\":\"" + Lvl + "\",\"start\":{\"xMm\":\"" + x1 + "\",\"zMm\":\"" + z1 + "\"},\"end\":{\"xMm\":\"" + x2 + "\",\"zMm\":\"" + z2 + "\"}," +
            "\"definitionRef\":{\"id\":\"game.base.wall.basic\",\"version\":1},\"thicknessMm\":\"200\",\"heightMm\":\"" + height + "\"}";

        private static string Wall(CommandCoordinator c, long x1, long z1, long x2, long z2, long height = 2700) =>
            new PlanningContext(Ok(c, ConstructionModule.BuildWall, WallPayload(x1, z1, x2, z2, height))).NewId("segment").ToString();

        /// <summary>A 6 x 4 m box of walls; returns the bottom wall's ID.</summary>
        private static string Box(CommandCoordinator c, long rightHeight = 2700)
        {
            string bottom = Wall(c, 0, 0, 6000, 0);
            Wall(c, 6000, 0, 6000, 4000, rightHeight);
            Wall(c, 6000, 4000, 0, 4000);
            Wall(c, 0, 4000, 0, 0);
            return bottom;
        }

        private const string Flat = "{\"roofType\":\"flat\",\"overhangMm\":\"0\",\"thicknessMm\":\"200\"}";
        private static string Gable(string axis = "X", string rise = "1500") =>
            "{\"roofType\":\"gable\",\"overhangMm\":\"0\",\"thicknessMm\":\"200\",\"ridgeAxis\":\"" + axis + "\",\"riseMm\":\"" + rise + "\"}";

        private static string Roof(string footprint, string parameters, string building = Bld) =>
            "{\"buildingId\":\"" + building + "\",\"footprint\":" + footprint + ",\"definitionRef\":{\"id\":\"game.base.roof.tile\",\"version\":1},\"parameters\":" + parameters + "}";

        private static readonly string BoxFootprint = Points(0, 0, 6000, 0, 6000, 4000, 0, 4000);

        [Fact]
        public void STR_T01_FlatRoofOnABoxOfWallsAndNotWithoutThem()
        {
            var c = Coordinator();
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.AddRoof, Roof(BoxFootprint, Flat)).Code);
            Box(c);
            var id = new PlanningContext(Ok(c, ConstructionModule.AddRoof, Roof(BoxFootprint, Flat))).NewId("roof");
            Assert.True(new WorldIndex(c.Current.Scene).TryGet(id, out var roof));
            Assert.Equal(EntityId.Parse(Bld), roof.OwnerId);
            Assert.Equal("flat", roof.Data.Get("parameters").Get("roofType").String);
        }

        [Fact]
        public void GEO_T12_GableFixtureAndUnsupportedFootprint()
        {
            var c = Coordinator();
            Box(c);
            Ok(c, ConstructionModule.AddRoof, Roof(BoxFootprint, Gable()));
            // GEO-T12-UNSUPPORTED: an L footprint cannot carry a gable.
            Assert.Equal(GeometryError.UnsupportedRoofFootprint, Rejected(c, ConstructionModule.AddRoof,
                Roof(Points(0, 0, 6000, 0, 6000, 2000, 3000, 2000, 3000, 4000, 0, 4000), Gable())).Code);
            // Run 2000 and rise 1000 give a slope of sqrt(5) m: not a whole number of mm, never rounded.
            Assert.Equal(GeometryError.NonIntegralDerivedLength, Rejected(c, ConstructionModule.AddRoof, Roof(BoxFootprint, Gable(rise: "1000"))).Code);
        }

        [Theory]
        [InlineData("{\"roofType\":\"dome\",\"overhangMm\":\"0\",\"thicknessMm\":\"200\"}", GeometryError.InvalidRoofParameters)]
        [InlineData("{\"roofType\":\"flat\",\"overhangMm\":\"0\"}", GeometryError.InvalidRoofParameters)]
        [InlineData("{\"roofType\":\"flat\",\"overhangMm\":\"0\",\"thicknessMm\":\"200\",\"color\":\"red\"}", GeometryError.InvalidRoofParameters)]
        [InlineData("{\"roofType\":\"flat\",\"overhangMm\":\"300\",\"thicknessMm\":\"200\"}", GeometryError.OffsetNotSupported)]
        [InlineData("{\"roofType\":\"gable\",\"overhangMm\":\"0\",\"thicknessMm\":\"200\",\"ridgeAxis\":\"Y\",\"riseMm\":\"1500\"}", GeometryError.InvalidRoofParameters)]
        [InlineData("{\"roofType\":\"gable\",\"overhangMm\":\"0\",\"thicknessMm\":\"200\",\"ridgeAxis\":\"X\"}", GeometryError.InvalidRoofParameters)]
        [InlineData("\"flat\"", CommandError.ValidationFailed)]
        [InlineData("{\"roofType\":\"flat\",\"overhangMm\":\"0\",\"thicknessMm\":\"0\"}", GeometryError.InvalidRoofParameters)]
        [InlineData("{\"roofType\":\"gable\",\"overhangMm\":\"0\",\"thicknessMm\":\"200\",\"ridgeAxis\":\"X\",\"riseMm\":\"1500\",\"pitch\":\"1\"}", GeometryError.InvalidRoofParameters)]
        public void BadRoofParametersAreRejected(string parameters, string code)
        {
            var c = Coordinator();
            Box(c);
            Assert.Equal(code, Rejected(c, ConstructionModule.AddRoof, Roof(BoxFootprint, parameters)).Code);
        }

        [Fact]
        public void ClockwiseFootprintRunsAgainstTheWallsAndStillFits()
        {
            var c = Coordinator();
            Box(c);
            Ok(c, ConstructionModule.AddRoof, Roof(Points(0, 0, 0, 4000, 6000, 4000, 6000, 0), Flat));
        }

        [Fact]
        public void RoofNeedsOneWallHeightAllAround()
        {
            var c = Coordinator();
            Box(c, rightHeight: 3000);
            var e = Rejected(c, ConstructionModule.AddRoof, Roof(BoxFootprint, Flat));
            Assert.Equal(GeometryError.MissingSupport, e.Code);
            Assert.Equal("roof_not_on_walls", e.Detail);
        }

        [Fact]
        public void AGapInAnEaveWallLeavesTheRoofUnsupported()
        {
            var c = Coordinator();
            Wall(c, 0, 0, 2000, 0);
            Wall(c, 3000, 0, 6000, 0);
            Wall(c, 6000, 0, 6000, 4000);
            Wall(c, 6000, 4000, 0, 4000);
            Wall(c, 0, 4000, 0, 0);
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.AddRoof, Roof(BoxFootprint, Flat)).Code);
            // A wall that only starts on the eave line does not close the gap, even if its shadow on the line would.
            Wall(c, 2000, 0, 3000, 1000);
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.AddRoof, Roof(BoxFootprint, Flat)).Code);
            Wall(c, 2000, 0, 3000, 0);
            Ok(c, ConstructionModule.AddRoof, Roof(BoxFootprint, Flat));
        }

        [Fact]
        public void STR_T02_T03_InnerWallCanGoCarryingWallCannot()
        {
            var c = Coordinator();
            string bottom = Box(c);
            string inner = Wall(c, 3000, 0, 3000, 4000); // splits the bottom and top walls; the roof edges stay covered by the parts
            Ok(c, ConstructionModule.AddRoof, Roof(BoxFootprint, Flat));
            Ok(c, ConstructionModule.RemoveElement, "{\"entityId\":\"" + inner + "\",\"resolution\":\"reject_dependencies\"}");
            var e = Rejected(c, ConstructionModule.RemoveElement, "{\"entityId\":\"" + bottom + "\",\"resolution\":\"reject_dependencies\"}");
            Assert.Equal(GeometryError.MissingSupport, e.Code);
        }

        [Fact]
        public void UpdateRoofRechecksShapeAndSupport()
        {
            var c = Coordinator();
            Box(c);
            string id = new PlanningContext(Ok(c, ConstructionModule.AddRoof, Roof(BoxFootprint, Flat))).NewId("roof").ToString();
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.UpdateRoof,
                "{\"roofId\":\"" + id + "\",\"footprint\":" + Points(0, 0, 8000, 0, 8000, 4000, 0, 4000) + "}").Code);
            Assert.Equal(GeometryError.NonIntegralDerivedLength, Rejected(c, ConstructionModule.UpdateRoof,
                "{\"roofId\":\"" + id + "\",\"parameters\":" + Gable("Z", "1000") + "}").Code);
            Ok(c, ConstructionModule.UpdateRoof, "{\"roofId\":\"" + id + "\",\"parameters\":" + Gable() + "}");
            Assert.True(new WorldIndex(c.Current.Scene).TryGet(EntityId.Parse(id), out var roof));
            Assert.Equal("gable", roof.Data.Get("parameters").Get("roofType").String);
            Assert.Equal(CommandError.ValidationFailed, Rejected(c, ConstructionModule.UpdateRoof, "{\"roofId\":\"" + id + "\"}").Code);
            Assert.Equal(CommandError.ValidationFailed, Rejected(c, ConstructionModule.UpdateRoof, "{\"roofId\":\"" + Lvl + "\",\"parameters\":" + Flat + "}").Code);
            Assert.Equal(CommandError.ValidationFailed, Rejected(c, ConstructionModule.AddRoof, Roof(BoxFootprint, Flat, building: Lvl)).Code);
            Ok(c, ConstructionModule.RemoveElement, "{\"entityId\":\"" + id + "\",\"resolution\":\"reject_dependencies\"}");
            Assert.DoesNotContain(c.Current.Scene.Entities, x => x.Kind == EntityKinds.Roof);
        }

        private static string Slab(string role, long elevation) =>
            "{\"levelId\":\"" + Lvl + "\",\"polygon\":" + BoxFootprint + ",\"holes\":[],\"thicknessMm\":\"200\"," +
            "\"definitionRef\":{\"id\":\"game.base.ceiling\",\"version\":1},\"elevationMm\":\"" + elevation + "\",\"role\":\"" + role + "\"}";

        [Fact]
        public void OverheadSlabRestsOnWallTops()
        {
            var c = Coordinator();
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.AddSlab, Slab("overhead", 2900)).Code);
            Box(c);
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.AddSlab, Slab("overhead", 2800)).Code); // bottom 2600
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.AddSlab, Slab("interlevel", 3000)).Code); // bottom 2800
            Ok(c, ConstructionModule.AddSlab, Slab("overhead", 2900)); // bottom 2700 = wall top
            Ok(c, ConstructionModule.AddSlab, Slab("floor", 0));      // floors are not carried by walls
        }

        [Fact]
        public void WallTopsIncludeTheLevelElevation()
        {
            var c = Coordinator(levelElevation: 500);
            Box(c);
            Assert.Equal(GeometryError.MissingSupport, Rejected(c, ConstructionModule.AddSlab, Slab("overhead", 2900)).Code);
            Ok(c, ConstructionModule.AddSlab, Slab("overhead", 3400)); // bottom 3200 = 500 + 2700
        }
    }
}
