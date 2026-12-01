using System;
using System.Collections.Generic;

namespace HouseBuilder.Core.World.Geometry
{
    public readonly struct SegmentInput
    {
        public readonly Point2 Start;
        public readonly Point2 End;

        public SegmentInput(Point2 start, Point2 end)
        {
            Start = start;
            End = end;
        }
    }

    /// <summary>Normalized edge between canonical node indices (A &lt; B).</summary>
    public readonly struct GraphEdge
    {
        public readonly int A;
        public readonly int B;
        /// <summary>Index of the input segment this edge came from (for ID inheritance / remap plans).</summary>
        public readonly int Source;

        public GraphEdge(int a, int b, int source)
        {
            A = a;
            B = b;
            Source = source;
        }
    }

    public sealed class NormalizedGraph
    {
        public NormalizedGraph(IReadOnlyList<Point2> nodes, IReadOnlyList<GraphEdge> edges, int droppedDuplicates)
        {
            Nodes = nodes;
            Edges = edges;
            DroppedDuplicates = droppedDuplicates;
        }

        /// <summary>Nodes sorted by (X, Z); index is canonical and independent of input order.</summary>
        public IReadOnlyList<Point2> Nodes { get; }

        /// <summary>Edges sorted by (A, B).</summary>
        public IReadOnlyList<GraphEdge> Edges { get; }

        /// <summary>Exact duplicate input segments treated as no-op (GEO-T05 duplicate case).</summary>
        public int DroppedDuplicates { get; }
    }

    public sealed class GeometryProfile
    {
        /// <summary>Minimum wall piece length after splitting (GEO-01 candidate 250 mm).</summary>
        public long MinSegmentLengthMm { get; set; } = 250;

        public static GeometryProfile Default => new GeometryProfile();
    }

    /// <summary>
    /// GEO-02 graph normalization: classify every pair of segments exactly (disjoint, endpoint, T,
    /// proper crossing, collinear overlap), split at integer intersection points, merge coincident nodes.
    /// Prototype uses O(n^2) candidate pairs; a spatial index is an optimisation to measure in S1.
    /// </summary>
    public static class WallGraph
    {
        public static GeometryResult<NormalizedGraph> Normalize(IReadOnlyList<SegmentInput> input, GeometryProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));

            // 1. Validate and drop exact duplicates (no-op).
            var segments = new List<SegmentInput>(input.Count);
            var sourceIndex = new List<int>(input.Count);
            var seen = new HashSet<(Point2, Point2)>();
            int duplicates = 0;
            for (int i = 0; i < input.Count; i++)
            {
                var s = input[i];
                if (!ExactMath.InRange(s.Start) || !ExactMath.InRange(s.End))
                    return GeometryResult<NormalizedGraph>.Fail(GeometryError.CoordinateOutOfRange);
                if (s.Start == s.End)
                    return GeometryResult<NormalizedGraph>.Fail(GeometryError.ZeroLengthSegment);
                var key = s.Start.CompareTo(s.End) < 0 ? (s.Start, s.End) : (s.End, s.Start);
                if (!seen.Add(key))
                {
                    duplicates++;
                    continue;
                }
                segments.Add(s);
                sourceIndex.Add(i);
            }

            // 2. Pairwise exact classification; collect split points per segment.
            var splits = new List<Point2>[segments.Count];
            for (int i = 0; i < segments.Count; i++)
                splits[i] = new List<Point2> { segments[i].Start, segments[i].End };

