using System.Collections.Generic;
using System.Linq;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Modules.Economy.Domain;
using Xunit;
using Xunit.Abstractions;

namespace HouseBuilder.Core.Tests
{
    /// <summary>
    /// S6 / IMP-06 simulation with the ECO-09 *candidate* playtest table (not approved prices).
    /// Costs come from authoritative geometry (wall graph, exact inner area), never from a mesh.
    /// Asserts only invariants; the printed numbers are evidence for the S6 report.
    /// </summary>
    public class EconomySimulationTests
    {
        private readonly ITestOutputHelper _out;
        public EconomySimulationTests(ITestOutputHelper output) => _out = output;

        private const string Me = "acc:personal";
        private static readonly PriceRule Wall = new PriceRule("game.price.wall", 1, PriceUnit.LengthMm, 20, 0, PriceRounding.Up);
        private static readonly PriceRule Floor = new PriceRule("game.price.floor", 1, PriceUnit.AreaMm2, 5, 0, PriceRounding.Up);
        private static readonly PriceRule Door = new PriceRule("game.price.door", 1, PriceUnit.Item, 40, 0, PriceRounding.Up);
        private static readonly PriceRule Bed = new PriceRule("game.price.bed", 1, PriceUnit.Item, 80, 0, PriceRounding.Up);
        private static readonly PriceRule Lamp = new PriceRule("game.price.lamp", 1, PriceUnit.Item, 20, 0, PriceRounding.Up);
        private const long StarterGrant = 1000, OrderReward = 200;

        private static SegmentInput S(long x0, long z0, long x1, long z1) => new SegmentInput(new Point2(x0, z0), new Point2(x1, z1));

        /// <summary>Cost of a plan: every normalized wall piece priced by its integer length, every room floor by inner area.</summary>
        private static (long walls, long floors, int rooms) PlanCost(IReadOnlyList<SegmentInput> segs, long thickness)
        {
            var g = WallGraph.Normalize(segs, GeometryProfile.Default);
            Assert.True(g.IsOk, g.Error);
            long wallMm = g.Value.Edges.Sum(e =>
            {
                var a = g.Value.Nodes[e.A];
                var b = g.Value.Nodes[e.B];
                return PricedMeasure.CeilLengthMm(b.X - a.X, b.Z - a.Z);
            });
            var rooms = RoomDetector.Detect(g.Value);
            long floors = 0;
            foreach (var r in rooms)
            {
                var inner = PolygonRules.OrthogonalInnerArea(r.Boundary, thickness);
                Assert.True(inner.IsOk, inner.Error);
                floors += Floor.Price(inner.Value).Value;
            }
            return (Wall.Price(wallMm).Value, floors, rooms.Count);
        }

        private static List<SegmentInput> Rect(long w, long h) => new List<SegmentInput>
        {
            S(0, 0, w, 0), S(w, 0, w, h), S(w, h, 0, h), S(0, h, 0, 0),
        };

        private (long total, string line) Scenario(string name, List<SegmentInput> plan, int doors, int beds, int lamps)
        {
            var (walls, floors, rooms) = PlanCost(plan, 200);
            long items = Door.Price(doors).Value + Bed.Price(beds).Value + Lamp.Price(lamps).Value;
            long total = walls + floors + items;
            long ordersNeeded = total <= StarterGrant ? 0 : (total - StarterGrant + OrderReward - 1) / OrderReward;
            string line = $"{name}: rooms={rooms} walls={walls} floors={floors} items={items} total={total} " +
                          $"left={StarterGrant - total} ordersNeeded={ordersNeeded}";
            _out.WriteLine(line);
            return (total, line);
        }

        [Fact]
        public void S6_NewPlayerScenarios()
        {
            var studio = Scenario("studio 4x3, 1 door, bed, lamp", Rect(4000, 3000), 1, 1, 1);
            var twoRoom = Rect(8000, 6000);
            twoRoom.Add(S(4000, 0, 4000, 6000));
            var house = Scenario("house 8x6 + partition, 2 doors, bed, 2 lamps", twoRoom, 2, 1, 2);
            var threeRoom = Rect(10000, 8000);
            threeRoom.Add(S(5000, 0, 5000, 8000));
            threeRoom.Add(S(5000, 4000, 10000, 4000));
            var family = Scenario("house 10x8, 3 rooms, 3 doors, 2 beds, 3 lamps", threeRoom, 3, 2, 3);

            Assert.True(studio.total <= StarterGrant, "first room must be affordable from the starter grant");
            Assert.True(house.total > studio.total && family.total > house.total);
            _out.WriteLine("NOT PRICED in ECO-09 table: foundation, roof, windows, plot. Totals are lower bounds.");
        }

        [Fact]
        public void S6_RepeatedOrdersAndResaleLoopKeepLedgerConsistent()
        {
            var s = new EconomyState();
            s.OpenAccount(Me, 1_000_000_000);
            var grant = new EconomyTransaction("grant", "grant", 0);
            grant.Postings.Add(new Posting(Me, StarterGrant, ReasonIds.StarterGrant));
            s.Apply(grant);
            var book = new OrderBook(s, "p1");
            for (int i = 0; i < 20; i++)
            {
                var o = book.Start("start" + i, "order.repeatable.basic", OrderMode.Paid, 300, OrderReward, 1_000_000).Value;
                Assert.Equal(i + 1, o.CycleId);
                Assert.True(book.Submit("submit" + i, o.OrderId, Me).IsOk);
            }
            Assert.Equal(StarterGrant + 20 * OrderReward, s.Balance(Me));

            long peak = s.Balance(Me);
            for (int i = 0; i < 100; i++)
            {
                var q = Quote.Create("b" + i, s.Revision, ShopOperations.Line(Bed, ReasonIds.ShopPurchase, 1, out _)).Value;
                ShopOperations.Purchase(s, "b" + i, Me, "bed", "bed" + i, q, q);
                ShopOperations.Sell(s, "s" + i, Me, "bed" + i, 500);
                Assert.True(s.Balance(Me) < peak);
                peak = s.Balance(Me);
            }
            _out.WriteLine($"20 orders -> {StarterGrant + 20 * OrderReward}; after 100 buy/sell@50% -> {s.Balance(Me)}; ledger entries={s.Ledger.Count}");
            Assert.True(s.Reconciles());
        }
    }
}
