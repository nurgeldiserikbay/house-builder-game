using System;
using System.Collections.Generic;

namespace HouseBuilder.Core.World.Geometry
{
    /// <summary>GEO-10 polygon validity and exact area helpers.</summary>
    public static class PolygonRules
    {
        /// <summary>
        /// Simple ring: no closing duplicate, &gt;=3 distinct vertices, no zero edges, adjacent edges meet
        /// only at their shared vertex, non-adjacent edges never touch, non-zero area (GEO-T16).
        /// </summary>
        public static bool IsSimpleRing(IReadOnlyList<Point2> ring)
        {
            int n = ring.Count;
            if (n < 3) return false;
            foreach (var p in ring)
                if (!ExactMath.InRange(p)) return false;
            for (int i = 0; i < n; i++)
                if (ring[i] == ring[(i + 1) % n]) return false;
            for (int i = 0; i < n; i++)
            {
                Point2 a0 = ring[i], a1 = ring[(i + 1) % n];
                for (int j = i + 1; j < n; j++)
                {
                    Point2 b0 = ring[j], b1 = ring[(j + 1) % n];
                    bool adjacentNext = j == i + 1;
                    bool adjacentWrap = i == 0 && j == n - 1;
                    if (adjacentNext || adjacentWrap)
                    {
                        // Shared vertex only: reject a fold-back (collinear, opposite direction).
                        Point2 shared = adjacentNext ? a1 : a0;
                        Point2 other = adjacentNext ? b1 : b0;
                        Point2 mine = adjacentNext ? a0 : a1;
                        if (ExactMath.Orientation(mine, shared, other) == 0 &&
                            ExactMath.DotAlong(shared, mine.X - shared.X, mine.Z - shared.Z, other) > 0)
                            return false;
                        continue;
                    }
                    if (ExactMath.SegmentsIntersect(a0, a1, b0, b1)) return false;
                }
            }
            return ExactMath.SignedArea2(ring) != 0;
        }

        /// <summary>Slab/polygon with holes (GEO-T10, GEO-T17). Returns net area in mm^2.</summary>
        public static GeometryResult<long> NetAreaWithHoles(IReadOnlyList<Point2> outer, IReadOnlyList<IReadOnlyList<Point2>> holes)
        {
            if (!IsSimpleRing(outer)) return GeometryResult<long>.Fail(GeometryError.InvalidPolygon);
            long twice = Math.Abs(ExactMath.SignedArea2(outer));
            for (int h = 0; h < holes.Count; h++)
            {
                var hole = holes[h];
                if (!IsSimpleRing(hole)) return GeometryResult<long>.Fail(GeometryError.InvalidPolygon);
                if (RingsTouch(outer, hole)) return GeometryResult<long>.Fail(GeometryError.InvalidHole);
                foreach (var p in hole)
                    if (ExactMath.WindingNumber(outer, p) == 0) return GeometryResult<long>.Fail(GeometryError.InvalidHole);
                for (int k = 0; k < h; k++)
                {
                    if (RingsTouch(holes[k], hole)) return GeometryResult<long>.Fail(GeometryError.InvalidHole);
                    if (ExactMath.WindingNumber(holes[k], hole[0]) != 0 || ExactMath.WindingNumber(hole, holes[k][0]) != 0)
                        return GeometryResult<long>.Fail(GeometryError.InvalidHole);
                }
                twice -= Math.Abs(ExactMath.SignedArea2(hole));
            }
            if (twice <= 0 || twice % 2 != 0) return GeometryResult<long>.Fail(GeometryError.InvalidPolygon);
            return GeometryResult<long>.Ok(twice / 2);
        }

        /// <summary>
        /// Inner (finish) area after insetting every wall by thickness/2, exact. Prototype support is limited
        /// to simple axis-aligned (orthogonal) rings with uniform thickness: A' = A - t*P/2 + t^2.
        /// General polygon offset is an open S1 question (OD-04) and returns OFFSET_NOT_SUPPORTED.
        /// </summary>
        public static GeometryResult<long> OrthogonalInnerArea(IReadOnlyList<Point2> ring, long thicknessMm)
        {
            if (thicknessMm <= 0) return GeometryResult<long>.Fail(GeometryError.InvalidPolygon);
            var r = RemoveCollinear(ring);
            if (!IsSimpleRing(r)) return GeometryResult<long>.Fail(GeometryError.OffsetNotSupported);
            long perimeter = 0;
            for (int i = 0; i < r.Count; i++)
            {
                Point2 a = r[i], b = r[(i + 1) % r.Count];
                if (a.X != b.X && a.Z != b.Z) return GeometryResult<long>.Fail(GeometryError.OffsetNotSupported);
                long len = Math.Abs(b.X - a.X) + Math.Abs(b.Z - a.Z);
                if (len <= thicknessMm) return GeometryResult<long>.Fail(GeometryError.OffsetCollapse);
                perimeter = checked(perimeter + len);
            }
            long area2 = Math.Abs(ExactMath.SignedArea2(r));
            long inner2 = checked(area2 - thicknessMm * perimeter + 2 * thicknessMm * thicknessMm);
            if (inner2 <= 0) return GeometryResult<long>.Fail(GeometryError.OffsetCollapse);
            if (inner2 % 2 != 0) return GeometryResult<long>.Fail(GeometryError.NonIntegralDerivedLength);
            return GeometryResult<long>.Ok(inner2 / 2);
        }

        public static List<Point2> RemoveCollinear(IReadOnlyList<Point2> ring)
        {
            var result = new List<Point2>(ring.Count);
            int n = ring.Count;
            for (int i = 0; i < n; i++)
            {
                Point2 prev = ring[(i - 1 + n) % n], cur = ring[i], next = ring[(i + 1) % n];
                if (ExactMath.Orientation(prev, cur, next) != 0) result.Add(cur);
            }
            return result;
        }

        private static bool RingsTouch(IReadOnlyList<Point2> a, IReadOnlyList<Point2> b)
        {
            for (int i = 0; i < a.Count; i++)
                for (int j = 0; j < b.Count; j++)
                    if (ExactMath.SegmentsIntersect(a[i], a[(i + 1) % a.Count], b[j], b[(j + 1) % b.Count]))
                        return true;
            return false;
        }
    }
}
