using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Infrastructure.Persistence;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>
    /// IMP-03 (S3) pure C# part. The crash model below is an in-memory filesystem: it proves the protocol logic,
    /// NOT Android fsync/rename durability (that needs on-device crash injection, SAVE-T20).
    /// </summary>
    public class PersistenceTests
    {
        private const string World = "00000000-0000-4000-8000-000000000001";

        private sealed class CrashException : Exception { }

        /// <summary>Durable vs pending content per file; crash drops pending writes or tears them to a prefix.</summary>
        private sealed class CrashFs : IDurableFiles
        {
            private readonly Dictionary<string, byte[]> _durable = new Dictionary<string, byte[]>();
            private readonly Dictionary<string, byte[]> _pending = new Dictionary<string, byte[]>();
            public int CrashAtOp = -1;
            public bool Tear;
            public int Ops;

            private void Tick()
            {
                if (Ops++ == CrashAtOp)
                {
                    foreach (var kv in _pending)
                    {
                        if (Tear && kv.Value.Length > 1) _durable[kv.Key] = kv.Value.Take(kv.Value.Length / 2).ToArray();
                    }
                    _pending.Clear();
                    CrashAtOp = -1;
                    throw new CrashException();
                }
            }

            public byte[] Read(string name)
            {
                Tick();
                if (_pending.TryGetValue(name, out var p)) return (byte[])p.Clone();
                return _durable.TryGetValue(name, out var d) ? (byte[])d.Clone() : null;
            }

            public void Write(string name, byte[] bytes)
            {
                Tick();
                _pending[name] = (byte[])bytes.Clone();
            }

            public void Flush(string name)
            {
                Tick();
                if (_pending.TryGetValue(name, out var p))
                {
                    _durable[name] = p;
                    _pending.Remove(name);
                }
            }

            /// <summary>Power loss outside any operation: pending (unflushed) writes vanish.</summary>
            public void PowerLoss()
            {
                _pending.Clear();
                CrashAtOp = -1;
            }

            public void Corrupt(string name) => _durable[name][_durable[name].Length / 2] ^= 0x5a;
            public void Put(string name, byte[] bytes) => _durable[name] = bytes;
            public byte[] Durable(string name) => _durable.TryGetValue(name, out var d) ? d : null;
        }

        private static DataValue WorldAt(ulong rev, long coins) => DataValue.Object(new[]
        {
            new KeyValuePair<string, DataValue>("worldId", DataValue.Of(World)),
            new KeyValuePair<string, DataValue>("modeId", DataValue.Of("progression")),
            new KeyValuePair<string, DataValue>("revision", DataValue.Of(rev.ToString())),
            new KeyValuePair<string, DataValue>("coins", DataValue.Of(coins.ToString())),
            new KeyValuePair<string, DataValue>("unknownModule", DataValue.Object(new[] { new KeyValuePair<string, DataValue>("keep", DataValue.Of("me")) })),
        });

        private static SaveIdentity Id(ulong rev) => new SaveIdentity(World, "progression", rev);

        private static (SaveStore store, CrashFs fs) Fresh()
        {
            var fs = new CrashFs();
            var store = new SaveStore(fs, World);
            Assert.Equal(RecoveryKind.RecoveryNone, store.Open().Kind);
            return (store, fs);
        }

        [Fact]
        public void SAVE_T01_T09_RoundTripKeepsUnknownPayload()
        {
            var (store, fs) = Fresh();
            store.Commit(Id(1), WorldAt(1, 1000), "2026-12-01T00:00:00Z", "0.1.0");
            var opened = new SaveStore(fs, World).Open();
            Assert.Equal(RecoveryKind.Committed, opened.Kind);
            Assert.Equal(CanonicalJson.Write(WorldAt(1, 1000)), CanonicalJson.Write(opened.World));
        }

        public static IEnumerable<object[]> RecoveryCases()
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(FixturePath()));
            return doc.RootElement.GetProperty("cases").EnumerateArray().Select(c => new object[] { c.GetProperty("id").GetString() }).ToList();
        }

        private static string FixturePath()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(dir.FullName, "docs-pin.json"))) dir = dir.Parent;
            return Path.Combine(dir.FullName, "Fixtures", "docs", "persistence", "recovery.v1.json");
        }

        [Theory]
        [MemberData(nameof(RecoveryCases))]
        public void SAVE_T21_T22_T23_SelectionMatchesDocsFixture(string id)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(FixturePath()));
            var c = doc.RootElement.GetProperty("cases").EnumerateArray().Single(x => x.GetProperty("id").GetString() == id);
            var markers = c.GetProperty("markers").EnumerateArray().Select(m => new MarkerFacts(
                m.GetProperty("generation").GetUInt64(), m.GetProperty("revision").GetUInt64(), m.GetProperty("slot").GetString()[0], m.GetProperty("valid").GetBoolean())).ToList();
            var slots = c.GetProperty("slots").EnumerateObject().ToDictionary(p => p.Name[0], p => new SlotFacts(
                p.Value.GetProperty("generation").GetUInt64(), p.Value.GetProperty("revision").GetUInt64(), p.Value.GetProperty("valid").GetBoolean()));
            var (kind, gen) = RecoverySelector.Select(markers, slots);
            string actual = kind == RecoveryKind.Committed ? gen.ToString() : kind == RecoveryKind.RecoveryWithBackup ? "recovery:" + gen : "recovery:none";
            Assert.Equal(c.GetProperty("expected").GetString(), actual);
        }

        [Fact]
        public void SAVE_T03_T04_CrashAtEveryStepLeavesOldOrNewNeverMixed()
        {
            // Count ops of one commit, then crash at each op (drop pending and torn variants).
            var (probeStore, probeFs) = Fresh();
            probeStore.Commit(Id(1), WorldAt(1, 1000), "t", "0.1.0");
            int before = probeFs.Ops;
            probeStore.Commit(Id(2), WorldAt(2, 920), "t", "0.1.0");
            int opsPerCommit = probeFs.Ops - before;
            Assert.True(opsPerCommit >= 5);

            int sawOld = 0, sawNew = 0;
            foreach (bool tear in new[] { false, true })
            {
                // k == opsPerCommit: the commit returned (durable point passed), then power is lost.
                for (int k = 0; k <= opsPerCommit; k++)
                {
                    var (store, fs) = Fresh();
                    store.Commit(Id(1), WorldAt(1, 1000), "t", "0.1.0");
                    fs.CrashAtOp = fs.Ops + k;
                    fs.Tear = tear;
                    bool committed = false;
                    try
                    {
                        store.Commit(Id(2), WorldAt(2, 920), "t", "0.1.0");
                        committed = true;
                    }
                    catch (CrashException)
                    {
                    }
                    Assert.Equal(k == opsPerCommit, committed);
                    fs.PowerLoss();

                    var reopened = new SaveStore(fs, World);
                    var r = reopened.Open();
                    Assert.Equal(RecoveryKind.Committed, r.Kind);
                    string got = CanonicalJson.Write(r.World);
                    // A commit that returned must survive power loss (SAVE-T04); an unfinished one must not appear.
                    Assert.Equal(committed, got == CanonicalJson.Write(WorldAt(2, 920)));
                    if (got == CanonicalJson.Write(WorldAt(1, 1000))) sawOld++;
                    else if (got == CanonicalJson.Write(WorldAt(2, 920))) sawNew++;
                    else Assert.Fail("mixed state after crash at op " + k + " tear=" + tear);

                    // The store stays usable: the next commit gets a fresh, higher generation.
                    ulong g = reopened.Commit(Id(3), WorldAt(3, 900), "t", "0.1.0");
                    Assert.True(g > r.Generation);
                    Assert.Equal(CanonicalJson.Write(WorldAt(3, 900)), CanonicalJson.Write(new SaveStore(fs, World).Open().World));
                }
            }
            Assert.True(sawOld > 0 && sawNew > 0, $"old={sawOld} new={sawNew}");
        }

        [Fact]
        public void SAVE_T06_T23_CorruptLatestSlotOffersBackupAndWritesNothingUntilAccepted()
        {
            var (store, fs) = Fresh();
            store.Commit(Id(1), WorldAt(1, 1000), "t", "0.1.0");
            store.Commit(Id(2), WorldAt(2, 920), "t", "0.1.0");
            var latestSlot = fs.Durable(SaveStore.MarkerFile('B')) != null ? 'B' : 'A';
            fs.Corrupt(SaveStore.SlotFile(latestSlot));
            byte[] damaged = fs.Durable(SaveStore.SlotFile(latestSlot)).ToArray();

            var s2 = new SaveStore(fs, World);
            var r = s2.Open();
            Assert.Equal(RecoveryKind.RecoveryWithBackup, r.Kind);
            Assert.Equal(1UL, r.Identity.Revision);
            Assert.Throws<InvalidOperationException>(() => s2.Commit(Id(2), WorldAt(2, 1000), "t", "0.1.0"));
            Assert.Equal(damaged, fs.Durable(SaveStore.SlotFile(latestSlot))); // untouched before the decision

            s2.AcceptBackup(r);
            ulong g = s2.Commit(Id(2), WorldAt(2, 1000), "t", "0.1.0");
            Assert.True(g > r.HighestKnownGeneration);
            Assert.Equal(RecoveryKind.Committed, new SaveStore(fs, World).Open().Kind);
        }

        [Fact]
        public void SAVE_T07_BothCopiesCorruptMeansRecoveryWithoutWriting()
        {
            var (store, fs) = Fresh();
            store.Commit(Id(1), WorldAt(1, 1000), "t", "0.1.0");
            store.Commit(Id(2), WorldAt(2, 920), "t", "0.1.0");
            fs.Corrupt(SaveStore.SlotFile('A'));
            fs.Corrupt(SaveStore.SlotFile('B'));
            var s2 = new SaveStore(fs, World);
            Assert.Equal(RecoveryKind.RecoveryNone, s2.Open().Kind);
            Assert.Throws<InvalidOperationException>(() => s2.Commit(Id(3), WorldAt(3, 0), "t", "0.1.0"));
        }

        [Fact]
        public void SAVE_T08_FutureFormatOpensReadOnly()
        {
            var (store, fs) = Fresh();
            store.Commit(Id(1), WorldAt(1, 1000), "t", "0.1.0");
            char slot = fs.Durable(SaveStore.MarkerFile('A')) != null ? 'A' : 'B';
            string text = Encoding.UTF8.GetString(fs.Durable(SaveStore.SlotFile(slot))).Replace("\"formatVersion\":1", "\"formatVersion\":2");
            var bytes = Encoding.UTF8.GetBytes(text);
            fs.Put(SaveStore.SlotFile(slot), bytes);
            var marker = CommitMarker.Decode(fs.Durable(SaveStore.MarkerFile(slot)));
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
            fs.Put(SaveStore.MarkerFile(slot), new CommitMarker(World, marker.Generation, marker.Revision, slot, digest).Encode());
            var s2 = new SaveStore(fs, World);
            var r = s2.Open();
            Assert.True(r.ReadOnly);
            Assert.Equal(SaveError.UnsupportedFutureVersion, r.Error);
            Assert.Throws<InvalidOperationException>(() => s2.Commit(Id(2), WorldAt(2, 1), "t", "0.1.0"));
            Assert.Equal(bytes, fs.Durable(SaveStore.SlotFile(slot)));
        }

        [Fact]
        public void EnvelopeVectorsMatchSaveIntegrityChecks()
        {
            byte[] good = SaveEnvelope.Encode(Id(3), WorldAt(3, 5), "2026-11-30T00:00:00Z", "2026-11-30T00:00:00Z", "0.1.0");
            Assert.Null(SaveEnvelope.Decode(good).error);
            Assert.True(CanonicalJson.TryParse(Encoding.UTF8.GetString(good), out var env, out _));

            byte[] Mut(string key, DataValue v) => Encoding.UTF8.GetBytes(CanonicalJson.Write(v == null ? env.Without(key) : env.With(key, v)));
            Assert.Equal(SaveError.InvalidEnvelope, SaveEnvelope.Decode(Mut("checksum", null)).error);
            Assert.Equal(SaveError.ChecksumMismatch, SaveEnvelope.Decode(Mut("checksum", DataValue.Of(new string('0', 64)))).error);
            Assert.Equal(SaveError.IdentityMismatch, SaveEnvelope.Decode(Mut("revision", DataValue.Of("4"))).error);
            long len = long.Parse(env.Get("payloadLength").String);
            Assert.Equal(SaveError.LengthMismatch, SaveEnvelope.Decode(Mut("payloadLength", DataValue.Of((len + 1).ToString()))).error);
            Assert.Equal(SaveError.InvalidBase64, SaveEnvelope.Decode(Mut("payload", DataValue.Of("!!!!"))).error);
            Assert.Equal(SaveError.InvalidEnvelope, SaveEnvelope.Decode(Encoding.UTF8.GetBytes("{\"magic\":\"HB-SAVE\",\"magic\":1}")).error);
            Assert.Equal(SaveError.TooLarge, SaveEnvelope.Decode(Mut("payloadLength", DataValue.Of("999999999999"))).error);
        }

        [Fact]
        public void TornOrForeignMarkerIsIgnored()
        {
            var m = new CommitMarker(World, 7, 5, 'A', new string('a', 64)).Encode();
            Assert.NotNull(CommitMarker.Decode(m));
            Assert.Null(CommitMarker.Decode(m.Take(m.Length - 3).ToArray()));
            var edited = Encoding.UTF8.GetString(m).Replace("\"7\"", "\"8\"");
            Assert.Null(CommitMarker.Decode(Encoding.UTF8.GetBytes(edited)));
        }

        [Fact]
        public void SAVE_T19_ConcurrentCommitOnSameStoreRejected()
        {
            var fs = new ReentrantFs();
            var store = new SaveStore(fs, World);
            store.Open();
            fs.OnWrite = () => store.Commit(Id(2), WorldAt(2, 1), "t", "0.1.0");
            var ex = Assert.Throws<InvalidOperationException>(() => store.Commit(Id(1), WorldAt(1, 1), "t", "0.1.0"));
            Assert.Equal("WRITER_BUSY", ex.Message);
        }

        /// <summary>
        /// A world of a few MB (chunked into strings below the 1 MiB string limit) must commit and reopen: the envelope's
        /// base64 "payload" string is then larger than the default JsonLimits.MaxStringLength (found on device, IMP-03).
        /// </summary>
        [Theory]
        [InlineData(100 * 1024)]
        [InlineData(1024 * 1024)]
        [InlineData(5 * 1024 * 1024)]
        public void SAVE_LargeWorldCommitsAndReopens(int approxBytes)
        {
            var chunks = new List<DataValue>();
            for (int left = approxBytes; left > 0; left -= 64 * 1024) chunks.Add(DataValue.Of(new string('x', Math.Min(64 * 1024, left))));
            var world = WorldAt(1, 1).With("blob", DataValue.Array(chunks));
            var (store, fs) = Fresh();
            store.Commit(Id(1), world, "t", "0.1.0");
            var opened = new SaveStore(fs, World).Open();
            Assert.Equal(RecoveryKind.Committed, opened.Kind);
            Assert.Equal(CanonicalJson.Sha256Hex(world), CanonicalJson.Sha256Hex(opened.World));
        }

        /// <summary>
        /// Stress-shaped world (PERFORMANCE.md stress fixture scale: tens of thousands of small entities). Its node count
        /// exceeds the general 100k JsonLimits default; it must still commit and reopen (node budget 2M, SECURITY.md).
        /// </summary>
        [Fact]
        public void SAVE_StressShapedWorldWithManyNodesCommitsAndReopens()
        {
            var ents = new List<DataValue>();
            for (int i = 0; i < 30_000; i++)
                ents.Add(DataValue.Object(new[]
                {
                    new KeyValuePair<string, DataValue>("id", DataValue.Of("ent-" + i)),
                    new KeyValuePair<string, DataValue>("a", DataValue.Array(new[] { DataValue.Of(i * 250L), DataValue.Of(0L) })),
                    new KeyValuePair<string, DataValue>("b", DataValue.Array(new[] { DataValue.Of(i * 250L + 3000), DataValue.Of(0L) })),
                }));
            var world = WorldAt(1, 1).With("entities", DataValue.Array(ents));
            var (store, fs) = Fresh();
            store.Commit(Id(1), world, "t", "0.1.0");
            var opened = new SaveStore(fs, World).Open();
            Assert.Equal(RecoveryKind.Committed, opened.Kind);
            Assert.Equal(CanonicalJson.Sha256Hex(world), CanonicalJson.Sha256Hex(opened.World));
        }

        [Fact]
        public void SAVE_PayloadOverCeilingIsRejectedBeforeAnyWrite()
        {
            var chunks = new List<DataValue>();
            for (long left = SaveEnvelope.MaxPayloadBytes + 1024; left > 0; left -= 512 * 1024) chunks.Add(DataValue.Of(new string('x', 512 * 1024)));
            var (store, fs) = Fresh();
            int opsBefore = fs.Ops;
            var ex = Assert.Throws<InvalidOperationException>(() => store.Commit(Id(1), WorldAt(1, 1).With("blob", DataValue.Array(chunks)), "t", "0.1.0"));
            Assert.Equal(SaveError.TooLarge, ex.Message);
            Assert.Equal(opsBefore, fs.Ops);
            Assert.Equal(RecoveryKind.RecoveryNone, new SaveStore(fs, World).Open().Kind);
        }

        [Fact]
        public void SAVE_ReadbackThatDiffersFromWrittenBytesFailsCommitAndKeepsOldRevision()
        {
            var (store, fs) = Fresh();
            store.Commit(Id(1), WorldAt(1, 10), "t", "0.1.0");
            var bad = new CorruptingFs(fs);
            var store2 = new SaveStore(bad, World);
            Assert.Equal(RecoveryKind.Committed, store2.Open().Kind);
            bad.CorruptReads = true;
            var ex = Assert.Throws<InvalidOperationException>(() => store2.Commit(Id(2), WorldAt(2, 20), "t", "0.1.0"));
            Assert.StartsWith("STORAGE_FAILED", ex.Message);
            var reopened = new SaveStore(fs, World).Open();
            Assert.Equal(RecoveryKind.Committed, reopened.Kind);
            Assert.Equal("1", reopened.World.Get("revision").String);
        }

        private sealed class CorruptingFs : IDurableFiles
        {
            private readonly IDurableFiles _inner;
            public bool CorruptReads;
            public CorruptingFs(IDurableFiles inner) { _inner = inner; }
            public byte[] Read(string name)
            {
                var b = _inner.Read(name);
                if (CorruptReads && b != null && b.Length > 10 && name.EndsWith(".hbsave")) { b = (byte[])b.Clone(); b[b.Length / 2] ^= 0x01; }
                return b;
            }
            public void Write(string name, byte[] bytes) => _inner.Write(name, bytes);
            public void Flush(string name) => _inner.Flush(name);
        }

        private sealed class ReentrantFs : IDurableFiles
        {
            public Action OnWrite;
            private readonly Dictionary<string, byte[]> _d = new Dictionary<string, byte[]>();
            public byte[] Read(string name) => _d.TryGetValue(name, out var b) ? b : null;

            public void Write(string name, byte[] bytes)
            {
                var a = OnWrite;
                OnWrite = null;
                a?.Invoke();
                _d[name] = bytes;
            }

            public void Flush(string name) { }
        }
    }
}
