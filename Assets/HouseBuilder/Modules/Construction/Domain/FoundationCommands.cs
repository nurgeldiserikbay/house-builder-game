using System.Collections.Generic;
using HouseBuilder.Core.Application;
using HouseBuilder.Core.Contracts.Data;
using HouseBuilder.Core.Contracts.Modules;
using HouseBuilder.Core.World.Geometry;
using HouseBuilder.Core.World.Model;

namespace HouseBuilder.Modules.Construction.Domain
{
    /// <summary>Structure rule codes from STRUCTURE_RULES STR-05 that are not geometry codes.</summary>
    public static class StructureError
    {
        public const string OutsidePlot = "OUTSIDE_PLOT";

        /// <summary>Walls cross or touch away from a shared node (candidate code, not yet in the docs error list).</summary>
        public const string WallCrossing = "WALL_CROSSING";
    }

    /// <summary>Reading helpers shared by the foundation planners and the support rules.</summary>
    internal static class Structure
    {
        internal static bool TryPoints(DataValue list, out List<Point2> points)
        {
            points = new List<Point2>();
            if (list == null || list.Kind != DataKind.Array || list.Items.Count < 3 || list.Items.Count > 4096) return false;
            foreach (var item in list.Items)
            {
                if (item?.Kind != DataKind.Object || !DecimalText.TryParseInt64(item.Get("xMm")?.String, out var x) ||
                    !DecimalText.TryParseInt64(item.Get("zMm")?.String, out var z)) return false;
                var p = new Point2(x, z);
                if (!ExactMath.InRange(p)) return false;
                points.Add(p);
            }
            return true;
        }

        internal static bool TryRing(DataValue list, out List<Point2> ring) => TryPoints(list, out ring) && PolygonRules.IsSimpleRing(ring);

        internal static bool TryLong(DataValue v, out long n)
        {
            n = 0;
            return v != null && v.Kind == DataKind.String && DecimalText.TryParseInt64(v.String, out n);
        }

        internal static bool Positive(DataValue v) => TryLong(v, out var n) && n > 0;

        /// <summary>Foundation ring in building coordinates; null when the stored polygon is not a simple ring.</summary>
        internal static List<Point2> Ring(WorldEntity foundation) => TryRing(foundation.Data.Get("polygon"), out var r) ? r : null;
    }

    /// <summary>
    /// game.construction.add_foundation v1: one foundation slab under a building. Elevation is the top surface the walls
    /// of a level at that elevation stand on; the slab reaches down by its thickness. Placement (inside the plot, resting
    /// on terrain) is checked by <see cref="FoundationPlacementRule"/>, wall contact by <see cref="WallSupportRule"/>.
    /// </summary>
    public sealed class AddFoundationPlanner : ICommandPlanner
    {
        public string TypeId => ConstructionModule.AddFoundation;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            if (command.PayloadVersion != 1 || !Structure.TryPoints(p.Get("polygon"), out var polygon) ||
                !Structure.Positive(p.Get("thicknessMm")) || !Structure.TryLong(p.Get("elevationMm"), out _) ||
                p.Get("definitionRef")?.Kind != DataKind.Object ||
                p.Get("buildingId")?.Kind != DataKind.String || !EntityId.TryParse(p.Get("buildingId").String, out var buildingId))
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            if (!PolygonRules.IsSimpleRing(polygon)) return PlanResult.Fail(GeometryError.InvalidPolygon);

            var scene = ConstructionModule.SceneOf(snapshot, buildingId, out var building);
            if (scene == null || building.Kind != EntityKinds.Building)
                return PlanResult.Fail(CommandError.ValidationFailed, "building_not_found", buildingId);

