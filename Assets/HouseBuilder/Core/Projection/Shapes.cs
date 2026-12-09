using System;
using System.Collections.Generic;
using HouseBuilder.Core.World.Geometry;

namespace HouseBuilder.Core.Projection
{
    /// <summary>One opening as the wall mesh needs it: a stable key and its rectangle on the wall face.</summary>
    public readonly struct WallHole
    {
        public WallHole(string key, OpeningSpec spec)
        {
            Key = key;
            Spec = spec;
        }

        public string Key { get; }
        public OpeningSpec Spec { get; }
    }

    /// <summary>
    /// GEO-04..07 shape builders on plain numbers. Every builder emits a closed solid (positive signed volume equal
    /// to the exact solid volume), with triangles facing outward and stable surface keys. Inputs are assumed valid:
    /// the construction rules (OpeningRule, SlabShape, RoofShape) have already accepted them.
    /// </summary>
    public static class Shapes
    {
        private static readonly Vec3 Up = new Vec3(0, 1, 0);
        private static readonly Vec3 Down = new Vec3(0, -1, 0);

        /// <summary>
        /// A horizontal plate (foundation, slab, flat roof): the polygon with holes between <paramref name="bottomMm"/>
        /// and <paramref name="topMm"/>. Keys: top, bottom, edge/{i} (outer ring edge i, from its vertex i),
        /// hole/{h}/edge/{i}. Null when the polygon cannot be triangulated.
        /// </summary>
        public static MeshBuffer Plate(IReadOnlyList<Point2> outer, IReadOnlyList<IReadOnlyList<Point2>> holes, long bottomMm, long topMm)
        {
            var tris = Triangulator.Triangulate(outer, holes);
            if (tris == null || topMm <= bottomMm) return null;
            var mesh = new MeshBuffer();
            mesh.Surface("top");
            foreach (var (a, b, c) in tris) mesh.Triangle(P(a, topMm), P(b, topMm), P(c, topMm), Up);
            mesh.Surface("bottom");
            foreach (var (a, b, c) in tris) mesh.Triangle(P(a, bottomMm), P(b, bottomMm), P(c, bottomMm), Down);
            Edges(mesh, "edge/", outer, hole: false, bottomMm, topMm);
            for (int h = 0; h < holes.Count; h++) Edges(mesh, "hole/" + h + "/edge/", holes[h], hole: true, bottomMm, topMm);
            return mesh.Close();
        }

        private static void Edges(MeshBuffer mesh, string prefix, IReadOnlyList<Point2> ring, bool hole, long bottom, long top)
        {
            // Outward of the solid: right of a CCW outer edge, left of a CCW hole edge.
            bool ccw = ExactMath.SignedArea2(ring) > 0;
            double sign = ccw != hole ? 1 : -1;
            for (int i = 0; i < ring.Count; i++)
            {
                Point2 a = ring[i], b = ring[(i + 1) % ring.Count];
                var outward = new Vec3((b.Z - a.Z) * sign, 0, -(b.X - a.X) * sign);
                mesh.Surface(prefix + i);
                mesh.Quad(P(a, bottom), P(b, bottom), P(b, top), P(a, top), outward);
            }
        }