            for (int i = 0; i < segments.Count; i++)
            {
                Point2 a0 = segments[i].Start, a1 = segments[i].End;
                for (int j = i + 1; j < segments.Count; j++)
                {
                    Point2 b0 = segments[j].Start, b1 = segments[j].End;
                    int o1 = ExactMath.Orientation(a0, a1, b0), o2 = ExactMath.Orientation(a0, a1, b1);
                    if (o1 == 0 && o2 == 0)
                    {
                        if (CollinearOverlapLength(a0, a1, b0, b1) > 0)
                            return GeometryResult<NormalizedGraph>.Fail(GeometryError.CollinearOverlap);
                        continue; // disjoint or touching at a shared endpoint
                    }
                    int o3 = ExactMath.Orientation(b0, b1, a0), o4 = ExactMath.Orientation(b0, b1, a1);
                    if (o1 * o2 > 0 || o3 * o4 > 0) continue; // disjoint

                    if (o1 != 0 && o2 != 0 && o3 != 0 && o4 != 0)
                    {
                        if (!ExactMath.TryProperIntersection(a0, a1, b0, b1, out var x))
                            return GeometryResult<NormalizedGraph>.Fail(GeometryError.FractionalIntersection);
                        splits[i].Add(x);
                        splits[j].Add(x);
                        continue;
                    }
                    // T-junction or shared endpoint: the touching endpoint becomes a split point.
                    if (o1 == 0) splits[i].Add(b0);
                    if (o2 == 0) splits[i].Add(b1);
                    if (o3 == 0) splits[j].Add(a0);
                    if (o4 == 0) splits[j].Add(a1);
                }
            }

            // 3. Emit sub-edges in parameter order; enforce minimum length.
            long minSq = checked(profile.MinSegmentLengthMm * profile.MinSegmentLengthMm);
            var rawEdges = new List<(Point2 a, Point2 b, int src)>();
            for (int i = 0; i < segments.Count; i++)
            {
                Point2 a0 = segments[i].Start;
                long dx = segments[i].End.X - a0.X, dz = segments[i].End.Z - a0.Z;
                var pts = splits[i];
                pts.Sort((p, q) => ExactMath.DotAlong(a0, dx, dz, p).CompareTo(ExactMath.DotAlong(a0, dx, dz, q)));
                for (int k = 1; k < pts.Count; k++)
                {
                    if (pts[k] == pts[k - 1]) continue;
                    Point2 prev = pts[k - 1];
                    if (ExactMath.LengthSquared(prev, pts[k]) < minSq)
                        return GeometryResult<NormalizedGraph>.Fail(GeometryError.SegmentTooShort);
                    rawEdges.Add((prev, pts[k], sourceIndex[i]));
                }
            }

            // 4. Canonical node numbering (sorted coordinates) and edge ordering.
            var nodeSet = new SortedSet<Point2>();
            foreach (var e in rawEdges)
            {
                nodeSet.Add(e.a);
                nodeSet.Add(e.b);
            }
            var nodes = new List<Point2>(nodeSet);
            var index = new Dictionary<Point2, int>(nodes.Count);
            for (int i = 0; i < nodes.Count; i++) index[nodes[i]] = i;

            var edges = new List<GraphEdge>(rawEdges.Count);
            foreach (var e in rawEdges)
            {
                int a = index[e.a], b = index[e.b];
                edges.Add(a < b ? new GraphEdge(a, b, e.src) : new GraphEdge(b, a, e.src));
            }
            edges.Sort((p, q) => p.A != q.A ? p.A.CompareTo(q.A) : p.B.CompareTo(q.B));
            return GeometryResult<NormalizedGraph>.Ok(new NormalizedGraph(nodes, edges, duplicates));
        }

        /// <summary>Overlap length (in squared-direction units) of two collinear segments; 0 when only touching.</summary>
        private static long CollinearOverlapLength(Point2 a0, Point2 a1, Point2 b0, Point2 b1)
        {
            long dx = a1.X - a0.X, dz = a1.Z - a0.Z;
            long ta1 = ExactMath.DotAlong(a0, dx, dz, a1);
            long tb0 = ExactMath.DotAlong(a0, dx, dz, b0);
            long tb1 = ExactMath.DotAlong(a0, dx, dz, b1);
            long lo = Math.Max(0, Math.Min(tb0, tb1));
            long hi = Math.Min(ta1, Math.Max(tb0, tb1));
            return hi - lo;
        }
    }
}
