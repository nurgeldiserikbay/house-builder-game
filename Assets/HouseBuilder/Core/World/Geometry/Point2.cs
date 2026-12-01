using System;

namespace HouseBuilder.Core.World.Geometry
{
    /// <summary>Plan-view point in the domain (x,z) plane, integer millimetres (WORLD_MODEL WM-03).</summary>
    public readonly struct Point2 : IEquatable<Point2>, IComparable<Point2>
    {
        public readonly long X;
        public readonly long Z;

        public Point2(long x, long z)
        {
            X = x;
            Z = z;
        }

        public bool Equals(Point2 other) => X == other.X && Z == other.Z;
        public override bool Equals(object obj) => obj is Point2 p && Equals(p);
        public override int GetHashCode() => unchecked((X.GetHashCode() * 397) ^ Z.GetHashCode());
        public static bool operator ==(Point2 a, Point2 b) => a.Equals(b);
        public static bool operator !=(Point2 a, Point2 b) => !a.Equals(b);

        /// <summary>Canonical order: X, then Z. Used for deterministic node numbering.</summary>
        public int CompareTo(Point2 other)
        {
            int c = X.CompareTo(other.X);
            return c != 0 ? c : Z.CompareTo(other.Z);
        }

        public override string ToString() => "(" + X + "," + Z + ")";
    }
}
