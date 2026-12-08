using System;
using System.Collections.Generic;
using System.Linq;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;
using HouseBuilder.Modules.Construction.Domain;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>IMP-09: command coordinator, change sets, revision, dedup, undo/redo, batch (TX-T*, HIST-T01/02, GP-T09).</summary>
    public class CommandCoordinatorTests
    {
        private const string Root = "00000000-0000-4000-8000-000000000001";
        private const string Prop = "00000000-0000-4000-8000-000000000002";
        private const string Terr = "00000000-0000-4000-8000-000000000003";
        private const string Bld = "00000000-0000-4000-8000-000000000004";
        private const string Lvl = "00000000-0000-4000-8000-000000000005";
        private static readonly EntityId Actor = EntityId.Parse("00000000-0000-4000-8000-0000000000ac");

        private sealed class MemoryStore : IProjectCommitStore
        {
            public StoreOutcome Next = StoreOutcome.Durable;
            public readonly List<ProjectState> Written = new List<ProjectState>();

            public StoreOutcome Commit(ProjectState proposed, ulong expectedRevision)
            {
                var outcome = Next;
                if (outcome != StoreOutcome.DefiniteFailure) Written.Add(proposed); // Unknown: the write may have landed
                return outcome;
            }
        }

        private static string Id(int n) => "00000000-0000-4000-8000-" + n.ToString("x12");

        private static ProjectState EmptyWorld(string extraEntities = "")
        {
            string json =
                "{\"worldId\":\"" + Root + "\",\"schemaVersion\":1,\"revision\":\"0\",\"modeId\":\"creative\",\"catalogLock\":[]," +
                "\"scene\":{\"worldId\":\"" + Root + "\",\"entities\":[" +
                "{\"entityId\":\"" + Prop + "\",\"kind\":\"property\",\"ownerId\":\"" + Root + "\",\"origin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"}," +
                "\"boundaryPolygon\":[{\"xMm\":\"0\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"20000\"},{\"xMm\":\"0\",\"zMm\":\"20000\"}],\"terrainId\":\"" + Terr + "\",\"components\":[]}," +
                "{\"entityId\":\"" + Terr + "\",\"kind\":\"terrain\",\"ownerId\":\"" + Prop + "\",\"baseElevationMm\":\"0\",\"components\":[]}," +
                "{\"entityId\":\"" + Bld + "\",\"kind\":\"building\",\"ownerId\":\"" + Prop + "\",\"localOrigin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"},\"components\":[]}," +
                "{\"entityId\":\"" + Lvl + "\",\"kind\":\"level\",\"ownerId\":\"" + Bld + "\",\"elevationMm\":\"0\",\"heightMm\":\"2700\",\"components\":[]}" + TestWorlds.Foundation(Bld) +
                extraEntities + "],\"inventory\":[],\"wallets\":[],\"moduleStates\":[]}," +
                "\"orders\":[],\"questStates\":[],\"rewardClaims\":[],\"dedupFloorRevision\":\"0\",\"appliedCommands\":[],\"ledger\":[]," +
                "\"undoHistory\":[],\"redoHistory\":[],\"moduleManifest\":[],\"unlocks\":[]}";
            var r = ProjectStateCodec.Parse(json);
            Assert.True(r.IsOk, r.Error?.ToString());
            return r.Value;
        }

        private static (CommandCoordinator, MemoryStore) Coordinator(ProjectState state = null, int retention = 10000, IEnumerable<ICommandPlanner> extra = null)
        {
            var store = new MemoryStore();
            var planners = ConstructionModule.Planners().Concat(extra ?? new ICommandPlanner[0]);
            return (new CommandCoordinator(state ?? EmptyWorld(), planners, ConstructionModule.Rules(), store, retention), store);
        }

        private static DataValue Parse(string json)
        {
            Assert.True(CanonicalJson.TryParse(json, out var v, out var e), e);
            return v;
        }

        private static DataValue WallPayload(long x1, long z1, long x2, long z2, string level = Lvl) => Parse(
            "{\"levelId\":\"" + level + "\",\"start\":{\"xMm\":\"" + x1 + "\",\"zMm\":\"" + z1 + "\"},\"end\":{\"xMm\":\"" + x2 + "\",\"zMm\":\"" + z2 + "\"}," +
            "\"definitionRef\":{\"id\":\"game.base.wall.basic\",\"version\":1},\"thicknessMm\":\"200\",\"heightMm\":\"2700\"}");

        private static int _next = 0x100;

        private static CommandEnvelope Cmd(CommandCoordinator c, string type, DataValue payload, EntityId? id = null, EntityId? actor = null,
            ulong? expected = null, ulong? issued = null)
        {
            ulong rev = expected ?? c.Current.Revision;
            return CommandEnvelope.Create(id ?? EntityId.Parse(Id(_next++)), actor ?? Actor, type, rev, issued ?? rev, payload);
        }

        private static CommitResult Run(CommandCoordinator c, CommandEnvelope cmd) => c.Commit(cmd, c.Preview(cmd).Token);

        private static CommandEnvelope Wall(CommandCoordinator c, long x1, long z1, long x2, long z2) =>
            Cmd(c, ConstructionModule.BuildWall, WallPayload(x1, z1, x2, z2));

        private static DataValue Batch(params (string type, DataValue payload)[] items) => DataValue.Object(new[]
        {
            new KeyValuePair<string, DataValue>("items", DataValue.Array(items.Select(i => DataValue.Object(new[]
            {
                new KeyValuePair<string, DataValue>("typeId", DataValue.Of(i.type)),
                new KeyValuePair<string, DataValue>("payloadVersion", DataValue.Of(1)),
                new KeyValuePair<string, DataValue>("payload", i.payload),
            })))),
        });

        private static DataValue HistoryPayload(string entryId) => Parse("{\"historyEntryId\":\"" + entryId + "\"}");

        private static string TopUndo(CommandCoordinator c) => c.Current.Data.Get("undoHistory").Items.Last().Get("historyEntryId").String;
        private static string TopRedo(CommandCoordinator c) => c.Current.Data.Get("redoHistory").Items.Last().Get("historyEntryId").String;
        private static int Walls(CommandCoordinator c) => c.Current.Scene.Entities.Count(e => e.Kind == EntityKinds.WallSegment);

        // ---- preview / commit ------------------------------------------------------------------------

        [Fact]
        public void PreviewDoesNotMutateAndCommitAppliesOnceWithHistoryAndReceipt()
        {
            var (c, store) = Coordinator();
            string before = c.Current.ToCanonicalJson();
            var cmd = Wall(c, 0, 0, 4000, 0);
            var preview = c.Preview(cmd);
            Assert.True(preview.IsOk);
            Assert.Equal(3, preview.Changes.Changes.Count); // 2 nodes + 1 segment
            Assert.Equal(before, c.Current.ToCanonicalJson());
            Assert.Empty(store.Written);

            var result = c.Commit(cmd, preview.Token);
            Assert.Equal(CommitStatus.Committed, result.Status);
            Assert.Equal(1UL, c.Current.Revision);
            Assert.Equal(1UL, result.Receipt.CommittedRevision);
            Assert.Equal(cmd.Digest, result.Receipt.CommandDigest);
            Assert.Single(c.Current.Data.Get("undoHistory").Items);
            Assert.Single(c.Current.Data.Get("appliedCommands").Items);
            Assert.Same(c.Current, store.Written.Single());
            Assert.Empty(WorldInvariants.Check(c.Current));
        }

        [Fact]
        public void PlanningIsDeterministicAndIdsComeFromTheCommand()
        {
            var (c, _) = Coordinator();
            var cmd = Wall(c, 0, 0, 4000, 0);
            var a = c.Preview(cmd);
            var b = c.Preview(cmd);
            Assert.Equal(a.Token.PlanDigest, b.Token.PlanDigest);
            var ctx = new PlanningContext(cmd.CommandId);
            var ids = a.Changes.Changes.Select(x => x.RecordId).ToHashSet();
            Assert.Contains(ctx.NewId("segment"), ids);
            Assert.Contains(ctx.NewId("node/start"), ids);
            Assert.Contains(ctx.NewId("node/end"), ids);
        }

        [Fact]
        public void ConnectedWallsReuseNodesAndClosedLoopMakesARoom()
        {
            var (c, _) = Coordinator();
            Assert.Equal(CommitStatus.Committed, Run(c, Wall(c, 0, 0, 4000, 0)).Status);
            var second = Wall(c, 4000, 0, 4000, 3000);
            Assert.Equal(2, c.Preview(second).Changes.Changes.Count); // reuses the (4000,0) node
            Run(c, second);
            Run(c, Wall(c, 4000, 3000, 0, 3000));
            Run(c, Wall(c, 0, 3000, 0, 0));
            Assert.Equal(4, c.Current.Scene.Entities.Count(e => e.Kind == EntityKinds.WallNode));
            var rooms = LevelTopology.Build(new WorldIndex(c.Current.Scene), EntityId.Parse(Lvl), GeometryProfile.Default);
            Assert.Equal(12_000_000L, Assert.Single(rooms.Value.Rooms).NetAreaMm2);
        }

        [Fact]
        public void TX_T04_StaleExpectedRevisionConflicts()
        {
            var (c, _) = Coordinator();
            var stale = Wall(c, 0, 0, 4000, 0);
            var token = c.Preview(stale).Token;
            Run(c, Wall(c, 0, 5000, 4000, 5000));
            var r = c.Commit(stale, token);
            Assert.Equal((CommitStatus.Conflict, CommandError.RevisionConflict), (r.Status, r.Code));
            Assert.Equal(1UL, c.Current.Revision);
        }

        [Fact]
        public void CommitNeedsTheTokenOfThisCommand()
        {
            var (c, _) = Coordinator();
            var a = Wall(c, 0, 0, 4000, 0);
            var b = Wall(c, 0, 5000, 4000, 5000);
            var r = c.Commit(a, c.Preview(b).Token);
            Assert.Equal((CommitStatus.Rejected, CommandError.ValidationFailed, "preview_token_mismatch"), (r.Status, r.Code, r.Diagnostics[0].Detail));
            Assert.Equal(CommitStatus.Rejected, c.Commit(a, null).Status);
            Assert.Equal(0UL, c.Current.Revision);
        }

        // ---- dedup -----------------------------------------------------------------------------------

        [Fact]
        public void TX_T03_T09_ReplayReturnsOriginalReceiptEvenAfterLaterCommits()
        {
            var (c, store) = Coordinator();
            var cmd = Wall(c, 0, 0, 4000, 0);
            var token = c.Preview(cmd).Token;
            var first = c.Commit(cmd, token);
            Run(c, Wall(c, 0, 5000, 4000, 5000));
            int writes = store.Written.Count;

            var again = c.Commit(cmd, token);
            Assert.Equal(CommitStatus.AlreadyCommitted, again.Status);
            Assert.Equal(first.Receipt.CommittedRevision, again.Receipt.CommittedRevision);
            Assert.Equal(2UL, c.Current.Revision);
            Assert.Equal(writes, store.Written.Count);
            Assert.Equal(2, Walls(c));
        }

        [Fact]
        public void TX_T10_SameIdWithDifferentPayloadActorOrRevisionIsNotExecuted()
        {
            var (c, _) = Coordinator();
            var id = EntityId.Parse(Id(0x900));
            Run(c, Cmd(c, ConstructionModule.BuildWall, WallPayload(0, 0, 4000, 0), id, expected: 0));
            var variants = new[]
            {
                Cmd(c, ConstructionModule.BuildWall, WallPayload(0, 0, 5000, 0), id, expected: 0),
                Cmd(c, ConstructionModule.BuildWall, WallPayload(0, 0, 4000, 0), id, actor: EntityId.Parse(Id(0x901)), expected: 0),
                Cmd(c, ConstructionModule.BuildWall, WallPayload(0, 0, 4000, 0), id, expected: 1),
            };
            foreach (var v in variants)
            {
                var r = c.Commit(v, null);
                Assert.Equal((CommitStatus.Conflict, CommandError.CommandIdConflict), (r.Status, r.Code));
            }
            Assert.Equal(1UL, c.Current.Revision);
        }

        [Fact]
        public void TX_T11_ExpiredAndFutureIssuedRevisionsAreRejected()
        {
            var (c, _) = Coordinator(retention: 2);
            for (int i = 0; i < 4; i++) Run(c, Wall(c, 0, i * 1000L, 4000, i * 1000L));
            Assert.Equal(4UL, c.Current.Revision);
            Assert.Equal(2, c.Current.Data.Get("appliedCommands").Items.Count);
            Assert.Equal(2UL, c.Current.DedupFloorRevision);

            var old = Cmd(c, ConstructionModule.BuildWall, WallPayload(0, 9000, 4000, 9000), issued: 1);
            Assert.Equal(CommandError.CommandExpired, c.Commit(old, c.Preview(old).Token).Code);
            var future = Cmd(c, ConstructionModule.BuildWall, WallPayload(0, 9000, 4000, 9000), issued: 5);
            Assert.Equal(CommandError.ValidationFailed, c.Commit(future, c.Preview(future).Token).Code);
            Assert.Equal(4UL, c.Current.Revision);
        }

        // ---- no-op, storage --------------------------------------------------------------------------

        [Fact]
        public void TX_T12_NoOpKeepsRevisionAndRedo()
        {
            var (c, _) = Coordinator();
            Run(c, Wall(c, 0, 0, 4000, 0));
            Run(c, Wall(c, 0, 5000, 4000, 5000));
            Run(c, Cmd(c, CommandCoordinator.UndoType, HistoryPayload(TopUndo(c))));
            Assert.Single(c.Current.Data.Get("redoHistory").Items);
            ulong rev = c.Current.Revision;

            var duplicate = Wall(c, 4000, 0, 0, 0); // same wall, reversed: no-op (GEO-02)
            var r = Run(c, duplicate);
            Assert.Equal(CommitStatus.NoChanges, r.Status);
            Assert.Equal(rev, c.Current.Revision);
            Assert.Single(c.Current.Data.Get("redoHistory").Items);
        }

        [Fact]
        public void TX_T02_DefiniteStorageFailureKeepsPreviousState()
        {
            var (c, store) = Coordinator();
            store.Next = StoreOutcome.DefiniteFailure;
            string before = c.Current.ToCanonicalJson();
            var r = Run(c, Wall(c, 0, 0, 4000, 0));
            Assert.Equal((CommitStatus.Rejected, CommandError.StorageFailed), (r.Status, r.Code));
            Assert.Equal(before, c.Current.ToCanonicalJson());
            store.Next = StoreOutcome.Durable;
            Assert.Equal(CommitStatus.Committed, Run(c, Wall(c, 0, 0, 4000, 0)).Status);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TX_T13_UnknownOutcomeBlocksWriterUntilRecoveryAndRetryDoesNotDuplicate(bool writeLanded)
        {
            var (c, store) = Coordinator();
            var initial = c.Current;
            var cmd = Wall(c, 0, 0, 4000, 0);
            var token = c.Preview(cmd).Token;
            store.Next = StoreOutcome.Unknown;
            Assert.Equal(CommitStatus.OutcomeUnknown, c.Commit(cmd, token).Status);
            Assert.True(c.WriterBlocked);
            Assert.Same(initial, c.Current);
            store.Next = StoreOutcome.Durable;
            Assert.Equal(CommandError.CommitOutcomeUnknown, Run(c, Wall(c, 0, 5000, 4000, 5000)).Code);

            c.Recover(writeLanded ? store.Written.Last() : initial);
            var retry = c.Commit(cmd, token);
            Assert.Equal(writeLanded ? CommitStatus.AlreadyCommitted : CommitStatus.Committed, retry.Status);
            Assert.Equal(1UL, c.Current.Revision);
            Assert.Equal(1, Walls(c));
        }

        [Fact]
        public void TX_T06_FailingSubscriberDoesNotUndoCommit()
        {
            var (c, _) = Coordinator();
            int calls = 0;
            c.Committed += (s, r) => { calls++; throw new InvalidOperationException("projection crashed"); };
            Assert.Equal(CommitStatus.Committed, Run(c, Wall(c, 0, 0, 4000, 0)).Status);
            Assert.Equal(1, calls);
            Assert.Equal(1UL, c.Current.Revision);
        }

        // ---- undo / redo -----------------------------------------------------------------------------

        [Fact]
        public void TX_T05_UndoRedoAreNewRevisionsAndRestoreExactState()
        {
            var (c, _) = Coordinator();
            string empty = c.Current.Scene.Data.Get("entities").ToString();
            Run(c, Wall(c, 0, 0, 4000, 0));
            string withWall = c.Current.Scene.Data.Get("entities").ToString();

            Assert.Equal(CommitStatus.Committed, Run(c, Cmd(c, CommandCoordinator.UndoType, HistoryPayload(TopUndo(c)))).Status);
            Assert.Equal(2UL, c.Current.Revision);
            Assert.Equal(empty, c.Current.Scene.Data.Get("entities").ToString());
            Assert.Empty(c.Current.Data.Get("undoHistory").Items);

            Assert.Equal(CommitStatus.Committed, Run(c, Cmd(c, CommandCoordinator.RedoType, HistoryPayload(TopRedo(c)))).Status);
            Assert.Equal(3UL, c.Current.Revision);
            Assert.Equal(withWall, c.Current.Scene.Data.Get("entities").ToString());
            Assert.Empty(c.Current.Data.Get("redoHistory").Items);
        }

        [Fact]
        public void GP_T09_UndoOfAnEntryThatIsNotOnTopIsRejected()
        {
            var (c, _) = Coordinator();
            Run(c, Wall(c, 0, 0, 4000, 0));
            string first = TopUndo(c);
            Run(c, Wall(c, 0, 5000, 4000, 5000));
            var r = Run(c, Cmd(c, CommandCoordinator.UndoType, HistoryPayload(first)));
            Assert.Equal((CommitStatus.Rejected, "history_entry_not_on_top"), (r.Status, r.Diagnostics[0].Detail));
            Assert.Equal(CommitStatus.Rejected, Run(c, Cmd(c, CommandCoordinator.RedoType, HistoryPayload(first))).Status);
            Assert.Equal(2, Walls(c));
        }

        [Fact]
        public void NewOperationClearsRedo()
        {
            var (c, _) = Coordinator();
            Run(c, Wall(c, 0, 0, 4000, 0));
            Run(c, Cmd(c, CommandCoordinator.UndoType, HistoryPayload(TopUndo(c))));
            Assert.Single(c.Current.Data.Get("redoHistory").Items);
            Run(c, Wall(c, 0, 5000, 4000, 5000));
            Assert.Empty(c.Current.Data.Get("redoHistory").Items);
        }

        // ---- batch -----------------------------------------------------------------------------------

        [Fact]
        public void BatchIsOneRevisionOneHistoryEntryAndUndoesAsAWhole()
        {
            var (c, _) = Coordinator();
            var batch = Cmd(c, CommandCoordinator.BatchType, Batch(
                (ConstructionModule.BuildWall, WallPayload(0, 0, 4000, 0)),
                (ConstructionModule.BuildWall, WallPayload(4000, 0, 4000, 3000)),
                (ConstructionModule.BuildWall, WallPayload(4000, 3000, 0, 3000)),
                (ConstructionModule.BuildWall, WallPayload(0, 3000, 0, 0))));
            Assert.Equal(CommitStatus.Committed, Run(c, batch).Status);
            Assert.Equal(1UL, c.Current.Revision);
            Assert.Equal(4, Walls(c));
            Assert.Equal(4, c.Current.Scene.Entities.Count(e => e.Kind == EntityKinds.WallNode)); // later children reuse earlier nodes
            Assert.Single(c.Current.Data.Get("undoHistory").Items);

            Run(c, Cmd(c, CommandCoordinator.UndoType, HistoryPayload(TopUndo(c))));
            Assert.Equal(0, Walls(c));
            Assert.Equal(0, c.Current.Scene.Entities.Count(e => e.Kind == EntityKinds.WallNode));
        }

        [Fact]
        public void TX_T14_BatchChildFailureLeavesNothingAndNestedBatchIsRejected()
        {
            var (c, store) = Coordinator();
            var bad = Cmd(c, CommandCoordinator.BatchType, Batch(
                (ConstructionModule.BuildWall, WallPayload(0, 0, 4000, 0)),
                (ConstructionModule.BuildWall, WallPayload(0, 0, 4000, 0, level: Id(0x77)))));
            var r = Run(c, bad);
            Assert.Equal(CommitStatus.Rejected, r.Status);
            Assert.Equal(0UL, c.Current.Revision);
            Assert.Empty(store.Written);

            var nested = Cmd(c, CommandCoordinator.BatchType, Batch((CommandCoordinator.BatchType, Batch((ConstructionModule.BuildWall, WallPayload(0, 0, 4000, 0))))));
            var n = Run(c, nested);
            Assert.Equal(CommitStatus.Rejected, n.Status);
            Assert.EndsWith("_nested_batch", n.Diagnostics[0].Detail);
            var withUndo = Cmd(c, CommandCoordinator.BatchType, Batch((CommandCoordinator.UndoType, HistoryPayload(Id(1)))));
            Assert.Equal(CommitStatus.Rejected, Run(c, withUndo).Status);
        }

        // ---- rules -----------------------------------------------------------------------------------

        [Fact]
        public void FractionalCrossingIsRejectedAtPreviewAndCommitWithoutChanges()
        {
            var (c, _) = Coordinator();
            Run(c, Wall(c, 1, 1, 4000, 2999));
            var crossing = Wall(c, 0, 2999, 3999, 1); // crosses at a non-integer point
            var p = c.Preview(crossing);
            Assert.False(p.IsOk);
            Assert.Equal(GeometryError.FractionalIntersection, p.Errors[0].Code);
            Assert.Null(p.Token);
            Assert.Equal(GeometryError.FractionalIntersection, c.Commit(crossing, null).Code);
            Assert.Equal(1UL, c.Current.Revision);
        }

        [Fact]
        public void ZeroLengthAndShortWallsAreRejected()
        {
            var (c, _) = Coordinator();
            Assert.Equal(GeometryError.ZeroLengthSegment, c.Preview(Wall(c, 100, 100, 100, 100)).Errors[0].Code);
            Assert.Equal(GeometryError.SegmentTooShort, c.Preview(Wall(c, 0, 0, 100, 0)).Errors[0].Code);
        }

        [Fact]
        public void RemoveWallDropsOrphanNodesButKeepsSharedOnes()
        {
            var (c, _) = Coordinator();
            Run(c, Wall(c, 0, 0, 4000, 0));
            Run(c, Wall(c, 4000, 0, 4000, 3000));
            var first = c.Current.Scene.Entities.First(e => e.Kind == EntityKinds.WallSegment &&
                c.Current.Scene.Entities.Any(n => n.Id == e.Reference(ReferenceRoles.StartNode) && n.XMm == 0));
            var r = Run(c, Cmd(c, ConstructionModule.RemoveElement,
                Parse("{\"entityId\":\"" + first.Id + "\",\"resolution\":\"reject_dependencies\"}")));
            Assert.Equal(CommitStatus.Committed, r.Status);
            Assert.Equal(1, Walls(c));
            Assert.Equal(2, c.Current.Scene.Entities.Count(e => e.Kind == EntityKinds.WallNode));
            Assert.Empty(WorldInvariants.Check(c.Current));
        }

        [Fact]
        public void RemoveWallWithOpeningReportsDependency()
        {
            var opening = "{\"entityId\":\"" + Id(0x50) + "\",\"kind\":\"opening\",\"ownerId\":\"" + Id(0x40) + "\",\"offsetMm\":\"500\",\"widthMm\":\"900\"," +
                          "\"sillMm\":\"0\",\"heightMm\":\"2100\",\"definitionRef\":{\"id\":\"game.base.door\",\"version\":1},\"components\":[]}";
            string extra =
                ",{\"entityId\":\"" + Id(0x41) + "\",\"kind\":\"wallNode\",\"ownerId\":\"" + Lvl + "\",\"xMm\":\"0\",\"zMm\":\"0\",\"components\":[]}" +
                ",{\"entityId\":\"" + Id(0x42) + "\",\"kind\":\"wallNode\",\"ownerId\":\"" + Lvl + "\",\"xMm\":\"4000\",\"zMm\":\"0\",\"components\":[]}" +
                ",{\"entityId\":\"" + Id(0x40) + "\",\"kind\":\"wallSegment\",\"ownerId\":\"" + Lvl + "\",\"startNodeId\":\"" + Id(0x41) + "\",\"endNodeId\":\"" + Id(0x42) + "\"," +
                "\"thicknessMm\":\"200\",\"heightMm\":\"2700\",\"definitionRef\":{\"id\":\"game.base.wall.basic\",\"version\":1},\"components\":[]}," + opening;
            var (c, _) = Coordinator(EmptyWorld(extra));
            var r = Run(c, Cmd(c, ConstructionModule.RemoveElement, Parse("{\"entityId\":\"" + Id(0x40) + "\",\"resolution\":\"reject_dependencies\"}")));
            Assert.Equal(CommandError.DependencyUnresolved, r.Code);
            Assert.Equal(Id(0x50), Assert.Single(r.Diagnostics[0].EntityIds).ToString());
            Assert.Equal(0UL, c.Current.Revision);
        }

        // ---- change sets and ownership ---------------------------------------------------------------

        [Fact]
        public void HIST_T01_DuplicateRecordKeysAreRejected()
        {
            var scope = EntityId.Parse(Root);
            var rec = EntityId.Parse(Id(0x60));
            var after = Parse("{\"entityId\":\"" + Id(0x60) + "\"}");
            var set = ChangeSet.Normalize(new[]
            {
                new RecordChange(scope, "game.construction", ChangeSet.EntitiesCollection, rec, null, after),
                new RecordChange(scope, "game.construction", ChangeSet.EntitiesCollection, rec, null, after),
            }, out var error);
            Assert.Null(set);
            Assert.StartsWith("DUPLICATE_RECORD_KEY", error);
        }

        [Fact]
        public void HIST_T02_StaleBeforeRejectsTheWholeSet()
        {
            var state = EmptyWorld();
            var level = state.Scene.Entities.Single(e => e.Kind == EntityKinds.Level);
            var stale = level.Data.With("heightMm", DataValue.Of("9999"));
            var newRecord = Parse("{\"entityId\":\"" + Id(0x61) + "\",\"kind\":\"extension\",\"ownerId\":\"" + Root + "\"}");
            var set = ChangeSet.Normalize(new[]
            {
                new RecordChange(state.WorldId, "game.construction", ChangeSet.EntitiesCollection, EntityId.Parse(Id(0x61)), null, newRecord),
                new RecordChange(state.WorldId, "game.construction", ChangeSet.EntitiesCollection, level.Id, stale, level.Data.With("heightMm", DataValue.Of("3000"))),
            }, out _);
            Assert.Null(ChangeApplier.Apply(state, set, out var error));
            Assert.Equal("stale_before", error.Detail);
        }

        private sealed class ForeignPlanner : ICommandPlanner
        {
            public string TypeId => "game.test.foreign";
            public string OwnerModuleId => "game.test";

            public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
            {
                var id = context.NewId("x");
                var after = DataValue.Object(new[] { new KeyValuePair<string, DataValue>("entityId", DataValue.Of(id.ToString())) });
                return PlanResult.Ok(new[] { new RecordChange(snapshot.WorldId, "game.construction", ChangeSet.EntitiesCollection, id, null, after) });
            }
        }

        [Fact]
        public void MOD_T12_PlannerCannotWriteAnotherModulesRecords()
        {
            var (c, _) = Coordinator(extra: new[] { new ForeignPlanner() });
            var p = c.Preview(Cmd(c, "game.test.foreign", Parse("{}")));
            Assert.Equal("foreign_owner_module:game.construction", p.Errors[0].Detail);
        }

        [Fact]
        public void UnknownCommandTypeIsRejected()
        {
            var (c, _) = Coordinator();
            Assert.Equal("unknown_command_type:game.nope.x", c.Preview(Cmd(c, "game.nope.x", Parse("{}"))).Errors[0].Detail);
        }

        [Fact]
        public void CommittedSnapshotRoundTripsThroughTheCodec()
        {
            var (c, _) = Coordinator();
            Run(c, Wall(c, 0, 0, 4000, 0));
            Run(c, Cmd(c, CommandCoordinator.UndoType, HistoryPayload(TopUndo(c))));
            var reloaded = ProjectStateCodec.Parse(c.Current.ToCanonicalJson());
            Assert.True(reloaded.IsOk);
            Assert.Equal(c.Current.ToCanonicalJson(), reloaded.Value.ToCanonicalJson());
            // A coordinator over the reloaded snapshot continues history: redo works after "restart".
            var (c2, _) = Coordinator(reloaded.Value);
            Assert.Equal(CommitStatus.Committed, Run(c2, Cmd(c2, CommandCoordinator.RedoType, HistoryPayload(TopRedo(c2)))).Status);
            Assert.Equal(1, Walls(c2));
        }

        [Fact]
        public void CommandEnvelopeDecodeIsStrict()
        {
            var cmd = CommandEnvelope.Create(EntityId.Parse(Id(1)), Actor, ConstructionModule.BuildWall, 0, 0, WallPayload(0, 0, 4000, 0));
            var decoded = CommandEnvelope.Decode(Parse(cmd.Data.ToString()));
            Assert.Equal(cmd.Digest, decoded.Digest);
            Assert.Null(CommandEnvelope.Decode(cmd.Data.With("extra", DataValue.Of(1))));
            Assert.Null(CommandEnvelope.Decode(cmd.Data.With("expectedRevision", DataValue.Of(0))));
            Assert.Null(CommandEnvelope.Decode(cmd.Data.With("commandId", DataValue.Of("X"))));
        }
    }
}
