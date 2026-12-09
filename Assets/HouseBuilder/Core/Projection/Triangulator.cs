using System.Collections.Generic;
using HouseBuilder.Core.World.Geometry;

namespace HouseBuilder.Core.Projection
{
    /// <summary>
    /// GEO-06: triangulation of a simple polygon with holes, exact on integer millimetres (orientation predicates from
    /// <see cref="ExactMath"/>). Holes are joined to the outer ring by bridges (rightmost hole first, nearest visible
    /// vertex), then ears are clipped. The input must already be valid (<see cref="PolygonRules.NetAreaWithHoles"/>);
    /// the triangle areas then sum exactly to the net area. Deterministic: the same rings give the same triangles.
    /// This is our own small implementation instead of a library: a library choice needs a licence and IL2CPP check
    /// (GEO-06), and this one has no dependencies.
    /// </summary>
    public static class Triangulator
    {
        /// <summary>Triangles as triples of points; null when the polygon cannot be triangulated (invalid input).</summary>
        public static List<(Point2 a, Point2 b, Point2 c)> Triangulate(IReadOnlyList<Point2> outer, IReadOnlyList<IReadOnlyList<Point2>> holes)
        {
            var poly = Oriented(outer, ccw: true);
            var pending = new List<List<Point2>>();
            foreach (var h in holes) pending.Add(Oriented(h, ccw: false));
            // Rightmost hole first, so every bridge goes to the part of the polygon that is already merged.
            pending.Sort((p, q) => MaxX(q).CompareTo(MaxX(p)));
            for (int k = 0; k < pending.Count; k++)
            {
                poly = Bridge(poly, pending[k], pending.GetRange(k + 1, pending.Count - k - 1));
                if (poly == null) return null;
            }
            return Clip(poly);
        }

        private static List<Point2> Oriented(IReadOnlyList<Point2> ring, bool ccw)
        {
            var list = new List<Point2>(ring);
            // Straight vertices would only cost extra triangles. Dropped per ring, before bridging: once rings are
            // joined, a point may appear twice and dropping one copy would leave the other lying on an edge.
            for (int i = 0; i < list.Count && list.Count > 3;)
            {
                Point2 a = list[(i - 1 + list.Count) % list.Count], b = list[i], c = list[(i + 1) % list.Count];
                if (ExactMath.Orientation(a, b, c) == 0 && ExactMath.DotAlong(b, a.X - b.X, a.Z - b.Z, c) < 0) list.RemoveAt(i);
                else i++;
            }
            if (ExactMath.SignedArea2(list) > 0 != ccw) list.Reverse();
            return list;
        }

        private static long MaxX(List<Point2> ring)
        {
            long m = long.MinValue;
            foreach (var p in ring) if (p.X > m) m = p.X;
            return m;
        }

        /// <summary>Splices <paramref name="hole"/> into <paramref name="poly"/> through a bridge that crosses nothing.</summary>
        private static List<Point2> Bridge(List<Point2> poly, List<Point2> hole, List<List<Point2>> others)
        {
            int m = 0;
            for (int i = 1; i < hole.Count; i++)
                if (hole[i].X > hole[m].X || (hole[i].X == hole[m].X && hole[i].Z < hole[m].Z)) m = i;
            var from = hole[m];

            var order = new List<int>();
            for (int i = 0; i < poly.Count; i++) order.Add(i);
            order.Sort((i, j) =>
            {
                int c = ExactMath.LengthSquared(from, poly[i]).CompareTo(ExactMath.LengthSquared(from, poly[j]));
                return c != 0 ? c : i.CompareTo(j);
            });
            foreach (int i in order)
            {
                var to = poly[i];
                if (!Visible(from, to, poly, hole, others) || !Inside(poly, i, from)) continue;
                var merged = new List<Point2>(poly.Count + hole.Count + 2);
                for (int k = 0; k <= i; k++) merged.Add(poly[k]);
                for (int k = 0; k <= hole.Count; k++) merged.Add(hole[(m + k) % hole.Count]);
                for (int k = i; k < poly.Count; k++) merged.Add(poly[k]);
                return merged;
            }
            return null;
        }

