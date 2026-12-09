using System.Collections.Generic;
using System.Linq;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;
using HouseBuilder.Modules.Construction.Domain;
using HouseBuilder.Core.Projection;
using HouseBuilder.Modules.Construction.Projection;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>IMP-18: derived meshes (GEO-04..08, WM-03): triangulation, walls with openings, plates, roofs, Unity basis.</summary>
    public class ProjectionTests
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

        private static int _next = 0xf00;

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

        private static string WallPayload(long x1, long z1, long x2, long z2, long height = 2700, long thickness = 200) =>
            "{\"levelId\":\"" + Lvl + "\",\"start\":{\"xMm\":\"" + x1 + "\",\"zMm\":\"" + z1 + "\"},\"end\":{\"xMm\":\"" + x2 + "\",\"zMm\":\"" + z2 + "\"}," +
            "\"definitionRef\":{\"id\":\"game.base.wall.basic\",\"version\":1},\"thicknessMm\":\"" + thickness + "\",\"heightMm\":\"" + height + "\"}";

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

        private static List<Point2> Ring(params long[] xz)
        {
            var r = new List<Point2>();
            for (int i = 0; i < xz.Length; i += 2) r.Add(new Point2(xz[i], xz[i + 1]));
            return r;
        }

        private static readonly IReadOnlyList<IReadOnlyList<Point2>> NoHoles = new IReadOnlyList<Point2>[0];

        private static bool Contains(IReadOnlyList<Point2> ring, double x, double z)
        {
            bool c = false;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                if ((ring[i].Z > z) != (ring[j].Z > z) && x < (double)(ring[j].X - ring[i].X) * (z - ring[i].Z) / (ring[j].Z - ring[i].Z) + ring[i].X) c = !c;
            return c;
        }

        private static bool NearEdge((Point2 a, Point2 b, Point2 c) t, double x, double z)
        {
            bool Near(Point2 p, Point2 q)
            {
                double dx = q.X - p.X, dz = q.Z - p.Z;
                return System.Math.Abs(dx * (z - p.Z) - dz * (x - p.X)) / System.Math.Sqrt(dx * dx + dz * dz) < 0.5;
            }
            return Near(t.a, t.b) || Near(t.b, t.c) || Near(t.c, t.a);
        }

        private static bool InTriangle((Point2 a, Point2 b, Point2 c) t, double x, double z)
        {
            double S(Point2 p, Point2 q) => (q.X - p.X) * (z - p.Z) - (q.Z - p.Z) * (x - p.X);
            return S(t.a, t.b) > 0 && S(t.b, t.c) > 0 && S(t.c, t.a) > 0;
        }

        private static double TriArea2((Point2 a, Point2 b, Point2 c) t) => ExactMath.Cross(t.a, t.b, t.c);

        private static void AssertTriangulation(List<Point2> outer, IReadOnlyList<IReadOnlyList<Point2>> holes, int expectedTriangles)
        {
            var tris = Triangulator.Triangulate(outer, holes);
            Assert.NotNull(tris);
            foreach (var t in tris) Assert.True(TriArea2(t) > 0, "every triangle is counter-clockwise and not degenerate");
            Assert.Equal(PolygonRules.NetAreaWithHoles(outer, holes).Value * 2, (long)tris.Sum(TriArea2));
            Assert.Equal(expectedTriangles, tris.Count);
            // No overlaps and no gaps: sample points off the integer lattice lie in exactly one triangle inside the
            // polygon and in none outside it or inside a hole.
            for (double x = -311.3; x < 11000; x += 250)
                for (double z = -297.9; z < 9000; z += 233)
                {
                    if (tris.Any(t => NearEdge(t, x, z))) continue; // on a diagonal: either side is right
                    int inside = Contains(outer, x, z) ? 1 : 0;
                    foreach (var h in holes) if (Contains(h, x, z)) inside = 0;
                    Assert.True(inside == tris.Count(t => InTriangle(t, x, z)), "(" + x + "," + z + ") " + string.Join(" / ", holes.Select(hh => string.Join(";", hh))));
                }
            // Same input, same triangles (GEO-08 determinism).
            Assert.Equal(tris, Triangulator.Triangulate(outer, holes));
        }

        [Fact]
        public void GEO06_TriangulatesConvexConcaveAndClockwisePolygons()
        {
            AssertTriangulation(Ring(0, 0, 4000, 0, 4000, 3000, 0, 3000), NoHoles, 2);
            // L shape, clockwise input.
            AssertTriangulation(Ring(0, 0, 0, 4000, 2000, 4000, 2000, 2000, 4000, 2000, 4000, 0), NoHoles, 4);
            // Comb with three teeth: many reflex corners.
            AssertTriangulation(Ring(0, 0, 7000, 0, 7000, 3000, 6000, 3000, 6000, 1000, 5000, 1000, 5000, 3000, 4000, 3000, 4000, 1000,
                3000, 1000, 3000, 3000, 2000, 3000, 2000, 1000, 1000, 1000, 1000, 3000, 0, 3000), NoHoles, 14);
            // A straight vertex adds no triangle.
            AssertTriangulation(Ring(0, 0, 2000, 0, 4000, 0, 4000, 3000, 0, 3000), NoHoles, 2);
        }

        [Fact]
        public void GEO06_TriangulatesHolesSoTheAreaIsTheNetArea()
        {
            var outer = Ring(0, 0, 10000, 0, 10000, 8000, 0, 8000);
            AssertTriangulation(outer, new[] { Ring(2000, 2000, 4000, 2000, 4000, 4000, 2000, 4000) }, 8);
            // Two holes at the same height and a clockwise one: bridges must not cross each other.
            AssertTriangulation(outer, new[]
            {
                Ring(2000, 2000, 4000, 2000, 4000, 4000, 2000, 4000),
                Ring(8000, 2000, 6000, 2000, 6000, 4000, 8000, 4000),
                Ring(3000, 5000, 7000, 5000, 5000, 7000),
            }, 17);
            // Two holes whose nearest vertex is the same reflex corner of an L: the second bridge must use the copy of
            // that corner whose angle faces it.
            AssertTriangulation(Ring(0, 0, 10000, 0, 10000, 3000, 4000, 3000, 4000, 8000, 0, 8000),
                new[] { Ring(2500, 1500, 3000, 1500, 3000, 2000, 2500, 2000), Ring(2000, 4000, 2500, 4000, 2500, 4500, 2000, 4500) }, 16);
            // Hole beside a reflex corner of an L.
            AssertTriangulation(Ring(0, 0, 6000, 0, 6000, 3000, 3000, 3000, 3000, 6000, 0, 6000), new[] { Ring(1000, 1000, 2000, 1000, 2000, 2000, 1000, 2000) }, 10);
        }

        [Fact]
        public void GEO06_ManyHolesOnACoarseGridAlwaysTriangulateExactly()
        {
            // Seeded random layouts of square and triangular holes on a 500 mm grid: lots of shared lines, ties and
            // bridges that would cross another hole. Every layout must cover the net area exactly once.
            var rng = new System.Random(18);
            var outers = new[] { Ring(0, 0, 10000, 0, 10000, 8000, 0, 8000), Ring(0, 0, 10000, 0, 10000, 3000, 4000, 3000, 4000, 8000, 0, 8000) };
            for (int round = 0; round < 150; round++)
            {
                var outer = outers[round % 2];
                var holes = new List<IReadOnlyList<Point2>>();
                var used = new List<(long x0, long z0, long x1, long z1)>();
                int want = 1 + rng.Next(6);
                for (int tries = 0; tries < 200 && holes.Count < want; tries++)
                {
                    long x0 = 500 * (1 + rng.Next(17)), z0 = 500 * (1 + rng.Next(13)), w = 500 * (1 + rng.Next(3)), h = 500 * (1 + rng.Next(3));
                    long x1 = x0 + w, z1 = z0 + h;
                    if (x1 > 9500 || z1 > 7500 || (outer.Count == 6 && x1 > 3500 && z1 > 2500)) continue;
                    bool clash = false;
                    foreach (var u in used) if (x0 < u.x1 + 500 && u.x0 < x1 + 500 && z0 < u.z1 + 500 && u.z0 < z1 + 500) clash = true;
                    if (clash) continue;
                    used.Add((x0, z0, x1, z1));
                    holes.Add(rng.Next(3) == 0 ? Ring(x0, z0, x1, z0, x0, z1) : rng.Next(2) == 0 ? Ring(x0, z0, x1, z0, x1, z1, x0, z1) : Ring(x0, z0, x0, z1, x1, z1, x1, z0));
                }
                var tris = Triangulator.Triangulate(outer, holes);
                Assert.True(tris != null, "round " + round + " " + string.Join(" / ", holes.Select(hh => string.Join(";", hh))));
                int n = outer.Count;
                foreach (var hole in holes) n += hole.Count;
                AssertTriangulation(outer, holes, tris.Count);
                Assert.True(tris.Count <= n + 2 * holes.Count - 2, "round " + round);
            }
        }

        [Fact]
        public void GEO06_PlateIsAClosedSolidOfNetAreaTimesThickness()
        {
            var outer = Ring(0, 0, 10000, 0, 10000, 8000, 0, 8000);
            var holes = new[] { Ring(2000, 2000, 4000, 2000, 4000, 4000, 2000, 4000) };
            var mesh = Shapes.Plate(outer, holes, -300, 0);
            Assert.Equal(76_000_000, mesh.Area("top"));
            Assert.Equal(76_000_000, mesh.Area("bottom"));
            Assert.Equal(10000.0 * 300, mesh.Area("edge/0"));
            Assert.Equal(2000.0 * 300, mesh.Area("hole/0/edge/3"));
            Assert.Equal(76_000_000.0 * 300, Shapes.SignedVolume(mesh));
            Assert.All(mesh.Positions, p => Assert.InRange(p.Y, -300, 0));
            Assert.Equal(new[] { "top", "bottom", "edge/0", "edge/1", "edge/2", "edge/3", "hole/0/edge/0", "hole/0/edge/1", "hole/0/edge/2", "hole/0/edge/3" },
                mesh.Surfaces.Select(s => s.Key));
            // Clockwise input gives the same solid.
            var cw = Ring(0, 0, 0, 8000, 10000, 8000, 10000, 0);
            Assert.Equal(80_000_000.0 * 300, Shapes.SignedVolume(Shapes.Plate(cw, NoHoles, -300, 0)));
            Assert.Null(Shapes.Plate(outer, NoHoles, 0, 0));
        }

        private static WallHole Hole(string key, long offset, long width, long sill, long height) => new WallHole(key, new OpeningSpec(offset, width, sill, height));

        [Fact]
        public void GEO04_PlainWallIsABoxWithSidesFacingOut()
        {
            var mesh = Shapes.Wall(new Point2(0, 0), new Point2(5000, 0), 200, 0, 2700, new WallHole[0]);
            Assert.Equal(5000.0 * 2700 * 200, Shapes.SignedVolume(mesh));
            Assert.Equal(5000.0 * 2700, mesh.Area("side/a"));
            Assert.Equal(5000.0 * 2700, mesh.Area("side/b"));
            Assert.Equal(5000.0 * 200, mesh.Area("top"));
            Assert.Equal(200.0 * 2700, mesh.Area("end/start"));
            // Side a of a wall running +X faces -Z (Up x axis), at z = -100.
            var a = mesh.Surfaces.First(s => s.Key == "side/a");
            var p = mesh.Positions;
            int i = mesh.Indices[a.FirstIndex];
            var n = Vec3.Cross(p[mesh.Indices[a.FirstIndex + 1]] - p[i], p[mesh.Indices[a.FirstIndex + 2]] - p[i]);
            Assert.True(n.Z < 0 && n.X == 0 && n.Y == 0);
            Assert.Equal(-100, p[i].Z);
            Assert.Null(Shapes.Wall(new Point2(0, 0), new Point2(0, 0), 200, 0, 2700, new WallHole[0]));
        }

        [Fact]
        public void GEO05_OpeningsAreCutOutOfTheWall()
        {
            // Diagonal 3-4-5 wall on a raised level with a window, a door and a window right above the door.
            var holes = new[] { Hole("w", 500, 1000, 900, 1200), Hole("d", 2500, 900, 0, 2100), Hole("t", 2500, 900, 2300, 400) };
            var mesh = Shapes.Wall(new Point2(1000, 1000), new Point2(4000, 5000), 200, 3000, 2700, holes);
            long net = OpeningRules.ValidateAndNetSideArea(5000, 2700, holes.Select(h => h.Spec).ToList()).Value;
            Assert.Equal(net, mesh.Area("side/a"), 3);
            Assert.Equal(net, mesh.Area("side/b"), 3);
            Assert.Equal(net * 200.0, Shapes.SignedVolume(mesh), 1);
            Assert.Equal((5000 - 900) * 200.0, mesh.Area("bottom"), 3);
            Assert.Equal((5000 - 900) * 200.0, mesh.Area("top"), 3); // the top window reaches the wall top
            Assert.Equal(1200 * 200.0, mesh.Area("w/jamb/start"), 3);
            Assert.Equal(1000 * 200.0, mesh.Area("w/sill"), 3);
            Assert.Equal(900 * 200.0, mesh.Area("d/head"), 3);
            Assert.Equal(0, mesh.Area("d/sill"));
            Assert.Equal(0, mesh.Area("t/head")); // reaches the top of the wall
            Assert.All(mesh.Positions, p => Assert.InRange(p.Y, 3000, 5700));
        }

        [Fact]
        public void GEO05_OpeningAtTheWallEndLeavesNoEndFaceThere()
        {
            var mesh = Shapes.Wall(new Point2(0, 0), new Point2(3000, 0), 200, 0, 2700, new[] { Hole("d", 0, 900, 0, 2100), Hole("e", 2000, 1000, 1000, 1000) });
            Assert.Equal(600 * 200.0, mesh.Area("end/start"));
            Assert.Equal(1700 * 200.0, mesh.Area("end/end"));
            Assert.Equal(0, mesh.Area("d/jamb/start"));
            Assert.Equal(0, mesh.Area("e/jamb/end"));
            Assert.Equal(2100 * 200.0, mesh.Area("d/jamb/end"));
            // A full-height opening at the end leaves no end face at all, and no empty surface is listed.
            var open = Shapes.Wall(new Point2(0, 0), new Point2(3000, 0), 200, 0, 2700, new[] { Hole("g", 0, 900, 0, 2700) });
            Assert.DoesNotContain(open.Surfaces, x => x.Key == "end/start" || x.IndexCount == 0);
            Assert.Equal((3000.0 * 2700 - 900 * 2100 - 1000 * 1000) * 200, Shapes.SignedVolume(mesh), 1);
        }

        [Fact]
        public void GEO04_ExtensionLengthensTheWallPastItsNodes()
        {
            var mesh = Shapes.Wall(new Point2(0, 0), new Point2(4000, 0), 200, 0, 2700, new[] { Hole("w", 1000, 1000, 900, 1200) }, 100, 50);
            Assert.Equal(((4150.0 * 2700) - 1000 * 1200) * 200, Shapes.SignedVolume(mesh), 1);
            Assert.Equal(-100, mesh.Positions.Min(p => p.X));
            Assert.Equal(4050, mesh.Positions.Max(p => p.X));
            Assert.Equal(1000 * 200.0, mesh.Area("w/sill"));
        }

        [Fact]
        public void GEO07_GableIsTwoSlopesAndTwoGableEnds()
        {
            var rect = Ring(0, 0, 6000, 0, 6000, 4000, 0, 4000);
            var mesh = Shapes.Gable(rect, 'X', 1500, 2700);
            var gable = RoofRules.Gable(rect, 'X', 1500, 0).Value;
            Assert.Equal(gable.RoofAreaMm2, mesh.Area("slope/low") + mesh.Area("slope/high"), 3);
            Assert.Equal(6000.0 * 4000 / 2 * 1500, Shapes.SignedVolume(mesh), 1);
            Assert.Equal(4000.0 * 1500 / 2, mesh.Area("gable/start"));
            Assert.Equal(4200, mesh.Positions.Max(p => p.Y));
            Assert.Contains(new Vec3(0, 4200, 2000), mesh.Positions);
            var z = Shapes.Gable(rect, 'Z', 1500, 2700);
            Assert.Equal(6000.0 * 4000 / 2 * 1500, Shapes.SignedVolume(z), 1);
            Assert.Contains(new Vec3(3000, 4200, 0), z.Positions);
            Assert.Equal(6000.0 * 1500 / 2, z.Area("gable/end"));
            Assert.Null(Shapes.Gable(rect, 'X', 0, 2700));
        }

        [Fact]
        public void WM03_UnityBasisReflectsZScalesToMetresAndKeepsFacesOutward()
        {
            var mesh = Shapes.Wall(new Point2(0, 1000), new Point2(2000, 1000), 200, 0, 3000, new WallHole[0]);
            var pos = UnityBasis.Positions(mesh);
            var tri = UnityBasis.Triangles(mesh);
            Assert.Equal(mesh.Positions.Count * 3, pos.Length);
            Assert.Equal(mesh.Positions[0].X / 1000, pos[0], 6);
            Assert.Equal(mesh.Positions[0].Y / 1000, pos[1], 6);
            Assert.Equal(-mesh.Positions[0].Z / 1000, pos[2], 6);
            Assert.Equal(mesh.Indices[0], tri[0]);
            Assert.Equal(mesh.Indices[2], tri[1]);
            Assert.Equal(mesh.Indices[1], tri[2]);
            // Unity computes face normals as cross(b - a, c - a) in its own axes; for an outward mesh the divergence sum
            // stays positive and equals the volume in m^3.
            double v = 0;
            for (int i = 0; i < tri.Length; i += 3)
            {
                double[] P(int k) => new double[] { pos[k * 3], pos[k * 3 + 1], pos[k * 3 + 2] };
                var a = P(tri[i]);
                var b = P(tri[i + 1]);
                var c = P(tri[i + 2]);
                v += (a[0] * (b[1] * c[2] - b[2] * c[1]) - a[1] * (b[0] * c[2] - b[2] * c[0]) + a[2] * (b[0] * c[1] - b[1] * c[0])) / 6;
            }
            Assert.Equal(2.0 * 3.0 * 0.2, v, 5);
            Assert.Same(mesh.Surfaces, UnityBasis.Submeshes(mesh));
        }

        private static string Opening(string wall, long offset, long width, long sill, long height) =>
            "{\"wallId\":\"" + wall + "\",\"definitionRef\":{\"id\":\"game.base.door\",\"version\":1},\"offsetMm\":\"" + offset + "\"," +
            "\"widthMm\":\"" + width + "\",\"sillMm\":\"" + sill + "\",\"heightMm\":\"" + height + "\"}";

        private static string Slab(long elevation) =>
            "{\"levelId\":\"" + Lvl + "\",\"polygon\":" + BoxFootprint + ",\"holes\":[" + Points(1000, 1000, 2000, 1000, 2000, 2000, 1000, 2000) + "],\"thicknessMm\":\"200\"," +
            "\"definitionRef\":{\"id\":\"game.base.floor.wood\",\"version\":1},\"elevationMm\":\"" + elevation + "\",\"role\":\"floor\"}";

        private static Dictionary<EntityId, MeshBuffer> Meshes(CommandCoordinator c)
        {
            var index = new WorldIndex(c.Current.Scene);
            var result = new Dictionary<EntityId, MeshBuffer>();
            foreach (var e in c.Current.Scene.Entities)
            {
                var mesh = ConstructionProjection.Build(index, e);
                if (mesh != null) result[e.Id] = mesh;
            }
            return result;
        }

        private static CommandCoordinator House(string roof)
        {
            _next = 0xf80; // same command IDs, so the same entity IDs, every time
            var c = Coordinator();
            string bottom = Box(c);
            Ok(c, ConstructionModule.AddOpening, Opening(bottom, 1000, 900, 0, 2100));
            Ok(c, ConstructionModule.AddSlab, Slab(0));
            Ok(c, ConstructionModule.AddRoof, Roof(BoxFootprint, roof));
            return c;
        }

        [Fact]
        public void GEO08_HouseProjectsEveryStructuralEntityFromTheWorld()
        {
            var c = House(Flat);
            var meshes = Meshes(c);
            var kinds = meshes.Keys.Select(id => new WorldIndex(c.Current.Scene).TryGet(id, out var e) ? e.Kind : null).OrderBy(k => k).ToList();
            Assert.Equal(new[] { EntityKinds.Foundation, EntityKinds.Roof, EntityKinds.Slab, EntityKinds.WallSegment, EntityKinds.WallSegment, EntityKinds.WallSegment, EntityKinds.WallSegment }, kinds);
            var index = new WorldIndex(c.Current.Scene);
            foreach (var (id, mesh) in meshes)
            {
                Assert.True(Shapes.SignedVolume(mesh) > 0);
                index.TryGet(id, out var e);
                if (e.Kind == EntityKinds.Roof)
                {
                    Assert.Equal(2700, mesh.Positions.Min(p => p.Y));
                    Assert.Equal(2900, mesh.Positions.Max(p => p.Y));
                    Assert.Equal(6000.0 * 4000 * 200, Shapes.SignedVolume(mesh), 1);
                }
                if (e.Kind == EntityKinds.Slab) Assert.Equal((6000.0 * 4000 - 1000 * 1000) * 200, Shapes.SignedVolume(mesh), 1);
                if (e.Kind == EntityKinds.Foundation) Assert.Equal(20000.0 * 20000 * 300, Shapes.SignedVolume(mesh), 1);
            }
            // Four corners, each closed by exactly one wall lengthened by half the other wall (100 mm); the door is cut out.
            double walls = meshes.Where(m => index.TryGet(m.Key, out var e) && e.Kind == EntityKinds.WallSegment).Sum(m => Shapes.SignedVolume(m.Value));
            Assert.Equal(((20000.0 + 4 * 100) * 2700 - 900 * 2100) * 200, walls, 1);
            Assert.Null(ConstructionProjection.Build(index, c.Current.Scene.Entities.First(e => e.Kind == EntityKinds.WallNode)));
        }

        [Fact]
        public void GEO08_RebuildingFromAnEqualWorldGivesIdenticalBuffers()
        {
            var first = Meshes(House(Gable()));
            var second = Meshes(House(Gable()));
            Assert.Equal(first.Keys.OrderBy(k => k), second.Keys.OrderBy(k => k));
            foreach (var id in first.Keys)
            {
                Assert.Equal(first[id].Positions, second[id].Positions);
                Assert.Equal(first[id].Indices, second[id].Indices);
                Assert.Equal(first[id].Surfaces.Select(s => s.Key + ":" + s.FirstIndex + ":" + s.IndexCount), second[id].Surfaces.Select(s => s.Key + ":" + s.FirstIndex + ":" + s.IndexCount));
            }
            var roof = first.Values.Single(m => m.Surfaces.Any(s => s.Key == "slope/low"));
            Assert.Equal(4200, roof.Positions.Max(p => p.Y));
        }

        [Theory]
        [InlineData(200, 300)]
        [InlineData(300, 200)]
        public void GEO04_CornerFillUsesHalfTheOtherWallsThickness(long alongX, long alongZ)
        {
            _next = 0xfc0;
            var c = Coordinator();
            Ok(c, ConstructionModule.BuildWall, WallPayload(0, 0, 4000, 0, 2700, alongX));
            Ok(c, ConstructionModule.BuildWall, WallPayload(4000, 0, 4000, 3000, 2700, alongZ));
            var index = new WorldIndex(c.Current.Scene);
            var walls = Meshes(c).Where(m => index.TryGet(m.Key, out var e) && e.Kind == EntityKinds.WallSegment).Select(m => m.Value).ToList();
            var x = walls.Single(m => m.Positions.Min(p => p.X) <= 0);
            var z = walls.Single(m => m.Positions.Max(p => p.Z) >= 3000);
            double xExt = x.Positions.Max(p => p.X) - 4000, zExt = -z.Positions.Min(p => p.Z);
            // Exactly one of the two walls is lengthened, by half of the other one.
            Assert.True((xExt == alongZ / 2.0 && zExt == 0) || (zExt == alongX / 2.0 && xExt == 0), xExt + " " + zExt);
        }

        [Fact]
        public void GEO04_TJunctionRunsTheStemIntoTheThroughWall()
        {
            var c = Coordinator();
            Box(c);
            Wall(c, 3000, 0, 3000, 4000);
            var index = new WorldIndex(c.Current.Scene);
            var meshes = Meshes(c);
            // The stem gets +100 at both T nodes; the four through-wall halves are collinear there and stay put; the
            // four box corners still get +100 each.
            double walls = meshes.Where(m => index.TryGet(m.Key, out var e) && e.Kind == EntityKinds.WallSegment).Sum(m => Shapes.SignedVolume(m.Value));
            Assert.Equal((20000.0 + 4 * 100 + 4000 + 2 * 100) * 2700 * 200, walls, 1);
            var stem = meshes.Values.Single(m => m.Positions.All(p => p.X >= 2900 && p.X <= 3100));
            Assert.Equal(-100, stem.Positions.Min(p => p.Z));
            Assert.Equal(4100, stem.Positions.Max(p => p.Z));
        }
    }
}
