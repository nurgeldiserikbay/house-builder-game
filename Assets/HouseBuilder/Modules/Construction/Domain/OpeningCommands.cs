using System.Collections.Generic;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Modules.Construction.Domain
{
    /// <summary>
    /// game.construction.add_opening v1: a door or window cut into one wall segment. Offset is measured from the wall's
    /// start node along its axis; sill from the wall base. Fit and overlap are checked by <see cref="OpeningRule"/>.
    /// </summary>
    public sealed class AddOpeningPlanner : ICommandPlanner
    {
        public string TypeId => ConstructionModule.AddOpening;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            if (command.PayloadVersion != 1 || p.Get("wallId")?.Kind != DataKind.String || !EntityId.TryParse(p.Get("wallId").String, out var wallId) ||
                !OpeningFields.Valid(p, requireAll: true))
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            var scene = ConstructionModule.SceneOf(snapshot, wallId, out var wall);
            if (scene == null || wall.Kind != EntityKinds.WallSegment) return PlanResult.Fail(CommandError.ValidationFailed, "wall_not_found", wallId);

            var id = context.NewId("opening");
            var data = DataValue.Object(new[]
            {
                ConstructionModule.M("entityId", DataValue.Of(id.ToString())),
                ConstructionModule.M("kind", DataValue.Of(EntityKinds.Opening)),
                ConstructionModule.M("ownerId", DataValue.Of(wallId.ToString())),
                ConstructionModule.M("offsetMm", p.Get("offsetMm")),
                ConstructionModule.M("widthMm", p.Get("widthMm")),
                ConstructionModule.M("sillMm", p.Get("sillMm")),
                ConstructionModule.M("heightMm", p.Get("heightMm")),
                ConstructionModule.M("definitionRef", p.Get("definitionRef")),
                ConstructionModule.M("components", DataValue.Array(new DataValue[0])),
            });
            return PlanResult.Ok(new[] { ConstructionModule.Change(scene, id, null, data) });
        }
    }

    /// <summary>
    /// game.construction.move_opening v1 (new offset on the same wall) and update_opening v1 (width, height, sill or
    /// definition). Both only rewrite the opening; <see cref="OpeningRule"/> re-checks the whole wall.
    /// </summary>
    public sealed class ChangeOpeningPlanner : ICommandPlanner
    {
        private static readonly string[] MoveFields = { "offsetMm" };
        private static readonly string[] UpdateFields = { "widthMm", "heightMm", "sillMm", "definitionRef" };
        private readonly bool _move;

        public ChangeOpeningPlanner(bool move) => _move = move;

        public string TypeId => _move ? ConstructionModule.MoveOpening : ConstructionModule.UpdateOpening;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            var fields = _move ? MoveFields : UpdateFields;
            int present = 0;
            foreach (var f in fields) if (p.Get(f) != null) present++;
            if (command.PayloadVersion != 1 || p.Get("openingId")?.Kind != DataKind.String || !EntityId.TryParse(p.Get("openingId").String, out var id) ||
                present == 0 || (_move && present != 1) || !OpeningFields.Valid(p, requireAll: false))
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            var scene = ConstructionModule.SceneOf(snapshot, id, out var opening);
            if (scene == null || opening.Kind != EntityKinds.Opening) return PlanResult.Fail(CommandError.ValidationFailed, "opening_not_found", id);

            var after = opening.Data;
            foreach (var f in fields)
                if (p.Get(f) != null) after = after.With(f, p.Get(f));
            return PlanResult.Ok(new[] { ConstructionModule.Change(scene, id, opening.Data, after) });
        }
    }

    internal static class OpeningFields
    {
        /// <summary>Shape check of the payload fields that are present (all of them when <paramref name="requireAll"/>).</summary>
        internal static bool Valid(DataValue p, bool requireAll)
        {
            bool Field(string name, long min)
            {
                var v = p.Get(name);
                if (v == null) return !requireAll;
                return Structure.TryLong(v, out var n) && n >= min;
            }
            var def = p.Get("definitionRef");
            return Field("offsetMm", 0) && Field("widthMm", 1) && Field("sillMm", 0) && Field("heightMm", 1) &&
                   (def == null ? !requireAll : def.Kind == DataKind.Object);
        }
    }

    /// <summary>
    /// GEO-05 / GEO-T08: every opening of a wall lies within the wall (offset ≥ 0, end ≤ wall length, top ≤ wall height;
    /// edge clearance 0 as in the docs fixtures) and no two openings share wall area. Length is compared squared, so
    /// diagonal walls with a non-integral length are exact. Re-checked when an opening, its wall or a wall node moves.
    /// </summary>
    public sealed class OpeningRule : IProjectRule
    {
        public IReadOnlyList<Diagnostic> Validate(ProjectState proposed, ChangeSet changes)
        {
            var walls = new HashSet<EntityId>();
            var nodes = new HashSet<EntityId>();
            foreach (var c in changes.Changes)
                foreach (var side in new[] { c.Before, c.After })
                {
                    var kind = side?.Get("kind")?.String;
                    EntityId.TryParse(side?.Get("ownerId")?.String, out var owner);
                    EntityId.TryParse(side?.Get("entityId")?.String, out var self);
                    if (kind == EntityKinds.Opening) walls.Add(owner);
                    else if (kind == EntityKinds.WallSegment) walls.Add(self);
                    else if (kind == EntityKinds.WallNode) nodes.Add(self);
                }

            var result = new List<Diagnostic>();
            foreach (var scene in proposed.AllScenes())
            {
                var index = new WorldIndex(scene);
                var check = new List<WorldEntity>();
                foreach (var e in scene.Entities)
                    if (e.Kind == EntityKinds.WallSegment && (walls.Contains(e.Id) ||
                        nodes.Contains(e.Reference(ReferenceRoles.StartNode)) || nodes.Contains(e.Reference(ReferenceRoles.EndNode))))
                        check.Add(e);
                check.Sort((a, b) => a.Id.CompareTo(b.Id));
                foreach (var wall in check) CheckWall(index, wall, result);
            }
            return result;
        }

        private static void CheckWall(WorldIndex index, WorldEntity wall, List<Diagnostic> result)
        {
            var openings = new List<WorldEntity>(index.ChildrenOf(wall.Id, EntityKinds.Opening));
            if (openings.Count == 0) return;
            openings.Sort((a, b) => a.Id.CompareTo(b.Id));
            if (!index.TryGet(wall.Reference(ReferenceRoles.StartNode), out var s) || !index.TryGet(wall.Reference(ReferenceRoles.EndNode), out var e)) return;
            long len2 = ExactMath.LengthSquared(new Point2(s.XMm, s.ZMm), new Point2(e.XMm, e.ZMm));
            Structure.TryLong(wall.Data.Get("heightMm"), out var height);

            var specs = new List<OpeningSpec>(openings.Count);
            foreach (var o in openings)
            {
                Structure.TryLong(o.Data.Get("offsetMm"), out var offset);
                Structure.TryLong(o.Data.Get("widthMm"), out var width);
                Structure.TryLong(o.Data.Get("sillMm"), out var sill);
                Structure.TryLong(o.Data.Get("heightMm"), out var h);
                var spec = new OpeningSpec(offset, width, sill, h);
                // end^2 <= length^2 with end >= 0; BigInteger-free because coordinates are bounded by ExactMath.InRange.
                bool fits = width > 0 && h > 0 && sill >= 0 && offset >= 0 && spec.End <= 3037000499L &&
                            spec.End * spec.End <= len2 && spec.Top <= height;
                if (!fits) result.Add(new Diagnostic(GeometryError.OpeningOutsideWall, new[] { o.Id, wall.Id }));
                specs.Add(spec);
            }
            for (int i = 0; i < specs.Count; i++)
                for (int j = i + 1; j < specs.Count; j++)
                    if (OpeningRules.Overlap(specs[i], specs[j]))
                        result.Add(new Diagnostic(GeometryError.OpeningConflict, new[] { openings[i].Id, openings[j].Id }));
        }
    }
}
