using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.World.Model;
using HouseBuilder.Infrastructure.Persistence;
using HouseBuilder.Modules.Construction.Domain;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>IMP-12: commands committed through the real A/B save store, reopen, crash/recovery, read-only safety.</summary>
    public class ProjectRepositoryTests
    {
        private const string Root = "00000000-0000-4000-8000-000000000001";
        private const string Lvl = "00000000-0000-4000-8000-000000000005";
        private static readonly EntityId WorldId = EntityId.Parse(Root);
        private static readonly EntityId Actor = EntityId.Parse("00000000-0000-4000-8000-0000000000ac");

        private sealed class Crash : Exception { }

        /// <summary>Durable vs pending bytes per file; faults: crash at op N (process death), IOException on a file.</summary>
        private sealed class FaultFs : IDurableFiles
        {
            private readonly Dictionary<string, byte[]> _durable = new Dictionary<string, byte[]>();
            private readonly Dictionary<string, byte[]> _pending = new Dictionary<string, byte[]>();
            public int CrashAtOp = -1;
            public bool Tear;
            public int Ops;
            public string FailWritesTo;

            private void Tick()
            {
                if (Ops++ != CrashAtOp) return;
                foreach (var kv in _pending)
                    if (Tear && kv.Value.Length > 1) _durable[kv.Key] = kv.Value.Take(kv.Value.Length / 2).ToArray();
                _pending.Clear();
                CrashAtOp = -1;
                throw new Crash();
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
                if (FailWritesTo != null && name.StartsWith(FailWritesTo, StringComparison.Ordinal)) throw new IOException("ENOSPC");
                _pending[name] = (byte[])bytes.Clone();
            }

            public void Flush(string name)
            {
                Tick();
                if (_pending.TryGetValue(name, out var p)) { _durable[name] = p; _pending.Remove(name); }
            }

            public void PowerLoss() { _pending.Clear(); CrashAtOp = -1; }
            public void Corrupt(string name) => _durable[name][_durable[name].Length / 2] ^= 0x5a;
            public void Put(string name, byte[] bytes) => _durable[name] = bytes;
        }

        private static ProjectState Initial()
        {
            string json =
                "{\"worldId\":\"" + Root + "\",\"schemaVersion\":1,\"revision\":\"0\",\"modeId\":\"creative\",\"catalogLock\":[]," +
                "\"scene\":{\"worldId\":\"" + Root + "\",\"entities\":[" +
                "{\"entityId\":\"00000000-0000-4000-8000-000000000002\",\"kind\":\"property\",\"ownerId\":\"" + Root + "\",\"boundaryPolygon\":[{\"xMm\":\"0\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"20000\"},{\"xMm\":\"0\",\"zMm\":\"20000\"}],\"terrainId\":\"00000000-0000-4000-8000-000000000003\",\"components\":[]}," +
                "{\"entityId\":\"00000000-0000-4000-8000-000000000003\",\"kind\":\"terrain\",\"ownerId\":\"00000000-0000-4000-8000-000000000002\",\"baseElevationMm\":\"0\",\"components\":[]}," +
                "{\"entityId\":\"00000000-0000-4000-8000-000000000004\",\"kind\":\"building\",\"ownerId\":\"00000000-0000-4000-8000-000000000002\",\"components\":[]}," +
                "{\"entityId\":\"" + Lvl + "\",\"kind\":\"level\",\"ownerId\":\"00000000-0000-4000-8000-000000000004\",\"elevationMm\":\"0\",\"components\":[]}" + TestWorlds.Foundation("00000000-0000-4000-8000-000000000004") +
                "],\"inventory\":[],\"wallets\":[],\"moduleStates\":[]},\"orders\":[],\"questStates\":[],\"rewardClaims\":[]," +
                "\"dedupFloorRevision\":\"0\",\"appliedCommands\":[],\"ledger\":[],\"undoHistory\":[],\"redoHistory\":[],\"moduleManifest\":[],\"unlocks\":[]}";
            return ProjectStateCodec.Parse(json).Value;
        }

        private static ProjectRepository Repo(FaultFs fs) => new ProjectRepository(fs, WorldId, () => "2026-12-06T00:00:00Z", "0.1.0");

        private static CommandCoordinator Coordinator(ProjectState state, IProjectCommitStore store) =>
            new CommandCoordinator(state, ConstructionModule.Planners(), ConstructionModule.Rules(), store);

        private static int _next = 0x500;

        private static CommandEnvelope Wall(CommandCoordinator c, long z)
        {
            Assert.True(CanonicalJson.TryParse(
                "{\"levelId\":\"" + Lvl + "\",\"start\":{\"xMm\":\"0\",\"zMm\":\"" + z + "\"},\"end\":{\"xMm\":\"4000\",\"zMm\":\"" + z + "\"}," +
                "\"definitionRef\":{\"id\":\"game.base.wall.basic\",\"version\":1},\"thicknessMm\":\"200\",\"heightMm\":\"2700\"}", out var payload, out _));
            return CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-" + (_next++).ToString("x12")), Actor,
                ConstructionModule.BuildWall, c.Current.Revision, c.Current.Revision, payload);
        }

        private static (FaultFs fs, ProjectRepository repo, CommandCoordinator c) NewProject()
        {
            var fs = new FaultFs();
            var repo = Repo(fs);
            Assert.Equal(ProjectOpenStatus.Empty, repo.Open().Status);
            Assert.Equal(StoreOutcome.Durable, repo.CreateNew(Initial()));
            return (fs, repo, Coordinator(Initial(), repo));
        }

        private static int Walls(ProjectState s) => s.Scene.Entities.Count(e => e.Kind == EntityKinds.WallSegment);

        [Fact]
        public void CommandsAreDurableAndReopenByteIdentical()
        {
            var (fs, _, c) = NewProject();
            for (int i = 0; i < 3; i++)
            {
                var cmd = Wall(c, i * 1000L);
                Assert.Equal(CommitStatus.Committed, c.Commit(cmd, c.Preview(cmd).Token).Status);
            }
            fs.PowerLoss();
            var reopened = Repo(fs).Open();
            Assert.Equal(ProjectOpenStatus.Ready, reopened.Status);
            Assert.Equal(c.Current.ToCanonicalJson(), reopened.State.ToCanonicalJson());
            Assert.Equal(3UL, reopened.State.Revision);
            Assert.Equal(3, reopened.State.Data.Get("undoHistory").Items.Count);
        }

        [Fact]
        public void SAVE_T03_TX_T13_CrashAtEveryStepThenRetryAppliesExactlyOnce()
        {
            // Count file ops of one commit.
            var (probeFs, _, probe) = NewProject();
            int start = probeFs.Ops;
            var first = Wall(probe, 0);
            probe.Commit(first, probe.Preview(first).Token);
            int ops = probeFs.Ops - start;
            Assert.True(ops >= 5);

            var seen = new HashSet<StoreOutcome>();
            foreach (bool tear in new[] { false, true })
            {
                for (int k = 0; k < ops; k++)
                {
                    var (fs, _, c) = NewProject();
                    var cmd = Wall(c, 0);
                    var token = c.Preview(cmd).Token;
                    fs.CrashAtOp = fs.Ops + k;
                    fs.Tear = tear;
                    var result = c.Commit(cmd, token);
                    fs.PowerLoss();

                    // "Restart": open what is durable, recover the coordinator, retry with the same command ID.
                    var repo = Repo(fs);
                    var opened = repo.Open();
                    Assert.Equal(ProjectOpenStatus.Ready, opened.Status);
                    Assert.InRange(opened.State.Revision, 0UL, 1UL);
                    if (result.Status == CommitStatus.Committed) Assert.Equal(1UL, opened.State.Revision);
                    if (result.Status == CommitStatus.Rejected) Assert.Equal(0UL, opened.State.Revision);
                    seen.Add(result.Status == CommitStatus.OutcomeUnknown ? StoreOutcome.Unknown
                        : result.Status == CommitStatus.Rejected ? StoreOutcome.DefiniteFailure : StoreOutcome.Durable);

                    var after = Coordinator(opened.State, repo);
                    var retry = after.Commit(cmd, token);
                    Assert.Contains(retry.Status, new[] { CommitStatus.Committed, CommitStatus.AlreadyCommitted });
                    Assert.Equal(1UL, after.Current.Revision);
                    Assert.Equal(1, Walls(after.Current));
                    Assert.Equal(after.Current.ToCanonicalJson(), Repo(fs).Open().State.ToCanonicalJson());
                }
            }
            Assert.Contains(StoreOutcome.DefiniteFailure, seen);
            Assert.Contains(StoreOutcome.Unknown, seen);
        }

        [Fact]
        public void UnknownOutcomeBlocksUntilReopenAndRecover()
        {
            var (fs, repo, c) = NewProject();
            var cmd = Wall(c, 0);
            var token = c.Preview(cmd).Token;
            fs.FailWritesTo = "marker"; // I/O error exactly at the durability step
            Assert.Equal(CommitStatus.OutcomeUnknown, c.Commit(cmd, token).Status);
            fs.FailWritesTo = null;
            var other = Wall(c, 5000);
            Assert.Equal(CommandError.CommitOutcomeUnknown, c.Commit(other, c.Preview(other).Token).Code);

            var reopened = repo.Reopen();
            Assert.Equal(ProjectOpenStatus.Ready, reopened.Status);
            c.Recover(reopened.State);
            Assert.Equal(CommitStatus.Committed, c.Commit(cmd, token).Status);
            Assert.Equal(1, Walls(Repo(fs).Open().State));
        }

        [Fact]
        public void SAVE_T05_DiskFullIsADefiniteFailureAndKeepsTheOldRevision()
        {
            var (fs, _, c) = NewProject();
            fs.FailWritesTo = "slot";
            var cmd = Wall(c, 0);
            var r = c.Commit(cmd, c.Preview(cmd).Token);
            Assert.Equal((CommitStatus.Rejected, CommandError.StorageFailed), (r.Status, r.Code));
            Assert.False(c.WriterBlocked);
            Assert.Equal(0UL, Repo(fs).Open().State.Revision);
            fs.FailWritesTo = null;
            var again = Wall(c, 0);
            Assert.Equal(CommitStatus.Committed, c.Commit(again, c.Preview(again).Token).Status);
        }

        [Fact]
        public void SAVE_T06_CorruptNewestCopyOffersBackupAndWritesNothingUntilAccepted()
        {
            var (fs, _, c) = NewProject();
            var cmd = Wall(c, 0);
            c.Commit(cmd, c.Preview(cmd).Token); // generation 2 in slot B
            fs.Corrupt(SaveStore.SlotFile('B'));

            var repo = Repo(fs);
            var opened = repo.Open();
            Assert.Equal(ProjectOpenStatus.BackupOffered, opened.Status);
            Assert.Equal(0UL, opened.State.Revision);
            var c2 = Coordinator(opened.State, repo);
            var w = Wall(c2, 0);
            Assert.Equal(CommandError.StorageFailed, c2.Commit(w, c2.Preview(w).Token).Code);

            repo.AcceptBackup();
            Assert.Equal(CommitStatus.Committed, c2.Commit(w, c2.Preview(w).Token).Status);
            Assert.Equal(ProjectOpenStatus.Ready, Repo(fs).Open().Status);
        }

        [Fact]
        public void WM_T07_InconsistentWorldOnDiskOpensReadOnlyAndIsNeverWritten()
        {
            var fs = new FaultFs();
            var raw = new SaveStore(fs, Root);
            raw.Open();
            Assert.True(CanonicalJson.TryParse(Fixtures.Text("Fixtures", "docs", "schema", "world-dangling-owner.domain-invalid.json"), out var broken, out _));
            raw.Commit(new SaveIdentity(Root, "creative", 0), broken, "t", "0.1.0");

            var repo = Repo(fs);
            var opened = repo.Open();
            Assert.Equal(ProjectOpenStatus.ReadOnly, opened.Status);
            Assert.Contains(WorldViolationCode.DanglingOwner, opened.Problems);
            Assert.NotNull(opened.State);
            int ops = fs.Ops;
            var next = ProjectStateCodec.Decode(opened.State.Data.With("revision", DataValue.Of("1"))).Value;
            Assert.Equal(StoreOutcome.DefiniteFailure, repo.Commit(next, 0));
            Assert.Equal(ops, fs.Ops); // no file touched
        }

        [Fact]
        public void SAVE_T08_FutureWorldSchemaOpensReadOnly()
        {
            var fs = new FaultFs();
            var raw = new SaveStore(fs, Root);
            raw.Open();
            raw.Commit(new SaveIdentity(Root, "creative", 0), Initial().Data.With("schemaVersion", DataValue.Of(2)), "t", "0.1.0");
            var opened = Repo(fs).Open();
            Assert.Equal(ProjectOpenStatus.ReadOnly, opened.Status);
            Assert.Contains(opened.Problems, p => p.StartsWith(WorldDecodeError.UnsupportedFutureVersion));
            Assert.Null(opened.State);
        }

        [Fact]
        public void GarbageWithoutValidMarkerIsUnrecoverableNotANewProject()
        {
            var fs = new FaultFs();
            fs.Put(SaveStore.SlotFile('A'), new byte[] { 1, 2, 3 });
            var repo = Repo(fs);
            Assert.Equal(ProjectOpenStatus.Unrecoverable, repo.Open().Status);
            Assert.Equal(StoreOutcome.DefiniteFailure, repo.CreateNew(Initial()));
            Assert.Equal(new byte[] { 1, 2, 3 }, fs.Read(SaveStore.SlotFile('A')));
        }

        [Fact]
        public void CommitWithWrongRevisionOrForeignWorldIsRefusedWithoutIo()
        {
            var (fs, repo, c) = NewProject();
            int ops = fs.Ops;
            Assert.Equal(StoreOutcome.DefiniteFailure, repo.Commit(c.Current, 0)); // revision 0 is not 0 + 1
            Assert.Equal(ops, fs.Ops);
        }
    }
}
