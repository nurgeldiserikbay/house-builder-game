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
        public const string AddOpening = "game.construction.add_opening";
        public const string MoveOpening = "game.construction.move_opening";
        public const string UpdateOpening = "game.construction.update_opening";
        public const string AddSlab = "game.construction.add_slab";
        public const string UpdateSlab = "game.construction.update_slab";
        public const string AddRoof = "game.construction.add_roof";
        public const string UpdateRoof = "game.construction.update_roof";
        public const string SetWallProperties = "game.construction.set_wall_properties";
        public const string MoveWallNode = "game.construction.move_wall_node";
        public const string SplitWall = "game.construction.split_wall";

        public static IReadOnlyList<ICommandPlanner> Planners() => new ICommandPlanner[]
            { new BuildWallPlanner(), new RemoveElementPlanner(), new AddFoundationPlanner(), new UpdateFoundationPlanner(),
              new AddOpeningPlanner(), new ChangeOpeningPlanner(move: true), new ChangeOpeningPlanner(move: false),
              new AddSlabPlanner(), new UpdateSlabPlanner(), new AddRoofPlanner(), new UpdateRoofPlanner(),
              new SetWallPropertiesPlanner(), new MoveWallNodePlanner(), new SplitWallPlanner() };
        public static IReadOnlyList<IProjectRule> Rules() => new IProjectRule[]
            { new WallTopologyRule(), new FoundationPlacementRule(), new WallSupportRule(), new OpeningRule(), new RoofSupportRule() };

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
                ConstructionModule.AddOpening, ConstructionModule.MoveOpening, ConstructionModule.UpdateOpening,
                ConstructionModule.AddSlab, ConstructionModule.UpdateSlab, ConstructionModule.AddRoof, ConstructionModule.UpdateRoof,
                ConstructionModule.SetWallProperties, ConstructionModule.MoveWallNode, ConstructionModule.SplitWall,
            });

        public IReadOnlyList<IComponentCodec> Codecs { get; } = new IComponentCodec[0];
        public IReadOnlyList<ICommandPlanner> Planners { get; } = ConstructionModule.Planners();
        public IReadOnlyList<IProjectRule> Rules { get; } = ConstructionModule.Rules();
    }

    /// <summary>
    /// game.construction.build_wall v1: adds one wall on a level. T and X junctions are stored, not only derived: the
    /// level graph is normalized with the new wall (GEO-02) and every wall it touches is split at the junction, see
    /// <see cref="WallSplitPlan"/>. An exact duplicate of an existing segment is a no-op.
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

            return WallSplitPlan.Plan(scene, levelId, start, end, p, context);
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
    /// game.construction.remove_element v1 for wall segments, foundations, openings, slabs and roofs with resolution "reject_dependencies": removes the segment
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
            if (target.Kind != EntityKinds.WallSegment && target.Kind != EntityKinds.Foundation &&
                target.Kind != EntityKinds.Opening && target.Kind != EntityKinds.Slab && target.Kind != EntityKinds.Roof) return PlanResult.Fail(CommandError.ValidationFailed, "kind_not_supported_yet:" + target.Kind, id);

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
            // Foundations, openings and slabs own no nodes. Walls left on a removed foundation are caught by the support rule.
            if (target.Kind != EntityKinds.WallSegment) return PlanResult.Ok(changes);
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
                var index = new WorldIndex(scene);
                var topo = LevelTopology.Build(index, levelId, GeometryProfile.Default);
                if (!topo.IsOk) { result.Add(new Diagnostic(topo.Error, new[] { levelId })); continue; }
                var stored = Unsplit(index, levelId, topo.Value);
                if (stored != null) result.Add(stored);
            }
            return result;
        }

        /// <summary>
        /// The stored graph must already be the normalized one (IMP-15 keeps junctions as real nodes): every segment
        /// is exactly one edge, and no two used nodes share a point. A change that makes walls cross or touch away
        /// from their nodes (move_wall_node) is WALL_CROSSING, listing the walls involved.
        /// </summary>
        private static Diagnostic Unsplit(WorldIndex index, EntityId levelId, LevelRooms topo)
        {
            var edges = new Dictionary<int, int>();
            foreach (var e in topo.Graph.Edges) edges[e.Source] = edges.TryGetValue(e.Source, out var n) ? n + 1 : 1;
            var bad = new SortedSet<EntityId>();
            for (int i = 0; i < topo.SourceSegments.Count; i++)
                if (!edges.TryGetValue(i, out var n) || n != 1) bad.Add(topo.SourceSegments[i]);
            var nodes = new Dictionary<Point2, EntityId>();
            foreach (var seg in index.ChildrenOf(levelId, EntityKinds.WallSegment))
                foreach (var nodeId in new[] { seg.Reference(ReferenceRoles.StartNode), seg.Reference(ReferenceRoles.EndNode) })
                {
                    if (!index.TryGet(nodeId, out var node)) continue;
                    var at = new Point2(node.XMm, node.ZMm);
                    if (nodes.TryGetValue(at, out var other) && other != nodeId) { bad.Add(other); bad.Add(nodeId); }
                    else nodes[at] = nodeId;
                }
            return bad.Count == 0 ? null : new Diagnostic(StructureError.WallCrossing, new List<EntityId>(bad), "walls_must_meet_at_nodes");
        }
    }
}
