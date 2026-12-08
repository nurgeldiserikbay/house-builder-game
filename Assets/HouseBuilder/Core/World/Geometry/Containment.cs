using System;
using System.Collections.Generic;
using System.Numerics;

namespace HouseBuilder.Core.World.Geometry
{
    public enum RingSide
    {
        Outside,
        Boundary,
        Inside,
    }

    /// <summary>
    /// Exact footprint-in-ownership checks for LAND-02 (LAND-T01/T02/T16/T17). Integer millimetres, no epsilon: a footprint
    /// is accepted only if every point of it lies inside or on the property ring. Coordinates must satisfy
    /// <see cref="ExactMath.InRange"/>; distances are compared squared with BigInteger so nothing overflows or rounds.
    /// </summary>
    public static class Containment
    {
        public static RingSide Classify(IReadOnlyList<Point2> ring, Point2 p)
        {
            for (int i = 0; i < ring.Count; i++)
                if (ExactMath.OnSegment(ring[i], ring[(i + 1) % ring.Count], p)) return RingSide.Boundary;
            return ExactMath.WindingNumber(ring, p) != 0 ? RingSide.Inside : RingSide.Outside;
        }

        /// <summary>
        /// True when the closed polyline/polygon edges given by <paramref name="points"/> (closed when <paramref name="closed"/>)
        /// lie entirely inside or on <paramref name="ring"/>. Each edge is split at ring vertices lying on it and every piece's
        /// midpoint is tested (on a doubled grid, so midpoints stay integral); proper crossings fail immediately.
        /// </summary>
        public static bool PathInside(IReadOnlyList<Point2> points, bool closed, IReadOnlyList<Point2> ring)
        {
            if (points.Count == 0 || ring.Count < 3) return false;
            foreach (var p in points)
                if (Classify(ring, p) == RingSide.Outside) return false;
            var doubled = new List<Point2>(ring.Count);
            foreach (var r in ring) doubled.Add(new Point2(r.X * 2, r.Z * 2));
            int edges = closed ? points.Count : points.Count - 1;
            for (int i = 0; i < edges; i++)
            {
                Point2 a = points[i], b = points[(i + 1) % points.Count];
                for (int k = 0; k < ring.Count; k++)
                {
                    Point2 c = ring[k], d = ring[(k + 1) % ring.Count];
                    if (ProperCross(a, b, c, d)) return false;
                }
                // Split points along a->b: endpoints plus ring vertices on the edge, ordered by projection.
                var cuts = new List<Point2> { a, b };
                foreach (var r in ring)
                    if (ExactMath.OnSegment(a, b, r)) cuts.Add(r);
                long dx = b.X - a.X, dz = b.Z - a.Z;
                cuts.Sort((u, v) => ExactMath.DotAlong(a, dx, dz, u).CompareTo(ExactMath.DotAlong(a, dx, dz, v)));
                for (int k = 0; k + 1 < cuts.Count; k++)
                {
                    if (cuts[k] == cuts[k + 1]) continue;
                    var mid = new Point2(cuts[k].X + cuts[k + 1].X, cuts[k].Z + cuts[k + 1].Z);
                    if (Classify(doubled, mid) == RingSide.Outside) return false;
                }
            }
            // No closed-footprint extra check is needed: the ring is simple, so a closed footprint whose edges all lie in the
            // closed region also encloses only points of that region.
            return true;
        }

        /// <summary>
        /// LAND-T17: a polyline with width <paramref name="widthMm"/> (round caps) lies inside the ring iff the centre line
        /// does and no ring edge comes closer than width / 2 to it.
        /// </summary>
        public static bool BufferedPolylineInside(IReadOnlyList<Point2> polyline, long widthMm, IReadOnlyList<Point2> ring)
        {
            if (widthMm < 0) throw new ArgumentOutOfRangeException(nameof(widthMm));
            if (!PathInside(polyline, false, ring)) return false;
            var w2 = new BigInteger(widthMm) * widthMm; // compare 4 * dist^2 >= width^2
            for (int i = 0; i + 1 < polyline.Count; i++)
                for (int k = 0; k < ring.Count; k++)
                    if (!FartherThan(polyline[i], polyline[i + 1], ring[k], ring[(k + 1) % ring.Count], w2)) return false;
            return true;
        }

