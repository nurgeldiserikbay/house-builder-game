using System.Collections.Generic;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Modules.Construction.Domain
{
    /// <summary>
    /// game.construction.set_wall_properties v1: new thickness, height or definition of one wall segment (at least one).
    /// The wall keeps its ID, nodes and openings. Openings must still fit (OpeningRule) and roofs or ceilings carried
    /// by the wall must still rest on it (RoofSupportRule); otherwise the whole command is rejected.
    /// </summary>
    public sealed class SetWallPropertiesPlanner : ICommandPlanner
    {
        private static readonly string[] Fields = { "thicknessMm", "heightMm", "definitionRef" };

        public string TypeId => ConstructionModule.SetWallProperties;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            int present = 0;
            foreach (var f in Fields) if (p.Get(f) != null) present++;
            if (command.PayloadVersion != 1 || p.Get("wallId")?.Kind != DataKind.String || !EntityId.TryParse(p.Get("wallId").String, out var id) ||
                present == 0 || p.Members.Count != present + 1 ||
                (p.Get("thicknessMm") != null && !Structure.Positive(p.Get("thicknessMm"))) ||
                (p.Get("heightMm") != null && !Structure.Positive(p.Get("heightMm"))) ||
                (p.Get("definitionRef") != null && p.Get("definitionRef").Kind != DataKind.Object))
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            var scene = ConstructionModule.SceneOf(snapshot, id, out var wall);
            if (scene == null || wall.Kind != EntityKinds.WallSegment) return PlanResult.Fail(CommandError.ValidationFailed, "wall_not_found", id);
            var after = wall.Data;
            foreach (var f in Fields)
                if (p.Get(f) != null) after = after.With(f, p.Get(f));
            return PlanResult.Ok(new[] { ConstructionModule.Change(scene, id, wall.Data, after) });
        }
    }

    /// <summary>
    /// game.construction.move_wall_node v1: moves one wall node; every wall that uses it follows, IDs stay. Openings
    /// keep their offset from their wall's start node and must still fit; walls must stay on foundations; roofs must
    /// stay on walls. The moved walls may not cross or touch other walls anywhere but at shared nodes, and the node may
    /// not land on another node: the stored graph has to stay normalized (WallTopologyRule, WALL_CROSSING). To join
    /// walls the player builds a wall or uses split_wall. Moving to the same place is a no-op.
    /// </summary>
    public sealed class MoveWallNodePlanner : ICommandPlanner
    {
        public string TypeId => ConstructionModule.MoveWallNode;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            if (command.PayloadVersion != 1 || p.Get("nodeId")?.Kind != DataKind.String || !EntityId.TryParse(p.Get("nodeId").String, out var id) ||
                !Remodel.TryPoint(p.Get("position"), out var at) || p.Members.Count != 2)
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            var scene = ConstructionModule.SceneOf(snapshot, id, out var node);
            if (scene == null || node.Kind != EntityKinds.WallNode) return PlanResult.Fail(CommandError.ValidationFailed, "node_not_found", id);
            if (node.XMm == at.X && node.ZMm == at.Z) return PlanResult.Ok(new RecordChange[0]);
            var after = node.Data.With("xMm", DataValue.Of(DecimalText.Format(at.X))).With("zMm", DataValue.Of(DecimalText.Format(at.Z)));
            return PlanResult.Ok(new[] { ConstructionModule.Change(scene, id, node.Data, after) });
        }
    }

    /// <summary>
    /// game.construction.split_wall v1: puts a node exactly on a wall's axis, strictly between its ends, and cuts the
    /// wall there. Same rules as a junction made by build_wall (<see cref="WallSplitPlan"/>): the wall keeps its ID on
    /// the start part, the end part is "split/{wallId}/1", the node is "node/split"; openings move to their part, a cut
    /// inside an opening is OPENING_CONFLICT; parts shorter than the profile minimum fail in the topology rule.
    /// </summary>
    public sealed class SplitWallPlanner : ICommandPlanner
    {
        public string TypeId => ConstructionModule.SplitWall;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            if (command.PayloadVersion != 1 || p.Get("wallId")?.Kind != DataKind.String || !EntityId.TryParse(p.Get("wallId").String, out var id) ||
                !Remodel.TryPoint(p.Get("position"), out var at) || p.Members.Count != 2)
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            var scene = ConstructionModule.SceneOf(snapshot, id, out var wall);
            if (scene == null || wall.Kind != EntityKinds.WallSegment) return PlanResult.Fail(CommandError.ValidationFailed, "wall_not_found", id);
            var index = new WorldIndex(scene);
            if (!index.TryGet(wall.Reference(ReferenceRoles.StartNode), out var a) || !index.TryGet(wall.Reference(ReferenceRoles.EndNode), out var b))
                return PlanResult.Fail(GeometryError.InvalidSegmentReference, null, id);
            Point2 s = new Point2(a.XMm, a.ZMm), e = new Point2(b.XMm, b.ZMm);
            if (!ExactMath.OnSegment(s, e, at) || at == s || at == e)
                return PlanResult.Fail(CommandError.ValidationFailed, "position_not_inside_wall", id);

            var changes = new List<RecordChange>();
            var nodeId = context.NewId("node/split");
            changes.Add(ConstructionModule.Change(scene, nodeId, null, WallSplitPlan.NodeData(nodeId, wall.OwnerId, at)));
            EntityId Node(Point2 q) => q == s ? a.Id : q == e ? b.Id : nodeId;
            var host = new WallSplitPlan.Stored { Wall = wall, Start = s, End = e };
            var failure = WallSplitPlan.SplitStored(scene, index, host, new List<(Point2, Point2)> { (s, at), (at, e) }, Node, context, changes);
            return failure != null ? PlanResult.Fail(failure) : PlanResult.Ok(changes);
        }
    }

    internal static class Remodel
    {
        internal static bool TryPoint(DataValue v, out Point2 p)
        {
            p = default;
            if (v == null || v.Kind != DataKind.Object || v.Members.Count != 2) return false;
            if (!DecimalText.TryParseInt64(v.Get("xMm")?.String, out var x) || !DecimalText.TryParseInt64(v.Get("zMm")?.String, out var z)) return false;
            p = new Point2(x, z);
            return true;
        }
    }
}
