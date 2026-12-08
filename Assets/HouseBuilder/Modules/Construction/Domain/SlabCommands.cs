using System.Collections.Generic;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Modules.Construction.Domain
{
    internal static class SlabShape
    {
        internal static readonly HashSet<string> Roles = new HashSet<string> { "floor", "overhead", "interlevel" };

        internal static bool TryHoles(DataValue list, out List<IReadOnlyList<Point2>> holes)
        {
            holes = new List<IReadOnlyList<Point2>>();
            if (list == null || list.Kind != DataKind.Array || list.Items.Count > 128) return false;
            foreach (var h in list.Items)
            {
                if (!Structure.TryPoints(h, out var ring)) return false;
                holes.Add(ring);
            }
            return true;
        }

        /// <summary>GEO-06 / GEO-T10 / GEO-T16 / GEO-T17: simple outer ring, holes simple, strictly inside and disjoint. Null when valid.</summary>
        internal static string Check(DataValue polygon, DataValue holes)
        {
            if (!Structure.TryPoints(polygon, out var outer) || !TryHoles(holes, out var rings)) return CommandError.ValidationFailed;
            var r = PolygonRules.NetAreaWithHoles(outer, rings);
            return r.IsOk ? null : r.Error;
        }
    }

    /// <summary>
    /// game.construction.add_slab v1: a floor, overhead (ceiling) or interlevel slab on a level, an outer ring with holes.
    /// The floor is an explicit command result (GEO-06), never a side effect of rendering. Support of overhead and
    /// interlevel slabs on walls is STR-07 and comes with IMP-17.
    /// </summary>
    public sealed class AddSlabPlanner : ICommandPlanner
    {
        public string TypeId => ConstructionModule.AddSlab;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            if (command.PayloadVersion != 1 || p.Get("levelId")?.Kind != DataKind.String || !EntityId.TryParse(p.Get("levelId").String, out var levelId) ||
                !Structure.Positive(p.Get("thicknessMm")) || !Structure.TryLong(p.Get("elevationMm"), out _) ||
                p.Get("definitionRef")?.Kind != DataKind.Object || p.Get("role")?.Kind != DataKind.String || !SlabShape.Roles.Contains(p.Get("role").String))
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            var shape = SlabShape.Check(p.Get("polygon"), p.Get("holes"));
            if (shape != null) return PlanResult.Fail(shape, "slab_shape");
            var scene = ConstructionModule.SceneOf(snapshot, levelId, out var level);
            if (scene == null || level.Kind != EntityKinds.Level) return PlanResult.Fail(CommandError.ValidationFailed, "level_not_found", levelId);

            var id = context.NewId("slab");
            var data = DataValue.Object(new[]
            {
                ConstructionModule.M("entityId", DataValue.Of(id.ToString())),
                ConstructionModule.M("kind", DataValue.Of(EntityKinds.Slab)),
                ConstructionModule.M("ownerId", DataValue.Of(levelId.ToString())),
                ConstructionModule.M("polygon", p.Get("polygon")),
                ConstructionModule.M("holes", p.Get("holes")),
                ConstructionModule.M("thicknessMm", p.Get("thicknessMm")),
                ConstructionModule.M("elevationMm", p.Get("elevationMm")),
                ConstructionModule.M("role", p.Get("role")),
                ConstructionModule.M("definitionRef", p.Get("definitionRef")),
                ConstructionModule.M("components", DataValue.Array(new DataValue[0])),
            });
            return PlanResult.Ok(new[] { ConstructionModule.Change(scene, id, null, data) });
        }
    }

    /// <summary>game.construction.update_slab v1: new contour, holes, thickness or definition; the shape is re-validated as a whole.</summary>
    public sealed class UpdateSlabPlanner : ICommandPlanner
    {
        private static readonly string[] Fields = { "polygon", "holes", "thicknessMm", "definitionRef" };

        public string TypeId => ConstructionModule.UpdateSlab;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            int present = 0;
            foreach (var f in Fields) if (p.Get(f) != null) present++;
            if (command.PayloadVersion != 1 || p.Get("slabId")?.Kind != DataKind.String || !EntityId.TryParse(p.Get("slabId").String, out var id) ||
                present == 0 || (p.Get("thicknessMm") != null && !Structure.Positive(p.Get("thicknessMm"))) ||
                (p.Get("definitionRef") != null && p.Get("definitionRef").Kind != DataKind.Object))
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            var scene = ConstructionModule.SceneOf(snapshot, id, out var slab);
            if (scene == null || slab.Kind != EntityKinds.Slab) return PlanResult.Fail(CommandError.ValidationFailed, "slab_not_found", id);

            var after = slab.Data;
            foreach (var f in Fields)
                if (p.Get(f) != null) after = after.With(f, p.Get(f));
            var shape = SlabShape.Check(after.Get("polygon"), after.Get("holes"));
            if (shape != null) return PlanResult.Fail(shape, "slab_shape");
            return PlanResult.Ok(new[] { ConstructionModule.Change(scene, id, slab.Data, after) });
        }
    }
}