        /// <summary>The bridge from-to touches no ring edge except at its own end points.</summary>
        private static bool Visible(Point2 from, Point2 to, List<Point2> poly, List<Point2> hole, List<List<Point2>> others)
        {
            if (from == to) return false;
            bool Blocked(List<Point2> ring)
            {
                for (int k = 0; k < ring.Count; k++)
                {
                    Point2 c = ring[k], d = ring[(k + 1) % ring.Count];
                    if (c == from || d == from || c == to || d == to)
                    {
                        // Sharing an end point is fine unless the edge runs along the bridge.
                        if (ExactMath.Orientation(from, to, c) == 0 && ExactMath.Orientation(from, to, d) == 0 &&
                            (Between(from, to, c) || Between(from, to, d))) return true;
                        continue;
                    }
                    if (ExactMath.SegmentsIntersect(from, to, c, d)) return true;
                }
                return false;
            }
            if (Blocked(poly) || Blocked(hole)) return false;
            foreach (var o in others) if (Blocked(o)) return false;
            return true;
        }

        private static bool Between(Point2 a, Point2 b, Point2 p) => p != a && p != b && ExactMath.OnSegment(a, b, p);

        /// <summary>The bridge leaves vertex i of the CCW polygon into its interior (inside the angle at i).</summary>
        private static bool Inside(List<Point2> poly, int i, Point2 target)
        {
            var prev = poly[(i - 1 + poly.Count) % poly.Count];
            var cur = poly[i];
            var next = poly[(i + 1) % poly.Count];
            if (ExactMath.Orientation(prev, cur, next) >= 0) // convex (or straight) corner
                return ExactMath.Orientation(prev, cur, target) > 0 && ExactMath.Orientation(cur, next, target) > 0;
            return !(ExactMath.Orientation(cur, prev, target) >= 0 && ExactMath.Orientation(next, cur, target) >= 0);
        }

        private static List<(Point2, Point2, Point2)> Clip(List<Point2> poly)
        {
            var result = new List<(Point2, Point2, Point2)>();
            var v = new List<Point2>(poly);
            int guard = 0;
            while (v.Count > 3)
            {
                bool clipped = false;
                for (int i = 0; i < v.Count && !clipped; i++)
                {
                    var a = v[(i - 1 + v.Count) % v.Count];
                    var b = v[i];
                    var c = v[(i + 1) % v.Count];
                    int o = ExactMath.Orientation(a, b, c);
                    if (o == 0 && !(a == c))
                    {
                        // Straight vertex: drop it, the triangle would have no area. Not when the point is also elsewhere in
                        // the chain (a bridge end): the other copy would then lie on the new edge and block every ear.
                        // A spike (a == c) is not dropped here.
                        if (ExactMath.DotAlong(b, a.X - b.X, a.Z - b.Z, c) < 0 && Single(v, b)) { v.RemoveAt(i); clipped = true; }
                        continue;
                    }
                    if (o < 0 || !Empty(v, a, b, c)) continue;
                    result.Add((a, b, c));
                    v.RemoveAt(i);
                    clipped = true;
                }
                if (!clipped || ++guard > 1_000_000) return null;
            }
            if (v.Count == 3 && ExactMath.Orientation(v[0], v[1], v[2]) > 0) result.Add((v[0], v[1], v[2]));
            return result;
        }

        private static bool Single(List<Point2> v, Point2 p)
        {
            int n = 0;
            foreach (var q in v) if (q == p) n++;
            return n == 1;
        }

        /// <summary>No polygon vertex other than the corners lies inside or on triangle a-b-c.</summary>
        private static bool Empty(List<Point2> v, Point2 a, Point2 b, Point2 c)
        {
            foreach (var p in v)
            {
                if (p == a || p == b || p == c) continue;
                if (ExactMath.Orientation(a, b, p) >= 0 && ExactMath.Orientation(b, c, p) >= 0 && ExactMath.Orientation(c, a, p) >= 0) return false;
            }
            return true;
        }
    }
}