        /// <summary>
        /// GEO-04/05: a straight wall box around the axis start-end, <paramref name="thicknessMm"/> wide, from
        /// <paramref name="baseMm"/> up <paramref name="heightMm"/>, lengthened by <paramref name="extendStartMm"/> /
        /// <paramref name="extendEndMm"/> past its nodes (junction fill), with rectangular holes for openings (offsets from
        /// the start node, as stored). The faces are partitioned into rectangles around the openings, so triangles never
        /// cover a hole. Keys: side/a (normal Y × axis), side/b, top, bottom, end/start, end/end and for each opening
        /// {key}/jamb/start, {key}/jamb/end, {key}/head (unless it reaches the top), {key}/sill (unless sill is 0).
        /// </summary>
        public static MeshBuffer Wall(Point2 start, Point2 end, long thicknessMm, long baseMm, long heightMm, IReadOnlyList<WallHole> openings,
            double extendStartMm = 0, double extendEndMm = 0)
        {
            double dx = end.X - start.X, dz = end.Z - start.Z, len = Math.Sqrt(dx * dx + dz * dz);
            if (len == 0 || thicknessMm <= 0 || heightMm <= 0) return null;
            var dir = new Vec3(dx / len, 0, dz / len);
            var normal = new Vec3(dir.Z, 0, -dir.X); // Up × dir: side a
            var origin = new Vec3(start.X, baseMm, start.Z);
            double half = thicknessMm / 2.0;
            double u0 = -extendStartMm, u1 = len + extendEndMm;
            Vec3 At(double u, double v, double side) => origin + dir * u + Up * v + normal * (side * half);

            var holes = new List<(string key, double u0, double u1, double v0, double v1)>();
            foreach (var o in openings) holes.Add((o.Key, o.Spec.OffsetMm, o.Spec.End, o.Spec.SillMm, o.Spec.Top));

            // Column breaks along the wall.
            var cuts = new SortedSet<double> { u0, u1 };
            foreach (var h in holes) { cuts.Add(h.u0); cuts.Add(h.u1); }
            var cols = new List<double>(cuts);

            // Vertical intervals of solid material in column [ua, ub].
            List<(double, double)> Solid(double ua, double ub)
            {
                var gaps = new List<(double, double)>();
                foreach (var h in holes) if (h.u0 <= ua && ub <= h.u1) gaps.Add((h.v0, h.v1));
                gaps.Sort((p, q) => p.Item1.CompareTo(q.Item1));
                var result = new List<(double, double)>();
                double v = 0;
                foreach (var (g0, g1) in gaps)
                {
                    if (g0 > v) result.Add((v, g0));
                    if (g1 > v) v = g1;
                }
                if (v < heightMm) result.Add((v, heightMm));
                return result;
            }

            var mesh = new MeshBuffer();
            foreach (var (key, side) in new[] { ("side/a", 1.0), ("side/b", -1.0) })
            {
                mesh.Surface(key);
                var outward = normal * side;
                for (int c = 0; c + 1 < cols.Count; c++)
                    foreach (var (v0, v1) in Solid(cols[c], cols[c + 1]))
                        mesh.Quad(At(cols[c], v0, side), At(cols[c + 1], v0, side), At(cols[c + 1], v1, side), At(cols[c], v1, side), outward);
            }
            // Top and bottom strips: only columns whose material reaches that face.
            foreach (var (key, v, outward) in new[] { ("top", (double)heightMm, Up), ("bottom", 0.0, Down) })
            {
                mesh.Surface(key);
                for (int c = 0; c + 1 < cols.Count; c++)
                {
                    bool solid = false;
                    foreach (var (s0, s1) in Solid(cols[c], cols[c + 1])) if (s0 <= v && v <= s1) solid = true;
                    if (solid) mesh.Quad(At(cols[c], v, 1), At(cols[c + 1], v, 1), At(cols[c + 1], v, -1), At(cols[c], v, -1), outward);
                }
            }
            foreach (var (key, u, ua, ub, outward) in new[] { ("end/start", u0, u0, cols[1], dir * -1), ("end/end", u1, cols[cols.Count - 2], u1, dir) })
            {
                mesh.Surface(key);
                foreach (var (v0, v1) in Solid(ua, ub))
                    mesh.Quad(At(u, v0, 1), At(u, v0, -1), At(u, v1, -1), At(u, v1, 1), outward);
            }
            // Reveals: the inner faces of each hole, where there is material on the other side.
            foreach (var h in holes)
            {
                if (h.u0 > u0) Reveal(mesh, h.key + "/jamb/start", At, h.u0, h.v0, h.v1, dir);
                if (h.u1 < u1) Reveal(mesh, h.key + "/jamb/end", At, h.u1, h.v0, h.v1, dir * -1);
                if (h.v1 < heightMm)
                {
                    mesh.Surface(h.key + "/head");
                    mesh.Quad(At(h.u0, h.v1, 1), At(h.u1, h.v1, 1), At(h.u1, h.v1, -1), At(h.u0, h.v1, -1), Down);
                }
                if (h.v0 > 0)
                {
                    mesh.Surface(h.key + "/sill");
                    mesh.Quad(At(h.u0, h.v0, 1), At(h.u1, h.v0, 1), At(h.u1, h.v0, -1), At(h.u0, h.v0, -1), Up);
                }
            }
            return mesh.Close();
        }

