using System.Collections.Generic;

namespace HouseBuilder.Core.World.Geometry
{
    /// <summary>Rectangular opening in host-local coordinates; offset from host start node (GEO-05, GEO-10).</summary>
    public readonly struct OpeningSpec
    {
        public readonly long OffsetMm;
        public readonly long WidthMm;
        public readonly long SillMm;
        public readonly long HeightMm;

        public OpeningSpec(long offsetMm, long widthMm, long sillMm, long heightMm)
        {
            OffsetMm = offsetMm;
            WidthMm = widthMm;
            SillMm = sillMm;
            HeightMm = heightMm;
        }

        public long End => OffsetMm + WidthMm;
        public long Top => SillMm + HeightMm;
    }

    public readonly struct SplitOpeningRemap
    {
        public readonly int OpeningIndex;
        /// <summary>0 = part containing the original start (inherits host ID), 1 = new part.</summary>
        public readonly int Part;
        public readonly long NewOffsetMm;

        public SplitOpeningRemap(int openingIndex, int part, long newOffsetMm)
        {
            OpeningIndex = openingIndex;
            Part = part;
            NewOffsetMm = newOffsetMm;
        }
    }

    public static class OpeningRules
    {
        /// <param name="edgeClearanceMm">Construction profile clearance; fixtures use 0 to isolate geometry.</param>
        public static GeometryResult<long> ValidateAndNetSideArea(long wallLengthMm, long wallHeightMm, IReadOnlyList<OpeningSpec> openings, long edgeClearanceMm = 0)
        {
            foreach (var o in openings)
            {
                if (o.WidthMm <= 0 || o.HeightMm <= 0 || o.SillMm < 0 ||
                    o.OffsetMm < edgeClearanceMm || o.End > wallLengthMm - edgeClearanceMm || o.Top > wallHeightMm)
                    return GeometryResult<long>.Fail(GeometryError.OpeningOutsideWall);
            }
            for (int i = 0; i < openings.Count; i++)
                for (int j = i + 1; j < openings.Count; j++)
                    if (Overlap(openings[i], openings[j]))
                        return GeometryResult<long>.Fail(GeometryError.OpeningConflict);
            long area = checked(wallLengthMm * wallHeightMm);
            foreach (var o in openings) area -= checked(o.WidthMm * o.HeightMm);
            return GeometryResult<long>.Ok(area);
        }

        /// <summary>GEO-T09: a split strictly inside an opening is rejected; openings after the split move to the new part.</summary>
        public static GeometryResult<IReadOnlyList<SplitOpeningRemap>> PlanSplit(long wallLengthMm, long splitMm, IReadOnlyList<OpeningSpec> openings)
        {
            if (splitMm <= 0 || splitMm >= wallLengthMm)
                return GeometryResult<IReadOnlyList<SplitOpeningRemap>>.Fail(GeometryError.SegmentTooShort);
            var remap = new List<SplitOpeningRemap>(openings.Count);
            for (int i = 0; i < openings.Count; i++)
            {
                var o = openings[i];
                if (o.OffsetMm < splitMm && splitMm < o.End)
                    return GeometryResult<IReadOnlyList<SplitOpeningRemap>>.Fail(GeometryError.OpeningConflict);
                remap.Add(o.OffsetMm >= splitMm
                    ? new SplitOpeningRemap(i, 1, o.OffsetMm - splitMm)
                    : new SplitOpeningRemap(i, 0, o.OffsetMm));
            }
            return GeometryResult<IReadOnlyList<SplitOpeningRemap>>.Ok(remap);
        }

        /// <summary>GEO-10/GEO-T18: reversing a host maps offset to length - offset - width.</summary>
        public static long ReversedOffset(long wallLengthMm, OpeningSpec o) => wallLengthMm - o.OffsetMm - o.WidthMm;

        /// <summary>True when two openings share wall area (touching edges do not count).</summary>
        public static bool Overlap(OpeningSpec a, OpeningSpec b) =>
            System.Math.Max(a.OffsetMm, b.OffsetMm) < System.Math.Min(a.End, b.End) &&
            System.Math.Max(a.SillMm, b.SillMm) < System.Math.Min(a.Top, b.Top);
    }
}
