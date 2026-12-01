using System.Collections.Generic;

namespace HouseBuilder.Core.World.Geometry
{
    public sealed class GableRoofResult
    {
        public long RidgeLengthMm { get; set; }
        public long SlopeLengthMm { get; set; }
        public long RoofAreaMm2 { get; set; }
    }

    /// <summary>GEO-07 / GEO-T12 prototype. Only axis-aligned rectangles and zero overhang for gable (GEO-10 first checker scope).</summary>
    public static class RoofRules
    {
        public static GeometryResult<long> FlatProjectedArea(IReadOnlyList<Point2> footprint, long overhangMm)
        {
            if (overhangMm < 0) return GeometryResult<long>.Fail(GeometryError.InvalidRoofParameters);
            if (overhangMm != 0) return GeometryResult<long>.Fail(GeometryError.OffsetNotSupported);
            return PolygonRules.NetAreaWithHoles(footprint, new IReadOnlyList<Point2>[0]);
        }

        public static GeometryResult<GableRoofResult> Gable(IReadOnlyList<Point2> footprint, char ridgeAxis, long riseMm, long overhangMm)
        {
            if (riseMm <= 0 || overhangMm < 0 || (ridgeAxis != 'X' && ridgeAxis != 'Z'))
                return GeometryResult<GableRoofResult>.Fail(GeometryError.InvalidRoofParameters);
            if (footprint.Count != 4 || !PolygonRules.IsSimpleRing(footprint))
                return GeometryResult<GableRoofResult>.Fail(GeometryError.UnsupportedRoofFootprint);
            var xs = new HashSet<long>();
            var zs = new HashSet<long>();
            foreach (var p in footprint)
            {
                xs.Add(p.X);
                zs.Add(p.Z);
            }
            if (xs.Count != 2 || zs.Count != 2)
                return GeometryResult<GableRoofResult>.Fail(GeometryError.UnsupportedRoofFootprint);
            if (overhangMm != 0)
                return GeometryResult<GableRoofResult>.Fail(GeometryError.OffsetNotSupported);

            long minX = long.MaxValue, maxX = long.MinValue, minZ = long.MaxValue, maxZ = long.MinValue;
            foreach (var p in footprint)
            {
                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
                if (p.Z < minZ) minZ = p.Z;
                if (p.Z > maxZ) maxZ = p.Z;
            }
            long ridge = ridgeAxis == 'X' ? maxX - minX : maxZ - minZ;
            long span = ridgeAxis == 'X' ? maxZ - minZ : maxX - minX;
            if (span % 2 != 0) return GeometryResult<GableRoofResult>.Fail(GeometryError.NonIntegralDerivedLength);
            long run = span / 2;
            // Irrational slope lengths must not become authoritative data (GEO-10); numeric policy is an S1 ADR.
            if (!ExactMath.TryExactSqrt(checked(run * run + riseMm * riseMm), out long slope))
                return GeometryResult<GableRoofResult>.Fail(GeometryError.NonIntegralDerivedLength);
            return GeometryResult<GableRoofResult>.Ok(new GableRoofResult
            {
                RidgeLengthMm = ridge,
                SlopeLengthMm = slope,
                RoofAreaMm2 = checked(2 * ridge * slope),
            });
        }
    }
}
