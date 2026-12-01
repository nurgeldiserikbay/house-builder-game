namespace HouseBuilder.Core.World.Geometry
{
    /// <summary>
    /// GEO-11 tool helper: snap a cursor to the nearest interior integer lattice point of an existing segment.
    /// Lattice step for direction (dx,dz) is (dx/g, dz/g), g = gcd(|dx|,|dz|). UI tool only; never authoritative.
    /// </summary>
    public static class SegmentSnap
    {
        public static GeometryResult<Point2> SnapToSegmentLattice(Point2 a, Point2 b, Point2 cursor, long toleranceMm)
        {
            long dx = b.X - a.X, dz = b.Z - a.Z;
            long g = ExactMath.Gcd(dx, dz);
            if (g < 2) return GeometryResult<Point2>.Fail(GeometryError.NoLatticePointInTolerance);
            long sx = dx / g, sz = dz / g;
            long num = ExactMath.DotAlong(a, sx, sz, cursor);
            long den = checked(sx * sx + sz * sz);
            // Round num/den to nearest integer k (ties toward smaller k for determinism).
            long k = FloorDiv(checked(2 * num + den - 1), checked(2 * den));
            if (k < 1) k = 1;
            if (k > g - 1) k = g - 1;
            var p = new Point2(a.X + k * sx, a.Z + k * sz);
            if (ExactMath.LengthSquared(p, cursor) > checked(toleranceMm * toleranceMm))
                return GeometryResult<Point2>.Fail(GeometryError.NoLatticePointInTolerance);
            return GeometryResult<Point2>.Ok(p);
        }

        private static long FloorDiv(long a, long b)
        {
            long q = a / b;
            if ((a % b != 0) && ((a < 0) != (b < 0))) q--;
            return q;
        }
    }
}
