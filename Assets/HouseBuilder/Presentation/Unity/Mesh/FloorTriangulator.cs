using System;
using System.Collections.Generic;
using HouseBuilder.Core.World.Geometry;

namespace HouseBuilder.Presentation.Unity.Mesh
{
    /// <summary>
    /// Prototype room-floor triangulation (IMP-04): ear clipping with holes merged by bridges (Eberly).
    /// Works on integer mm points with exact 64-bit predicates; collinear pass-through and spike vertices are removed first.
    /// Output: triangle list over the returned vertex list, CCW in the domain (x, z) plane.
    /// </summary>
    public static class FloorTriangulator
    {
        public sealed class Result
        {
            public readonly List<Point2> Vertices = new List<Point2>();
            public readonly List<int> Triangles = new List<int>();
            /// <summary>Times no strict ear was found and a fallback clip was used (0 for well-formed rooms).</summary>
            public int Fallbacks;
        }

        public static Result Triangulate(IReadOnlyList<Point2> outer, IReadOnlyList<IReadOnlyList<Point2>> holes)
        {
            var ring = Clean(outer);
            if (SignedArea2(ring) < 0) ring.Reverse();
            var cleanedHoles = new List<List<Point2>>();
            if (holes != null)
            {
                foreach (var h in holes)
                {
                    var c = Clean(h);
                    if (c.Count < 3) continue;
                    if (SignedArea2(c) > 0) c.Reverse(); // holes CW
                    cleanedHoles.Add(c);
                }
            }
            cleanedHoles.Sort((a, b) => MaxX(b).CompareTo(MaxX(a)));
            foreach (var h in cleanedHoles) ring = Bridge(ring, h);
            return EarClip(ring);
        }

        private static long MaxX(List<Point2> ring)
        {
            long m = long.MinValue;
            foreach (var p in ring) if (p.X > m) m = p.X;
            return m;
        }

        public static long Cross(Point2 o, Point2 a, Point2 b) => (a.X - o.X) * (b.Z - o.Z) - (a.Z - o.Z) * (b.X - o.X);

        public static long SignedArea2(IReadOnlyList<Point2> ring)
        {
            long s = 0;
            for (int i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Count];
                s += a.X * b.Z - b.X * a.Z;
            }
            return s;
        }

        /// <summary>Drop consecutive duplicates and zero-turn vertices (collinear pass-through and spikes) until stable.</summary>
        private static List<Point2> Clean(IReadOnlyList<Point2> input)
        {
            var r = new List<Point2>(input);
            bool changed = true;
            while (changed && r.Count >= 3)
            {
                changed = false;
                for (int i = 0; i < r.Count && r.Count >= 3; i++)
                {
                    var prev = r[(i - 1 + r.Count) % r.Count];
                    var cur = r[i];
                    var next = r[(i + 1) % r.Count];
                    if (cur.Equals(prev) || Cross(prev, cur, next) == 0)
                    {
                        r.RemoveAt(i);
                        changed = true;
                        i--;
                    }
                }
            }
            return r;
        }

        /// <summary>Connect a CW hole to the CCW outer ring through a mutually visible vertex pair.</summary>
        private static List<Point2> Bridge(List<Point2> outer, List<Point2> hole)
        {
            int mi = 0;
            for (int i = 1; i < hole.Count; i++)
                if (hole[i].X > hole[mi].X || hole[i].X == hole[mi].X && hole[i].Z < hole[mi].Z) mi = i;
            Point2 m = hole[mi];

            // Ray from m towards +x: nearest outer edge crossing.
            double bestX = double.MaxValue;
            int bestEdge = -1;
            for (int i = 0; i < outer.Count; i++)
            {
                var a = outer[i];
                var b = outer[(i + 1) % outer.Count];
                if (a.Z == b.Z) continue;
                if (m.Z < Math.Min(a.Z, b.Z) || m.Z > Math.Max(a.Z, b.Z)) continue;
                double x = a.X + (double)(m.Z - a.Z) * (b.X - a.X) / (b.Z - a.Z);
                if (x < m.X) continue;
                if (x < bestX)
                {
                    bestX = x;
                    bestEdge = i;
                }
            }
            if (bestEdge < 0) return outer; // should not happen for a contained hole

            var ea = outer[bestEdge];
            var eb = outer[(bestEdge + 1) % outer.Count];
            int pi = ea.X > eb.X ? bestEdge : (bestEdge + 1) % outer.Count;
            Point2 p = outer[pi];

            // Reflex outer vertices inside triangle (m, i, p) could block visibility: take the one with the smallest angle to the ray.
            var iPoint = new Point2((long)Math.Round(bestX), m.Z);
            double bestAngle = double.MaxValue;
            for (int k = 0; k < outer.Count; k++)
            {
                var v = outer[k];
                if (v.Equals(p)) continue;
                var prev = outer[(k - 1 + outer.Count) % outer.Count];
                var next = outer[(k + 1) % outer.Count];
                if (Cross(prev, v, next) >= 0) continue; // convex in CCW ring
                if (!InTriangleInclusive(v, m, iPoint, p) && !InTriangleInclusive(v, m, p, iPoint)) continue;
                double angle = Math.Atan2(Math.Abs(v.Z - m.Z), v.X - m.X);
                if (angle < bestAngle)
                {
                    bestAngle = angle;
                    pi = k;
                }
            }

            var merged = new List<Point2>(outer.Count + hole.Count + 2);
            for (int k = 0; k <= pi; k++) merged.Add(outer[k]);
            for (int k = 0; k <= hole.Count; k++) merged.Add(hole[(mi + k) % hole.Count]);
            merged.Add(outer[pi]);
            for (int k = pi + 1; k < outer.Count; k++) merged.Add(outer[k]);
            return merged;
        }

