using System;
using System.Collections.Generic;
using System.Numerics;

namespace HouseBuilder.Core.World.Geometry
{
    /// <summary>
    /// Exact integer predicates. With |coordinate| &lt; 2^30 every difference is &lt; 2^31,
    /// every product &lt; 2^62 and every cross/dot product &lt; 2^63, so long arithmetic is exact.
    /// Rational intersection uses BigInteger (no rounding, GEO-01).
    /// </summary>
    public static class ExactMath
    {
        public const long CoordinateLimit = (1L << 30) - 1;

        public static bool InRange(Point2 p) =>
            p.X >= -CoordinateLimit && p.X <= CoordinateLimit && p.Z >= -CoordinateLimit && p.Z <= CoordinateLimit;

        /// <summary>Twice the signed area of triangle (o,a,b); &gt;0 when b is counter-clockwise of a around o.</summary>
        public static long Cross(Point2 o, Point2 a, Point2 b) =>
            checked((a.X - o.X) * (b.Z - o.Z) - (a.Z - o.Z) * (b.X - o.X));

        public static long Cross(long ax, long az, long bx, long bz) => checked(ax * bz - az * bx);

        public static int Orientation(Point2 o, Point2 a, Point2 b) => Math.Sign(Cross(o, a, b));

        /// <summary>Dot product of (p - origin) with direction (dx,dz).</summary>
        public static long DotAlong(Point2 origin, long dx, long dz, Point2 p) =>
            checked((p.X - origin.X) * dx + (p.Z - origin.Z) * dz);

        public static long LengthSquared(Point2 a, Point2 b)
        {
            long dx = b.X - a.X, dz = b.Z - a.Z;
            return checked(dx * dx + dz * dz);
        }

        /// <summary>True when p lies on the closed segment [a,b].</summary>
        public static bool OnSegment(Point2 a, Point2 b, Point2 p) =>
            Orientation(a, b, p) == 0 &&
            Math.Min(a.X, b.X) <= p.X && p.X <= Math.Max(a.X, b.X) &&
            Math.Min(a.Z, b.Z) <= p.Z && p.Z <= Math.Max(a.Z, b.Z);

        /// <summary>Closed-segment intersection test (touching counts).</summary>
        public static bool SegmentsIntersect(Point2 a0, Point2 a1, Point2 b0, Point2 b1)
        {
            int o1 = Orientation(a0, a1, b0), o2 = Orientation(a0, a1, b1);
            int o3 = Orientation(b0, b1, a0), o4 = Orientation(b0, b1, a1);
            if (o1 * o2 < 0 && o3 * o4 < 0) return true;
            return (o1 == 0 && OnSegment(a0, a1, b0)) || (o2 == 0 && OnSegment(a0, a1, b1)) ||
                   (o3 == 0 && OnSegment(b0, b1, a0)) || (o4 == 0 && OnSegment(b0, b1, a1));
        }

        /// <summary>
        /// Intersection point of two properly crossing segments. Returns false when the point is not
        /// an integer millimetre point (caller must reject, never round).
        /// </summary>
        public static bool TryProperIntersection(Point2 a0, Point2 a1, Point2 b0, Point2 b1, out Point2 point)
        {
            long dx = a1.X - a0.X, dz = a1.Z - a0.Z;
            long ex = b1.X - b0.X, ez = b1.Z - b0.Z;
            var den = new BigInteger(Cross(dx, dz, ex, ez));
            var num = new BigInteger(Cross(b0.X - a0.X, b0.Z - a0.Z, ex, ez));
            var nx = num * dx;
            var nz = num * dz;
            if (!(nx % den).IsZero || !(nz % den).IsZero)
            {
                point = default;
                return false;
            }
            point = new Point2(a0.X + (long)(nx / den), a0.Z + (long)(nz / den));
            return true;
        }

        /// <summary>Twice the signed shoelace area of a ring (positive = CCW in the (x,z) plane).</summary>
        public static long SignedArea2(IReadOnlyList<Point2> ring)
        {
            long sum = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                Point2 a = ring[i], b = ring[(i + 1) % ring.Count];
                sum = checked(sum + Cross(a.X, a.Z, b.X, b.Z));
            }
            return sum;
        }

        /// <summary>Exact winding number of ring around p; p must not lie on the ring.</summary>
        public static int WindingNumber(IReadOnlyList<Point2> ring, Point2 p)
        {
            int wn = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                Point2 a = ring[i], b = ring[(i + 1) % ring.Count];
                if (a.Z <= p.Z)
                {
                    if (b.Z > p.Z && Orientation(a, b, p) > 0) wn++;
                }
                else if (b.Z <= p.Z && Orientation(a, b, p) < 0)
                {
                    wn--;
                }
            }
            return wn;
        }

        public static long Gcd(long a, long b)
        {
            a = Math.Abs(a);
            b = Math.Abs(b);
            while (b != 0)
            {
                long t = a % b;
                a = b;
                b = t;
            }
            return a;
        }

        public static bool TryExactSqrt(long value, out long root)
        {
            root = 0;
            if (value < 0) return false;
            long r = (long)Math.Sqrt(value);
            while (r > 0 && checked(r * r) > value) r--;
            while (checked((r + 1) * (r + 1)) <= value) r++;
            root = r;
            return r * r == value;
        }
    }
}
