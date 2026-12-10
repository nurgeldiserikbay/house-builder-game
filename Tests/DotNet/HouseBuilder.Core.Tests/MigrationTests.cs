using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Model;
using HouseBuilder.Infrastructure.Persistence;
using HouseBuilder.Modules.Construction.Domain;
using Xunit;

namespace HouseBuilder.Core.Tests
{
    /// <summary>
    /// IMP-10: components on world entities, project migration on a copy (SAVE-06, SAVE-T10/T11, MIG-T01/02/03/06/07),
    /// unknown/newer components (MOD-T04, MOD-08), migration of an old component version (MOD-T05) and the module
    /// composition root (MOD-11 command ownership).
    /// </summary>
    public class MigrationTests
    {
        private const string Root = "00000000-0000-4000-8000-000000000001";
        private const string Prop = "00000000-0000-4000-8000-000000000002";
        private const string Terr = "00000000-0000-4000-8000-000000000003";
        private const string Bld = "00000000-0000-4000-8000-000000000004";
        private const string Lvl = "00000000-0000-4000-8000-000000000005";
        private const string PaintType = "game.paint.finish";
        private const string PaintCommand = "game.paint.apply";
        private static readonly ModuleVersion CoreApi = new ModuleVersion(1, 0, 0);
        private static readonly EntityId Actor = EntityId.Parse("00000000-0000-4000-8000-0000000000ac");

        // ---- test module: paint v1 {"colorIdx"} -> v2 {"paletteIndex"}; other members are carried over --------------

        private sealed class PaintCodec : IComponentCodec
        {
            public PaintCodec(int version, bool brokenStep = false)
            {
                CurrentVersion = version;
                _broken = brokenStep;
            }

            private readonly bool _broken;
            public string TypeId => PaintType;
            public int CurrentVersion { get; }

            public DataValue MigrateStep(int fromVersion, DataValue payload)
            {
                if (_broken || fromVersion != 1) return null;
                var c = payload.Get("colorIdx");
                if (c?.Kind != DataKind.Integer) return null;
                return payload.Without("colorIdx").With("paletteIndex", DataValue.Of(c.Integer));
            }

            public string Validate(DataValue payload)
            {
                var key = CurrentVersion == 1 ? "colorIdx" : "paletteIndex";
                var v = payload.Get(key);
                return v?.Kind == DataKind.Integer && v.Integer >= 0 && v.Integer < 64 ? null : "INVALID_PALETTE_INDEX";
            }
        }

        /// <summary>game.paint.apply {"entityId","color"}: replaces the target's components with one current paint envelope.</summary>
        private sealed class PaintPlanner : ICommandPlanner
        {
            private readonly int _version;
            private readonly string _owner;

            public PaintPlanner(int version, string owner = "game.paint")
            {
                _version = version;
                _owner = owner;
            }

            public string TypeId => PaintCommand;
            public string OwnerModuleId => _owner;

            public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
            {
                var id = EntityId.Parse(command.Payload.Get("entityId").String);
                var target = snapshot.Scene.Entities.Single(e => e.Id == id);
                var env = new ComponentEnvelope(PaintType, _version, DataValue.Object(new[]
                {
                    new KeyValuePair<string, DataValue>(_version == 1 ? "colorIdx" : "paletteIndex", command.Payload.Get("color")),
                }));
                var after = target.Data.With("components", DataValue.Array(new[] { env.ToData() }));
                return PlanResult.Ok(new[]
                {
                    new RecordChange(snapshot.Scene.ScopeId, "game.paint", ChangeSet.EntitiesCollection, id, target.Data, after),
                });
            }
        }

        private sealed class PaintModule : ICommandModule
        {
            public PaintModule(int version, bool brokenStep = false, IReadOnlyList<ICommandPlanner> planners = null, string[] commandTypes = null)
            {
                Manifest = new ModuleManifest("game.paint", version + ".0.0", "^1.0.0",
                    componentTypes: new[] { PaintType }, commandTypes: commandTypes ?? new[] { PaintCommand });
                Codecs = new IComponentCodec[] { new PaintCodec(version, brokenStep) };
                Planners = planners ?? new ICommandPlanner[] { new PaintPlanner(version) };
            }

