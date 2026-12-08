using System.Collections.Generic;
using System.Linq;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Catalog;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;
using HouseBuilder.Modules.Construction.Domain;
using HouseBuilder.Modules.Landscape.Domain;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>IMP-13: exact footprint containment and yard commands on a flat plot (LAND-02, LAND-09, LAND-T01/T02/T16/T17).</summary>
    public class LandscapeTests
    {
        private const string Root = "00000000-0000-4000-8000-000000000001";
        private const string Prop = "00000000-0000-4000-8000-000000000073"; // the property ID used by the docs command fixtures
        private const string Terr = "00000000-0000-4000-8000-000000000003";
        private static readonly EntityId Actor = EntityId.Parse("00000000-0000-4000-8000-000000000072");

        private static List<Point2> Ring(params long[] xz)
        {
            var r = new List<Point2>();
            for (int i = 0; i < xz.Length; i += 2) r.Add(new Point2(xz[i], xz[i + 1]));
            return r;
        }

        private static readonly List<Point2> Square = Ring(0, 0, 10000, 0, 10000, 10000, 0, 10000);

        /// <summary>L-shape: the square minus its top-right quarter (reflex corner at 5000,5000).</summary>
        private static readonly List<Point2> LShape = Ring(0, 0, 10000, 0, 10000, 5000, 5000, 5000, 5000, 10000, 0, 10000);

        // ---- geometry ---------------------------------------------------------------------------------------------

        [Fact]
        public void ClassifyPoints()
        {
            Assert.Equal(RingSide.Inside, Containment.Classify(Square, new Point2(1, 1)));
            Assert.Equal(RingSide.Boundary, Containment.Classify(Square, new Point2(0, 5000)));
            Assert.Equal(RingSide.Boundary, Containment.Classify(Square, new Point2(10000, 10000)));
            Assert.Equal(RingSide.Outside, Containment.Classify(Square, new Point2(10001, 5000)));
            Assert.Equal(RingSide.Outside, Containment.Classify(LShape, new Point2(7000, 7000)));
        }

        [Fact]
        public void PolygonInsideIncludingTouchingBoundary()
        {
            Assert.True(Containment.PathInside(Ring(1000, 1000, 4000, 1000, 4000, 4000), true, Square));
            Assert.True(Containment.PathInside(Square, true, Square)); // the whole plot
            Assert.True(Containment.PathInside(Ring(0, 0, 5000, 0, 5000, 5000, 0, 5000), true, LShape));
            Assert.False(Containment.PathInside(Ring(9000, 9000, 11000, 9000, 11000, 11000), true, Square));
        }

        [Fact]
        public void PolygonAcrossAConcaveNotchIsRejectedEvenWithAllVerticesInside()
        {
            // Every vertex lies inside the L, but the edge (8000,4000)->(4000,8000) passes through the missing quarter.
            var tri = Ring(1000, 1000, 8000, 4000, 4000, 8000);
            Assert.All(tri, p => Assert.NotEqual(RingSide.Outside, Containment.Classify(LShape, p)));
            Assert.False(Containment.PathInside(tri, true, LShape));
            // Running exactly along the two notch edges stays on the boundary and is accepted.
            Assert.True(Containment.PathInside(Ring(5000, 1000, 5000, 5000, 1000, 5000), true, LShape));
            // Endpoints inside and midpoint inside, but the segment cuts the notch corner between x=5000 and ~5529.
            Assert.Equal(RingSide.Inside, Containment.Classify(LShape, new Point2(2950, 6900)));
            Assert.False(Containment.PathInside(Ring(100, 9000, 5800, 4800), false, LShape));
            // A segment from one notch edge to the other through the notch is outside.
            Assert.False(Containment.PathInside(Ring(5000, 8000, 8000, 5000), false, LShape));
        }

        [Theory]
        [InlineData(2000, true)]  // 4 * 1000^2 == 2000^2: touches the boundary exactly
        [InlineData(2001, false)]
        public void BufferedPathUsesExactDistance(long width, bool expected) =>
            Assert.Equal(expected, Containment.BufferedPolylineInside(Ring(1000, 1000, 9000, 1000), width, Square));

        [Fact]
        public void BufferedPathFarOutsideThePlotIsRejected() =>
            Assert.False(Containment.BufferedPolylineInside(Ring(50000, 50000, 60000, 50000), 1000, Square));

        [Fact]
                public void BufferedPathNearAReflexCornerUsesTheCornerDistance()
        {
            // Path along z = 4000 ends at x = 6000: the reflex corner (5000,5000) is 1000 away (perpendicular), so
            // a 2000-wide path touches it and a 2001-wide one does not fit.
            var line = Ring(1000, 4000, 6000, 4000);
            Assert.True(Containment.BufferedPolylineInside(line, 2000, LShape));
            Assert.False(Containment.BufferedPolylineInside(line, 2001, LShape));
            // Diagonal approach: from (4000,4000) the corner is sqrt(2)*1000 ~ 1414.2 away; the start is 2500 from every edge.
            var diag = Ring(2500, 2500, 4000, 4000);
            Assert.True(Containment.BufferedPolylineInside(diag, 2828, LShape));  // 4*2e6 = 8,000,000 >= 7,997,584
            Assert.False(Containment.BufferedPolylineInside(diag, 2829, LShape)); // 8,003,241 > 8,000,000
        }

        // ---- module ---------------------------------------------------------------------------------------------------

        private sealed class MemoryStore : IProjectCommitStore
        {
            public StoreOutcome Commit(ProjectState proposed, ulong expectedRevision) => StoreOutcome.Durable;
        }

        private static DataValue Parse(string json)
        {
            Assert.True(CanonicalJson.TryParse(json, out var v, out var e), e);
            return v;
        }

        private static string Boundary(IEnumerable<Point2> ring) =>
            "[" + string.Join(",", ring.Select(p => "{\"xMm\":\"" + p.X + "\",\"zMm\":\"" + p.Z + "\"}")) + "]";

        private static ProjectState World(IEnumerable<Point2> boundary = null)
        {
            string json =
                "{\"worldId\":\"" + Root + "\",\"schemaVersion\":1,\"revision\":\"0\",\"modeId\":\"creative\",\"catalogLock\":[]," +
                "\"scene\":{\"worldId\":\"" + Root + "\",\"entities\":[" +
                "{\"entityId\":\"" + Prop + "\",\"kind\":\"property\",\"ownerId\":\"" + Root + "\",\"origin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"}," +
                "\"boundaryPolygon\":" + Boundary(boundary ?? Square) + ",\"terrainId\":\"" + Terr + "\",\"components\":[]}," +
                "{\"entityId\":\"" + Terr + "\",\"kind\":\"terrain\",\"ownerId\":\"" + Prop + "\",\"baseElevationMm\":\"0\",\"components\":[]}" +
                "],\"inventory\":[],\"wallets\":[],\"moduleStates\":[]}," +
                "\"orders\":[],\"questStates\":[],\"rewardClaims\":[],\"dedupFloorRevision\":\"0\",\"appliedCommands\":[],\"ledger\":[]," +
                "\"undoHistory\":[],\"redoHistory\":[],\"moduleManifest\":[],\"unlocks\":[]}";
            var r = ProjectStateCodec.Parse(json);
            Assert.True(r.IsOk, r.Error?.ToString());
            return r.Value;
        }

        private static string Def(string id, string kind, string components = "[]") =>
            "{\"id\":\"" + id + "\",\"version\":1,\"schemaVersion\":1,\"kindId\":\"" + kind + "\",\"categoryId\":\"yard.root\"," +
            "\"localizationKey\":\"item.x\",\"components\":" + components + ",\"assetRefs\":{}}";

        private static string Profile(string width) =>
            "[{\"typeId\":\"game.landscape.linear_profile\",\"schemaVersion\":1,\"payload\":{\"widthMm\":\"" + width + "\"}}]";

        private static (ModuleComposition composition, CatalogBuildResult catalog) Setup(string pathWidth = "1000")
        {
            ContentCatalog active = ContentCatalog.Empty;
            var comp = ModuleComposition.Build(new IGameModule[] { new ConstructionGameModule(), new LandscapeModule(() => active) },
                new ModuleVersion(1, 0, 0), out var d);
            Assert.True(comp != null, string.Join(",", d));
            var issues = new List<CatalogIssue>();
            var pack = CatalogCodec.DecodePack(Parse(
                "{\"packId\":\"game.base\",\"version\":\"1.0.0\",\"schemaVersion\":1,\"appApiRange\":\"1.x\",\"requiredModules\":{\"game.landscape\":\"^1.0.0\"}," +
                "\"requiredPacks\":{},\"definitions\":[" +
                Def("game.base.ground.grass", LandscapeModule.GroundKind) + "," +
                Def("game.base.path.stone", LandscapeModule.PathKind, Profile(pathWidth)) + "," +
                Def("game.base.fence.wood", LandscapeModule.FenceKind, Profile("100")) + "," +
                Def("game.base.path.noprofile", LandscapeModule.PathKind) +
                "],\"platformArtifacts\":[],\"locales\":[\"en\"],\"licenseManifest\":[]}"), issues);
            Assert.True(pack != null, string.Join(",", issues));
            var taxonomy = CatalogCodec.DecodeTaxonomy(Parse("{\"categories\":[{\"categoryId\":\"yard.root\",\"localizationKey\":\"c\",\"sortOrder\":0,\"tags\":[]}]}"), issues);
            var built = CatalogBuilder.Build(new[] { pack }, taxonomy, comp.Registry, new ModuleVersion(1, 0, 0));
            if (built.IsOk) active = built.Catalog;
            return (comp, built);
        }

        private static CommandCoordinator Coordinator(IEnumerable<Point2> boundary = null)
        {
            var (comp, catalog) = Setup();
            Assert.True(catalog.IsOk, string.Join(",", catalog.Issues));
            return comp.CreateCoordinator(World(boundary), new MemoryStore());
        }

        private static int _next = 0x700;

        private static CommandEnvelope Cmd(CommandCoordinator c, string type, string payload) =>
            CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-" + (_next++).ToString("x12")), Actor, type,
                c.Current.Revision, c.Current.Revision, Parse(payload));

        private static string Points(params long[] xz) => Boundary(Ring(xz));

        private static string PathPayload(string points, string def = "game.base.path.stone") =>
            "{\"propertyId\":\"" + Prop + "\",\"definitionRef\":{\"id\":\"" + def + "\",\"version\":1},\"points\":" + points + "}";

        private static string Paint(string region) =>
            "{\"propertyId\":\"" + Prop + "\",\"materialDefinitionRef\":{\"id\":\"game.base.ground.grass\",\"version\":1},\"region\":" + region + "}";

        private static IEnumerable<WorldEntity> Yard(CommandCoordinator c, string type) =>
            c.Current.Scene.Entities.Where(e => e.Kind == EntityKinds.Extension && e.Data.Get("typeId").String == type);

        [Fact]
        public void DocsCommandFixturesRunAgainstAPlot()
        {
            // The fixture path runs from (0,0) to (2000,0) and is 1000 mm wide, so the plot is centred on the origin.
            var c = Coordinator(Ring(-5000, -5000, 5000, -5000, 5000, 5000, -5000, 5000));
            foreach (var (file, type) in new[] { ("gameplay-ground.valid.json", LandscapeModule.GroundRegionType), ("gameplay-path.valid.json", LandscapeModule.PathType) })
            {
                var cmd = CommandEnvelope.Decode(Parse(Fixtures.Text("Fixtures", "docs", "schema", file)));
                Assert.NotNull(cmd);
                // The fixtures share one command ID, so give each a fresh ID at the current revision.
                var fresh = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-" + (_next++).ToString("x12")), cmd.ActorId, cmd.TypeId,
                    c.Current.Revision, c.Current.Revision, cmd.Payload);
                var r = c.Commit(fresh, c.Preview(fresh).Token);
                Assert.Equal(CommitStatus.Committed, r.Status);
                Assert.Single(Yard(c, type));
            }
            var path = Yard(c, LandscapeModule.PathType).Single();
            Assert.Equal("1000", path.Data.Get("payload").Get("widthMm").String);
            Assert.Equal(EntityId.Parse(Prop), path.OwnerId);
            Assert.Empty(WorldInvariants.Check(c.Current));

            var shortCmd = CommandEnvelope.Decode(Parse(Fixtures.Text("Fixtures", "docs", "schema", "gameplay-path-short.invalid.json")));
            var preview = c.Preview(CommandEnvelope.Create(shortCmd.CommandId, shortCmd.ActorId, shortCmd.TypeId, c.Current.Revision, c.Current.Revision, shortCmd.Payload));
            Assert.Equal(LandscapeError.InvalidPolyline, preview.Errors.Single().Code);
        }

        [Fact]
        public void PathWithPivotInsideButFootprintOutsideIsRejected()
        {
            var c = Coordinator();
            // Starts well inside; the end is inside too, but 300 mm from the edge while the path is 1000 mm wide (LAND-T17).
            var cmd = Cmd(c, LandscapeModule.BuildPath, PathPayload(Points(5000, 5000, 9700, 5000)));
            var e = c.Preview(cmd).Errors.Single();
            Assert.Equal(LandscapeError.OutsideProperty, e.Code);
            Assert.Equal(LandscapeModule.PathType, e.Detail);
            // 500 mm clearance is exactly half the width: accepted.
            var ok = Cmd(c, LandscapeModule.BuildPath, PathPayload(Points(5000, 5000, 9500, 5000)));
            Assert.Equal(CommitStatus.Committed, c.Commit(ok, c.Preview(ok).Token).Status);
        }

        [Fact]
        public void FenceUsesItsOwnWidth()
        {
            var c = Coordinator();
            var fence = Cmd(c, LandscapeModule.BuildFence, PathPayload(Points(50, 50, 9950, 50, 9950, 9950), "game.base.fence.wood"));
            Assert.Equal(CommitStatus.Committed, c.Commit(fence, c.Preview(fence).Token).Status);
            var tooClose = Cmd(c, LandscapeModule.BuildFence, PathPayload(Points(49, 100, 49, 900), "game.base.fence.wood"));
            Assert.Equal(LandscapeError.OutsideProperty, c.Preview(tooClose).Errors.Single().Code);
        }

        [Fact]
        public void PaintPolygonOutsideIsRejectedAtomically()
        {
            var c = Coordinator(LShape);
            string before = c.Current.ToCanonicalJson();
            var cmd = Cmd(c, LandscapeModule.PaintGround, Paint("{\"kind\":\"polygon\",\"vertices\":" + Points(1000, 1000, 8000, 4000, 4000, 8000) + "}"));
            var preview = c.Preview(cmd);
            Assert.Equal(LandscapeError.OutsideProperty, preview.Errors.Single().Code);
            Assert.Equal(CommitStatus.Rejected, c.Commit(cmd, preview.Token).Status);
            Assert.Equal(before, c.Current.ToCanonicalJson()); // LAND-T16
        }

        [Fact]
        public void PaintWholeReplacesAndPolygonsStackInLayers()
        {
            var c = Coordinator();
            void Run(string region)
            {
                var cmd = Cmd(c, LandscapeModule.PaintGround, Paint(region));
                Assert.Equal(CommitStatus.Committed, c.Commit(cmd, c.Preview(cmd).Token).Status);
            }

            Run("{\"kind\":\"whole\"}");
            Run("{\"kind\":\"polygon\",\"vertices\":" + Points(0, 0, 2000, 0, 2000, 2000) + "}");
            Run("{\"kind\":\"polygon\",\"vertices\":" + Points(0, 0, 3000, 0, 3000, 3000) + "}");
            // "whole" is layer 0; each polygon goes on top of the highest existing layer.
            Assert.Equal(new[] { "0", "1", "2" }, Yard(c, LandscapeModule.GroundRegionType)
                .Select(e => e.Data.Get("payload").Get("layer").String).OrderBy(x => x));
            Run("{\"kind\":\"whole\"}");
            Assert.Equal("whole", Yard(c, LandscapeModule.GroundRegionType).Single().Data.Get("payload").Get("region").Get("kind").String);

            // Undo brings back exactly the three earlier regions.
            string top = c.Current.Data.Get("undoHistory").Items.Last().Get("historyEntryId").String;
            var undo = Cmd(c, CommandCoordinator.UndoType, "{\"historyEntryId\":\"" + top + "\"}");
            Assert.Equal(CommitStatus.Committed, c.Commit(undo, c.Preview(undo).Token).Status);
            Assert.Equal(3, Yard(c, LandscapeModule.GroundRegionType).Count());
        }

        [Fact]
        public void BadRegionsDefinitionsAndPropertiesAreRejected()
        {
            var c = Coordinator();
            string Code(string type, string payload) => c.Preview(Cmd(c, type, payload)).Errors.Single().Code;

            Assert.Equal(LandscapeError.InvalidRegion, Code(LandscapeModule.PaintGround, Paint("{\"kind\":\"polygon\",\"vertices\":" + Points(0, 0, 1000, 1000, 1000, 0, 0, 1000) + "}")));
            Assert.Equal(LandscapeError.InvalidRegion, Code(LandscapeModule.PaintGround, Paint("{\"kind\":\"circle\"}")));
            Assert.Equal(LandscapeError.InvalidPolyline, Code(LandscapeModule.BuildPath, PathPayload(Points(0, 0, 0, 0, 100, 0))));
            Assert.Equal(LandscapeError.DefinitionNotFound, Code(LandscapeModule.BuildPath, PathPayload(Points(1000, 1000, 2000, 1000), "game.base.path.gold")));
            Assert.Equal(LandscapeError.DefinitionKindMismatch, Code(LandscapeModule.BuildPath, PathPayload(Points(1000, 1000, 2000, 1000), "game.base.fence.wood")));
            Assert.Equal(LandscapeError.DefinitionKindMismatch, Code(LandscapeModule.BuildPath, PathPayload(Points(1000, 1000, 2000, 1000), "game.base.path.noprofile")));
            Assert.Equal(LandscapeError.PropertyNotFound, Code(LandscapeModule.BuildPath, PathPayload(Points(1000, 1000, 2000, 1000)).Replace(Prop, Terr)));
        }

        [Fact]
        public void ShrinkingThePlotUnderAPathIsCaught()
        {
            var c = Coordinator();
            var cmd = Cmd(c, LandscapeModule.BuildPath, PathPayload(Points(1000, 1000, 9000, 1000)));
            Assert.Equal(CommitStatus.Committed, c.Commit(cmd, c.Preview(cmd).Token).Status);

            var property = c.Current.Scene.Entities.Single(e => e.Kind == EntityKinds.Property);
            var smaller = property.Data.With("boundaryPolygon", Parse(Boundary(Ring(0, 0, 5000, 0, 5000, 5000, 0, 5000))));
            var proposed = c.Current.WithSceneEntities(c.Current.Scene.Entities.Select(e => e.Id == property.Id ? smaller : e.Data));
            var changes = ChangeSet.Normalize(new[]
            {
                new RecordChange(c.Current.Scene.ScopeId, "game.landscape", ChangeSet.EntitiesCollection, property.Id, property.Data, smaller),
            }, out _);
            var errors = new YardContainmentRule().Validate(proposed, changes);
            Assert.Equal(LandscapeError.OutsideProperty, errors.Single().Code);
        }

        [Fact]
        public void CatalogRejectsABadLinearProfile()
        {
            var (_, catalog) = Setup(pathWidth: "0");
            Assert.False(catalog.IsOk);
            Assert.Contains(catalog.Issues, i => i.Code == CatalogError.ComponentInvalid && i.Subject.Contains("INVALID_WIDTH"));
        }
    }
}
