using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HouseBuilder.Core.World.Geometry;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>GEO-T08..T12, STR-T01..T04, STR-T11 against docs structures.v1.json.</summary>
    public class StructureFixtureTests
    {
        public static IEnumerable<object[]> Cases => Fixtures.Ids("structures.v1.json");

        private static List<OpeningSpec> Openings(JsonElement c) =>
            c.GetProperty("openings").EnumerateArray().Select(o => new OpeningSpec(
                o.GetProperty("offsetMm").GetInt64(), o.GetProperty("widthMm").GetInt64(),
                o.GetProperty("sillMm").GetInt64(), o.GetProperty("heightMm").GetInt64())).ToList();

        [Theory]
        [MemberData(nameof(Cases))]
        public void MatchesFixture(string id)
        {
            var c = Fixtures.Case("structures.v1.json", id);
            var exp = c.GetProperty("expected");
            bool valid = exp.GetProperty("valid").GetBoolean();
            string expectedError = exp.TryGetProperty("error", out var e) ? e.GetString() : null;

            switch (c.GetProperty("kind").GetString())
            {
                case "openings":
                {
                    var r = OpeningRules.ValidateAndNetSideArea(c.GetProperty("wallLengthMm").GetInt64(), c.GetProperty("wallHeightMm").GetInt64(), Openings(c));
                    Check(valid, expectedError, r.IsOk, r.Error);
                    if (valid) Assert.Equal(exp.GetProperty("netSideAreaMm2").GetInt64(), r.Value);
                    break;
                }
                case "wallSplit":
                {
                    var r = OpeningRules.PlanSplit(c.GetProperty("wallLengthMm").GetInt64(), c.GetProperty("splitMm").GetInt64(), Openings(c));
                    Check(valid, expectedError, r.IsOk, r.Error);
                    if (valid) Assert.Equal(exp.GetProperty("newOffsetMm").GetInt64(), r.Value[0].NewOffsetMm);
                    break;
                }
                case "slab":
                {
                    var holes = c.GetProperty("holes").EnumerateArray().Select(h => (IReadOnlyList<Point2>)Fixtures.Ring(h)).ToList();
                    var r = PolygonRules.NetAreaWithHoles(Fixtures.Ring(c.GetProperty("outer")), holes);
                    Check(valid, expectedError, r.IsOk, r.Error);
                    if (valid) Assert.Equal(exp.GetProperty("netAreaMm2").GetInt64(), r.Value);
                    break;
                }
                case "roof":
                {
                    var fp = Fixtures.Ring(c.GetProperty("footprint"));
                    long overhang = c.GetProperty("overhangMm").GetInt64();
                    if (c.GetProperty("roofType").GetString() == "flat")
                    {
                        var r = RoofRules.FlatProjectedArea(fp, overhang);
                        Check(valid, expectedError, r.IsOk, r.Error);
                        if (valid) Assert.Equal(exp.GetProperty("projectedAreaMm2").GetInt64(), r.Value);
                    }
                    else
                    {
                        char axis = c.TryGetProperty("ridgeAxis", out var ax) ? ax.GetString()[0] : 'X';
                        long rise = c.TryGetProperty("riseMm", out var rs) ? rs.GetInt64() : 1;
                        var r = RoofRules.Gable(fp, axis, rise, overhang);
                        Check(valid, expectedError, r.IsOk, r.Error);
                        if (valid)
                        {
                            Assert.Equal(exp.GetProperty("ridgeLengthMm").GetInt64(), r.Value.RidgeLengthMm);
                            Assert.Equal(exp.GetProperty("slopeLengthMm").GetInt64(), r.Value.SlopeLengthMm);
                            Assert.Equal(exp.GetProperty("roofAreaMm2").GetInt64(), r.Value.RoofAreaMm2);
                        }
                    }
                    break;
                }
                case "support":
                {
                    var nodes = c.GetProperty("nodes").EnumerateArray().Select(x => x.GetString()).ToList();
                    var roots = c.GetProperty("roots").EnumerateArray().Select(x => x.GetString()).ToList();
                    var edges = c.GetProperty("edges").EnumerateArray().Select(x => (x[0].GetString(), x[1].GetString())).ToList();
                    string err = SupportGraph.Validate(nodes, roots, edges);
                    Check(valid, expectedError, err == null, err);
                    break;
                }
                default:
                    Assert.Fail("unknown kind in " + id);
                    break;
            }
        }

        private static void Check(bool valid, string expectedError, bool ok, string error)
        {
            Assert.Equal(valid, ok);
            if (!valid) Assert.Equal(expectedError, error);
        }
    }
}
