using System;
using System.Collections.Generic;
using System.Linq;
using HouseBuilder.Core.World.Geometry;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>GEO-T13, T15, T16, T17, T18, T21 (partial) and extra S1 cases not covered by docs fixtures.</summary>
    public class GeometryPropertyTests
    {
        private static Point2 P(long x, long z) => new Point2(x, z);
        private static SegmentInput S(long x0, long z0, long x1, long z1) => new SegmentInput(P(x0, z0), P(x1, z1));

        private static string Canonical(NormalizedGraph g, IReadOnlyList<DetectedRoom> rooms) =>
            string.Join(";", g.Nodes) + "|" + string.Join(";", g.Edges.Select(e => e.A + "-" + e.B)) + "|" +
            string.Join(";", rooms.Select(r => r.NetArea2 + ":" + string.Join(",", r.Boundary)));

        [Fact]
        public void GEO_T13_InputOrderAndDirectionDoNotChangeResult()
        {
            var segs = new List<SegmentInput>
            {
                S(0, 0, 6000, 0), S(6000, 0, 6000, 4000), S(6000, 4000, 0, 4000), S(0, 4000, 0, 0),
                S(3000, 0, 3000, 4000), S(0, 2000, 6000, 2000), S(1000, 1000, 1000, 1500),
            };
            var reference = WallGraph.Normalize(segs, GeometryProfile.Default);
            Assert.True(reference.IsOk, reference.Error);
            string expected = Canonical(reference.Value, RoomDetector.Detect(reference.Value));
            Assert.Equal(4, RoomDetector.Detect(reference.Value).Count);

            var rng = new Random(1234);
            for (int i = 0; i < 50; i++)
            {
                var shuffled = segs.OrderBy(_ => rng.Next())
                    .Select(s => rng.Next(2) == 0 ? s : new SegmentInput(s.End, s.Start)).ToList();
                var r = WallGraph.Normalize(shuffled, GeometryProfile.Default);
                Assert.True(r.IsOk, r.Error);
                Assert.Equal(expected, Canonical(r.Value, RoomDetector.Detect(r.Value)));
            }
        }

        [Fact]
        public void GEO_T05_ExactDuplicateIsNoOp()
        {
            var r = WallGraph.Normalize(new[] { S(0, 0, 4000, 0), S(4000, 0, 0, 0) }, GeometryProfile.Default);
            Assert.True(r.IsOk);
            Assert.Equal(1, r.Value.DroppedDuplicates);
            Assert.Single(r.Value.Edges);
        }

        [Fact]
        public void CollinearTouchingAtEndpointIsAllowed()
        {
            var r = WallGraph.Normalize(new[] { S(0, 0, 2000, 0), S(2000, 0, 5000, 0) }, GeometryProfile.Default);
            Assert.True(r.IsOk, r.Error);
            Assert.Equal(3, r.Value.Nodes.Count);
        }

        [Fact]
        public void SplitShorterThanMinimumIsRejected()
        {
            var r = WallGraph.Normalize(new[] { S(0, 0, 4000, 0), S(100, 0, 100, 3000) }, GeometryProfile.Default);
            Assert.Equal(GeometryError.SegmentTooShort, r.Error);
        }

        [Fact]
        public void ZeroLengthAndOutOfRangeRejected()
        {
            Assert.Equal(GeometryError.ZeroLengthSegment, WallGraph.Normalize(new[] { S(5, 5, 5, 5) }, GeometryProfile.Default).Error);
            Assert.Equal(GeometryError.CoordinateOutOfRange,
                WallGraph.Normalize(new[] { S(0, 0, 1L << 40, 0) }, GeometryProfile.Default).Error);
        }

        [Fact]
        public void RoomWithDanglingWallAndBridgeKeepsArea()
        {
            // 4x4 room, a dangling wall inside, and an open "bridge" chain to a second 2x2 room outside.
            var segs = new[]
            {
                S(0, 0, 4000, 0), S(4000, 0, 4000, 4000), S(4000, 4000, 0, 4000), S(0, 4000, 0, 0),
                S(2000, 0, 2000, 1500),
                S(4000, 2000, 6000, 2000),
                S(6000, 2000, 8000, 2000), S(8000, 2000, 8000, 4000), S(8000, 4000, 6000, 4000), S(6000, 4000, 6000, 2000),
            };
            var g = WallGraph.Normalize(segs, GeometryProfile.Default);
            Assert.True(g.IsOk, g.Error);
            var rooms = RoomDetector.Detect(g.Value);
            Assert.Equal(new long[] { 4_000_000, 16_000_000 }, rooms.Select(r => r.NetAreaMm2).ToArray());
        }

        [Fact]
        public void DoublyNestedRingsSubtractOnlyDirectChildren()
        {
            var segs = new List<SegmentInput>();
            void Square(long a, long b)
            {
                segs.Add(S(a, a, b, a)); segs.Add(S(b, a, b, b)); segs.Add(S(b, b, a, b)); segs.Add(S(a, b, a, a));
            }
            Square(0, 12000);
            Square(2000, 10000);
            Square(4000, 8000);
            var g = WallGraph.Normalize(segs, GeometryProfile.Default);
            var rooms = RoomDetector.Detect(g.Value);
            // 144-64=80, 64-16=48, 16
            Assert.Equal(new long[] { 16_000_000, 48_000_000, 80_000_000 }, rooms.Select(r => r.NetAreaMm2).ToArray());
        }

        [Fact]
        public void LShapedInnerAreaUsesOrthogonalInset()
        {
            var ring = new[] { P(0, 0), P(6000, 0), P(6000, 2000), P(3000, 2000), P(3000, 5000), P(0, 5000) };
            var r = PolygonRules.OrthogonalInnerArea(ring, 200);
            // Inner L: (100..5900 x 100..1900) + (100..2900 x 1900..4900) = 5800*1800 + 2800*3000
            Assert.True(r.IsOk, r.Error);
            Assert.Equal(5800L * 1800 + 2800L * 3000, r.Value);
        }

        [Fact]
        public void NonOrthogonalInsetIsExplicitlyUnsupported()
        {
            var ring = new[] { P(0, 0), P(4000, 0), P(2000, 3000) };
            Assert.Equal(GeometryError.OffsetNotSupported, PolygonRules.OrthogonalInnerArea(ring, 200).Error);
        }

        [Fact]
        public void GEO_T16_SelfIntersectingOrTouchingPolygonRejected()
        {
            Assert.False(PolygonRules.IsSimpleRing(new[] { P(0, 0), P(4000, 4000), P(4000, 0), P(0, 4000) })); // bow-tie
            Assert.False(PolygonRules.IsSimpleRing(new[] { P(0, 0), P(4000, 0), P(4000, 4000), P(2000, 0), P(0, 4000) })); // vertex touches edge
            Assert.False(PolygonRules.IsSimpleRing(new[] { P(0, 0), P(4000, 0), P(2000, 0) })); // degenerate
            Assert.False(PolygonRules.IsSimpleRing(new[] { P(0, 0), P(4000, 0), P(4000, 4000), P(0, 0) })); // closing duplicate
            Assert.True(PolygonRules.IsSimpleRing(new[] { P(0, 0), P(4000, 0), P(4000, 4000), P(0, 4000) }));
        }

        [Fact]
        public void GEO_T17_HoleOutsideOrTouchingRejected()
        {
            var outer = new[] { P(0, 0), P(6000, 0), P(6000, 4000), P(0, 4000) };
            IReadOnlyList<Point2> Sq(long x, long z, long s) => new[] { P(x, z), P(x + s, z), P(x + s, z + s), P(x, z + s) };
            Assert.Equal(GeometryError.InvalidHole, PolygonRules.NetAreaWithHoles(outer, new[] { Sq(7000, 0, 1000) }).Error);
            Assert.Equal(GeometryError.InvalidHole, PolygonRules.NetAreaWithHoles(outer, new[] { Sq(0, 1000, 1000) }).Error);
            Assert.Equal(GeometryError.InvalidHole, PolygonRules.NetAreaWithHoles(outer, new[] { Sq(1000, 1000, 1000), Sq(2000, 1000, 1000) }).Error);
            Assert.Equal(GeometryError.InvalidHole, PolygonRules.NetAreaWithHoles(outer, new[] { Sq(1000, 1000, 2000), Sq(1500, 1500, 500) }).Error);
            Assert.Equal(22_000_000L, PolygonRules.NetAreaWithHoles(outer, new[] { Sq(1000, 1000, 1000), Sq(3000, 1000, 1000) }).Value);
        }

        [Fact]
        public void GEO_T18_ReverseHostRemapsOffset()
        {
            var o = new OpeningSpec(500, 900, 0, 2100);
            Assert.Equal(4600, OpeningRules.ReversedOffset(6000, o));
            var back = new OpeningSpec(4600, 900, 0, 2100);
            Assert.Equal(500, OpeningRules.ReversedOffset(6000, back));
        }

        [Fact]
        public void GableNonIntegralSlopeIsRejectedNotRounded()
        {
            var fp = new[] { P(0, 0), P(6000, 0), P(6000, 4000), P(0, 4000) };
            Assert.Equal(GeometryError.NonIntegralDerivedLength, RoofRules.Gable(fp, 'X', 1000, 0).Error);
        }

        [Fact]
        public void GEO_T21_NoLatticePointWithinToleranceIsRejected()
        {
            var r = SegmentSnap.SnapToSegmentLattice(P(0, 0), P(1000, 999), P(500, 500), 125);
            Assert.Equal(GeometryError.NoLatticePointInTolerance, r.Error);
        }

        [Fact(Skip = "Docs conflict: GEO-11 says 'nearest lattice point' = (1449,483), GEO-T21 expects (1500,500). Awaiting docs decision.")]
        public void GEO_T21_DiagonalSnapMatchesDocsExpectation()
        {
            var r = SegmentSnap.SnapToSegmentLattice(P(0, 0), P(3000, 1000), P(1450, 480), 125);
            Assert.Equal(P(1500, 500), r.Value);
        }

        [Fact]
        public void GEO_T21_NearestLatticePointPerGeo11Text()
        {
            var r = SegmentSnap.SnapToSegmentLattice(P(0, 0), P(3000, 1000), P(1450, 480), 125);
            Assert.True(r.IsOk);
            Assert.Equal(P(1449, 483), r.Value);
            Assert.Equal(0, ExactMath.Orientation(P(0, 0), P(3000, 1000), r.Value));
        }

        [Fact]
        public void GEO_T22_FortyFiveDegreeChainClosesWithoutFractionalNodes()
        {
            // Diamond with 45-degree walls on a 250 mm grid plus an axis-aligned cross wall.
            var segs = new[]
            {
                S(0, 2000, 2000, 0), S(2000, 0, 4000, 2000), S(4000, 2000, 2000, 4000), S(2000, 4000, 0, 2000),
                S(0, 2000, 4000, 2000),
            };
            var g = WallGraph.Normalize(segs, GeometryProfile.Default);
            Assert.True(g.IsOk, g.Error);
            Assert.Equal(new long[] { 4_000_000, 4_000_000 }, RoomDetector.Detect(g.Value).Select(r => r.NetAreaMm2).ToArray());
        }

        [Fact]
        public void GEO_T15_FuzzNeverThrowsAndIsDeterministic()
        {
            var rng = new Random(20261201);
            int ok = 0, rejected = 0;
            for (int iter = 0; iter < 2000; iter++)
            {
                int n = rng.Next(1, 12);
                var segs = new List<SegmentInput>();
                for (int i = 0; i < n; i++)
                {
                    // Mix of 250 mm grid and arbitrary millimetres to provoke fractional crossings.
                    long Coord() => rng.Next(3) == 0 ? rng.Next(0, 8001) : rng.Next(0, 33) * 250L;
                    segs.Add(new SegmentInput(P(Coord(), Coord()), P(Coord(), Coord())));
                }
                var a = WallGraph.Normalize(segs, GeometryProfile.Default);
                var b = WallGraph.Normalize(Enumerable.Reverse(segs).ToList(), GeometryProfile.Default);
                Assert.Equal(a.IsOk, b.IsOk);
                if (!a.IsOk)
                {
                    rejected++;
                    continue;
                }
                ok++;
                var ra = RoomDetector.Detect(a.Value);
                Assert.Equal(Canonical(a.Value, ra), Canonical(b.Value, RoomDetector.Detect(b.Value)));
                foreach (var room in ra) Assert.True(room.NetArea2 > 0);
            }
            Assert.True(ok > 100 && rejected > 100, $"ok={ok} rejected={rejected}");
        }
    }
}
