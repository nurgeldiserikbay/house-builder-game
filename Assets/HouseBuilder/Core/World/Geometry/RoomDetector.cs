using System;
using System.Collections.Generic;

namespace HouseBuilder.Core.World.Geometry
{
    public sealed class DetectedRoom
    {
        public DetectedRoom(IReadOnlyList<Point2> boundary, long boundaryArea2, IReadOnlyList<IReadOnlyList<Point2>> holes, long netArea2)
        {
            Boundary = boundary;
            BoundaryArea2 = boundaryArea2;
            Holes = holes;
            NetArea2 = netArea2;
        }

        /// <summary>CCW boundary cycle (may repeat vertices when a bridge/dangling wall enters the room).</summary>
        public IReadOnlyList<Point2> Boundary { get; }
        public long BoundaryArea2 { get; }
        /// <summary>Outer boundaries of components nested directly inside this room (CW).</summary>
        public IReadOnlyList<IReadOnlyList<Point2>> Holes { get; }
        /// <summary>Twice the centerline area minus directly nested components.</summary>
        public long NetArea2 { get; }
        public long NetAreaMm2 => NetArea2 / 2;
    }

    /// <summary>
    /// GEO-03 room detection on a normalized graph via half-edges. Outgoing edges are ordered by
    /// half-plane + exact cross product (no atan). Faces are traced with the face on the left; positive
    /// signed area = bounded face. Disconnected components are nested by exact winding test.
    /// </summary>
    public static class RoomDetector
    {
        public static IReadOnlyList<DetectedRoom> Detect(NormalizedGraph graph)
        {
            var nodes = graph.Nodes;
            int halfCount = graph.Edges.Count * 2;
            var tail = new int[halfCount];
            var head = new int[halfCount];
            for (int e = 0; e < graph.Edges.Count; e++)
            {
                tail[2 * e] = graph.Edges[e].A;
                head[2 * e] = graph.Edges[e].B;
                tail[2 * e + 1] = graph.Edges[e].B;
                head[2 * e + 1] = graph.Edges[e].A;
            }

            // Outgoing half-edges per node, sorted CCW starting from +X.
            var outgoing = new List<int>[nodes.Count];
            for (int i = 0; i < nodes.Count; i++) outgoing[i] = new List<int>();
            for (int h = 0; h < halfCount; h++) outgoing[tail[h]].Add(h);
            var position = new int[halfCount];
            for (int i = 0; i < nodes.Count; i++)
            {
                Point2 o = nodes[i];
                outgoing[i].Sort((p, q) => CompareDirection(
                    nodes[head[p]].X - o.X, nodes[head[p]].Z - o.Z,
                    nodes[head[q]].X - o.X, nodes[head[q]].Z - o.Z));
                for (int k = 0; k < outgoing[i].Count; k++) position[outgoing[i][k]] = k;
            }

            // Trace faces: next(h) = clockwise neighbour of twin(h) at head(h).
            var faceOf = new int[halfCount];
            for (int h = 0; h < halfCount; h++) faceOf[h] = -1;
            var cycles = new List<List<int>>();
            for (int start = 0; start < halfCount; start++)
            {
                if (faceOf[start] >= 0) continue;
                var cycle = new List<int>();
                int h = start;
                do
                {
                    faceOf[h] = cycles.Count;
                    cycle.Add(h);
                    int v = head[h];
                    int twin = h ^ 1;
                    var list = outgoing[v];
                    h = list[(position[twin] - 1 + list.Count) % list.Count];
                } while (h != start);
                cycles.Add(cycle);
            }

            // Components (union-find over edges).
            var parent = new int[nodes.Count];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            foreach (var e in graph.Edges) Union(parent, e.A, e.B);

            var rings = new List<Point2[]>(cycles.Count);
            var area2 = new long[cycles.Count];
            for (int c = 0; c < cycles.Count; c++)
            {
                var ring = new Point2[cycles[c].Count];
                for (int k = 0; k < ring.Length; k++) ring[k] = nodes[tail[cycles[c][k]]];
                rings.Add(ring);
                area2[c] = ExactMath.SignedArea2(ring);
            }

            // Each component has exactly one non-positive cycle: its outer boundary.
            var outerOfComponent = new Dictionary<int, int>();
            for (int c = 0; c < cycles.Count; c++)
                if (area2[c] <= 0) outerOfComponent[Find(parent, tail[cycles[c][0]])] = c;

            var bounded = new List<int>();
            for (int c = 0; c < cycles.Count; c++)
                if (area2[c] > 0) bounded.Add(c);

            // Nest each component's outer boundary into the smallest bounded face (of another component) containing it.
            var holesOf = new Dictionary<int, List<int>>();
            foreach (var kv in outerOfComponent)
            {
                int comp = kv.Key, outer = kv.Value;
                Point2 probe = rings[outer][0];
                int best = -1;
                foreach (int f in bounded)
                {
                    if (Find(parent, tail[cycles[f][0]]) == comp) continue;
                    if (ExactMath.WindingNumber(rings[f], probe) == 0) continue;
                    if (best < 0 || area2[f] < area2[best]) best = f;
                }
                if (best < 0) continue;
                if (!holesOf.TryGetValue(best, out var l)) holesOf[best] = l = new List<int>();
                l.Add(outer);
            }

            var rooms = new List<DetectedRoom>(bounded.Count);
            foreach (int f in bounded)
            {
                long net = area2[f];
                var holes = new List<IReadOnlyList<Point2>>();
                if (holesOf.TryGetValue(f, out var hs))
                {
                    foreach (int hc in hs)
                    {
                        net += area2[hc]; // outer boundaries are CW (negative)
                        holes.Add(rings[hc]);
                    }
                }
                rooms.Add(new DetectedRoom(Canonical(rings[f]), area2[f], holes, net));
            }
            rooms.Sort((a, b) =>
            {
                int c = a.NetArea2.CompareTo(b.NetArea2);
                return c != 0 ? c : a.Boundary[0].CompareTo(b.Boundary[0]);
            });
            return rooms;
        }

        /// <summary>Rotate ring to start at its smallest vertex (comparison only, not identity).</summary>
        private static IReadOnlyList<Point2> Canonical(Point2[] ring)
        {
            int min = 0;
            for (int i = 1; i < ring.Length; i++)
                if (ring[i].CompareTo(ring[min]) < 0) min = i;
            var r = new Point2[ring.Length];
            for (int i = 0; i < ring.Length; i++) r[i] = ring[(min + i) % ring.Length];
            return r;
        }

        private static int Half(long x, long z) => (z < 0 || (z == 0 && x < 0)) ? 1 : 0;

        private static int CompareDirection(long ax, long az, long bx, long bz)
        {
            int ha = Half(ax, az), hb = Half(bx, bz);
            if (ha != hb) return ha.CompareTo(hb);
            long c = ExactMath.Cross(ax, az, bx, bz);
            return c > 0 ? -1 : c < 0 ? 1 : 0;
        }

        private static int Find(int[] p, int x)
        {
            while (p[x] != x) x = p[x] = p[p[x]];
            return x;
        }

        private static void Union(int[] p, int a, int b)
        {
            a = Find(p, a);
            b = Find(p, b);
            if (a != b) p[Math.Max(a, b)] = Math.Min(a, b);
        }
    }
}
