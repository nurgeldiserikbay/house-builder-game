using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;
using HouseBuilder.Modules.Construction.Domain;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>IMP-16: openings and slabs through commands (GEO-05/06, GEO-T08, GEO-T10, GEO-T16, GEO-T17).</summary>
    public class OpeningSlabTests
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

        private static ProjectState World()
        {
            string json =
                "{\"worldId\":\"" + Root + "\",\"schemaVersion\":1,\"revision\":\"0\",\"modeId\":\"creative\",\"catalogLock\":[]," +
                "\"scene\":{\"worldId\":\"" + Root + "\",\"entities\":[" +
                "{\"entityId\":\"" + Prop + "\",\"kind\":\"property\",\"ownerId\":\"" + Root + "\",\"origin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"}," +
                "\"boundaryPolygon\":" + Points(0, 0, 20000, 0, 20000, 20000, 0, 20000) + ",\"terrainId\":\"" + Terr + "\",\"components\":[]}," +
                "{\"entityId\":\"" + Terr + "\",\"kind\":\"terrain\",\"ownerId\":\"" + Prop + "\",\"baseElevationMm\":\"0\",\"components\":[]}," +
                "{\"entityId\":\"" + Bld + "\",\"kind\":\"building\",\"ownerId\":\"" + Prop + "\",\"localOrigin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"},\"components\":[]}," +
                "{\"entityId\":\"" + Lvl + "\",\"kind\":\"level\",\"ownerId\":\"" + Bld + "\",\"elevationMm\":\"0\",\"heightMm\":\"2700\",\"components\":[]}" +
                TestWorlds.Foundation(Bld) +
                "],\"inventory\":[],\"wallets\":[],\"moduleStates\":[]}," +
                "\"orders\":[],\"questStates\":[],\"rewardClaims\":[],\"dedupFloorRevision\":\"0\",\"appliedCommands\":[],\"ledger\":[]," +
                "\"undoHistory\":[],\"redoHistory\":[],\"moduleManifest\":[],\"unlocks\":[]}";
            var r = ProjectStateCodec.Parse(json);
            Assert.True(r.IsOk, r.Error?.ToString());
            return r.Value;
        }

        private static string Points(params long[] xz)
        {
            var parts = new List<string>();
            for (int i = 0; i < xz.Length; i += 2) parts.Add("{\"xMm\":\"" + xz[i] + "\",\"zMm\":\"" + xz[i + 1] + "\"}");
            return "[" + string.Join(",", parts) + "]";
        }

        private static CommandCoordinator Coordinator()
        {
            var comp = ModuleComposition.Build(new IGameModule[] { new ConstructionGameModule() }, new ModuleVersion(1, 0, 0), out var d);
            Assert.True(comp != null, string.Join(",", d));
            return comp.CreateCoordinator(World(), new MemoryStore());
        }

        private static int _next = 0xc00;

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

        private static string WallId(CommandCoordinator c, EntityId command) => new PlanningContext(command).NewId("segment").ToString();

        private static EntityId BuildWall(CommandCoordinator c, long x1, long z1, long x2, long z2, long height = 2800) =>
            Ok(c, ConstructionModule.BuildWall,
                "{\"levelId\":\"" + Lvl + "\",\"start\":{\"xMm\":\"" + x1 + "\",\"zMm\":\"" + z1 + "\"},\"end\":{\"xMm\":\"" + x2 + "\",\"zMm\":\"" + z2 + "\"}," +
                "\"definitionRef\":{\"id\":\"game.base.wall.basic\",\"version\":1},\"thicknessMm\":\"200\",\"heightMm\":\"" + height + "\"}");

        private static string Opening(string wall, long offset, long width, long sill, long height) =>
            "{\"wallId\":\"" + wall + "\",\"definitionRef\":{\"id\":\"game.base.window\",\"version\":1},\"offsetMm\":\"" + offset + "\"," +
            "\"widthMm\":\"" + width + "\",\"sillMm\":\"" + sill + "\",\"heightMm\":\"" + height + "\"}";

        private static string OpeningId(EntityId command) => new PlanningContext(command).NewId("opening").ToString();

        // ---- openings -----------------------------------------------------------------------------------------------

        public static IEnumerable<object[]> OpeningCases =>
            Fixtures.Ids("structures.v1.json").Where(id => Fixtures.Case("structures.v1.json", (string)id[0]).GetProperty("kind").GetString() == "openings");

        /// <summary>GEO-T08 fixtures as commands: openings are added one by one; an invalid case fails on the last one.</summary>
        [Theory]
        [MemberData(nameof(OpeningCases))]
        public void GEO_T08_FixtureThroughCommands(string id)
        {
            var fixture = Fixtures.Case("structures.v1.json", id);
            var exp = fixture.GetProperty("expected");
            var c = Coordinator();
            string wall = WallId(c, BuildWall(c, 0, 0, fixture.GetProperty("wallLengthMm").GetInt64(), 0, fixture.GetProperty("wallHeightMm").GetInt64()));
            var openings = fixture.GetProperty("openings").EnumerateArray().ToList();
            for (int i = 0; i < openings.Count; i++)
            {
                var o = openings[i];
                string payload = Opening(wall, o.GetProperty("offsetMm").GetInt64(), o.GetProperty("widthMm").GetInt64(),
                    o.GetProperty("sillMm").GetInt64(), o.GetProperty("heightMm").GetInt64());
                if (exp.GetProperty("valid").GetBoolean() || i < openings.Count - 1) Ok(c, ConstructionModule.AddOpening, payload);
                else Assert.Equal(exp.GetProperty("error").GetString(), Rejected(c, ConstructionModule.AddOpening, payload).Code);
            }
        }

        [Fact]
        public void OpeningOnADiagonalWallUsesTheExactLength()
        {
            var c = Coordinator();
            string wall = WallId(c, BuildWall(c, 0, 0, 3000, 1000)); // length sqrt(10^7) ~ 3162.28 mm
            Assert.Equal(GeometryError.OpeningOutsideWall, Rejected(c, ConstructionModule.AddOpening, Opening(wall, 0, 3163, 0, 2100)).Code);
            Ok(c, ConstructionModule.AddOpening, Opening(wall, 0, 3162, 0, 2100));
        }

        [Fact]
        public void OpeningExactlyAsLongAsAWallJustOverAWholeLengthIsRejected()
        {
            // (408,408): length^2 = 332928, and 577^2 = 332929 is one more: a 577 mm opening is 1 mm^2 too long.
            var c = Coordinator();
            string wall = WallId(c, BuildWall(c, 0, 0, 408, 408));
            Assert.Equal(GeometryError.OpeningOutsideWall, Rejected(c, ConstructionModule.AddOpening, Opening(wall, 0, 577, 0, 2100)).Code);
            Ok(c, ConstructionModule.AddOpening, Opening(wall, 0, 576, 0, 2100));
        }

        [Fact]
        public void OpeningTallerThanTheWallIsRejected()
        {
            var c = Coordinator();
            string wall = WallId(c, BuildWall(c, 0, 0, 4000, 0, height: 2500));
            Assert.Equal(GeometryError.OpeningOutsideWall, Rejected(c, ConstructionModule.AddOpening, Opening(wall, 500, 900, 500, 2001)).Code);
            Ok(c, ConstructionModule.AddOpening, Opening(wall, 500, 900, 500, 2000));
        }

        [Fact]
        public void MoveAndUpdateRecheckTheWholeWall()
        {
            var c = Coordinator();
            string wall = WallId(c, BuildWall(c, 0, 0, 6000, 0));
            string door = OpeningId(Ok(c, ConstructionModule.AddOpening, Opening(wall, 500, 900, 0, 2100)));
            string window = OpeningId(Ok(c, ConstructionModule.AddOpening, Opening(wall, 3000, 1200, 900, 1000)));

            Assert.Equal(GeometryError.OpeningConflict,
                Rejected(c, ConstructionModule.MoveOpening, "{\"openingId\":\"" + door + "\",\"offsetMm\":\"2500\"}").Code);
            Ok(c, ConstructionModule.MoveOpening, "{\"openingId\":\"" + door + "\",\"offsetMm\":\"1000\"}");
            Assert.True(new WorldIndex(c.Current.Scene).TryGet(EntityId.Parse(door), out var moved));
            Assert.Equal("1000", moved.Data.Get("offsetMm").String);

            Assert.Equal(GeometryError.OpeningOutsideWall,
                Rejected(c, ConstructionModule.UpdateOpening, "{\"openingId\":\"" + window + "\",\"widthMm\":\"3001\"}").Code);
            Ok(c, ConstructionModule.UpdateOpening, "{\"openingId\":\"" + window + "\",\"widthMm\":\"3000\",\"sillMm\":\"800\"}");
            Assert.True(new WorldIndex(c.Current.Scene).TryGet(EntityId.Parse(window), out var updated));
            Assert.Equal("3000", updated.Data.Get("widthMm").String);
            Assert.Equal("800", updated.Data.Get("sillMm").String);
            Assert.Equal("3000", updated.Data.Get("offsetMm").String);

            // Removing the opening frees the wall for removal.
            Assert.Equal(CommandError.DependencyUnresolved,
                Rejected(c, ConstructionModule.RemoveElement, "{\"entityId\":\"" + wall + "\",\"resolution\":\"reject_dependencies\"}").Code);
            Ok(c, ConstructionModule.RemoveElement, "{\"entityId\":\"" + door + "\",\"resolution\":\"reject_dependencies\"}");
            Ok(c, ConstructionModule.RemoveElement, "{\"entityId\":\"" + window + "\",\"resolution\":\"reject_dependencies\"}");
            Ok(c, ConstructionModule.RemoveElement, "{\"entityId\":\"" + wall + "\",\"resolution\":\"reject_dependencies\"}");
            Assert.DoesNotContain(c.Current.Scene.Entities, e => e.Kind == EntityKinds.WallSegment || e.Kind == EntityKinds.Opening);
        }

        [Fact]
        public void ShorteningAWallUnderAnOpeningIsCaughtByTheRule()
        {
            var c = Coordinator();
            string wall = WallId(c, BuildWall(c, 0, 0, 6000, 0));
            Ok(c, ConstructionModule.AddOpening, Opening(wall, 4000, 900, 0, 2100));
            var index = new WorldIndex(c.Current.Scene);
            Assert.True(index.TryGet(EntityId.Parse(wall), out var w));
            Assert.True(index.TryGet(w.Reference(ReferenceRoles.EndNode), out var endNode));
            var moved = endNode.Data.With("xMm", DataValue.Of("4500"));
            var proposed = c.Current.WithSceneEntities(c.Current.Scene.Entities.Select(e => e.Id == endNode.Id ? moved : e.Data));
            var changes = ChangeSet.Normalize(new[]
            {
                new RecordChange(c.Current.Scene.ScopeId, "game.construction", ChangeSet.EntitiesCollection, endNode.Id, endNode.Data, moved),
            }, out _);
            Assert.Equal(GeometryError.OpeningOutsideWall, new OpeningRule().Validate(proposed, changes).Single().Code);
        }

        [Fact]
        public void StoredNegativeOffsetIsCaughtByTheRule()
        {
            var c = Coordinator();
            string wall = WallId(c, BuildWall(c, 0, 0, 6000, 0));
            string id = OpeningId(Ok(c, ConstructionModule.AddOpening, Opening(wall, 0, 900, 0, 2100)));
            Assert.True(new WorldIndex(c.Current.Scene).TryGet(EntityId.Parse(id), out var opening));
            var bad = opening.Data.With("offsetMm", DataValue.Of("-100"));
            var proposed = c.Current.WithSceneEntities(c.Current.Scene.Entities.Select(e => e.Id == opening.Id ? bad : e.Data));
            var changes = ChangeSet.Normalize(new[]
            {
                new RecordChange(c.Current.Scene.ScopeId, "game.construction", ChangeSet.EntitiesCollection, opening.Id, opening.Data, bad),
            }, out _);
            Assert.Equal(GeometryError.OpeningOutsideWall, new OpeningRule().Validate(proposed, changes).Single().Code);
        }

        [Fact]
        public void BadOpeningPayloadsAreRejected()
        {
            var c = Coordinator();
            string wall = WallId(c, BuildWall(c, 0, 0, 6000, 0));
            string door = OpeningId(Ok(c, ConstructionModule.AddOpening, Opening(wall, 500, 900, 0, 2100)));
            string Code(string type, string payload) => c.Preview(Cmd(c, type, payload)).Errors.Single().Code;
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.AddOpening, Opening(Lvl, 0, 900, 0, 2100)));
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.AddOpening, Opening(wall, 0, 0, 0, 2100)));
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.AddOpening, Opening(wall, -1, 900, 0, 2100)));
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.AddOpening, Opening(wall, 0, 900, 0, 2100).Replace(",\"sillMm\":\"0\"", "")));
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.MoveOpening, "{\"openingId\":\"" + door + "\"}"));
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.MoveOpening, "{\"openingId\":\"" + wall + "\",\"offsetMm\":\"0\"}"));
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.UpdateOpening, "{\"openingId\":\"" + door + "\"}"));
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.UpdateOpening, "{\"openingId\":\"" + door + "\",\"heightMm\":\"0\"}"));
            // update_opening does not take an offset, move_opening does not take a width.
            Assert.Equal(CommandError.ValidationFailed, Code(ConstructionModule.UpdateOpening, "{\"openingId\":\"" + door + "\",\"offsetMm\":\"100\"}"));
        }

        // ---- slabs ------------------------------------------------------------------------------------------------------

        private static string Slab(string polygon, string holes = "[]", string role = "floor", string level = Lvl) =>
            "{\"levelId\":\"" + level + "\",\"polygon\":" + polygon + ",\"holes\":" + holes + ",\"thicknessMm\":\"200\"," +
            "\"definitionRef\":{\"id\":\"game.base.floor.wood\",\"version\":1},\"elevationMm\":\"0\",\"role\":\"" + role + "\"}";

        private static string Json(JsonElement ring) =>
            Points(ring.EnumerateArray().SelectMany(p => new[] { p[0].GetInt64(), p[1].GetInt64() }).ToArray());

        [Fact]
        public void GEO_T10_SlabWithAHoleFromTheFixture()
        {
            var f = Fixtures.Case("structures.v1.json", "GEO-T10");
            var c = Coordinator();
            var cmd = Ok(c, ConstructionModule.AddSlab, Slab(Json(f.GetProperty("outer")),
                "[" + string.Join(",", f.GetProperty("holes").EnumerateArray().Select(Json)) + "]"));
            Assert.True(new WorldIndex(c.Current.Scene).TryGet(new PlanningContext(cmd).NewId("slab"), out var slab));
            Assert.Equal(EntityId.Parse(Lvl), slab.OwnerId);
            Assert.Equal("floor", slab.Data.Get("role").String);
            Assert.Single(slab.Data.Get("holes").Items);
        }

        [Fact]
        public void GEO_T16_T17_BadSlabShapesAreRejected()
        {
            var c = Coordinator();
            string square = Points(0, 0, 6000, 0, 6000, 4000, 0, 4000);
            Assert.Equal(GeometryError.InvalidPolygon, Rejected(c, ConstructionModule.AddSlab, Slab(Points(0, 0, 6000, 4000, 6000, 0, 0, 4000))).Code);
            Assert.Equal(GeometryError.InvalidHole, Rejected(c, ConstructionModule.AddSlab, Slab(square, "[" + Points(0, 1000, 2000, 1000, 2000, 2000) + "]")).Code);
            Assert.Equal(GeometryError.InvalidHole, Rejected(c, ConstructionModule.AddSlab, Slab(square, "[" + Points(7000, 1000, 8000, 1000, 8000, 2000) + "]")).Code);
            Assert.Equal(CommandError.ValidationFailed, Rejected(c, ConstructionModule.AddSlab, Slab(square, role: "wall")).Code);
            Assert.Equal(CommandError.ValidationFailed, Rejected(c, ConstructionModule.AddSlab, Slab(square, level: Bld)).Code);
        }

        [Fact]
        public void UpdateSlabRevalidatesTheWholeShapeAndRemoveWorks()
        {
            var c = Coordinator();
            string id = new PlanningContext(Ok(c, ConstructionModule.AddSlab, Slab(Points(0, 0, 6000, 0, 6000, 4000, 0, 4000)))).NewId("slab").ToString();
            Ok(c, ConstructionModule.UpdateSlab, "{\"slabId\":\"" + id + "\",\"holes\":[" + Points(1000, 1000, 2000, 1000, 2000, 2000) + "]}");
            // Shrinking the outer ring so that the existing hole touches it is rejected as a whole.
            Assert.Equal(GeometryError.InvalidHole, Rejected(c, ConstructionModule.UpdateSlab,
                "{\"slabId\":\"" + id + "\",\"polygon\":" + Points(0, 0, 2000, 0, 2000, 4000, 0, 4000) + "}").Code);
            Ok(c, ConstructionModule.UpdateSlab, "{\"slabId\":\"" + id + "\",\"thicknessMm\":\"250\"}");
            Assert.True(new WorldIndex(c.Current.Scene).TryGet(EntityId.Parse(id), out var slab));
            Assert.Equal("250", slab.Data.Get("thicknessMm").String);
            Assert.Single(slab.Data.Get("holes").Items);
            Assert.Equal(CommandError.ValidationFailed, Rejected(c, ConstructionModule.UpdateSlab, "{\"slabId\":\"" + id + "\"}").Code);
            Assert.Equal(CommandError.ValidationFailed, Rejected(c, ConstructionModule.UpdateSlab, "{\"slabId\":\"" + Lvl + "\",\"thicknessMm\":\"100\"}").Code);
            Ok(c, ConstructionModule.RemoveElement, "{\"entityId\":\"" + id + "\",\"resolution\":\"reject_dependencies\"}");
            Assert.DoesNotContain(c.Current.Scene.Entities, e => e.Kind == EntityKinds.Slab);
        }
    }
}