        /// <summary>
        /// STR-08 / STR-T14: true when every point of segment a-b lies inside or on at least one of <paramref name="rings"/>.
        /// Adjacent rings that share an edge cover a segment crossing that edge; any gap between them leaves it uncovered.
        /// The segment is cut wherever it meets a ring edge's line (exact rationals); within each piece no ring boundary is
        /// crossed, so testing the piece's midpoint decides the whole piece.
        /// </summary>
        public static bool SegmentCovered(Point2 a, Point2 b, IReadOnlyList<IReadOnlyList<Point2>> rings)
        {
            long dx = b.X - a.X, dz = b.Z - a.Z;
            var cuts = new List<(BigInteger n, BigInteger d)> { (0, 1), (1, 1) };
            BigInteger len2 = new BigInteger(dx) * dx + new BigInteger(dz) * dz;
            foreach (var ring in rings)
                for (int i = 0; i < ring.Count; i++)
                {
                    Point2 c = ring[i], d = ring[(i + 1) % ring.Count];
                    BigInteger denom = new BigInteger(dx) * (d.Z - c.Z) - new BigInteger(dz) * (d.X - c.X);
                    if (!denom.IsZero)
                        AddCut(cuts, new BigInteger(c.X - a.X) * (d.Z - c.Z) - new BigInteger(c.Z - a.Z) * (d.X - c.X), denom);
                    else if (!len2.IsZero)
                    {
                        AddCut(cuts, new BigInteger(c.X - a.X) * dx + new BigInteger(c.Z - a.Z) * dz, len2);
                        AddCut(cuts, new BigInteger(d.X - a.X) * dx + new BigInteger(d.Z - a.Z) * dz, len2);
                    }
                }
            cuts.Sort((u, v) => (u.n * v.d).CompareTo(v.n * u.d));
            for (int k = 0; k + 1 < cuts.Count; k++)
            {
                var (n0, d0) = cuts[k];
                var (n1, d1) = cuts[k + 1];
                if (n0 * d1 == n1 * d0) continue;
                // Midpoint parameter t = num / den; the point is (a * den + num * (b - a)) / den.
                BigInteger num = n0 * d1 + n1 * d0, den = 2 * d0 * d1;
                BigInteger px = a.X * den + num * dx, pz = a.Z * den + num * dz;
                bool covered = false;
                foreach (var ring in rings)
                    if (InsideOrOn(ring, px, pz, den)) { covered = true; break; }
                if (!covered) return false;
            }
            return true;
        }

        private static void AddCut(List<(BigInteger n, BigInteger d)> cuts, BigInteger n, BigInteger d)
        {
            if (d.Sign < 0) { n = -n; d = -d; }
            if (n.Sign > 0 && n < d) cuts.Add((n, d));
        }

        /// <summary>Point (px/den, pz/den), den &gt; 0, inside or on the ring; exact.</summary>
        private static bool InsideOrOn(IReadOnlyList<Point2> ring, BigInteger px, BigInteger pz, BigInteger den)
        {
            int wn = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                Point2 a = ring[i], b = ring[(i + 1) % ring.Count];
                BigInteger ax = a.X * den, az = a.Z * den, bx = b.X * den, bz = b.Z * den;
                BigInteger cross = (bx - ax) * (pz - az) - (bz - az) * (px - ax);
                if (cross.IsZero && BigInteger.Min(ax, bx) <= px && px <= BigInteger.Max(ax, bx) &&
                    BigInteger.Min(az, bz) <= pz && pz <= BigInteger.Max(az, bz)) return true;
                if (az <= pz) { if (bz > pz && cross.Sign > 0) wn++; }
                else if (bz <= pz && cross.Sign < 0) wn--;
            }
            return wn != 0;
        }

        private static bool ProperCross(Point2 a, Point2 b, Point2 c, Point2 d)
        {
            int o1 = ExactMath.Orientation(a, b, c), o2 = ExactMath.Orientation(a, b, d);
            int o3 = ExactMath.Orientation(c, d, a), o4 = ExactMath.Orientation(c, d, b);
            return o1 * o2 < 0 && o3 * o4 < 0;
        }

        /// <summary>4 * dist(segment ab, segment cd)^2 &gt;= w2.</summary>
        private static bool FartherThan(Point2 a, Point2 b, Point2 c, Point2 d, BigInteger w2)
        {
            if (ExactMath.SegmentsIntersect(a, b, c, d)) return w2.IsZero;
            return PointFarther(c, a, b, w2) && PointFarther(d, a, b, w2) && PointFarther(a, c, d, w2) && PointFarther(b, c, d, w2);
        }

        /// <summary>4 * dist(p, segment ab)^2 &gt;= w2, exactly.</summary>
        private static bool PointFarther(Point2 p, Point2 a, Point2 b, BigInteger w2)
        {
            long dx = b.X - a.X, dz = b.Z - a.Z;
            BigInteger len2 = new BigInteger(dx) * dx + new BigInteger(dz) * dz;
            BigInteger t = new BigInteger(p.X - a.X) * dx + new BigInteger(p.Z - a.Z) * dz;
            if (len2.IsZero || t <= 0) return 4 * Sq(p.X - a.X, p.Z - a.Z) >= w2;
            if (t >= len2) return 4 * Sq(p.X - b.X, p.Z - b.Z) >= w2;
            BigInteger cross = new BigInteger(dx) * (p.Z - a.Z) - new BigInteger(dz) * (p.X - a.X);
            return 4 * cross * cross >= w2 * len2;
        }

        private static BigInteger Sq(long x, long z) => new BigInteger(x) * x + new BigInteger(z) * z;
    }
}
