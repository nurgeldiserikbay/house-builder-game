using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Infrastructure.Persistence;
using HouseBuilder.Modules.Economy.Domain;
using NUnit.Framework;

namespace HouseBuilder.Tests.EditMode
{
    /// <summary>
    /// IMP-07 smoke tests: the same pure C# domain sources the .NET xUnit harness covers, compiled and run by
    /// Unity 6000.6.8f1 (Mono, EditMode). Not a replacement for the full suite, the IL2CPP player run or device tests.
    /// </summary>
    public class DomainSmokeTests
    {
        [Test]
        public void Geometry_Rectangle4000x3000_IsOneRoomOf12M()
        {
            var segments = new List<SegmentInput>
            {
                new SegmentInput(new Point2(0, 0), new Point2(4000, 0)),
                new SegmentInput(new Point2(4000, 0), new Point2(4000, 3000)),
                new SegmentInput(new Point2(4000, 3000), new Point2(0, 3000)),
                new SegmentInput(new Point2(0, 3000), new Point2(0, 0)),
            };
            var graph = WallGraph.Normalize(segments, GeometryProfile.Default);
            Assert.IsTrue(graph.IsOk, graph.Error);
            Assert.AreEqual(4, graph.Value.Nodes.Count);
            Assert.AreEqual(4, graph.Value.Edges.Count);

            var rooms = RoomDetector.Detect(graph.Value);
            Assert.AreEqual(1, rooms.Count);
            Assert.AreEqual(12_000_000L, rooms[0].NetAreaMm2);
        }

        [Test]
        public void CanonicalJson_SortsKeys_AndHashesUtf8()
        {
            Assert.IsTrue(CanonicalJson.TryParse("{\"b\":1,\"a\":2}", out var value, out var error), error);
            string canonical = CanonicalJson.Write(value);
            Assert.AreEqual("{\"a\":2,\"b\":1}", canonical);

            string expected;
            using (var sha = SHA256.Create())
            {
                var sb = new StringBuilder();
                foreach (byte b in sha.ComputeHash(Encoding.UTF8.GetBytes(canonical))) sb.Append(b.ToString("x2"));
                expected = sb.ToString();
            }
            Assert.AreEqual(expected, CanonicalJson.Sha256Hex(value));
        }

        [Test]
        public void Economy_PurchaseThenLedgerReconciles()
        {
            const string me = "acc:personal";
            var s = new EconomyState();
            Assert.IsTrue(s.OpenAccount(me, 1_000_000_000).IsOk);
            var grant = new EconomyTransaction("cmd:grant", "grant", 0);
            grant.Postings.Add(new Posting(me, 1000, ReasonIds.StarterGrant));
            Assert.IsTrue(s.Apply(grant).IsOk);

            var bed = new PriceRule("game.price.bed", 1, PriceUnit.Item, 80, 0, PriceRounding.Up);
            var lines = ShopOperations.Line(bed, ReasonIds.ShopPurchase, 1, out var lineError);
            Assert.IsNull(lineError);
            var quote = Quote.Create("h", s.Revision, lines).Value;

            var result = ShopOperations.Purchase(s, "cmd:buy", me, "bed", "inst:bed1", quote, quote);
            Assert.IsTrue(result.IsOk, result.Error);
            Assert.AreEqual(920, s.Balance(me));
            Assert.IsTrue(s.Owned.ContainsKey("inst:bed1"));
            Assert.IsTrue(s.Reconciles());
        }

        [Test]
        public void SaveStore_CommitThenOpen_RoundTrips()
        {
            const string worldId = "00000000-0000-4000-8000-000000000001";
            var fs = new MemoryFiles();
            var store = new SaveStore(fs, worldId);
            Assert.AreEqual(RecoveryKind.RecoveryNone, store.Open().Kind);

            var world = DataValue.Object(new[]
            {
                new KeyValuePair<string, DataValue>("worldId", DataValue.Of(worldId)),
                new KeyValuePair<string, DataValue>("modeId", DataValue.Of("progression")),
                new KeyValuePair<string, DataValue>("revision", DataValue.Of("1")),
                new KeyValuePair<string, DataValue>("coins", DataValue.Of("1000")),
            });
            store.Commit(new SaveIdentity(worldId, "progression", 1), world, "2026-12-03T00:00:00Z", "0.1.0");

            var opened = new SaveStore(fs, worldId).Open();
            Assert.AreEqual(RecoveryKind.Committed, opened.Kind);
            Assert.AreEqual(CanonicalJson.Write(world), CanonicalJson.Write(opened.World));
        }

        /// <summary>In-memory IDurableFiles: pending writes become durable on Flush (no crash injection here).</summary>
        private sealed class MemoryFiles : IDurableFiles
        {
            private readonly Dictionary<string, byte[]> _durable = new Dictionary<string, byte[]>();
            private readonly Dictionary<string, byte[]> _pending = new Dictionary<string, byte[]>();

            public byte[] Read(string name)
            {
                if (_pending.TryGetValue(name, out var p)) return (byte[])p.Clone();
                return _durable.TryGetValue(name, out var d) ? (byte[])d.Clone() : null;
            }

            public void Write(string name, byte[] bytes) => _pending[name] = (byte[])bytes.Clone();

            public void Flush(string name)
            {
                if (_pending.TryGetValue(name, out var p))
                {
                    _durable[name] = p;
                    _pending.Remove(name);
                }
            }
        }
    }
}
