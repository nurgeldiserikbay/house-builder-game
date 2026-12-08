using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Model;
using HouseBuilder.Infrastructure.Persistence;
using HouseBuilder.Modules.Construction.Domain;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>IMP-12: project export/import with a typed ID remap (SAVE-08, SAVE-12, SAVE-T14/T15/T25/T26, SEC-T20).</summary>
    public class TransferTests
    {
        private const string Root = "00000000-0000-4000-8000-000000000001";
        private const string Prop = "00000000-0000-4000-8000-000000000002";
        private const string Terr = "00000000-0000-4000-8000-000000000003";
        private const string Bld = "00000000-0000-4000-8000-000000000004";
        private const string Lvl = "00000000-0000-4000-8000-000000000005";
        private const string Account = "00000000-0000-4000-8000-0000000000a1";
        private const string Claim = "00000000-0000-4000-8000-0000000000c1";
        private const string Now = "2026-12-08T00:00:00Z";
        private static readonly EntityId NewWorld = EntityId.Parse("11111111-2222-4333-8444-555555555555");
        private static readonly EntityId Actor = EntityId.Parse("00000000-0000-4000-8000-0000000000ac");
        private static readonly string[] Soft = { "game.coins" };
        private static readonly Regex Uuid = new Regex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}");

        private sealed class MemoryStore : IProjectCommitStore
        {
            public StoreOutcome Commit(ProjectState proposed, ulong expectedRevision) => StoreOutcome.Durable;
        }

        private sealed class MemFiles : IDurableFiles
        {
            public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();
            public byte[] Read(string name) => Files.TryGetValue(name, out var b) ? (byte[])b.Clone() : null;
            public void Write(string name, byte[] bytes) => Files[name] = (byte[])bytes.Clone();
            public void Flush(string name) { }
        }

        /// <summary>game.links.link v1 {"target": entityId}: a component that holds an ID and can remap it.</summary>
        private sealed class LinkCodec : IComponentCodec, IComponentRemapper
        {
            public string TypeId => "game.links.link";
            public int CurrentVersion => 1;
            public DataValue MigrateStep(int fromVersion, DataValue payload) => null;
            public string Validate(DataValue payload) => payload.Get("target")?.Kind == DataKind.String ? null : "NO_TARGET";
            public DataValue RemapIds(DataValue payload, Func<string, string> map) => payload.With("target", DataValue.Of(map(payload.Get("target").String)));
        }

        /// <summary>Same shape, but its codec cannot remap.</summary>
        private sealed class OpaqueCodec : IComponentCodec
        {
            public string TypeId => "game.links.opaque";
            public int CurrentVersion => 1;
            public DataValue MigrateStep(int fromVersion, DataValue payload) => null;
            public string Validate(DataValue payload) => null;
        }

        private sealed class LinksModule : IGameModule
        {
            public ModuleManifest Manifest { get; } = new ModuleManifest("game.links", "1.0.0", "^1.0.0",
                componentTypes: new[] { "game.links.link", "game.links.opaque" });

            public IReadOnlyList<IComponentCodec> Codecs { get; } = new IComponentCodec[] { new LinkCodec(), new OpaqueCodec() };
        }

        private static ModuleComposition Composition()
        {
            var c = ModuleComposition.Build(new IGameModule[] { new ConstructionGameModule(), new LinksModule() }, new ModuleVersion(1, 0, 0), out var d);
            Assert.True(c != null, string.Join(",", d));
            return c;
        }

        private static DataValue Parse(string json)
        {
            Assert.True(CanonicalJson.TryParse(json, out var v, out var e), e);
            return v;
        }

        private static string WorldJson(string terrainExtra = "", string terrainComponents = "[]", string currency = "game.coins")
        {
            return
                "{\"worldId\":\"" + Root + "\",\"schemaVersion\":1,\"revision\":\"0\",\"modeId\":\"progression\",\"catalogLock\":[]," +
                "\"scene\":{\"worldId\":\"" + Root + "\",\"entities\":[" +
                "{\"entityId\":\"" + Prop + "\",\"kind\":\"property\",\"ownerId\":\"" + Root + "\",\"origin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"}," +
                "\"boundaryPolygon\":[{\"xMm\":\"0\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"20000\"},{\"xMm\":\"0\",\"zMm\":\"20000\"}],\"terrainId\":\"" + Terr + "\",\"components\":[]}," +
                "{\"entityId\":\"" + Terr + "\",\"kind\":\"terrain\",\"ownerId\":\"" + Prop + "\",\"baseElevationMm\":\"0\"" + terrainExtra + ",\"components\":" + terrainComponents + "}," +
                "{\"entityId\":\"" + Bld + "\",\"kind\":\"building\",\"ownerId\":\"" + Prop + "\",\"localOrigin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"},\"components\":[]}," +
                "{\"entityId\":\"" + Lvl + "\",\"kind\":\"level\",\"ownerId\":\"" + Bld + "\",\"elevationMm\":\"0\",\"heightMm\":\"2700\",\"components\":[]}" + TestWorlds.Foundation(Bld) +
                "],\"inventory\":[],\"wallets\":[{\"accountId\":\"" + Account + "\",\"currencyId\":\"" + currency + "\",\"balance\":\"500\"}],\"moduleStates\":[]}," +
                "\"orders\":[],\"questStates\":[],\"rewardClaims\":[{\"claimId\":\"" + Claim + "\",\"scopeInstanceId\":\"" + Root + "\",\"questId\":\"game.quest.first_wall\",\"cycleId\":\"1\"}]," +
                "\"dedupFloorRevision\":\"0\",\"appliedCommands\":[],\"ledger\":[]," +
                "\"undoHistory\":[],\"redoHistory\":[],\"moduleManifest\":[],\"unlocks\":[{\"unlockId\":\"game.unlock.sofa\",\"sourceClaimId\":\"" + Claim + "\"}]}";
        }

        /// <summary>A project with walls and undo history, as it would be exported.</summary>
        private static ProjectState Played(string json = null)
        {
            var r = ProjectStateCodec.Parse(json ?? WorldJson());
            Assert.True(r.IsOk, r.Error?.ToString());
            var c = Composition().CreateCoordinator(r.Value, new MemoryStore());
            int n = 0x400;
            foreach (var (x1, z1, x2, z2) in new[] { (0L, 0L, 4000L, 0L), (4000L, 0L, 4000L, 3000L) })
            {
                var cmd = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-" + (n++).ToString("x12")), Actor, ConstructionModule.BuildWall,
                    c.Current.Revision, c.Current.Revision, Parse(
                        "{\"levelId\":\"" + Lvl + "\",\"start\":{\"xMm\":\"" + x1 + "\",\"zMm\":\"" + z1 + "\"},\"end\":{\"xMm\":\"" + x2 + "\",\"zMm\":\"" + z2 + "\"}," +
                        "\"definitionRef\":{\"id\":\"game.base.wall.basic\",\"version\":1},\"thicknessMm\":\"200\",\"heightMm\":\"2700\"}"));
                Assert.Equal(CommitStatus.Committed, c.Commit(cmd, c.Preview(cmd).Token).Status);
            }
            return c.Current;
        }

        private static ImportResult Import(byte[] bytes) => ProjectTransfer.Import(bytes, NewWorld, Composition().Registry, Soft);

        // ---- SAVE-12 / SAVE-T25: full copy -------------------------------------------------------------------------

        [Fact]
        public void ImportCreatesNewIdentityAndRemapsEveryIdConsistently()
        {
            var source = Played();
            var bytes = ProjectTransfer.Export(source, Now, "0.1.0");
            var result = Import(bytes);
            Assert.Equal(ImportStatus.Writable, result.Status);
            var copy = result.State;

            Assert.Equal(NewWorld, copy.WorldId);
            Assert.Equal(NewWorld, copy.Scene.ScopeId);
            Assert.Equal(source.Revision, copy.Revision);
            Assert.Equal(source.ModeId, copy.ModeId);
            Assert.Empty(WorldInvariants.Check(copy));

            // No source ID survives anywhere in the copy.
            string copyJson = copy.ToCanonicalJson();
            var oldIds = Uuid.Matches(source.ToCanonicalJson()).Select(m => m.Value).Distinct().ToList();
            Assert.True(oldIds.Count > 15, oldIds.Count.ToString());
            foreach (var old in oldIds) Assert.DoesNotContain(old, copyJson);

            // Same shape: entity kinds, wall geometry, balance, history length.
            Assert.Equal(source.Scene.Entities.Select(e => e.Kind).OrderBy(k => k), copy.Scene.Entities.Select(e => e.Kind).OrderBy(k => k));
            Assert.Equal("500", copy.Scene.Data.Get("wallets").Items.Single().Get("balance").String);
            Assert.Equal(2, copy.Data.Get("undoHistory").Items.Count);

            // Reward history keeps its meaning and its links (SAVE-T25).
            var claim = copy.Data.Get("rewardClaims").Items.Single();
            Assert.Equal("game.quest.first_wall", claim.Get("questId").String);
            Assert.Equal("1", claim.Get("cycleId").String);
            Assert.Equal(NewWorld.ToString(), claim.Get("scopeInstanceId").String);
            Assert.Equal(claim.Get("claimId").String, copy.Data.Get("unlocks").Items.Single().Get("sourceClaimId").String);
        }

        [Fact]
        public void ImportIsDeterministicAndLeavesTheSourceUnchanged()
        {
            var source = Played();
            string before = source.ToCanonicalJson();
            var bytes = ProjectTransfer.Export(source, Now, "0.1.0");
            var copyOfBytes = (byte[])bytes.Clone();
            var a = Import(bytes);
            var b = Import(bytes);
            Assert.Equal(a.State.ToCanonicalJson(), b.State.ToCanonicalJson());
            Assert.Equal(before, source.ToCanonicalJson());
            Assert.Equal(copyOfBytes, bytes);
        }

        [Fact]
        public void UndoAndNewCommandsWorkOnTheImportedCopy()
        {
            var copy = Import(ProjectTransfer.Export(Played(), Now, "0.1.0")).State;
            var c = Composition().CreateCoordinator(copy, new MemoryStore());
            string top = c.Current.Data.Get("undoHistory").Items.Last().Get("historyEntryId").String;
            var undo = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-000000000501"), Actor, CommandCoordinator.UndoType,
                c.Current.Revision, c.Current.Revision, Parse("{\"historyEntryId\":\"" + top + "\"}"));
            Assert.Equal(CommitStatus.Committed, c.Commit(undo, c.Preview(undo).Token).Status);
            Assert.Single(c.Current.Scene.Entities, e => e.Kind == EntityKinds.WallSegment);
            Assert.Empty(WorldInvariants.Check(c.Current));
        }

        [Fact]
        public void ImportedCopyIsSavedAsANewProject()
        {
            var copy = Import(ProjectTransfer.Export(Played(), Now, "0.1.0")).State;
            var repo = new ProjectRepository(new MemFiles(), NewWorld, () => Now, "0.1.0");
            Assert.Equal(ProjectOpenStatus.Empty, repo.Open().Status);
            Assert.Equal(StoreOutcome.Durable, repo.CreateFromImport(copy));
            var reopened = repo.Reopen();
            Assert.Equal(ProjectOpenStatus.Ready, reopened.Status);
            Assert.Equal(copy.ToCanonicalJson(), reopened.State.ToCanonicalJson());

            // A repository for another identity refuses it.
            var other = new ProjectRepository(new MemFiles(), EntityId.Parse(Root), () => Now, "0.1.0");
            other.Open();
            Assert.Equal(StoreOutcome.DefiniteFailure, other.CreateFromImport(copy));
        }

        // ---- SAVE-T14 / SEC-T20: hostile or broken files are rejected ---------------------------------------------------

        [Fact]
        public void OversizedFileRejectedBeforeParsing()
        {
            var huge = new byte[SaveEnvelope.MaxEnvelopeBytes + 1];
            var r = Import(huge);
            Assert.Equal(ImportStatus.Rejected, r.Status);
            Assert.Equal(ImportError.Envelope + ":" + SaveError.TooLarge, r.Problems.Single());
            Assert.Null(r.State);
        }

        [Fact]
        public void TamperedPayloadRejected()
        {
            var bytes = ProjectTransfer.Export(Played(), Now, "0.1.0");
            string text = System.Text.Encoding.UTF8.GetString(bytes);
            int i = text.IndexOf("\"payload\":\"", StringComparison.Ordinal) + 20;
            char swapped = text[i] == 'A' ? 'B' : 'A';
            var tampered = System.Text.Encoding.UTF8.GetBytes(text.Substring(0, i) + swapped + text.Substring(i + 1));
            var r = Import(tampered);
            Assert.Equal(ImportStatus.Rejected, r.Status);
            Assert.StartsWith(ImportError.Envelope, r.Problems.Single());
        }

        [Fact]
        public void BrokenWorldAndSameIdentityRejected()
        {
            var dangling = ProjectStateCodec.Parse(Fixtures.Text("Fixtures", "docs", "schema", "world-dangling-owner.domain-invalid.json")).Value;
            var r = Import(ProjectTransfer.Export(dangling, Now, "0.1.0"));
            Assert.Equal(ImportStatus.Rejected, r.Status);
            Assert.StartsWith(ImportError.Invariant, r.Problems.Single());

            var self = ProjectTransfer.Import(ProjectTransfer.Export(Played(), Now, "0.1.0"), EntityId.Parse(Root), Composition().Registry, Soft);
            Assert.Equal(ImportError.SameIdentity, self.Problems.Single());
        }

        [Fact]
        public void PremiumOrUnknownCurrencyIsNotImported()
        {
            var r = Import(ProjectTransfer.Export(Played(WorldJson(currency: "game.gems")), Now, "0.1.0"));
            Assert.Equal(ImportStatus.Rejected, r.Status);
            Assert.Equal(ImportError.CurrencyNotImportable + ":game.gems", r.Problems.Single());
        }

        // ---- SAVE-T26: anything that cannot be remapped safely blocks a writable copy ---------------------------------------

        [Fact]
        public void UnknownFieldHoldingAnIdBlocksWritableImport()
        {
            var source = Played(WorldJson(terrainExtra: ",\"futureLinkId\":\"" + Bld + "\""));
            var r = Import(ProjectTransfer.Export(source, Now, "0.1.0"));
            Assert.Equal(ImportStatus.ReadOnly, r.Status);
            Assert.Contains(r.Problems, p => p.StartsWith(RemapError.UnmappedId) && p.Contains("futureLinkId"));
            Assert.Equal(source.ToCanonicalJson(), r.State.ToCanonicalJson()); // the original, for viewing
        }

        [Fact]
        public void UnknownFieldWithoutIdsIsCarriedOver()
        {
            var r = Import(ProjectTransfer.Export(Played(WorldJson(terrainExtra: ",\"futureNote\":\"mossy\"")), Now, "0.1.0"));
            Assert.Equal(ImportStatus.Writable, r.Status);
            Assert.Contains("\"futureNote\":\"mossy\"", r.State.ToCanonicalJson());
        }

        [Fact]
        public void ComponentsRemapThroughTheirCodec()
        {
            string link = "[{\"typeId\":\"game.links.link\",\"schemaVersion\":1,\"payload\":{\"target\":\"" + Bld + "\"}}]";
            var r = Import(ProjectTransfer.Export(Played(WorldJson(terrainComponents: link)), Now, "0.1.0"));
            Assert.Equal(ImportStatus.Writable, r.Status);
            var building = r.State.Scene.Entities.Single(e => e.Kind == EntityKinds.Building);
            var terrain = r.State.Scene.Entities.Single(e => e.Kind == EntityKinds.Terrain);
            var payload = ComponentEnvelope.FromData(terrain.Data.Get("components").Items.Single()).Payload;
            Assert.Equal(building.Id.ToString(), payload.Get("target").String);
        }

        [Theory]
        [InlineData("game.links.opaque")]   // known type, codec cannot remap
        [InlineData("game.wiring.circuit")] // module not installed
        public void ComponentHoldingIdsWithoutRemapperBlocksWritableImport(string type)
        {
            string comp = "[{\"typeId\":\"" + type + "\",\"schemaVersion\":1,\"payload\":{\"target\":\"" + Bld + "\"}}]";
            var r = Import(ProjectTransfer.Export(Played(WorldJson(terrainComponents: comp)), Now, "0.1.0"));
            Assert.Equal(ImportStatus.ReadOnly, r.Status);
            Assert.Contains(r.Problems, p => p.StartsWith(RemapError.ComponentNotRemappable) && p.Contains(type));
        }

        [Fact]
        public void UnknownComponentWithoutIdsIsCarriedOverAndStaysLocked()
        {
            string comp = "[{\"typeId\":\"game.wiring.circuit\",\"schemaVersion\":1,\"payload\":{\"amps\":16}}]";
            var r = Import(ProjectTransfer.Export(Played(WorldJson(terrainComponents: comp)), Now, "0.1.0"));
            Assert.Equal(ImportStatus.Writable, r.Status);
            var migration = ProjectMigration.Run(r.State, Composition().Registry);
            Assert.Single(migration.LockedEntities);
        }

        [Fact]
        public void NewerComponentVersionImportsReadOnly()
        {
            string comp = "[{\"typeId\":\"game.links.link\",\"schemaVersion\":2,\"payload\":{\"target\":\"x\"}}]";
            var r = Import(ProjectTransfer.Export(Played(WorldJson(terrainComponents: comp)), Now, "0.1.0"));
            Assert.Equal(ImportStatus.ReadOnly, r.Status);
            Assert.Contains(r.Problems, p => p.Contains(MigrationError.NewerVersion));
        }
    }
}
