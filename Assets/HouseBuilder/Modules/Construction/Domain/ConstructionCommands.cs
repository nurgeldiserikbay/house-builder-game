using System.Collections.Generic;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Modules.Construction.Domain
{
    public static class ConstructionModule
    {
        public const string ModuleId = "game.construction";
        public const string BuildWall = "game.construction.build_wall";
        public const string RemoveElement = "game.construction.remove_element";
        public const string AddFoundation = "game.construction.add_foundation";
        public const string UpdateFoundation = "game.construction.update_foundation";

        public static IReadOnlyList<ICommandPlanner> Planners() => new ICommandPlanner[]
            { new BuildWallPlanner(), new RemoveElementPlanner(), new AddFoundationPlanner(), new UpdateFoundationPlanner() };
        public static IReadOnlyList<IProjectRule> Rules() => new IProjectRule[]
            { new WallTopologyRule(), new FoundationPlacementRule(), new WallSupportRule() };

        internal static KeyValuePair<string, DataValue> M(string k, DataValue v) => new KeyValuePair<string, DataValue>(k, v);

        /// <summary>Scene that holds an entity (the personal scene or an order scene); null if none.</summary>
        internal static Scene SceneOf(ProjectState state, EntityId id, out WorldEntity entity)
        {
            foreach (var scene in state.AllScenes())
                foreach (var e in scene.Entities)
                    if (e.Id == id) { entity = e; return scene; }
            entity = null;
            return null;
        }

        internal static RecordChange Change(Scene scene, EntityId id, DataValue before, DataValue after) =>
            new RecordChange(scene.ScopeId, ModuleId, ChangeSet.EntitiesCollection, id, before, after);
    }

    /// <summary>
    /// Module descriptor for the composition root (IMP-10): manifest + planners + rules. Construction owns no component
    /// types yet; walls and nodes are core world entities.
    /// </summary>
    public sealed class ConstructionGameModule : ICommandModule
    {
        public const string Version = "1.0.0";

        public ModuleManifest Manifest { get; } = new ModuleManifest(ConstructionModule.ModuleId, Version, "^1.0.0",
            commandTypes: new[]
            {
                ConstructionModule.BuildWall, ConstructionModule.RemoveElement,
                ConstructionModule.AddFoundation, ConstructionModule.UpdateFoundation,
            });

        public IReadOnlyList<IComponentCodec> Codecs { get; } = new IComponentCodec[0];
        public IReadOnlyList<ICommandPlanner> Planners { get; } = ConstructionModule.Planners();
        public IReadOnlyList<IProjectRule> Rules { get; } = ConstructionModule.Rules();
    }

    /// <summary>
    /// game.construction.build_wall v1: adds one wall segment on a level, reusing a wall node that already sits at an
    /// endpoint and creating the others. New IDs come from the command ID ("node/start", "node/end", "segment").
    /// An exact duplicate of an existing segment is a no-op (GEO-02). Crossings are left to the topology rule; splitting
    /// stored segments at T/X junctions is IMP-14/15.
    /// </summary>
    public sealed class BuildWallPlanner : ICommandPlanner
    {
        public string TypeId => ConstructionModule.BuildWall;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            if (command.PayloadVersion != 1 || !Point(p.Get("start"), out var start) || !Point(p.Get("end"), out var end) ||
                !Positive(p.Get("thicknessMm")) || !Positive(p.Get("heightMm")) || p.Get("definitionRef")?.Kind != DataKind.Object ||
                p.Get("levelId")?.Kind != DataKind.String || !EntityId.TryParse(p.Get("levelId").String, out var levelId))
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            if (start == end) return PlanResult.Fail(GeometryError.ZeroLengthSegment);

            var scene = ConstructionModule.SceneOf(snapshot, levelId, out var level);
            if (scene == null || level.Kind != EntityKinds.Level) return PlanResult.Fail(CommandError.ValidationFailed, "level_not_found", levelId);

            var index = new WorldIndex(scene);
            var changes = new List<RecordChange>();
            var a = NodeAt(index, scene, levelId, start, context.NewId("node/start"), changes);
            var b = NodeAt(index, scene, levelId, end, context.NewId("node/end"), changes);

            foreach (var seg in index.ChildrenOf(levelId, EntityKinds.WallSegment))
            {
                var s = seg.Reference(ReferenceRoles.StartNode);
                var e = seg.Reference(ReferenceRoles.EndNode);
                if ((s == a && e == b) || (s == b && e == a)) return PlanResult.Ok(new RecordChange[0]);
            }

            var segmentId = context.NewId("segment");
            var segment = DataValue.Object(new[]
            {
                ConstructionModule.M("entityId", DataValue.Of(segmentId.ToString())),
                ConstructionModule.M("kind", DataValue.Of(EntityKinds.WallSegment)),
                ConstructionModule.M("ownerId", DataValue.Of(levelId.ToString())),
                ConstructionModule.M("startNodeId", DataValue.Of(a.ToString())),
                ConstructionModule.M("endNodeId", DataValue.Of(b.ToString())),
                ConstructionModule.M("thicknessMm", p.Get("thicknessMm")),
                ConstructionModule.M("heightMm", p.Get("heightMm")),
                ConstructionModule.M("definitionRef", p.Get("definitionRef")),
                ConstructionModule.M("components", DataValue.Array(new DataValue[0])),
            });
            changes.Add(ConstructionModule.Change(scene, segmentId, null, segment));
            return PlanResult.Ok(changes);
        }

        private static EntityId NodeAt(WorldIndex index, Scene scene, EntityId levelId, Point2 p, EntityId newId, List<RecordChange> changes)
        {
            foreach (var n in index.ChildrenOf(levelId, EntityKinds.WallNode))
                if (n.XMm == p.X && n.ZMm == p.Z) return n.Id;
            var node = DataValue.Object(new[]
            {
                ConstructionModule.M("entityId", DataValue.Of(newId.ToString())),
                ConstructionModule.M("kind", DataValue.Of(EntityKinds.WallNode)),
                ConstructionModule.M("ownerId", DataValue.Of(levelId.ToString())),
                ConstructionModule.M("xMm", DataValue.Of(DecimalText.Format(p.X))),
                ConstructionModule.M("zMm", DataValue.Of(DecimalText.Format(p.Z))),
                ConstructionModule.M("components", DataValue.Array(new DataValue[0])),
            });
            changes.Add(ConstructionModule.Change(scene, newId, null, node));
            return newId;
        }

        private static bool Point(DataValue v, out Point2 p)
        {
            p = default;
            if (v == null || v.Kind != DataKind.Object) return false;
            if (!DecimalText.TryParseInt64(v.Get("xMm")?.String, out var x) || !DecimalText.TryParseInt64(v.Get("zMm")?.String, out var z)) return false;
            p = new Point2(x, z);
            return true;
        }

        private static bool Positive(DataValue v) => v != null && v.Kind == DataKind.String && DecimalText.TryParseInt64(v.String, out var n) && n > 0;
    }

    /// <summary>
    /// game.construction.remove_element v1 for wall segments and foundations with resolution "reject_dependencies": removes the segment
    /// and every endpoint node no other segment uses. Openings, finishes or objects that depend on the wall block the
    /// removal with DEPENDENCY_UNRESOLVED listing them. "return_objects_to_inventory" needs inventory (IMP-22/23).
    /// </summary>
    public sealed class RemoveElementPlanner : ICommandPlanner
    {
        public string TypeId => ConstructionModule.RemoveElement;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            if (command.PayloadVersion != 1 || p.Get("entityId")?.Kind != DataKind.String ||
                !EntityId.TryParse(p.Get("entityId").String, out var id) || p.Get("resolution")?.Kind != DataKind.String)
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            string resolution = p.Get("resolution").String;
            if (resolution == "return_objects_to_inventory") return PlanResult.Fail(CommandError.ValidationFailed, "resolution_not_supported_yet");
            if (resolution != "reject_dependencies") return PlanResult.Fail(CommandError.ValidationFailed, "payload");

            var scene = ConstructionModule.SceneOf(snapshot, id, out var target);
            if (scene == null) return PlanResult.Fail(CommandError.ValidationFailed, "entity_not_found", id);
            if (target.Kind != EntityKinds.WallSegment && target.Kind != EntityKinds.Foundation) return PlanResult.Fail(CommandError.ValidationFailed, "kind_not_supported_yet:" + target.Kind, id);

            var dependents = new List<EntityId>();
            foreach (var e in scene.Entities)
            {
                if (e.Id == id) continue;
                if (e.OwnerId == id) { dependents.Add(e.Id); continue; }
                foreach (var r in e.References)
                    if (r.Target == id) { dependents.Add(e.Id); break; }
            }
            if (dependents.Count > 0)
            {
                dependents.Sort();
                return PlanResult.Fail(new Diagnostic(CommandError.DependencyUnresolved, dependents, "wall_has_dependents"));
            }

            var changes = new List<RecordChange> { ConstructionModule.Change(scene, id, target.Data, null) };
            // A foundation owns nothing; walls standing on it are caught by the support rule (MISSING_SUPPORT).
            if (target.Kind == EntityKinds.Foundation) return PlanResult.Ok(changes);
            var index = new WorldIndex(scene);
            foreach (var nodeId in new[] { target.Reference(ReferenceRoles.StartNode), target.Reference(ReferenceRoles.EndNode) })
            {
                bool used = false;
                foreach (var seg in index.ChildrenOf(target.OwnerId, EntityKinds.WallSegment))
                    if (seg.Id != id && (seg.Reference(ReferenceRoles.StartNode) == nodeId || seg.Reference(ReferenceRoles.EndNode) == nodeId)) used = true;
                bool referencedElsewhere = false;
                foreach (var e in scene.Entities)
                    if (e.Kind != EntityKinds.WallSegment && (e.OwnerId == nodeId || HasRef(e, nodeId))) referencedElsewhere = true;
                if (!used && !referencedElsewhere && index.TryGet(nodeId, out var node))
                    changes.Add(ConstructionModule.Change(scene, nodeId, node.Data, null));
            }
            return PlanResult.Ok(changes);
        }

        private static bool HasRef(WorldEntity e, EntityId target)
        {
            foreach (var r in e.References) if (r.Target == target) return true;
            return false;
        }
    }

    /// <summary>
    /// GEO-02 on commit: every level whose walls changed must still normalise exactly (no fractional crossing,
    /// collinear overlap, short or out-of-range segment). Rooms are derived later, never stored.
    /// </summary>
    public sealed class WallTopologyRule : IProjectRule
    {
        public IReadOnlyList<Diagnostic> Validate(ProjectState proposed, ChangeSet changes)
        {
            var levels = new HashSet<EntityId>();
            foreach (var c in changes.Changes)
            {
                foreach (var side in new[] { c.Before, c.After })
                {
                    var kind = side?.Get("kind")?.String;
                    if ((kind == EntityKinds.WallSegment || kind == EntityKinds.WallNode) &&
                        EntityId.TryParse(side.Get("ownerId")?.String, out var owner)) levels.Add(owner);
                }
            }
            var result = new List<Diagnostic>();
            var sorted = new List<EntityId>(levels);
            sorted.Sort();
            foreach (var levelId in sorted)
            {
                var scene = ConstructionModule.SceneOf(proposed, levelId, out _);
                if (scene == null) continue; // the level itself was removed; invariants report orphans
                var topo = LevelTopology.Build(new WorldIndex(scene), levelId, GeometryProfile.Default);
                if (!topo.IsOk) result.Add(new Diagnostic(topo.Error, new[] { levelId }));
            }
            return result;
        }
    }
}