        private static void Reveal(MeshBuffer mesh, string key, Func<double, double, double, Vec3> at, double u, double v0, double v1, Vec3 outward)
        {
            mesh.Surface(key);
            mesh.Quad(at(u, v0, 1), at(u, v0, -1), at(u, v1, -1), at(u, v1, 1), outward);
        }

        /// <summary>
        /// GEO-07: a gable roof over an axis-aligned rectangle as a closed solid: the two slopes meet at a ridge
        /// <paramref name="riseMm"/> above the eaves (<paramref name="eaveMm"/>), running along <paramref name="ridgeAxis"/>.
        /// Keys: slope/low (side with the smaller cross coordinate), slope/high, gable/start, gable/end, bottom.
        /// Overhang and the visible shell thickness are not modelled yet (overhang must be 0 in v1).
        /// </summary>
        public static MeshBuffer Gable(IReadOnlyList<Point2> rectangle, char ridgeAxis, long riseMm, long eaveMm)
        {
            long minX = long.MaxValue, maxX = long.MinValue, minZ = long.MaxValue, maxZ = long.MinValue;
            foreach (var p in rectangle)
            {
                minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
                minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
            }
            if (riseMm <= 0 || minX == maxX || minZ == maxZ) return null;
            bool alongX = ridgeAxis == 'X';
            // (a, c) = along-ridge and cross coordinates mapped back to x/z.
            Vec3 Pt(double a, double c, double y) => alongX ? new Vec3(a, y, c) : new Vec3(c, y, a);
            double a0 = alongX ? minX : minZ, a1 = alongX ? maxX : maxZ;
            double c0 = alongX ? minZ : minX, c1 = alongX ? maxZ : maxX, cm = (c0 + c1) / 2.0;
            double top = eaveMm + riseMm;
            var along = alongX ? new Vec3(1, 0, 0) : new Vec3(0, 0, 1);
            var cross = alongX ? new Vec3(0, 0, 1) : new Vec3(1, 0, 0);

            var mesh = new MeshBuffer();
            mesh.Surface("slope/low");
            mesh.Quad(Pt(a0, c0, eaveMm), Pt(a1, c0, eaveMm), Pt(a1, cm, top), Pt(a0, cm, top), Up + cross * -1);
            mesh.Surface("slope/high");
            mesh.Quad(Pt(a0, c1, eaveMm), Pt(a1, c1, eaveMm), Pt(a1, cm, top), Pt(a0, cm, top), Up + cross);
            mesh.Surface("gable/start");
            mesh.Triangle(Pt(a0, c0, eaveMm), Pt(a0, c1, eaveMm), Pt(a0, cm, top), along * -1);
            mesh.Surface("gable/end");
            mesh.Triangle(Pt(a1, c0, eaveMm), Pt(a1, c1, eaveMm), Pt(a1, cm, top), along);
            mesh.Surface("bottom");
            mesh.Quad(Pt(a0, c0, eaveMm), Pt(a1, c0, eaveMm), Pt(a1, c1, eaveMm), Pt(a0, c1, eaveMm), Down);
            return mesh.Close();
        }

        private static Vec3 P(Point2 p, long y) => new Vec3(p.X, y, p.Z);

        /// <summary>Signed volume (mm³) by the divergence theorem; equals the solid volume for a closed outward mesh.</summary>
        public static double SignedVolume(MeshBuffer mesh)
        {
            double v = 0;
            var p = mesh.Positions;
            var ix = mesh.Indices;
            for (int i = 0; i < ix.Count; i += 3)
                v += Vec3.Dot(p[ix[i]], Vec3.Cross(p[ix[i + 1]], p[ix[i + 2]])) / 6.0;
            return v;
        }
    }
}