            var id = context.NewId("foundation");
            var foundation = DataValue.Object(new[]
            {
                ConstructionModule.M("entityId", DataValue.Of(id.ToString())),
                ConstructionModule.M("kind", DataValue.Of(EntityKinds.Foundation)),
                ConstructionModule.M("ownerId", DataValue.Of(buildingId.ToString())),
                ConstructionModule.M("polygon", p.Get("polygon")),
                ConstructionModule.M("thicknessMm", p.Get("thicknessMm")),
                ConstructionModule.M("elevationMm", p.Get("elevationMm")),
                ConstructionModule.M("definitionRef", p.Get("definitionRef")),
                ConstructionModule.M("components", DataValue.Array(new DataValue[0])),
            });
            return PlanResult.Ok(new[] { ConstructionModule.Change(scene, id, null, foundation) });
        }
    }

    /// <summary>
    /// game.construction.update_foundation v1: changes polygon, thickness, elevation or definition of one foundation.
    /// This is the main way to extend a house (STR-08): the support rule re-checks every wall of the building, so a
    /// shrink that leaves a wall hanging is rejected as a whole.
    /// </summary>
    public sealed class UpdateFoundationPlanner : ICommandPlanner
    {
        private static readonly string[] Fields = { "polygon", "thicknessMm", "elevationMm", "definitionRef" };

        public string TypeId => ConstructionModule.UpdateFoundation;
        public string OwnerModuleId => ConstructionModule.ModuleId;

        public PlanResult Plan(CommandEnvelope command, ProjectState snapshot, PlanningContext context)
        {
            var p = command.Payload;
            if (command.PayloadVersion != 1 || p.Get("foundationId")?.Kind != DataKind.String ||
                !EntityId.TryParse(p.Get("foundationId").String, out var id))
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            int present = 0;
            foreach (var f in Fields) if (p.Get(f) != null) present++;
            if (present == 0 ||
                (p.Get("polygon") != null && !Structure.TryPoints(p.Get("polygon"), out _)) ||
                (p.Get("thicknessMm") != null && !Structure.Positive(p.Get("thicknessMm"))) ||
                (p.Get("elevationMm") != null && !Structure.TryLong(p.Get("elevationMm"), out _)) ||
                (p.Get("definitionRef") != null && p.Get("definitionRef").Kind != DataKind.Object))
                return PlanResult.Fail(CommandError.ValidationFailed, "payload");
            if (p.Get("polygon") != null && !Structure.TryRing(p.Get("polygon"), out _)) return PlanResult.Fail(GeometryError.InvalidPolygon);

            var scene = ConstructionModule.SceneOf(snapshot, id, out var foundation);
            if (scene == null || foundation.Kind != EntityKinds.Foundation)
                return PlanResult.Fail(CommandError.ValidationFailed, "foundation_not_found", id);

            var after = foundation.Data;
            foreach (var f in Fields)
                if (p.Get(f) != null) after = after.With(f, p.Get(f));
            return PlanResult.Ok(new[] { ConstructionModule.Change(scene, id, foundation.Data, after) });
        }
    }

    /// <summary>
    /// STR-07 / STR-T13: a foundation is a simple ring inside the property boundary (building origin applied) and rests
    /// on the flat terrain: its bottom (elevation - thickness) is at or below the terrain base and its top at or above.
    /// Re-checked whenever a foundation, building, property or terrain changes, so shrinking the plot is caught too.
    /// </summary>
    public sealed class FoundationPlacementRule : IProjectRule
    {
        private static readonly HashSet<string> Triggers = new HashSet<string>
            { EntityKinds.Foundation, EntityKinds.Building, EntityKinds.Property, EntityKinds.Terrain };

        public IReadOnlyList<Diagnostic> Validate(ProjectState proposed, ChangeSet changes)
        {
            var scopes = new HashSet<EntityId>();
            foreach (var c in changes.Changes)
                if (Triggers.Contains(c.After?.Get("kind")?.String) || Triggers.Contains(c.Before?.Get("kind")?.String)) scopes.Add(c.ScopeId);

            var result = new List<Diagnostic>();
            foreach (var scene in proposed.AllScenes())
            {
                if (!scopes.Contains(scene.ScopeId)) continue;
                var index = new WorldIndex(scene);
                var foundations = new List<WorldEntity>();
                foreach (var e in scene.Entities) if (e.Kind == EntityKinds.Foundation) foundations.Add(e);
                foundations.Sort((a, b) => a.Id.CompareTo(b.Id));
                foreach (var f in foundations)
                {
                    var d = Check(index, f);
                    if (d != null) result.Add(d);
                }
            }
            return result;
        }

        private static Diagnostic Check(WorldIndex index, WorldEntity f)
        {
            var ring = Structure.Ring(f);
            if (ring == null) return new Diagnostic(GeometryError.InvalidPolygon, new[] { f.Id });
            if (!index.TryGet(f.OwnerId, out var building) || building.Kind != EntityKinds.Building ||
                !index.TryGet(building.OwnerId, out var property) || property.Kind != EntityKinds.Property ||
                !Structure.TryRing(property.Data.Get("boundaryPolygon"), out var boundary))
                return new Diagnostic(StructureError.OutsidePlot, new[] { f.Id }, "no_plot");

            var origin = building.Data.Get("localOrigin");
            Structure.TryLong(origin?.Get("xMm"), out var ox);
            Structure.TryLong(origin?.Get("zMm"), out var oz);
            var placed = new List<Point2>(ring.Count);
            foreach (var p in ring)
            {
                var q = new Point2(p.X + ox, p.Z + oz);
                if (!ExactMath.InRange(q)) return new Diagnostic(StructureError.OutsidePlot, new[] { f.Id });
                placed.Add(q);
            }
            if (!Containment.PathInside(placed, true, boundary)) return new Diagnostic(StructureError.OutsidePlot, new[] { f.Id });

            Structure.TryLong(f.Data.Get("elevationMm"), out var top);
            Structure.TryLong(f.Data.Get("thicknessMm"), out var thickness);
            var terrainId = property.Reference(ReferenceRoles.Terrain);
            if (!index.TryGet(terrainId, out var terrain) || !Structure.TryLong(terrain.Data.Get("baseElevationMm"), out var ground) ||
                top - thickness > ground || top < ground)
                return new Diagnostic(GeometryError.MissingSupport, new[] { f.Id }, "foundation_not_on_terrain");
            return null;
        }
    }

    /// <summary>
    /// STR-01 / STR-07 / STR-08 (first-release profile): every wall segment of a level stands on foundations of its
    /// building whose top equals the level elevation, and the union of those foundations covers the wall axis
    /// completely. Two adjacent foundations without a gap carry a wall across their joint; any gap is MISSING_SUPPORT
    /// (STR-T14). Re-checked when walls, nodes, foundations, levels or buildings change. Upper levels on slabs are R7.
    /// </summary>
    public sealed class WallSupportRule : IProjectRule
    {
        public IReadOnlyList<Diagnostic> Validate(ProjectState proposed, ChangeSet changes)
        {
            var levels = new HashSet<EntityId>();
            var buildings = new HashSet<EntityId>();
            foreach (var c in changes.Changes)
                foreach (var side in new[] { c.Before, c.After })
                {
                    var kind = side?.Get("kind")?.String;
                    EntityId.TryParse(side?.Get("ownerId")?.String, out var owner);
                    EntityId.TryParse(side?.Get("entityId")?.String, out var self);
                    if (kind == EntityKinds.WallSegment || kind == EntityKinds.WallNode) levels.Add(owner);
                    else if (kind == EntityKinds.Level) levels.Add(self);
                    else if (kind == EntityKinds.Foundation) buildings.Add(owner);
                    else if (kind == EntityKinds.Building) buildings.Add(self);
                }

            var result = new List<Diagnostic>();
            foreach (var scene in proposed.AllScenes())
            {
                var index = new WorldIndex(scene);
                var checkLevels = new List<WorldEntity>();
                foreach (var e in scene.Entities)
                    if (e.Kind == EntityKinds.Level && (levels.Contains(e.Id) || buildings.Contains(e.OwnerId))) checkLevels.Add(e);
                checkLevels.Sort((a, b) => a.Id.CompareTo(b.Id));
                foreach (var level in checkLevels) CheckLevel(index, level, result);
            }
            return result;
        }

        private static void CheckLevel(WorldIndex index, WorldEntity level, List<Diagnostic> result)
        {
            Structure.TryLong(level.Data.Get("elevationMm"), out var elevation);
            var rings = new List<IReadOnlyList<Point2>>();
            foreach (var f in index.ChildrenOf(level.OwnerId, EntityKinds.Foundation))
            {
                var ring = Structure.Ring(f);
                if (ring != null && Structure.TryLong(f.Data.Get("elevationMm"), out var top) && top == elevation) rings.Add(ring);
            }
            var walls = new List<WorldEntity>(index.ChildrenOf(level.Id, EntityKinds.WallSegment));
            walls.Sort((a, b) => a.Id.CompareTo(b.Id));
            foreach (var wall in walls)
            {
                if (!index.TryGet(wall.Reference(ReferenceRoles.StartNode), out var s) ||
                    !index.TryGet(wall.Reference(ReferenceRoles.EndNode), out var e)) continue; // invariants report dangling nodes
                if (!Containment.SegmentCovered(new Point2(s.XMm, s.ZMm), new Point2(e.XMm, e.ZMm), rings))
                    result.Add(new Diagnostic(GeometryError.MissingSupport, new[] { wall.Id }, "wall_not_on_foundation"));
            }
        }
    }
}