        private static bool InTriangleInclusive(Point2 p, Point2 a, Point2 b, Point2 c)
        {
            long d1 = Cross(a, b, p), d2 = Cross(b, c, p), d3 = Cross(c, a, p);
            bool hasNeg = d1 < 0 || d2 < 0 || d3 < 0;
            bool hasPos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(hasNeg && hasPos);
        }

        private static Result EarClip(List<Point2> ring)
        {
            var result = new Result();
            result.Vertices.AddRange(ring);
            var idx = new List<int>(ring.Count);
            for (int i = 0; i < ring.Count; i++) idx.Add(i);

            int guard = 0;
            while (idx.Count > 3 && guard++ < 100000)
            {
                bool clipped = false;
                for (int k = 0; k < idx.Count; k++)
                {
                    int ip = idx[(k - 1 + idx.Count) % idx.Count], ic = idx[k], inx = idx[(k + 1) % idx.Count];
                    Point2 a = ring[ip], b = ring[ic], c = ring[inx];
                    long cr = Cross(a, b, c);
                    if (cr < 0) continue;
                    if (cr == 0)
                    {
                        // Degenerate (bridge seam or collinear): drop without emitting a triangle.
                        idx.RemoveAt(k);
                        clipped = true;
                        break;
                    }
                    bool blocked = false;
                    foreach (int o in idx)
                    {
                        if (o == ip || o == ic || o == inx) continue;
                        var q = ring[o];
                        if (q.Equals(a) || q.Equals(b) || q.Equals(c)) continue;
                        if (InTriangleInclusive(q, a, b, c)) { blocked = true; break; }
                    }
                    if (blocked) continue;
                    result.Triangles.Add(ip);
                    result.Triangles.Add(ic);
                    result.Triangles.Add(inx);
                    idx.RemoveAt(k);
                    clipped = true;
                    break;
                }
                if (!clipped)
                {
                    // Fallback: clip the first convex vertex anyway and count it.
                    result.Fallbacks++;
                    int k = 0;
                    for (; k < idx.Count; k++)
                        if (Cross(ring[idx[(k - 1 + idx.Count) % idx.Count]], ring[idx[k]], ring[idx[(k + 1) % idx.Count]]) > 0) break;
                    if (k == idx.Count) break;
                    result.Triangles.Add(idx[(k - 1 + idx.Count) % idx.Count]);
                    result.Triangles.Add(idx[k]);
                    result.Triangles.Add(idx[(k + 1) % idx.Count]);
                    idx.RemoveAt(k);
                }
            }
            if (idx.Count == 3 && Cross(ring[idx[0]], ring[idx[1]], ring[idx[2]]) > 0)
            {
                result.Triangles.Add(idx[0]);
                result.Triangles.Add(idx[1]);
                result.Triangles.Add(idx[2]);
            }
            return result;
        }

        /// <summary>Even-odd point in polygon in mm (doubles; used only for the CPU-side raycast check).</summary>
        public static bool Contains(IReadOnlyList<Point2> ring, double x, double z)
        {
            bool inside = false;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            {
                double xi = ring[i].X, zi = ring[i].Z, xj = ring[j].X, zj = ring[j].Z;
                if ((zi > z) != (zj > z) && x < (xj - xi) * (z - zi) / (zj - zi) + xi) inside = !inside;
            }
            return inside;
        }

        public static double TriangleArea2Sum(Result r)
        {
            double s = 0;
            for (int t = 0; t < r.Triangles.Count; t += 3)
                s += Cross(r.Vertices[r.Triangles[t]], r.Vertices[r.Triangles[t + 1]], r.Vertices[r.Triangles[t + 2]]);
            return s;
        }
    }
}