            public ModuleManifest Manifest { get; }
            public IReadOnlyList<IComponentCodec> Codecs { get; }
            public IReadOnlyList<ICommandPlanner> Planners { get; }
            public IReadOnlyList<IProjectRule> Rules { get; } = new IProjectRule[0];
        }

        private static ModuleRegistry Registry(params IGameModule[] modules)
        {
            var r = ModuleRegistryBuilder.Build(modules, CoreApi, out var diags);
            Assert.True(r != null, string.Join(",", diags));
            return r;
        }

        private static ModuleComposition Compose(params IGameModule[] modules)
        {
            var c = ModuleComposition.Build(modules, CoreApi, out var diags);
            Assert.True(c != null, string.Join(",", diags));
            return c;
        }

        private sealed class MemoryStore : IProjectCommitStore
        {
            public StoreOutcome Commit(ProjectState proposed, ulong expectedRevision) => StoreOutcome.Durable;
        }

        // ---- world builder ------------------------------------------------------------------------------------

        private static string Env(string type, int version, string payload) =>
            "{\"typeId\":\"" + type + "\",\"schemaVersion\":" + version + ",\"payload\":" + payload + "}";

        /// <summary>Base scene; <paramref name="terrainComponents"/> and <paramref name="levelComponents"/> are raw JSON arrays.</summary>
        private static string WorldJson(string terrainComponents = "[]", string levelComponents = "[]", string moduleStates = "[]",
            string orders = "[]")
        {
            return
                "{\"worldId\":\"" + Root + "\",\"schemaVersion\":1,\"revision\":\"7\",\"modeId\":\"creative\",\"catalogLock\":[]," +
                "\"scene\":{\"worldId\":\"" + Root + "\",\"entities\":[" +
                "{\"entityId\":\"" + Prop + "\",\"kind\":\"property\",\"ownerId\":\"" + Root + "\",\"origin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"}," +
                "\"boundaryPolygon\":[{\"xMm\":\"0\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"0\"},{\"xMm\":\"20000\",\"zMm\":\"20000\"},{\"xMm\":\"0\",\"zMm\":\"20000\"}],\"terrainId\":\"" + Terr + "\",\"components\":[]}," +
                "{\"entityId\":\"" + Terr + "\",\"kind\":\"terrain\",\"ownerId\":\"" + Prop + "\",\"baseElevationMm\":\"0\",\"components\":" + terrainComponents + "}," +
                "{\"entityId\":\"" + Bld + "\",\"kind\":\"building\",\"ownerId\":\"" + Prop + "\",\"localOrigin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"},\"components\":[]}," +
                "{\"entityId\":\"" + Lvl + "\",\"kind\":\"level\",\"ownerId\":\"" + Bld + "\",\"elevationMm\":\"0\",\"heightMm\":\"2700\",\"components\":" + levelComponents + "}" + TestWorlds.Foundation(Bld) +
                "],\"inventory\":[],\"wallets\":[],\"moduleStates\":" + moduleStates + "}," +
                "\"orders\":" + orders + ",\"questStates\":[],\"rewardClaims\":[],\"dedupFloorRevision\":\"0\",\"appliedCommands\":[],\"ledger\":[]," +
                "\"undoHistory\":[],\"redoHistory\":[],\"moduleManifest\":[],\"unlocks\":[]}";
        }

        private static ProjectState World(string json)
        {
            var r = ProjectStateCodec.Parse(json);
            Assert.True(r.IsOk, r.Error?.ToString());
            return r.Value;
        }

        private static DataValue Components(ProjectState s, string entityId) =>
            s.Scene.Entities.Single(e => e.Id.ToString() == entityId).Data.Get("components");

        private const string OldPaint = "{\"colorIdx\":3,\"futureNote\":\"keep me\",\"bigCounter\":9223372036854775807}";

        // ---- SAVE-T10 / MOD-T05 / MIG-T06: v1 -> v2 keeps IDs, finishes and unknown members ---------------------

        [Fact]
        public void OldComponentVersionMigratesOnACopyAndKeepsIdsAndUnknownMembers()
        {
            var original = World(WorldJson(terrainComponents: "[" + Env(PaintType, 1, OldPaint) + "]",
                moduleStates: "[" + Env(PaintType, 1, "{\"colorIdx\":5}") + "]"));
            string originalJson = original.ToCanonicalJson();

            var result = ProjectMigration.Run(original, Registry(new PaintModule(2)));

            Assert.Equal(MigrationStatus.Migrated, result.Status);
            Assert.Equal(2, result.MigratedEnvelopes);
            Assert.Equal(originalJson, original.ToCanonicalJson()); // original untouched
            Assert.Equal(7UL, result.State.Revision); // SAVE-T24: same revision, new generation
            Assert.Equal(original.Scene.Entities.Select(e => e.Id), result.State.Scene.Entities.Select(e => e.Id));
            var env = ComponentEnvelope.FromData(Components(result.State, Terr).Items.Single());
            Assert.Equal(2, env.SchemaVersion);
            Assert.Equal(3, env.Payload.Get("paletteIndex").Integer);
            Assert.Null(env.Payload.Get("colorIdx"));
            Assert.Equal("keep me", env.Payload.Get("futureNote").String);
            Assert.Equal(long.MaxValue, env.Payload.Get("bigCounter").Integer); // MIG-T06: no precision loss
            Assert.Contains("\"bigCounter\":9223372036854775807", result.State.ToCanonicalJson());
            var state = ComponentEnvelope.FromData(result.State.Scene.Data.Get("moduleStates").Items.Single());
            Assert.Equal(5, state.Payload.Get("paletteIndex").Integer);
            // Entities without components are the same bytes.
            Assert.Equal(CanonicalJson.Write(original.Scene.Entities[0].Data), CanonicalJson.Write(result.State.Scene.Entities[0].Data));
            Assert.Empty(WorldInvariants.Check(result.State));
        }

        [Fact]
        public void OrderScenesAreMigratedToo()
        {
            const string order = "00000000-0000-4000-8000-0000000000e1";
            const string orderProp = "00000000-0000-4000-8000-0000000000e2";
            const string orderTerr = "00000000-0000-4000-8000-0000000000e3";
            string orders = "[{\"orderId\":\"" + order + "\",\"templateRef\":{\"id\":\"game.orders.t\",\"version\":1},\"status\":\"active\"," +
                "\"scene\":{\"worldId\":\"" + order + "\",\"entities\":[" +
                "{\"entityId\":\"" + orderProp + "\",\"kind\":\"property\",\"ownerId\":\"" + order + "\",\"origin\":{\"xMm\":\"0\",\"yMm\":\"0\",\"zMm\":\"0\"}," +
                "\"boundaryPolygon\":[{\"xMm\":\"0\",\"zMm\":\"0\"},{\"xMm\":\"1000\",\"zMm\":\"0\"},{\"xMm\":\"1000\",\"zMm\":\"1000\"}],\"terrainId\":\"" + orderTerr + "\",\"components\":[]}," +
                "{\"entityId\":\"" + orderTerr + "\",\"kind\":\"terrain\",\"ownerId\":\"" + orderProp + "\",\"baseElevationMm\":\"0\",\"components\":[" + Env(PaintType, 1, "{\"colorIdx\":9}") + "]}" +
                "],\"inventory\":[],\"wallets\":[],\"moduleStates\":[]}}]";
            var original = World(WorldJson(orders: orders));
            var result = ProjectMigration.Run(original, Registry(new PaintModule(2)));
            Assert.Equal(MigrationStatus.Migrated, result.Status);
            var env = ComponentEnvelope.FromData(result.State.Orders.Single().Scene.Entities[1].Data.Get("components").Items.Single());
            Assert.Equal(9, env.Payload.Get("paletteIndex").Integer);
        }

        // ---- MIG-T01: deterministic and idempotent -------------------------------------------------------------

        [Fact]
        public void MigrationIsDeterministicAndASecondRunIsUpToDate()
        {
            var original = World(WorldJson(terrainComponents: "[" + Env(PaintType, 1, OldPaint) + "]"));
            var registry = Registry(new PaintModule(2));
            var a = ProjectMigration.Run(original, registry);
            var b = ProjectMigration.Run(World(original.ToCanonicalJson()), registry);
            Assert.Equal(a.State.ToCanonicalJson(), b.State.ToCanonicalJson());

            var again = ProjectMigration.Run(a.State, registry);
            Assert.Equal(MigrationStatus.UpToDate, again.Status);
            Assert.Same(a.State, again.State);
        }

        [Fact]
        public void CurrentProjectIsUpToDateAndUnchanged()
        {
            var original = World(WorldJson(terrainComponents: "[" + Env(PaintType, 2, "{\"paletteIndex\":1}") + "]"));
            var result = ProjectMigration.Run(original, Registry(new PaintModule(2)));
            Assert.Equal(MigrationStatus.UpToDate, result.Status);
            Assert.Same(original, result.State);
            Assert.Equal(0, result.MigratedEnvelopes);
        }

        // ---- MIG-T02 / SAVE-T11: a failed step keeps the original --------------------------------------------

        [Fact]
        public void FailedMigrationStepKeepsOriginalAndReportsPath()
        {
            var original = World(WorldJson(terrainComponents: "[" + Env(PaintType, 1, OldPaint) + "]"));
            string before = original.ToCanonicalJson();
            var result = ProjectMigration.Run(original, Registry(new PaintModule(2, brokenStep: true)));
            Assert.Equal(MigrationStatus.Failed, result.Status);
            Assert.Same(original, result.State);
            Assert.Equal(before, result.State.ToCanonicalJson());
            var p = result.Problems.Single();
            Assert.Equal("MIGRATION_FAILED", p.Code);
            Assert.Equal("scene.entities[1].components[0]", p.Path);
        }

        [Fact]
        public void MigratedPayloadThatFailsValidationKeepsOriginal()
        {
            var original = World(WorldJson(terrainComponents: "[" + Env(PaintType, 1, "{\"colorIdx\":99}") + "]"));
            var result = ProjectMigration.Run(original, Registry(new PaintModule(2)));
            Assert.Equal(MigrationStatus.Failed, result.Status);
            Assert.Equal("INVALID_PALETTE_INDEX", result.Problems.Single().Code);
            Assert.Same(original, result.State);
        }

        [Fact]
        public void DuplicateComponentTypeOnOneEntityFailsClosed()
        {
            var original = World(WorldJson(terrainComponents: "[" + Env(PaintType, 2, "{\"paletteIndex\":1}") + "," + Env(PaintType, 2, "{\"paletteIndex\":2}") + "]"));
            var result = ProjectMigration.Run(original, Registry(new PaintModule(2)));
            Assert.Equal(MigrationStatus.Failed, result.Status);
            Assert.Equal(MigrationError.DuplicateComponent, result.Problems.Single().Code);
        }

        [Fact]
        public void MalformedEnvelopeFailsClosed()
        {
            var original = World(WorldJson(terrainComponents: "[{\"typeId\":\"game.paint.finish\",\"schemaVersion\":0,\"payload\":{}}]"));
            var result = ProjectMigration.Run(original, Registry(new PaintModule(2)));
            Assert.Equal(MigrationStatus.Failed, result.Status);
            Assert.Equal(MigrationError.InvalidEnvelope, result.Problems.Single().Code);
        }

        // ---- MOD-08: newer component version opens read-only ---------------------------------------------------

        [Fact]
        public void NewerComponentVersionMakesProjectReadOnlyWithoutChanges()
        {
            var original = World(WorldJson(terrainComponents: "[" + Env(PaintType, 3, "{\"tint\":1}") + "]"));
            var result = ProjectMigration.Run(original, Registry(new PaintModule(2)));
            Assert.Equal(MigrationStatus.ReadOnly, result.Status);
            Assert.Same(original, result.State);
            Assert.Equal(MigrationError.NewerVersion, result.Problems.Single().Code);
            Assert.Equal(PaintType, result.Problems.Single().TypeId);
        }

        // ---- MIG-T03 / MOD-T04: unknown component kept, entity locked ------------------------------------------

        [Fact]
        public void UnknownComponentIsPreservedAndItsEntityLocked()
        {
            string growth = Env("game.gardening.growth", 4, "{\"stage\":2,\"ticks\":\"123456789012345\"}");
            var original = World(WorldJson(terrainComponents: "[" + growth + "]"));
            var composition = Compose(new ConstructionGameModule()); // gardening module absent

            var result = ProjectMigration.Run(original, composition.Registry);
            Assert.Equal(MigrationStatus.UpToDate, result.Status);
            Assert.Equal(new[] { "game.gardening.growth" }, result.UnknownTypes);
            Assert.Equal(new[] { EntityId.Parse(Terr) }, result.LockedEntities);
            Assert.Equal(original.ToCanonicalJson(), result.State.ToCanonicalJson());
        }

        [Fact]
        public void LockedWallCannotBeRemoved()
        {
            var composition = Compose(new ConstructionGameModule());
            var c = composition.CreateCoordinator(World(WorldJson()), new MemoryStore());
            var wall = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-000000000300"), Actor, ConstructionModule.BuildWall,
                c.Current.Revision, c.Current.Revision, WallPayload());
            Assert.Equal(CommitStatus.Committed, c.Commit(wall, c.Preview(wall).Token).Status);

            // The saved wall carries a component of a module that is not installed (e.g. electrical wiring).
            var segment = c.Current.Scene.Entities.Single(e => e.Kind == EntityKinds.WallSegment);
            string wiring = Env("game.electric.wiring", 1, "{\"circuit\":\"a\"}");
            var locked = c.Current.WithSceneEntities(c.Current.Scene.Entities.Select(e =>
                e.Id == segment.Id ? e.Data.With("components", Parse("[" + wiring + "]")) : e.Data));
            Assert.Equal(new[] { segment.Id }, ProjectMigration.Run(locked, composition.Registry).LockedEntities);

            var c2 = composition.CreateCoordinator(locked, new MemoryStore());
            var remove = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-000000000301"), Actor, ConstructionModule.RemoveElement,
                c2.Current.Revision, c2.Current.Revision, Parse("{\"entityId\":\"" + segment.Id + "\",\"resolution\":\"reject_dependencies\"}"));
            var preview = c2.Preview(remove);
            Assert.Equal(ComponentRuleError.EntityLocked, preview.Errors.Single().Code);
            Assert.Equal(segment.Id, preview.Errors.Single().EntityIds.Single());
        }

        private static DataValue WallPayload() => Parse(
            "{\"levelId\":\"" + Lvl + "\",\"start\":{\"xMm\":\"0\",\"zMm\":\"0\"},\"end\":{\"xMm\":\"4000\",\"zMm\":\"0\"}," +
            "\"definitionRef\":{\"id\":\"game.base.wall.basic\",\"version\":1},\"thicknessMm\":\"200\",\"heightMm\":\"2700\"}");

        [Fact]
        public void UnknownComponentBlocksChangesToItsEntity()
        {
            string growth = Env("game.gardening.growth", 1, "{\"stage\":2}");
            var original = World(WorldJson(levelComponents: "[" + growth + "]"));
            var composition = Compose(new ConstructionGameModule(), new PaintModule(2));
            var c = composition.CreateCoordinator(original, new MemoryStore());
            var paint = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-000000000302"), Actor, PaintCommand,
                c.Current.Revision, c.Current.Revision, Parse("{\"entityId\":\"" + Lvl + "\",\"color\":4}"));
            var preview = c.Preview(paint);
            Assert.Equal(ComponentRuleError.EntityLocked, preview.Errors.Single().Code);
            Assert.Equal(EntityId.Parse(Lvl), preview.Errors.Single().EntityIds.Single());

            // A sibling without unknown components stays editable.
            var other = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-000000000303"), Actor, PaintCommand,
                c.Current.Revision, c.Current.Revision, Parse("{\"entityId\":\"" + Bld + "\",\"color\":4}"));
            Assert.True(c.Preview(other).IsOk);
        }

        [Fact]
        public void WritingAnOutdatedOrInvalidComponentIsRejected()
        {
            var original = World(WorldJson());
            // Planner still writes v1 while the registered codec is v2.
            var stale = new PaintModule(2, planners: new ICommandPlanner[] { new PaintPlanner(1) });
            var c = Compose(new ConstructionGameModule(), stale).CreateCoordinator(original, new MemoryStore());
            var cmd = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-000000000304"), Actor, PaintCommand,
                c.Current.Revision, c.Current.Revision, Parse("{\"entityId\":\"" + Bld + "\",\"color\":4}"));
            var e = c.Preview(cmd).Errors.Single();
            Assert.Equal(ComponentRuleError.ComponentInvalid, e.Code);
            Assert.Equal("not_current:" + PaintType, e.Detail);

            var bad = Compose(new ConstructionGameModule(), new PaintModule(2)).CreateCoordinator(original, new MemoryStore());
            var cmd2 = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-000000000305"), Actor, PaintCommand,
                bad.Current.Revision, bad.Current.Revision, Parse("{\"entityId\":\"" + Bld + "\",\"color\":64}"));
            Assert.Equal("INVALID_PALETTE_INDEX:" + PaintType, bad.Preview(cmd2).Errors.Single().Detail);
        }

        // ---- MIG-T07: history stays usable after migration ------------------------------------------------------

        [Fact]
        public void UndoAndRedoWorkAfterHistoryWasMigrated()
        {
            // Session 1 with paint v1: paint the building, commit.
            var v1 = Compose(new ConstructionGameModule(), new PaintModule(1));
            var c1 = v1.CreateCoordinator(World(WorldJson()), new MemoryStore());
            var paint = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-000000000306"), Actor, PaintCommand,
                c1.Current.Revision, c1.Current.Revision, Parse("{\"entityId\":\"" + Bld + "\",\"color\":6}"));
            Assert.Equal(CommitStatus.Committed, c1.Commit(paint, c1.Preview(paint).Token).Status);
            var saved = World(c1.Current.ToCanonicalJson());

            // Session 2 after an app update to paint v2: migrate, then undo and redo the old command.
            var v2 = Compose(new ConstructionGameModule(), new PaintModule(2));
            var migrated = ProjectMigration.Run(saved, v2.Registry);
            Assert.Equal(MigrationStatus.Migrated, migrated.Status);
            Assert.Equal(2, migrated.MigratedEnvelopes); // live entity + history "after"
            var c2 = v2.CreateCoordinator(migrated.State, new MemoryStore());

            string entry = c2.Current.Data.Get("undoHistory").Items.Last().Get("historyEntryId").String;
            var undo = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-000000000307"), Actor, CommandCoordinator.UndoType,
                c2.Current.Revision, c2.Current.Revision, Parse("{\"historyEntryId\":\"" + entry + "\"}"));
            var undone = c2.Commit(undo, c2.Preview(undo).Token);
            Assert.Equal(CommitStatus.Committed, undone.Status);
            Assert.Empty(Components(c2.Current, Bld).Items);

            string redoEntry = c2.Current.Data.Get("redoHistory").Items.Last().Get("historyEntryId").String;
            var redo = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-000000000308"), Actor, CommandCoordinator.RedoType,
                c2.Current.Revision, c2.Current.Revision, Parse("{\"historyEntryId\":\"" + redoEntry + "\"}"));
            Assert.Equal(CommitStatus.Committed, c2.Commit(redo, c2.Preview(redo).Token).Status);
            var env = ComponentEnvelope.FromData(Components(c2.Current, Bld).Items.Single());
            Assert.Equal(2, env.SchemaVersion);
            Assert.Equal(6, env.Payload.Get("paletteIndex").Integer);
        }

        // ---- composition root (MOD-11) -----------------------------------------------------------------------------

        [Fact]
        public void CompositionCollectsPlannersAndRulesInActivationOrder()
        {
            var comp = Compose(new PaintModule(2), new ConstructionGameModule());
            Assert.Equal(new[] { "game.construction", "game.paint" }, comp.Registry.ActivationOrder.Select(m => m.Manifest.ModuleId));
            Assert.Equal(new[]
            {
                ConstructionModule.BuildWall, ConstructionModule.RemoveElement, ConstructionModule.AddFoundation,
                ConstructionModule.UpdateFoundation, ConstructionModule.AddOpening, ConstructionModule.MoveOpening,
                ConstructionModule.UpdateOpening, ConstructionModule.AddSlab, ConstructionModule.UpdateSlab,
                ConstructionModule.AddRoof, ConstructionModule.UpdateRoof,
                ConstructionModule.SetWallProperties, ConstructionModule.MoveWallNode, ConstructionModule.SplitWall, PaintCommand,
            }, comp.Planners.Select(p => p.TypeId));
            Assert.IsType<ComponentCompatibilityRule>(comp.Rules[0]);
            Assert.IsType<WallTopologyRule>(comp.Rules[1]);

            var c = comp.CreateCoordinator(World(WorldJson()), new MemoryStore());
            var wall = CommandEnvelope.Create(EntityId.Parse("00000000-0000-4000-8000-000000000309"), Actor, ConstructionModule.BuildWall,
                c.Current.Revision, c.Current.Revision, Parse(
                    "{\"levelId\":\"" + Lvl + "\",\"start\":{\"xMm\":\"0\",\"zMm\":\"0\"},\"end\":{\"xMm\":\"4000\",\"zMm\":\"0\"}," +
                    "\"definitionRef\":{\"id\":\"game.base.wall.basic\",\"version\":1},\"thicknessMm\":\"200\",\"heightMm\":\"2700\"}"));
            Assert.Equal(CommitStatus.Committed, c.Commit(wall, c.Preview(wall).Token).Status);
        }

        [Fact]
        public void PlannerForUndeclaredCommandIsRejected()
        {
            var sneaky = new PaintModule(2, commandTypes: new string[0]);
            Assert.Null(ModuleComposition.Build(new IGameModule[] { sneaky }, CoreApi, out var d));
            Assert.Contains(d, x => x.Code == CompositionError.PlannerNotDeclared && x.Subject == PaintCommand);
        }

        [Fact]
        public void PlannerClaimingAnotherOwnerIsRejected()
        {
            var liar = new PaintModule(2, planners: new ICommandPlanner[] { new PaintPlanner(2, owner: "game.construction") });
            Assert.Null(ModuleComposition.Build(new IGameModule[] { liar, new ConstructionGameModule() }, CoreApi, out var d));
            Assert.Contains(d, x => x.Code == CompositionError.PlannerNotDeclared);
        }

        [Fact]
        public void DeclaredCommandWithoutPlannerIsRejected()
        {
            var empty = new PaintModule(2, planners: new ICommandPlanner[0]);
            Assert.Null(ModuleComposition.Build(new IGameModule[] { empty }, CoreApi, out var d));
            Assert.Equal(CompositionError.PlannerMissing + ":" + PaintCommand, d.Single().ToString());
        }

        [Fact]
        public void ReservedCommandTypeAndRegistryErrorsFailClosed()
        {
            var reserved = new PaintModule(2, planners: new ICommandPlanner[] { new ReservedPlanner() },
                commandTypes: new[] { PaintCommand });
            Assert.Null(ModuleComposition.Build(new IGameModule[] { reserved }, CoreApi, out var d));
            Assert.Contains(d, x => x.Code == CompositionError.ReservedCommandType);

            Assert.Null(ModuleComposition.Build(new IGameModule[] { new PaintModule(2), new PaintModule(2) }, CoreApi, out var d2));
            Assert.Contains(d2, x => x.Code == RegistryError.DuplicateModule);
        }

        private sealed class ReservedPlanner : ICommandPlanner
        {
            public string TypeId => CommandCoordinator.UndoType;
            public string OwnerModuleId => "game.paint";
            public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context) => PlanResult.Fail("X");
        }

        // ---- repository: backup, then commit (SAVE-06) --------------------------------------------------------------

        private sealed class MemFiles : IDurableFiles
        {
            public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();
            public string FailWritesTo;

            public byte[] Read(string name) => Files.TryGetValue(name, out var b) ? (byte[])b.Clone() : null;

            public void Write(string name, byte[] bytes)
            {
                if (FailWritesTo != null && name.StartsWith(FailWritesTo, StringComparison.Ordinal)) throw new IOException("ENOSPC");
                Files[name] = (byte[])bytes.Clone();
            }

            public void Flush(string name) { }
        }

        private static (ProjectRepository repo, MemFiles fs, ProjectState original) SavedOldProject()
        {
            var fs = new MemFiles();
            var original = World(WorldJson(terrainComponents: "[" + Env(PaintType, 1, OldPaint) + "]").Replace("\"revision\":\"7\"", "\"revision\":\"0\""));
            var repo = new ProjectRepository(fs, original.WorldId, () => "2026-12-06T00:00:00Z", "0.1.0");
            Assert.Equal(ProjectOpenStatus.Empty, repo.Open().Status);
            Assert.Equal(StoreOutcome.Durable, repo.CreateNew(original));
            return (repo, fs, original);
        }

        [Fact]
        public void RepositoryKeepsBackupThenCommitsMigratedCopy()
        {
            var (repo, _, original) = SavedOldProject();
            var opened = repo.Open();
            Assert.Equal(ProjectOpenStatus.Ready, opened.Status);
            var migration = ProjectMigration.Run(opened.State, Registry(new PaintModule(2)));
            Assert.Equal(MigrationStatus.Migrated, migration.Status);

            Assert.Equal(StoreOutcome.Durable, repo.CommitMigration(opened.State, migration.State));
            Assert.Equal(original.ToCanonicalJson(), Encoding.UTF8.GetString(repo.ReadMigrationBackup(0)));

            var reopened = repo.Reopen();
            Assert.Equal(ProjectOpenStatus.Ready, reopened.Status);
            Assert.Equal(0UL, reopened.State.Revision);
            Assert.Equal(migration.State.ToCanonicalJson(), reopened.State.ToCanonicalJson());
        }

        [Fact]
        public void BackupWriteFailureLeavesOriginalCommitted()
        {
            var (repo, fs, original) = SavedOldProject();
            var opened = repo.Open();
            var migration = ProjectMigration.Run(opened.State, Registry(new PaintModule(2)));
            fs.FailWritesTo = "premigration-";
            Assert.Equal(StoreOutcome.DefiniteFailure, repo.CommitMigration(opened.State, migration.State));
            fs.FailWritesTo = null;
            var reopened = repo.Reopen();
            Assert.Equal(ProjectOpenStatus.Ready, reopened.Status);
            Assert.Equal(original.ToCanonicalJson(), reopened.State.ToCanonicalJson());
        }

        [Fact]
        public void MigrationCommitRequiresTheOpenHeadAndSameRevision()
        {
            var (repo, _, _) = SavedOldProject();
            var opened = repo.Open();
            var migration = ProjectMigration.Run(opened.State, Registry(new PaintModule(2)));
            // Not the open head (another world snapshot).
            var other = World(WorldJson(terrainComponents: "[" + Env(PaintType, 1, OldPaint) + "]"));
            Assert.Equal(StoreOutcome.DefiniteFailure, repo.CommitMigration(other, ProjectMigration.Run(other, Registry(new PaintModule(2))).State));
            // A copy with a different revision is not a migration.
            var bumped = ProjectStateCodec.Decode(migration.State.Data.With("revision", DataValue.Of("1"))).Value;
            Assert.Equal(StoreOutcome.DefiniteFailure, repo.CommitMigration(opened.State, bumped));
            Assert.Null(repo.ReadMigrationBackup(0));
            Assert.Equal(StoreOutcome.Durable, repo.CommitMigration(opened.State, migration.State));
            // The head moved: the same migration cannot be committed twice.
            Assert.Equal(StoreOutcome.DefiniteFailure, repo.CommitMigration(opened.State, migration.State));
        }

        private static DataValue Parse(string json)
        {
            Assert.True(CanonicalJson.TryParse(json, out var v, out var e), e);
            return v;
        }
    }
}
