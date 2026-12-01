using System.Collections.Generic;
using System.Linq;
using HouseBuilder.Core.World.Geometry;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>GEO-T01..T07: real C# normalization + room detection against docs topology.v1.json.</summary>
    public class TopologyFixtureTests
    {
        public static IEnumerable<object[]> Cases => Fixtures.Ids("topology.v1.json");

        [Theory]
        [MemberData(nameof(Cases))]
        public void MatchesFixture(string id)
        {
            var c = Fixtures.Case("topology.v1.json", id);
            var expected = c.GetProperty("expected");
            var result = WallGraph.Normalize(Fixtures.Segments(c), GeometryProfile.Default);

            if (expected.TryGetProperty("error", out var err))
            {
                Assert.False(result.IsOk, id);
                Assert.Equal(err.GetString(), result.Error);
                return;
            }
            Assert.True(result.IsOk, id + ": " + result.Error);
            var graph = result.Value;
            var rooms = RoomDetector.Detect(graph);

            if (expected.TryGetProperty("normalizedNodes", out var nn)) Assert.Equal(nn.GetInt32(), graph.Nodes.Count);
            if (expected.TryGetProperty("normalizedSegments", out var ns)) Assert.Equal(ns.GetInt32(), graph.Edges.Count);
            if (expected.TryGetProperty("boundedFaces", out var bf)) Assert.Equal(bf.GetInt32(), rooms.Count);
            if (expected.TryGetProperty("centerlineAreaMm2", out var ca))
                Assert.Equal(Fixtures.Long(ca), Assert.Single(rooms).NetAreaMm2);
            if (expected.TryGetProperty("centerlineAreasMm2", out var cas))
                Assert.Equal(cas.EnumerateArray().Select(Fixtures.Long).OrderBy(x => x), rooms.Select(r => r.NetAreaMm2).OrderBy(x => x));
            if (expected.TryGetProperty("innerAreaMm2", out var ia))
            {
                var room = Assert.Single(rooms);
                var inner = PolygonRules.OrthogonalInnerArea(room.Boundary, c.GetProperty("thicknessMm").GetInt64());
                Assert.True(inner.IsOk, inner.Error);
                Assert.Equal(Fixtures.Long(ia), inner.Value);
            }
        }
    }
}
